using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.DTOs.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

internal static class StudentProgressApiChecks
{
    public static async Task RunAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "ProgressChecks", ["Jwt:Audience"] = "ProgressChecks", ["Jwt:Key"] = key
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connection));
        builder.Services.AddIdentityServices();
        builder.Services.AddJwtAuthentication(builder.Configuration);
        var service = new CapturedProgressService();
        builder.Services.AddSingleton<IStudentProgressService>(service);
        builder.Services.AddControllers().AddApplicationPart(typeof(StudentProgressController).Assembly);
        await using var app = builder.Build();
        var securityStamps = new Dictionary<string, string> { ["student-a"] = Guid.NewGuid().ToString("N"), ["student-b"] = Guid.NewGuid().ToString("N") };
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.Users.AddRange(securityStamps.Select(pair => new ApplicationUser
            { Id = pair.Key, UserName = pair.Key, Email = pair.Key + "@example.invalid", SecurityStamp = pair.Value }));
            await db.SaveChangesAsync();
        }
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        try
        {
            using var http = new HttpClient
            {
                BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
            };
            await JwtAuthorizationChecks.CheckRejectedTokensAsync(http, "/api/student-progress/me", key,
                "ProgressChecks", "ProgressChecks", () => service.UserIds.Count);
            Check((await http.GetAsync("/api/student-progress/me")).StatusCode == HttpStatusCode.Unauthorized, "anonymous 401");
            Check(service.UserIds.Count == 0, "anonymous request never invokes service");
            var tokens = new TokenService(app.Services.GetRequiredService<IOptions<JwtOptions>>());
            foreach (var id in new[] { "student-a", "student-b" })
            {
                var token = tokens.CreateAccessToken(new ApplicationUser { Id = id, Email = id + "@example.invalid", SecurityStamp = securityStamps[id] }, ["User"]).AccessToken;
                using var request = new HttpRequestMessage(HttpMethod.Get, "/api/student-progress/me?userId=someone-else");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Content = JsonContent.Create(new { userId = "body-user" });
                var response = await http.SendAsync(request);
                var body = await response.Content.ReadFromJsonAsync<StudentProgressResponse>();
                Check(response.StatusCode == HttpStatusCode.OK && body!.TotalXp == 10
                    && response.Headers.CacheControl?.NoStore == true, "authenticated 200 DTO and no-store");
                Check(service.UserIds.Last() == id, "only JWT subject forwarded; query/body ignored");
            }
            var calls = service.UserIds.Count;
            string Signed(IEnumerable<Claim> claims)
            {
                return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                    issuer: "ProgressChecks", audience: "ProgressChecks", claims: claims,
                    expires: DateTime.UtcNow.AddMinutes(5),
                    signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(key)), SecurityAlgorithms.HmacSha256)));
            }
            foreach (var token in new[]
            {
                "invalid-token",
                Signed([]),
                Signed([new Claim("sub", " ")]),
                Signed([new Claim("sub", "student-a"), new Claim("sub", "student-b")])
            })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/api/student-progress/me");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                Check((await http.SendAsync(request)).StatusCode == HttpStatusCode.Unauthorized, "invalid token/subject 401");
            }
            Check(service.UserIds.Count == calls, "invalid identities never invoke service");

            const string completionRoute = "/api/student-progress/activities/137/complete-lesson";
            Check((await http.PostAsync(completionRoute, null)).StatusCode == HttpStatusCode.Unauthorized, "anonymous POST 401");
            foreach (var invalidToken in new[]
            {
                "invalid-token", Signed([]), Signed([new Claim("sub", " ")]),
                Signed([new Claim("sub", "student-a"), new Claim("sub", "student-b")])
            })
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, completionRoute);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", invalidToken);
                Check((await http.SendAsync(request)).StatusCode == HttpStatusCode.Unauthorized, "invalid POST identity 401");
            }
            Check(service.CompletionCalls.Count == 0, "unauthorized POST never calls completion");
            foreach (var id in new[] { "student-a", "student-b" })
            {
                var token = tokens.CreateAccessToken(new ApplicationUser { Id = id, Email = id + "@example.invalid", SecurityStamp = securityStamps[id] }, ["User"]).AccessToken;
                foreach (var (outcome, expected) in new[]
                {
                    (LessonCompletionStatus.Completed, HttpStatusCode.OK),
                    (LessonCompletionStatus.AlreadyCompleted, HttpStatusCode.OK),
                    (LessonCompletionStatus.ActivityNotFound, HttpStatusCode.NotFound),
                    (LessonCompletionStatus.NotLesson, HttpStatusCode.BadRequest),
                    (LessonCompletionStatus.Locked, HttpStatusCode.Conflict)
                })
                {
                    service.NextCompletionStatus = outcome;
                    using var request = new HttpRequestMessage(HttpMethod.Post, completionRoute + "?userId=other&activityId=999&xp=999");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    // The action has no body-bound parameters; none of these fields may influence completion.
                    request.Content = JsonContent.Create(new
                    {
                        userId = "other", activityId = 999, xp = 999, completedAt = "2000-01-01", success = true
                    });
                    var response = await http.SendAsync(request);
                    var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
                    Check(response.StatusCode == expected && json.GetProperty("status").GetString() == outcome.ToString()
                        && json.EnumerateObject().Count() == 1 && response.Headers.CacheControl?.NoStore == true,
                        "POST outcome " + outcome);
                    Check(service.CompletionCalls.Last() == (id, 137), "POST uses JWT user and route activity only");
                }
                using var bodyless = new HttpRequestMessage(HttpMethod.Post, completionRoute);
                bodyless.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                service.NextCompletionStatus = LessonCompletionStatus.Completed;
                Check((await http.SendAsync(bodyless)).StatusCode == HttpStatusCode.OK, "bodyless POST supported");
            }
            Console.WriteLine("PASS: Lesson POST: all five HTTP/status outcomes, anonymous/invalid/ambiguous JWT 401, two-user isolation, route-only activity, client completion fields ignored, bodyless requests and no-store.");

            const string puzzleCompletionRoute = "/api/student-progress/activities/137/complete-puzzle";
            Check((await http.PostAsync(puzzleCompletionRoute, null)).StatusCode == HttpStatusCode.Unauthorized, "anonymous POST 401");
            foreach (var invalidToken in new[]
            {
                "invalid-token", Signed([]), Signed([new Claim("sub", " ")]),
                Signed([new Claim("sub", "student-a"), new Claim("sub", "student-b")])
            })
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, puzzleCompletionRoute);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", invalidToken);
                Check((await http.SendAsync(request)).StatusCode == HttpStatusCode.Unauthorized, "invalid POST identity 401");
            }
            Check(service.PuzzleCompletionCalls.Count == 0, "unauthorized POST never calls completion");
            foreach (var id in new[] { "student-a", "student-b" })
            {
                var token = tokens.CreateAccessToken(new ApplicationUser { Id = id, Email = id + "@example.invalid", SecurityStamp = securityStamps[id] }, ["User"]).AccessToken;
                foreach (var (outcome, expected) in new[]
                {
                    (PuzzleCompletionStatus.Completed, HttpStatusCode.OK),
                    (PuzzleCompletionStatus.AlreadyCompleted, HttpStatusCode.OK),
                    (PuzzleCompletionStatus.ActivityNotFound, HttpStatusCode.NotFound),
                    (PuzzleCompletionStatus.NotPuzzle, HttpStatusCode.BadRequest),
                    (PuzzleCompletionStatus.Locked, HttpStatusCode.Conflict)
                })
                {
                    service.NextPuzzleCompletionStatus = outcome;
                    using var request = new HttpRequestMessage(HttpMethod.Post, puzzleCompletionRoute + "?userId=other&activityId=999&xp=999");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    // The action has no body-bound parameters; none of these fields may influence completion.
                    request.Content = JsonContent.Create(new
                    {
                        userId = "other", activityId = 999, xp = 999, completedAt = "2000-01-01", success = true
                    });
                    var response = await http.SendAsync(request);
                    var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
                    Check(response.StatusCode == expected && json.GetProperty("status").GetString() == outcome.ToString()
                        && json.EnumerateObject().Count() == 1 && response.Headers.CacheControl?.NoStore == true,
                        "POST outcome " + outcome);
                    Check(service.PuzzleCompletionCalls.Last() == (id, 137), "POST uses JWT user and route activity only");
                }
                using var bodyless = new HttpRequestMessage(HttpMethod.Post, puzzleCompletionRoute);
                bodyless.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                service.NextPuzzleCompletionStatus = PuzzleCompletionStatus.Completed;
                Check((await http.SendAsync(bodyless)).StatusCode == HttpStatusCode.OK, "bodyless POST supported");
            }
            Console.WriteLine("PASS: Puzzle POST: all five HTTP/status outcomes, anonymous/invalid/ambiguous JWT 401, two-user isolation, route-only activity, client completion fields ignored, bodyless requests and no-store.");

            const string gameCompletionRoute = "/api/student-progress/activities/137/complete-game";
            Check((await http.PostAsync(gameCompletionRoute, null)).StatusCode == HttpStatusCode.Unauthorized, "Game anonymous POST 401");
            foreach (var invalidToken in new[]
            {
                "invalid-token", Signed([]), Signed([new Claim("sub", " ")]),
                Signed([new Claim("sub", "student-a"), new Claim("sub", "student-b")])
            })
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, gameCompletionRoute);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", invalidToken);
                Check((await http.SendAsync(request)).StatusCode == HttpStatusCode.Unauthorized, "Game invalid identity 401");
            }
            Check(service.GameCompletionCalls.Count == 0, "unauthorized Game request never calls service");
            foreach (var id in new[] { "student-a", "student-b" })
            {
                var token = tokens.CreateAccessToken(new ApplicationUser { Id = id, Email = id + "@example.invalid", SecurityStamp = securityStamps[id] }, ["User"]).AccessToken;
                foreach (var (outcome, expected) in new[]
                {
                    (GameCompletionStatus.Completed, HttpStatusCode.OK),
                    (GameCompletionStatus.AlreadyCompleted, HttpStatusCode.OK),
                    (GameCompletionStatus.ActivityNotFound, HttpStatusCode.NotFound),
                    (GameCompletionStatus.NotGame, HttpStatusCode.BadRequest),
                    (GameCompletionStatus.Locked, HttpStatusCode.Conflict)
                })
                {
                    service.NextGameCompletionStatus = outcome;
                    using var request = new HttpRequestMessage(HttpMethod.Post, gameCompletionRoute + "?userId=other&xp=999");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    request.Content = JsonContent.Create(new { userId = "other", xp = 999, completedAt = "2000-01-01", success = true });
                    var response = await http.SendAsync(request);
                    var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
                    Check(response.StatusCode == expected && json.GetProperty("status").GetString() == outcome.ToString()
                        && json.EnumerateObject().Count() == 1 && response.Headers.CacheControl?.NoStore == true,
                        "Game POST outcome " + outcome);
                    Check(service.GameCompletionCalls.Last() == (id, 137), "Game POST uses JWT user and route activity only");
                }
            }
            Console.WriteLine("PASS: Game POST: all outcomes, anonymous/invalid JWT 401, user isolation, route-only activity, no client completion fields, and no-store.");

            const string quizCompletionRoute = "/api/student-progress/activities/137/complete-quiz";
            Check((await http.PostAsync(quizCompletionRoute, null)).StatusCode == HttpStatusCode.Unauthorized, "Quiz anonymous POST 401");
            foreach (var invalidToken in new[]
            {
                "invalid-token", Signed([]), Signed([new Claim("sub", " ")]),
                Signed([new Claim("sub", "student-a"), new Claim("sub", "student-b")])
            })
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, quizCompletionRoute);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", invalidToken);
                Check((await http.SendAsync(request)).StatusCode == HttpStatusCode.Unauthorized, "Quiz invalid identity 401");
            }
            Check(service.QuizCompletionCalls.Count == 0, "unauthorized Quiz request never calls service");
            foreach (var id in new[] { "student-a", "student-b" })
            {
                var token = tokens.CreateAccessToken(new ApplicationUser { Id = id, Email = id + "@example.invalid", SecurityStamp = securityStamps[id] }, ["User"]).AccessToken;
                foreach (var (outcome, expected) in new[]
                {
                    (QuizCompletionStatus.Completed, HttpStatusCode.OK),
                    (QuizCompletionStatus.AlreadyCompleted, HttpStatusCode.OK),
                    (QuizCompletionStatus.ActivityNotFound, HttpStatusCode.NotFound),
                    (QuizCompletionStatus.NotQuiz, HttpStatusCode.BadRequest),
                    (QuizCompletionStatus.Locked, HttpStatusCode.Conflict)
                })
                {
                    service.NextQuizCompletionStatus = outcome;
                    using var request = new HttpRequestMessage(HttpMethod.Post, quizCompletionRoute + "?userId=other&xp=999");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    request.Content = JsonContent.Create(new { userId = "other", xp = 999, completedAt = "2000-01-01", success = true });
                    var response = await http.SendAsync(request);
                    var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
                    Check(response.StatusCode == expected && json.GetProperty("status").GetString() == outcome.ToString()
                        && json.EnumerateObject().Count() == 1 && response.Headers.CacheControl?.NoStore == true,
                        "Quiz POST outcome " + outcome);
                    Check(service.QuizCompletionCalls.Last() == (id, 137), "Quiz POST uses JWT user and route activity only");
                }
            }
            Console.WriteLine("PASS: Quiz POST: all outcomes, anonymous/invalid JWT 401, user isolation, route-only activity, no client completion fields, and no-store.");

            // Direct controller check ensures exact CancellationToken forwarding.
            using var cancellation = new CancellationTokenSource();
            var controller = new StudentProgressController(service)
            {
                ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "student-a")], "test"))
                    }
                }
            };
            await controller.GetMe(cancellation.Token);
            Check(service.LastToken == cancellation.Token, "controller forwards cancellation");
            await controller.CompletePuzzle(137, cancellation.Token);
            Check(service.LastToken == cancellation.Token, "Puzzle completion forwards cancellation");
            await controller.CompleteQuiz(137, cancellation.Token);
            Check(service.LastToken == cancellation.Token, "Quiz completion forwards cancellation");
            await controller.CompleteGame(137, cancellation.Token);
            Check(service.LastToken == cancellation.Token, "Game completion forwards cancellation");
            await controller.CompleteLesson(137, cancellation.Token);
            Check(service.LastToken == cancellation.Token, "completion forwards cancellation");
            Console.WriteLine("PASS: Student Progress API: anonymous/invalid JWT 401, missing/blank/duplicate subject 401, two users isolated by real JWT subjects, query/body user IDs ignored, 200 DTO, no-store and cancellation.");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception("FAIL: Student Progress API: " + message);
        }
    }

    private sealed class CapturedProgressService : IStudentProgressService
    {
        public Task<LessonCompletionStatus> CompleteLessonAsync(string userId, int activityId, CancellationToken cancellationToken = default)
        {
            CompletionCalls.Add((userId, activityId));
            LastToken = cancellationToken;
            return Task.FromResult(NextCompletionStatus);
        }

        public List<(string UserId, int ActivityId)> CompletionCalls { get; } = [];
        public LessonCompletionStatus NextCompletionStatus { get; set; } = LessonCompletionStatus.Completed;
        public Task<PuzzleCompletionStatus> CompletePuzzleAsync(string userId, int activityId, CancellationToken cancellationToken = default)
        {
            PuzzleCompletionCalls.Add((userId, activityId));
            LastToken = cancellationToken;
            return Task.FromResult(NextPuzzleCompletionStatus);
        }

        public List<(string UserId, int ActivityId)> PuzzleCompletionCalls { get; } = [];
        public PuzzleCompletionStatus NextPuzzleCompletionStatus { get; set; } = PuzzleCompletionStatus.Completed;
        public Task<GameCompletionStatus> CompleteGameAsync(string userId, int activityId, CancellationToken cancellationToken = default)
        {
            GameCompletionCalls.Add((userId, activityId));
            LastToken = cancellationToken;
            return Task.FromResult(NextGameCompletionStatus);
        }

        public List<(string UserId, int ActivityId)> GameCompletionCalls { get; } = [];
        public GameCompletionStatus NextGameCompletionStatus { get; set; } = GameCompletionStatus.Completed;
        public Task<QuizCompletionStatus> CompleteQuizAsync(string userId, int activityId, CancellationToken cancellationToken = default)
        {
            QuizCompletionCalls.Add((userId, activityId));
            LastToken = cancellationToken;
            return Task.FromResult(NextQuizCompletionStatus);
        }

        public List<(string UserId, int ActivityId)> QuizCompletionCalls { get; } = [];
        public QuizCompletionStatus NextQuizCompletionStatus { get; set; } = QuizCompletionStatus.Completed;
        public Task<CodingChallengeCompletionStatus> CompleteCodingChallengeAsync(string userId, int activityId,
            CancellationToken cancellationToken = default) => Task.FromResult(CodingChallengeCompletionStatus.Completed);
        public List<string> UserIds { get; } = [];
        public CancellationToken LastToken { get; private set; }

        public Task<StudentProgressResponse> GetProgressAsync(string userId, CancellationToken cancellationToken = default)
        {
            UserIds.Add(userId);
            LastToken = cancellationToken;
            return Task.FromResult(new StudentProgressResponse { TotalXp = 10, CompletedActivitiesCount = 1 });
        }
    }
}
