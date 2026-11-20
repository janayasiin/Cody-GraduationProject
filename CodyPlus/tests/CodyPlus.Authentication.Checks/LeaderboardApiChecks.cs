using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.Leaderboard;
using CodyPlus.DAL.DTOs.Leaderboard;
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

internal static class LeaderboardApiChecks
{
    public static async Task RunAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        { ["Jwt:Key"] = key, ["Jwt:Issuer"] = "LeaderboardChecks", ["Jwt:Audience"] = "LeaderboardChecks" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connection));
        builder.Services.AddIdentityServices();
        builder.Services.AddJwtAuthentication(builder.Configuration);
        var service = new CapturedService();
        builder.Services.AddSingleton<ILeaderboardService>(service);
        builder.Services.AddControllers().AddApplicationPart(typeof(LeaderboardController).Assembly);
        await using var app = builder.Build();
        var securityStamps = new Dictionary<string, string> { ["a"] = Guid.NewGuid().ToString("N"), ["b"] = Guid.NewGuid().ToString("N") };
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
            using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
            string Signed(IEnumerable<Claim> claims) => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                issuer: "LeaderboardChecks", audience: "LeaderboardChecks", claims: claims, expires: DateTime.UtcNow.AddMinutes(5),
                signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(key)), SecurityAlgorithms.HmacSha256)));
            foreach (var token in new string?[] { null, "invalid-token", Signed([]), Signed([new Claim("sub", " ")]),
                Signed([new Claim("sub", "a"), new Claim("sub", "b")]) })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/api/leaderboard");
                if (token != null) { request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token); }
                using var response = await http.SendAsync(request);
                Check(response.StatusCode == HttpStatusCode.Unauthorized && service.Calls.Count == 0,
                    "anonymous/invalid/ambiguous identity rejected before service");
            }
            var tokens = new TokenService(app.Services.GetRequiredService<IOptions<JwtOptions>>());
            foreach (var id in new[] { "a", "b" })
            {
                var token = tokens.CreateAccessToken(new ApplicationUser { Id = id, Email = id + "@example.invalid", SecurityStamp = securityStamps[id] }, ["User"]).AccessToken;
                foreach (var suffix in new[] { "", "&limit=3", "&limit=100" })
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, "/api/leaderboard?userId=someone-else" + suffix);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using var response = await http.SendAsync(request);
                    var data = await response.Content.ReadFromJsonAsync<LeaderboardResponse>();
                    var expectedLimit = suffix == "" ? 20 : suffix == "&limit=3" ? 3 : 100;
                    Check(response.StatusCode == HttpStatusCode.OK && service.Calls.Last() == (id, expectedLimit)
                        && data != null && response.Headers.CacheControl?.NoStore == true,
                        "JWT owner and valid/default limit forwarded with no-store");
                }
                foreach (var limit in new[] { "2", "101", "not-an-integer" })
                {
                    var before = service.Calls.Count;
                    using var request = new HttpRequestMessage(HttpMethod.Get, "/api/leaderboard?limit=" + limit);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using var response = await http.SendAsync(request);
                    Check(response.StatusCode == HttpStatusCode.BadRequest && service.Calls.Count == before,
                        "invalid limit rejected before service");
                }
            }
            Console.WriteLine("Leaderboard JWT API checks passed.");
        }
        finally { await app.StopAsync(); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) { throw new Exception("FAIL Leaderboard API: " + message); }
        Console.WriteLine("PASS Leaderboard API: " + message);
    }

    private sealed class CapturedService : ILeaderboardService
    {
        public List<(string UserId, int Limit)> Calls { get; } = [];
        public Task<LeaderboardResponse> GetAsync(string userId, int limit = 20, CancellationToken cancellationToken = default)
        {
            Calls.Add((userId, limit));
            return Task.FromResult(new LeaderboardResponse());
        }
    }
}
