using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.DAL.DTOs.CodingChallenges;
using CodyPlus.DAL.Models;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

internal static class CodingChallengeApiChecks
{
    public static async Task RunAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "CodingChecks",
            ["Jwt:Audience"] = "CodingChecks",
            ["Jwt:Key"] = key,
            ["CodingChallengeRateLimits:RunPermitLimit"] = "2",
            ["CodingChallengeRateLimits:EvaluatePermitLimit"] = "10",
            ["CodingChallengeRateLimits:HintPermitLimit"] = "10",
            ["CodingChallengeRateLimits:WindowMinutes"] = "1"
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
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
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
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
                    { Id = userId, UserName = userId, Email = userId + "@example.invalid" }, ["User"]).AccessToken;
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
                { Id = "student-c", UserName = "student-c", Email = "student-c@example.invalid" }, ["User"]).AccessToken;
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

            using var hint = new HttpRequestMessage(HttpMethod.Post, root + "/hint")
                { Content = JsonContent.Create(new CodingChallengeHintRequest { SourceCode = "unfinished" }) };
            hint.Headers.Authorization = new AuthenticationHeaderValue("Bearer", finalToken);
            Check((await http.SendAsync(hint)).StatusCode == HttpStatusCode.OK
                && service.HintUsers.Last() == "student-c", "hint endpoint is authenticated");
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
            return Task.FromResult(new CodingChallengeResult<CodingChallengeHintResponse>
            {
                Status = CodingChallengeActionStatus.Success,
                Response = new CodingChallengeHintResponse { Hint = "Try a loop." }
            });
        }
    }
}
