using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.DAL.DTOs.CodingChallenges;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

internal static class CodingChallengeApiChecks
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
            ["Jwt:Issuer"] = "CodingChecks",
            ["Jwt:Audience"] = "CodingChecks",
            ["Jwt:Key"] = key,
            // One anonymous smoke request plus the existing two authorized requests.
            ["CodingChallengeRateLimits:RunPermitLimit"] = "3",
            ["CodingChallengeRateLimits:EvaluatePermitLimit"] = "10",
            ["CodingChallengeRateLimits:HintPermitLimit"] = "10",
            ["CodingChallengeRateLimits:WindowMinutes"] = "1"
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connection));
        builder.Services.AddIdentityServices();
        builder.Services.AddJwtAuthentication(builder.Configuration);
        builder.Services.AddAuthenticationRateLimiting(builder.Configuration);
        builder.Services.AddPasswordResetRateLimiting();
        builder.Services.AddEmailConfirmationRateLimiting();
        builder.Services.AddPuzzleRateLimiting();
        builder.Services.AddCodingChallengeRateLimiting(builder.Configuration);
        var service = new CapturedCodingChallengeService();
        builder.Services.AddSingleton<ICodingChallengeService>(service);
        builder.Services.AddControllers().AddApplicationPart(typeof(CodingChallengesController).Assembly);
        await using var app = builder.Build();
        var securityStamps = new Dictionary<string, string>
        {
            ["student-a"] = Guid.NewGuid().ToString("N"), ["student-b"] = Guid.NewGuid().ToString("N"),
            ["student-c"] = Guid.NewGuid().ToString("N")
        };
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.Users.AddRange(securityStamps.Select(pair => new ApplicationUser
            { Id = pair.Key, UserName = pair.Key, Email = pair.Key + "@example.invalid", SecurityStamp = pair.Value }));
            await db.SaveChangesAsync();
        }
        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        try
        {
            using var http = new HttpClient
            {
                BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
                    .Features.Get<IServerAddressesFeature>()!.Addresses.Single())
            };
            const string root = "/api/coding-challenges/activities/404";
            await JwtAuthorizationChecks.CheckRejectedTokensAsync(http, root, key,
                "CodingChecks", "CodingChecks", () => service.Calls);
            foreach (var suffix in new[] { "/run", "/hint", "/hints" })
            {
                using var request = new HttpRequestMessage(suffix == "/hints" ? HttpMethod.Get : HttpMethod.Post,
                    root + suffix);
                request.Content = JsonContent.Create(new { sourceCode = "synthetic", requestId = Guid.NewGuid() });
                using var response = await http.SendAsync(request);
                Check(response.StatusCode == HttpStatusCode.Unauthorized && service.Calls == 0,
                    "anonymous " + suffix + " returns 401 without invoking service");
            }
            Check((await http.GetAsync(root)).StatusCode == HttpStatusCode.Unauthorized,
                "coding challenge GET requires authentication");
            Check((await http.PostAsJsonAsync(root + "/evaluate", new { sourceCode = "int main() {}" })).StatusCode
                == HttpStatusCode.Unauthorized, "coding challenge POST requires authentication");

            string Signed(IEnumerable<Claim> claims)
            {
                return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                    issuer: "CodingChecks", audience: "CodingChecks", claims: claims,
                    expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(
                        new SymmetricSecurityKey(Convert.FromBase64String(key)), SecurityAlgorithms.HmacSha256)));
            }
            foreach (var token in new[]
            {
                "invalid-token", Signed([]), Signed([new Claim("sub", " ")]),
                Signed([new Claim("sub", "student-a"), new Claim("sub", "student-b")])
            })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, root);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                Check((await http.SendAsync(request)).StatusCode == HttpStatusCode.Unauthorized,
                    "invalid JWT subject is rejected");
            }
            Check(service.Calls == 0, "unauthenticated/invalid JWT requests never reach the service");

            var tokens = new TokenService(app.Services.GetRequiredService<IOptions<JwtOptions>>());
            foreach (var userId in new[] { "student-a", "student-b" })
            {
                var token = tokens.CreateAccessToken(new ApplicationUser
                    { Id = userId, UserName = userId, Email = userId + "@example.invalid", SecurityStamp = securityStamps[userId] }, ["User"]).AccessToken;
                using var get = new HttpRequestMessage(HttpMethod.Get, root + "?userId=attacker");
                get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                var getResponse = await http.SendAsync(get);
                Check(getResponse.StatusCode == HttpStatusCode.OK
                    && getResponse.Headers.CacheControl?.NoStore == true,
                    "authenticated GET returns no-store challenge response");
                Check(service.GetUsers.Last() == userId, "GET uses only the JWT subject");

                using var run = new HttpRequestMessage(HttpMethod.Post, root + "/run")
                {
                    Content = JsonContent.Create(new
                    {
                        sourceCode = "safe source",
                        stdin = "sample",
                        userId = "attacker",
                        xp = 999,
                        completedAt = "2100-01-01T00:00:00Z",
                        success = true,
                        evaluationResult = "Accepted"
                    })
                };
                run.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                var firstRun = await http.SendAsync(run);
                Check(firstRun.StatusCode == HttpStatusCode.OK && service.RunUsers.Last() == userId
                    && service.RunRequests.Last().SourceCode == "safe source"
                    && service.RunRequests.Last().Stdin == "sample",
                    "run accepts only source/stdin and binds identity to JWT even when extra fields are sent");
            }

            var finalToken = tokens.CreateAccessToken(new ApplicationUser
                { Id = "student-c", UserName = "student-c", Email = "student-c@example.invalid", SecurityStamp = securityStamps["student-c"] }, ["User"]).AccessToken;
            using var limited = new HttpRequestMessage(HttpMethod.Post, root + "/run")
                { Content = JsonContent.Create(new RunCodeRequest { SourceCode = "code" }) };
            limited.Headers.Authorization = new AuthenticationHeaderValue("Bearer", finalToken);
            limited.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.250");
            Check((await http.SendAsync(limited)).StatusCode == HttpStatusCode.TooManyRequests,
                "per-IP run rate limit returns 429 after the configured quota");

            using var evaluate = new HttpRequestMessage(HttpMethod.Post, root + "/evaluate")
                { Content = JsonContent.Create(new EvaluateCodingChallengeRequest { SourceCode = "source" }) };
            evaluate.Headers.Authorization = new AuthenticationHeaderValue("Bearer", finalToken);
            var evaluated = await http.SendAsync(evaluate);
            var evaluationBody = await evaluated.Content.ReadFromJsonAsync<CodingChallengeEvaluationResponse>();
            Check(evaluated.StatusCode == HttpStatusCode.OK && evaluationBody!.Status == "Completed"
                && service.EvaluateUsers.Last() == "student-c", "evaluate uses authenticated identity and machine-readable status");

            var hintRequestId = Guid.NewGuid();
            using var hint = new HttpRequestMessage(HttpMethod.Post, root + "/hint")
                { Content = JsonContent.Create(new CodingChallengeHintRequest
                    { RequestId = hintRequestId, SourceCode = "unfinished" }) };
            hint.Headers.Authorization = new AuthenticationHeaderValue("Bearer", finalToken);
            var hintResponse = await http.SendAsync(hint);
            Check(hintResponse.StatusCode == HttpStatusCode.OK && service.HintUsers.Last() == "student-c"
                && service.HintRequests.Last().RequestId == hintRequestId,
                "hint endpoint requires and forwards the caller request ID");

            using var missingRequestId = new HttpRequestMessage(HttpMethod.Post, root + "/hint")
                { Content = JsonContent.Create(new { sourceCode = "unfinished" }) };
            missingRequestId.Headers.Authorization = new AuthenticationHeaderValue("Bearer", finalToken);
            var callsBeforeInvalidHintRequests = service.Calls;
            Check((await http.SendAsync(missingRequestId)).StatusCode == HttpStatusCode.BadRequest
                && service.Calls == callsBeforeInvalidHintRequests,
                "missing hint request ID is rejected before service execution");

            using var invalidRequestId = new HttpRequestMessage(HttpMethod.Post, root + "/hint")
                { Content = new StringContent("{\"requestId\":\"not-a-uuid\",\"sourceCode\":\"unfinished\"}",
                    System.Text.Encoding.UTF8, "application/json") };
            invalidRequestId.Headers.Authorization = new AuthenticationHeaderValue("Bearer", finalToken);
            Check((await http.SendAsync(invalidRequestId)).StatusCode == HttpStatusCode.BadRequest
                && service.Calls == callsBeforeInvalidHintRequests,
                "invalid hint request ID is rejected without service execution");

            service.NextHintStatus = CodingChallengeActionStatus.HintReservationUnavailable;
            using var unavailableHint = new HttpRequestMessage(HttpMethod.Post, root + "/hint")
                { Content = JsonContent.Create(new CodingChallengeHintRequest
                    { RequestId = Guid.NewGuid(), SourceCode = "unfinished" }) };
            unavailableHint.Headers.Authorization = new AuthenticationHeaderValue("Bearer", finalToken);
            var unavailableResponse = await http.SendAsync(unavailableHint);
            var unavailableBody = await unavailableResponse.Content.ReadFromJsonAsync<CodingChallengeHintStatusResponse>();
            Check(unavailableResponse.StatusCode == HttpStatusCode.ServiceUnavailable
                && unavailableResponse.Headers.RetryAfter?.Delta == TimeSpan.FromSeconds(5)
                && unavailableBody?.Status == CodingChallengeActionStatus.HintReservationUnavailable.ToString()
                && unavailableBody.HintsUsed == 1 && unavailableBody.HintsRemaining == 2,
                "reservation lock timeout returns safe retryable 503 without changing quota");
            service.NextHintStatus = CodingChallengeActionStatus.Success;

            using var history = new HttpRequestMessage(HttpMethod.Get, root + "/hints?userId=attacker");
            history.Headers.Authorization = new AuthenticationHeaderValue("Bearer", finalToken);
            var historyResponse = await http.SendAsync(history);
            var historyBody = await historyResponse.Content.ReadFromJsonAsync<CodingChallengeHintHistoryResponse>();
            Check(historyResponse.StatusCode == HttpStatusCode.OK && historyResponse.Headers.CacheControl?.NoStore == true
                && historyBody?.HintsRemaining == 3 && service.HintHistoryUsers.Last() == "student-c",
                "hint history is authenticated, no-store, and bound to JWT subject");
        }
        finally
        {
            await app.StopAsync();
        }
        Console.WriteLine("Coding Challenge API checks passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception("FAIL Coding Challenge API: " + message);
        }
        Console.WriteLine("PASS Coding Challenge API: " + message);
    }

    private sealed class CapturedCodingChallengeService : ICodingChallengeService
    {
        public int Calls { get; private set; }
        public List<string> GetUsers { get; } = [];
        public List<string> RunUsers { get; } = [];
        public List<RunCodeRequest> RunRequests { get; } = [];
        public List<string> EvaluateUsers { get; } = [];
        public List<string> HintUsers { get; } = [];
        public List<string> HintHistoryUsers { get; } = [];
        public List<CodingChallengeHintRequest> HintRequests { get; } = [];
        public CodingChallengeActionStatus NextHintStatus { get; set; } = CodingChallengeActionStatus.Success;

        public Task<CodingChallengeResult<CodingChallengeResponse>> GetAsync(string userId, int activityId,
            CancellationToken cancellationToken)
        {
            Calls++;
            GetUsers.Add(userId);
            return Task.FromResult(new CodingChallengeResult<CodingChallengeResponse>
            {
                Status = CodingChallengeActionStatus.Success,
                Response = new CodingChallengeResponse { ActivityId = activityId, Topic = "loops", ProblemStatement = "sum" }
            });
        }

        public Task<CodingChallengeResult<CodeRunResponse>> RunAsync(string userId, int activityId,
            RunCodeRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            RunUsers.Add(userId);
            RunRequests.Add(request);
            return Task.FromResult(new CodingChallengeResult<CodeRunResponse>
            {
                Status = CodingChallengeActionStatus.Success,
                Response = new CodeRunResponse { Status = "Accepted", Stdout = "ok" }
            });
        }

        public Task<CodingChallengeResult<CodingChallengeEvaluationResponse>> EvaluateAsync(string userId, int activityId,
            EvaluateCodingChallengeRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            EvaluateUsers.Add(userId);
            return Task.FromResult(new CodingChallengeResult<CodingChallengeEvaluationResponse>
            {
                Status = CodingChallengeActionStatus.Completed,
                Response = new CodingChallengeEvaluationResponse { Status = "Completed", CompletionStatus = "Completed" }
            });
        }

        public Task<CodingChallengeResult<CodingChallengeHintResponse>> GetHintAsync(string userId, int activityId,
            CodingChallengeHintRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            HintUsers.Add(userId);
            HintRequests.Add(request);
            return Task.FromResult(new CodingChallengeResult<CodingChallengeHintResponse>
            {
                Status = NextHintStatus,
                HintsUsed = 1,
                HintsRemaining = 2,
                Response = new CodingChallengeHintResponse { Hint = "Try a loop.", HintNumber = 1,
                    HintsUsed = 1, HintsRemaining = 2, RequestId = request.RequestId ?? Guid.NewGuid() }
            });
        }

        public Task<CodingChallengeResult<CodingChallengeHintHistoryResponse>> GetHintHistoryAsync(string userId,
            int activityId, CancellationToken cancellationToken)
        {
            Calls++;
            HintHistoryUsers.Add(userId);
            return Task.FromResult(new CodingChallengeResult<CodingChallengeHintHistoryResponse>
            {
                Status = CodingChallengeActionStatus.Success,
                Response = new CodingChallengeHintHistoryResponse { HintsRemaining = 3 }
            });
        }
    }
}
