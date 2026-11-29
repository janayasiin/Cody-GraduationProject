using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using CodyPlus.BLL.Mapping;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.CodingChallenges;
using CodyPlus.DAL.DTOs.StudentProgress;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static class JwtOwnershipChecks
{
    public static async Task RunAsync()
    {
        // A private in-memory SQLite database survives only while this connection is open.
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        MapsterConfig.RegisterMappings();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        var options = new JwtOptions { Issuer = "OwnershipChecks", Audience = "OwnershipChecks",
            Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)) };
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = options.Issuer, ["Jwt:Audience"] = options.Audience, ["Jwt:Key"] = options.Key
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddJwtAuthentication(builder.Configuration);
        builder.Services.AddCodingChallengeRateLimiting(builder.Configuration);
        builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseSqlite(connection));
        builder.Services.AddIdentityServices();
        builder.Services.AddScoped<IStageRepository, StageRepository>();
        builder.Services.AddScoped<IUserActivityProgressRepository, UserActivityProgressRepository>();
        builder.Services.AddScoped<ICodingChallengeRepository, CodingChallengeRepository>();
        builder.Services.AddScoped<ICodingChallengeHintRepository, CodingChallengeHintRepository>();
        LessonVideoTestFixtures.Register(builder.Services);
        builder.Services.AddScoped<IStudentProgressService, StudentProgressService>();
        builder.Services.AddScoped<ICodingChallengeService, CodingChallengeService>();
        builder.Services.Configure<Judge0Options>(_ => { });
        builder.Services.AddSingleton<IJudge0Client, FakeJudge0>();
        builder.Services.AddSingleton<IGeminiHintClient, FakeGemini>();
        builder.Services.AddControllers().AddApplicationPart(typeof(StudentProgressController).Assembly);
        await using var app = builder.Build();
        int activityId;
        int nextLessonId;
        var requestId = Guid.NewGuid();
        var bHintId = 0;
        List<(int Id, int ActivityId, DateTimeOffset CompletedAt)> bBefore;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.Users.AddRange(new ApplicationUser { Id = "a", UserName = "a", Email = "a@example.invalid", SecurityStamp = "stamp-a" },
                new ApplicationUser { Id = "b", UserName = "b", Email = "b@example.invalid", SecurityStamp = "stamp-b" },
                new ApplicationUser { Id = "admin", UserName = "admin", Email = "admin@example.invalid",
                    SecurityStamp = "stamp-admin", EmailConfirmed = true, IsDeactivated = false });
            var stages = new List<Stage>();
            int[] rewards = [10, 15, 20, 25, 30];
            for (var order = 1; order <= 5; order++)
            {
                var stage = new Stage { Order = order };
                for (var index = 1; index <= 5; index++)
                {
                    stage.Activities.Add(new Activity { Order = index, Type = (ActivityType)index,
                        XpReward = rewards[index - 1] });
                }
                stages.Add(stage);
                db.Stages.Add(stage);
            }
            await db.SaveChangesAsync();
            activityId = stages[0].Activities.Single(a => a.Order == 4).Id;
            nextLessonId = stages[1].Activities.Single(a => a.Order == 1).Id;
            db.CodingChallenges.Add(new CodingChallenge { ActivityId = activityId, Topic = "Output",
                ProblemStatement = "Print a greeting.", StarterCode = "#include <iostream>",
                TestCases = [new CodingChallengeTestCase { Order = 1, Input = "", ExpectedOutput = "hello", IsHidden = true }] });
            foreach (var user in new[] { "a", "b" })
            {
                foreach (var activity in stages[0].Activities.Where(a => a.Order <= (user == "a" ? 3 : 5)))
                {
                    db.UserActivityProgresses.Add(new UserActivityProgress { UserId = user,
                        ActivityId = activity.Id, CompletedAt = DateTimeOffset.UtcNow });
                }
            }
            var hint = new CodingChallengeHint { UserId = "b", ActivityId = activityId, HintNumber = 1,
                HintText = "Private guidance for B", Status = CodingChallengeHintStatus.Generated,
                RequestId = requestId, ReservationId = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow,
                GeneratedAt = DateTimeOffset.UtcNow };
            db.CodingChallengeHints.Add(hint);
            await db.SaveChangesAsync();
            bHintId = hint.Id;
            bBefore = (await db.UserActivityProgresses.AsNoTracking().Where(p => p.UserId == "b").ToListAsync())
                .Select(p => (p.Id, p.ActivityId, p.CompletedAt)).OrderBy(p => p.Id).ToList();
        }
        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        // This endpoint exists only in this disposable test host, never in the production app.
        var adminCalls = 0;
        app.MapGet("/__checks/admin", () => { adminCalls++; return Results.Ok(); })
            .RequireAuthorization(policy => policy.RequireRole("Admin"));
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
            string Token(string user, string role = "User") => new TokenService(Options.Create(options))
                .CreateAccessToken(new ApplicationUser { Id = user, Email = user + "@example.invalid",
                    SecurityStamp = $"stamp-{user}" }, [role]).AccessToken;
            async Task<HttpResponseMessage> Send(HttpMethod method, string route, string user, object? body = null, string role = "User")
            {
                using var request = new HttpRequestMessage(method, route);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(user, role));
                if (body != null) { request.Content = JsonContent.Create(body); }
                return await http.SendAsync(request);
            }
            var root = $"/api/coding-challenges/activities/{activityId}";
            using (var history = await Send(HttpMethod.Get, root + "/hints?userId=b", "a"))
            {
                var data = await history.Content.ReadFromJsonAsync<CodingChallengeHintHistoryResponse>();
                Check(history.StatusCode == HttpStatusCode.OK && data!.Hints.Count == 0 && data.HintsUsed == 0,
                    "A cannot retrieve B's stored hints through query input");
            }
            using (var hint = await Send(HttpMethod.Post, root + "/hint?userId=b", "a",
                new { requestId, sourceCode = "synthetic", userId = "b" }))
            {
                var data = await hint.Content.ReadFromJsonAsync<CodingChallengeHintResponse>();
                Check(hint.StatusCode == HttpStatusCode.OK && data!.Hint == "Mock guidance for A" && data.HintNumber == 1,
                    "B's request ID cannot replay B's hint; generation belongs to A");
            }
            using (var locked = await Send(HttpMethod.Post,
                $"/api/student-progress/activities/{nextLessonId}/complete-lesson?userId=b", "a",
                new { userId = "b", xp = 999, success = true }))
            {
                Check(locked.StatusCode == HttpStatusCode.Conflict,
                    "A cannot borrow B's unlocked stage by supplying B's ID");
            }
            using (var evaluated = await Send(HttpMethod.Post, root + "/evaluate?userId=b", "a",
                new { sourceCode = "synthetic", userId = "b", xp = 999, success = true }))
            {
                var data = await evaluated.Content.ReadFromJsonAsync<CodingChallengeEvaluationResponse>();
                Check(evaluated.StatusCode == HttpStatusCode.OK && data!.Status == "Completed",
                    "real evaluation with mocked Judge0 completes only A's challenge");
            }
            foreach (var user in new[] { "a", "b" })
            {
                using var progress = await Send(HttpMethod.Get, "/api/student-progress/me?userId=b", user);
                var data = await progress.Content.ReadFromJsonAsync<StudentProgressResponse>();
                Check(progress.StatusCode == HttpStatusCode.OK && data!.TotalXp == (user == "a" ? 70 : 100)
                    && data.CompletedActivitiesCount == (user == "a" ? 4 : 5), "JWT-scoped progress and XP for " + user);
            }
            using (var history = await Send(HttpMethod.Get, root + "/hints", "b"))
            {
                var data = await history.Content.ReadFromJsonAsync<CodingChallengeHintHistoryResponse>();
                Check(history.StatusCode == HttpStatusCode.OK && data!.Hints.Count == 1
                    && data.Hints[0].Hint == "Private guidance for B", "B's hint history remains unchanged");
            }
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var after = (await db.UserActivityProgresses.AsNoTracking().Where(p => p.UserId == "b").ToListAsync())
                    .Select(p => (p.Id, p.ActivityId, p.CompletedAt)).OrderBy(p => p.Id).ToList();
                Check(bBefore.SequenceEqual(after), "B's progress IDs and timestamps are unchanged");
                Check(await db.CodingChallengeHints.CountAsync(h => h.UserId == "a") == 1
                    && await db.CodingChallengeHints.CountAsync(h => h.UserId == "b") == 1
                    && await db.CodingChallengeHints.AnyAsync(h => h.Id == bHintId && h.UserId == "b"
                        && h.RequestId == requestId && h.HintText == "Private guidance for B"),
                    "hint writes stay scoped to A, preserving B's row");
            }
            using (var student = await Send(HttpMethod.Get, "/__checks/admin", "a"))
            {
                Check(student.StatusCode == HttpStatusCode.Forbidden && adminCalls == 0, "student receives 403 on test-only Admin probe");
            }
            using (var admin = await Send(HttpMethod.Get, "/__checks/admin", "admin", role: "Admin"))
            {
                Check(admin.StatusCode == HttpStatusCode.OK && adminCalls == 1, "Admin role mapping permits test-only Admin probe");
            }
        }
        finally
        {
            await app.StopAsync();
        }
        // await using disposes the app before the private SQLite connection/database.
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) { throw new Exception("FAIL JWT ownership: " + message); }
        Console.WriteLine("PASS JWT ownership: " + message);
    }

    private sealed class FakeJudge0 : IJudge0Client
    {
        public Task<Judge0ExecutionResult> ExecuteAsync(string sourceCode, string? stdin, CancellationToken cancellationToken) =>
            Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted, "hello"));
    }

    private sealed class FakeGemini : IGeminiHintClient
    {
        public Task<string> GetHintAsync(string topic, string problemStatement, string sourceCode, int hintNumber,
            IReadOnlyList<string> previousHints, CancellationToken cancellationToken) => Task.FromResult("Mock guidance for A");
    }
}
