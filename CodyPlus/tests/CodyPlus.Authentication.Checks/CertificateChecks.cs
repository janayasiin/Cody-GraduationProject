using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using CodyPlus.BLL.Mapping;
using CodyPlus.BLL.Services.Account;
using CodyPlus.BLL.Services.Achievements;
using CodyPlus.BLL.Services.Certificates;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.SeedData;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.ExceptionHandling;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static class CertificateChecks
{
    public static async Task RunAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["Jwt:Issuer"] = "CertificateChecks", ["Jwt:Audience"] = "CertificateChecks"
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connection));
        builder.Services.AddIdentityServices();
        builder.Services.AddJwtAuthentication(builder.Configuration);
        builder.Services.AddRepositories();
        LessonVideoTestFixtures.Register(builder.Services);
        builder.Services.AddScoped<StudentProgressService>();
        builder.Services.AddScoped<IAchievementService, AchievementService>();
        builder.Services.AddScoped<IStudentProgressService, AchievementProgressService>();
        builder.Services.AddScoped<IAccountService, AccountService>();
        builder.Services.AddScoped<ICertificateService, CertificateService>();
        builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
        builder.Services.AddProblemDetails();
        builder.Services.AddControllers().AddApplicationPart(typeof(CertificatesController).Assembly);
        builder.Services.AddSwaggerDocumentation();
        MapsterConfig.RegisterMappings();
        await using var app = builder.Build();
        var users = new Dictionary<string, ApplicationUser>();
        var fixtures = new[]
        {
            (Id: "new", Count: 0, Eligible: false),
            (Id: "partial", Count: 7, Eligible: false),
            (Id: "four-stages", Count: 20, Eligible: false),
            (Id: "almost", Count: 24, Eligible: false),
            (Id: "all", Count: 25, Eligible: true),
            (Id: "deactivated", Count: 25, Eligible: true)
        };
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            await StageSeedData.SeedAsync(db);
            await ActivitySeedData.SeedAsync(db);
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            Check((await roles.CreateAsync(new IdentityRole("User"))).Succeeded, "isolated student role created");
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var activities = await db.Activities.OrderBy(activity => activity.Stage.Order).ThenBy(activity => activity.Order).ToListAsync();
            foreach (var fixture in fixtures)
            {
                var user = new ApplicationUser
                {
                    Id = fixture.Id, Email = fixture.Id + "@example.invalid", UserName = fixture.Id + "@example.invalid",
                    FullName = "Example " + fixture.Id, EmailConfirmed = true, IsDeactivated = fixture.Id == "deactivated"
                };
                Check((await manager.CreateAsync(user)).Succeeded && (await manager.AddToRoleAsync(user, "User")).Succeeded,
                    "isolated identity created: " + fixture.Id);
                users.Add(fixture.Id, user);
                db.UserActivityProgresses.AddRange(activities.Take(fixture.Count).Select(activity => new UserActivityProgress
                { UserId = fixture.Id, ActivityId = activity.Id, CompletedAt = DateTimeOffset.UtcNow }));
            }
            await db.SaveChangesAsync();
        }
        app.UseExceptionHandler();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapOpenApi();
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
            var tokens = new TokenService(app.Services.GetRequiredService<IOptions<JwtOptions>>());
            string Token(string id) => tokens.CreateAccessToken(users[id], ["User"]).AccessToken;
            async Task<HttpResponseMessage> Get(string? token = null, string suffix = "", object? body = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/api/certificates/me" + suffix);
                if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (body is not null) request.Content = JsonContent.Create(body);
                return await http.SendAsync(request);
            }
            async Task Verify(string id, bool eligible, string? name = null, string suffix = "", object? input = null)
            {
                using var response = await Get(Token(id), suffix, input);
                Check(response.StatusCode == HttpStatusCode.OK, id + " returns HTTP 200");
                var json = await response.Content.ReadFromJsonAsync<JsonElement>();
                Check(json.EnumerateObject().Select(property => property.Name).Order().SequenceEqual(new[] { "isEligible", "studentName" }),
                    "response has exactly eligibility and name");
                Check(json.GetProperty("isEligible").GetBoolean() == eligible
                    && json.GetProperty("studentName").GetString() == (name ?? "Example " + id),
                    id + " has authoritative eligibility and current account name");
                Check(response.Headers.CacheControl?.NoStore == true, "certificate metadata is not cached");
            }
            using (var anonymous = await Get())
                Check(anonymous.StatusCode == HttpStatusCode.Unauthorized, "anonymous access returns 401");
            using (var invalid = await Get("invalid-token"))
                Check(invalid.StatusCode == HttpStatusCode.Unauthorized, "invalid JWT returns 401");
            using (var inactive = await Get(Token("deactivated")))
                Check(inactive.StatusCode == HttpStatusCode.Unauthorized, "deactivated account returns 401 despite full completion");
            var missingToken = tokens.CreateAccessToken(new ApplicationUser
            { Id = "missing", Email = "missing@example.invalid", SecurityStamp = "not-a-real-stamp" }, ["User"]).AccessToken;
            using (var missing = await Get(missingToken))
                Check(missing.StatusCode == HttpStatusCode.Unauthorized, "JWT for nonexistent account returns 401");
            foreach (var fixture in fixtures.Where(fixture => fixture.Id != "deactivated"))
                await Verify(fixture.Id, fixture.Eligible);
            await Verify("new", false, suffix: "?studentId=all&userId=all&studentName=Other&isEligible=true&xp=500",
                input: new { studentId = "all", studentName = "Other", isEligible = true, completedActivitiesCount = 25 });
            await Verify("all", true, suffix: "?studentId=new&userId=new");
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var user = (await manager.FindByIdAsync("all"))!;
                user.FullName = "Updated Example Name";
                Check((await manager.UpdateAsync(user)).Succeeded, "isolated account name updated");
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Check(await db.UserActivityProgresses.CountAsync() == fixtures.Sum(fixture => fixture.Count)
                    && !await db.UserAchievements.AnyAsync() && !await db.UserLoginDays.AnyAsync() && !await db.RefreshTokens.AnyAsync(),
                    "certificate GET requests do not create progress, achievements, login days, or sessions");
                foreach (var activity in await db.Activities.ToListAsync()) activity.XpReward = 1000;
                await db.SaveChangesAsync();
            }
            await Verify("partial", false); // 7,000 configured XP cannot substitute for missing completions.
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                foreach (var activity in await db.Activities.ToListAsync()) activity.XpReward = 0;
                await db.SaveChangesAsync();
            }
            await Verify("all", true, "Updated Example Name"); // 0 configured XP does not negate full completion.
            using (var openApi = await http.GetAsync("/openapi/v1.json"))
            {
                Check(openApi.StatusCode == HttpStatusCode.OK, "OpenAPI generates successfully");
                using var document = JsonDocument.Parse(await openApi.Content.ReadAsStringAsync());
                var root = document.RootElement;
                var operation = root.GetProperty("paths").GetProperty("/api/certificates/me").GetProperty("get");
                var responses = operation.GetProperty("responses");
                Check(responses.EnumerateObject().Select(response => response.Name).Order().SequenceEqual(new[] { "200", "401", "500" }),
                    "OpenAPI documents the exact response statuses");
                var schema = responses.GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema");
                if (schema.TryGetProperty("$ref", out var reference))
                    schema = root.GetProperty("components").GetProperty("schemas").GetProperty(reference.GetString()!.Split('/').Last());
                Check(schema.GetProperty("properties").EnumerateObject().Select(property => property.Name).Order()
                    .SequenceEqual(new[] { "isEligible", "studentName" })
                    && operation.GetProperty("security").EnumerateArray().Any(security => security.TryGetProperty("Bearer", out _)),
                    "OpenAPI documents only the two response fields and Bearer security");
            }
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                db.Activities.Remove(await db.Activities.SingleAsync(activity => activity.Stage.Order == 5 && activity.Order == 5));
                await db.SaveChangesAsync();
            }
            using (var invalidCatalog = await Get(Token("all")))
            {
                var text = await invalidCatalog.Content.ReadAsStringAsync();
                Check(invalidCatalog.StatusCode == HttpStatusCode.InternalServerError
                    && invalidCatalog.Content.Headers.ContentType?.MediaType == "application/problem+json"
                    && !text.Contains("incorrectly configured", StringComparison.OrdinalIgnoreCase)
                    && !text.Contains("isEligible", StringComparison.Ordinal),
                    "malformed catalog fails closed through safe global error handling");
            }
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                db.Stages.RemoveRange(await db.Stages.ToListAsync());
                await db.SaveChangesAsync();
            }
            await Verify("all", false, "Updated Example Name");
            Console.WriteLine("Certificate offline checks passed using isolated SQLite; no PDF, providers, or existing databases.");
        }
        finally { await app.StopAsync(); }
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("FAIL Certificate: " + label);
        Console.WriteLine("PASS Certificate: " + label);
    }
}
