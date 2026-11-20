using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using CodyPlus.BLL.Services.Achievements;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.DAL.DTOs.Achievements;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

internal static class AchievementApiChecks
{
    public static async Task RunAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "AchievementChecks", ["Jwt:Audience"] = "AchievementChecks",
            ["Jwt:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connection));
        builder.Services.AddIdentityServices();
        builder.Services.AddJwtAuthentication(builder.Configuration);
        var service = new CapturedService();
        builder.Services.AddSingleton<IAchievementService>(service);
        builder.Services.AddControllers().AddApplicationPart(typeof(AchievementsController).Assembly);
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
            using var anonymous = await http.GetAsync("/api/achievements/me");
            if (anonymous.StatusCode != HttpStatusCode.Unauthorized || service.Users.Count != 0)
            {
                throw new Exception("Anonymous achievement request was not rejected before service execution.");
            }
            using var malformed = new HttpRequestMessage(HttpMethod.Get, "/api/achievements/me");
            malformed.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "invalid-token");
            using var rejected = await http.SendAsync(malformed);
            if (rejected.StatusCode != HttpStatusCode.Unauthorized || service.Users.Count != 0)
            {
                throw new Exception("Invalid bearer token reached achievement service.");
            }
            var tokens = new TokenService(app.Services.GetRequiredService<IOptions<JwtOptions>>());
            foreach (var id in new[] { "a", "b" })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/api/achievements/me?userId=someone-else");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                    tokens.CreateAccessToken(new ApplicationUser { Id = id, Email = id + "@example.invalid", SecurityStamp = securityStamps[id] }, ["User"]).AccessToken);
                using var response = await http.SendAsync(request);
                if (response.StatusCode != HttpStatusCode.OK || service.Users.Last() != id || response.Headers.CacheControl?.NoStore != true)
                {
                    throw new Exception("Achievement response did not use the JWT owner and no-store.");
                }
            }
            Console.WriteLine("Achievement API checks passed: JWT required, owner scoped, no-store, read-only service.");
        }
        finally { await app.StopAsync(); }
    }

    private sealed class CapturedService : IAchievementService
    {
        public List<string> Users { get; } = [];
        public Task<AchievementsResponse> GetAsync(string userId, CancellationToken cancellationToken = default)
        {
            Users.Add(userId);
            return Task.FromResult(new AchievementsResponse());
        }
        public Task AwardEligibleAsync(string userId, CancellationToken cancellationToken = default)
        {
            throw new Exception("GET must never award achievements.");
        }
    }
}
