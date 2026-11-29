using System.Security.Claims;
using System.Security.Cryptography;
using CodyPlus.BLL.Mapping;
using CodyPlus.BLL.Services.Achievements;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.Email;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.Authentication;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

internal static class AchievementChecks
{
    public static async Task RunAsync()
    {
        MapsterConfig.RegisterMappings();
        await using var connection = new SqliteConnection($"Data Source=AchievementChecks_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(o => o.UseSqlite(connection));
        services.AddScoped<ApplicationDbContext>(sp => new VerificationDbContext(sp.GetRequiredService<DbContextOptions<ApplicationDbContext>>()));
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityServices();
        services.AddRepositories();
        LessonVideoTestFixtures.Register(services);
        services.AddScoped<StudentProgressService>();
        services.AddScoped<IAchievementService, AchievementService>();
        services.AddScoped<IStudentProgressService, AchievementProgressService>();
        services.Configure<JwtOptions>(o => { o.Issuer = "Checks"; o.Audience = "Checks";
            o.Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)); });
        services.Configure<EmailConfirmationOptions>(o => o.PublicBaseUrl = "https://example.invalid");
        services.AddSingleton<ConfirmationEmailResendCooldown>();
        services.AddSingleton<IEmailSender, NoEmail>();
        services.AddScoped<ITokenService, TokenService>();
        services.AddScoped<IAuthenticationService, AuthenticationService>();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var activities = new List<Activity>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            foreach (var userId in new[] { "student", "other", "gap", "login-only", "completion-only", "utc", "threshold", "exact", "login-first", "completion-first" })
            {
                Check((await manager.CreateAsync(new ApplicationUser { Id = userId, Email = userId + "@example.invalid",
                    UserName = userId + "@example.invalid", EmailConfirmed = userId != "other" }, "Fixture1!Password")).Succeeded,
                    "isolated Identity fixture created");
            }
            int[] rewards = [10, 15, 20, 25, 30];
            for (var stageOrder = 1; stageOrder <= 5; stageOrder++)
            {
                var stage = new Stage { Id = stageOrder * 11, Order = stageOrder };
                for (var index = 0; index < 5; index++)
                {
                    var activity = new Activity { Id = 100 + stageOrder * 20 + index * 2,
                        Order = index + 1, Type = (ActivityType)(index + 1), XpReward = rewards[index] };
                    stage.Activities.Add(activity);
                    activities.Add(activity);
                }
                db.Stages.Add(stage);
            }
            await db.SaveChangesAsync();
        }

        async Task<AchievementsResponseWrapper> Read(string user)
        {
            await using var scope = provider.CreateAsyncScope();
            var response = await scope.ServiceProvider.GetRequiredService<IAchievementService>().GetAsync(user);
            return new AchievementsResponseWrapper(response);
        }
        async Task Evaluate(string user)
        {
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAchievementService>().AwardEligibleAsync(user);
        }
        async Task CompleteFixture(string user, Activity activity, DateTimeOffset at)
        {
            await using var scope = provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.UserActivityProgresses.Add(new UserActivityProgress { UserId = user, ActivityId = activity.Id, CompletedAt = at });
            await db.SaveChangesAsync();
        }
        async Task LoginDay(string user, DateTimeOffset at)
        {
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IUserLoginDayRepository>().RecordAsync(user, at);
        }

        Check((await Read("student")).Response.EarnedCount == 0, "GET returns six locked definitions without awarding");
        Check((await Read("student")).Response.Achievements.Count == 6, "six stable achievement codes");
        await using (var scope = provider.CreateAsyncScope())
        {
            var progress = scope.ServiceProvider.GetRequiredService<IStudentProgressService>();
            Check(await progress.CompleteGameAsync("student", activities[2].Id) == GameCompletionStatus.Locked, "locked completion preserved");
            await LessonVideoTestFixtures.CoverageAsync(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(), "student", activities[0].Id);
            await progress.CompleteLessonAsync("student", activities[0].Id);
            await progress.CompletePuzzleAsync("student", activities[1].Id);
            await progress.CompleteGameAsync("student", activities[2].Id);
            Check((await Read("student")).Has(AchievementCode.FirstGame), "automatic FirstGame with nonsequential IDs");
            await progress.CompleteCodingChallengeAsync("student", activities[3].Id);
        }
        Check((await Read("student")).Has(AchievementCode.FirstCodingChallenge), "automatic trusted Coding Challenge completion hook");
        // Quiz is fixture data only; no new Quiz completion implementation is introduced.
        await CompleteFixture("student", activities[4], now);
        await Evaluate("student");
        Check((await Read("student")).Has(AchievementCode.StageOneComplete), "all five Stage 1 activities required");
        Check(!(await Read("student")).Has(AchievementCode.Halfway), "100 XP does not earn Halfway");
        foreach (var activity in activities.Take(12)) { await CompleteFixture("threshold", activity, now); }
        await Evaluate("threshold");
        Check(!(await Read("threshold")).Has(AchievementCode.Halfway), "225 XP below threshold");
        await CompleteFixture("threshold", activities[12], now); // 245 XP
        await Evaluate("threshold");
        Check(!(await Read("threshold")).Has(AchievementCode.Halfway), "245 XP below threshold");
        await CompleteFixture("threshold", activities[13], now); // 270 XP
        await Evaluate("threshold");
        Check((await Read("threshold")).Has(AchievementCode.Halfway), "above 250 XP earns Halfway");
        foreach (var activity in activities.Take(10).Concat(new[] { activities[10], activities[11], activities[13] }))
        {
            await CompleteFixture("exact", activity, now);
        }
        await Evaluate("exact");
        Check((await Read("exact")).Has(AchievementCode.Halfway), "exactly 250 XP earns Halfway");
        Check(!(await Read("exact")).Has(AchievementCode.CodyPlusLegend), "incomplete stages do not earn Legend");
        foreach (var activity in activities.Skip(5)) { await CompleteFixture("student", activity, now); }
        await Evaluate("student");
        Check((await Read("student")).Has(AchievementCode.CodyPlusLegend), "all five stages and 500 XP earn Legend");

        DateTimeOffset Day(int offset) => new(today.AddDays(offset).ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
        foreach (var user in new[] { "login-first", "completion-first" })
        {
            for (var index = 0; index < 2; index++)
            {
                await CompleteFixture(user, activities[index], Day(-2 + index));
                await LoginDay(user, Day(-2 + index));
            }
            await using var scope = provider.CreateAsyncScope();
            var auth = scope.ServiceProvider.GetRequiredService<IAuthenticationService>();
            var progress = scope.ServiceProvider.GetRequiredService<IStudentProgressService>();
            if (user == "login-first")
            {
                await auth.LoginAsync(new() { Email = user + "@example.invalid", Password = "Fixture1!Password" });
                Check(!(await Read(user)).Has(AchievementCode.ThreeQualifyingDays), "login alone does not finish streak");
                await progress.CompleteGameAsync(user, activities[2].Id);
            }
            else
            {
                await progress.CompleteGameAsync(user, activities[2].Id);
                Check(!(await Read(user)).Has(AchievementCode.ThreeQualifyingDays), "completion alone does not finish streak");
                await auth.LoginAsync(new() { Email = user + "@example.invalid", Password = "Fixture1!Password" });
            }
            Check((await Read(user)).Has(AchievementCode.ThreeQualifyingDays), "automatic streak award for " + user);
        }
        foreach (var user in new[] { "gap", "login-only", "completion-only", "utc" })
        {
            for (var index = 0; index < 3; index++)
            {
                var day = user == "gap" && index == 2 ? Day(-5) : Day(-3 + index);
                if (user != "completion-only") { await LoginDay(user, day); await LoginDay(user, day.AddHours(1)); }
                if (user != "login-only") { await CompleteFixture(user, activities[index], day.ToOffset(TimeSpan.FromHours(14))); }
            }
            await Evaluate(user);
        }
        Check((await Read("utc")).Has(AchievementCode.ThreeQualifyingDays), "three UTC days intersect login and new completion dates");
        foreach (var user in new[] { "gap", "login-only", "completion-only" })
        {
            Check(!(await Read(user)).Has(AchievementCode.ThreeQualifyingDays), "nonqualifying dates rejected for " + user);
        }
        var originalAwards = (await Read("utc")).Response.Achievements.Where(a => a.IsEarned).Select(a => a.EarnedAt).ToArray();
        await Evaluate("utc");
        Check(originalAwards.SequenceEqual((await Read("utc")).Response.Achievements.Where(a => a.IsEarned).Select(a => a.EarnedAt)),
            "historical streak persists and re-evaluation preserves award timestamps");
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Check(await db.UserLoginDays.CountAsync(row => row.UserId == "utc") == 3, "duplicate logins do not create extra days");
            var before = await db.UserActivityProgresses.CountAsync(row => row.UserId == "student");
            await scope.ServiceProvider.GetRequiredService<IStudentProgressService>().CompleteGameAsync("student", activities[2].Id);
            Check(await db.UserActivityProgresses.CountAsync(row => row.UserId == "student") == before, "repeated completion adds no new qualifying day");
            var auth = scope.ServiceProvider.GetRequiredService<IAuthenticationService>();
            Check((await auth.LoginAsync(new LoginRequest { Email = "other@example.invalid", Password = "Fixture1!Password" })).Session == null,
                "unconfirmed login rejected");
            Check((await auth.LoginAsync(new LoginRequest { Email = "other@example.invalid", Password = "Wrong1!Password" })).Session == null,
                "wrong password rejected");
            Check(!await db.UserLoginDays.AnyAsync(row => row.UserId == "other"), "failed logins persist no login days");
            var session = (await auth.LoginAsync(new LoginRequest { Email = "student@example.invalid", Password = "Fixture1!Password" })).Session;
            Check(session != null && await db.UserLoginDays.AnyAsync(row => row.UserId == "student" && row.Date == today),
                "successful login records UTC day inside existing transaction");
            var days = await db.UserLoginDays.CountAsync();
            Check(await auth.RefreshAsync(session!.RawRefreshToken) != null, "refresh behavior preserved");
            Check(await db.UserLoginDays.CountAsync() == days, "refresh rotation records no login day");
            // The repository participates in its caller's transaction.
            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                await scope.ServiceProvider.GetRequiredService<IUserLoginDayRepository>().RecordAsync("other", now);
                await transaction.RollbackAsync();
            }
            Check(!await db.UserLoginDays.AnyAsync(row => row.UserId == "other"), "rolled-back login day is not persisted");
        }
        var calls = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            // Independent contexts/connections and worker threads exercise competing insert statements.
            await using var context = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(connection.ConnectionString).Options);
            await new UserAchievementRepository(context)
                .AddIfMissingAsync("student", AchievementCode.FirstGame, now.AddDays(1));
        }));
        await Task.WhenAll(calls);
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Check(await db.UserAchievements.CountAsync(row => row.UserId == "student" && row.Code == AchievementCode.FirstGame) == 1,
                "concurrent idempotent award requests retain one row");
            var service = scope.ServiceProvider.GetRequiredService<IAchievementService>();
            var controller = new AchievementsController(service)
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
                { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "other")], "test")) } } };
            var result = (OkObjectResult)await controller.GetMe(default);
            Check(((CodyPlus.DAL.DTOs.Achievements.AchievementsResponse)result.Value!).EarnedCount == 0,
                "controller reads JWT owner, not another student's awards");
            controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "student"), new Claim("sub", "other")], "test"));
            Check(await controller.GetMe(default) is UnauthorizedResult, "ambiguous subject rejected");
            db.UserLoginDays.RemoveRange(await db.UserLoginDays.Where(row => row.UserId == "utc").ToListAsync());
            await db.SaveChangesAsync();
        }
        await Evaluate("utc");
        Check((await Read("utc")).Has(AchievementCode.ThreeQualifyingDays), "stored award survives loss of current eligibility evidence");
        await AuthenticationSecurityChecks.CheckLockoutAsync(provider);
        await StudentProgressChecks.RunAsync();
        Console.WriteLine("Achievement offline checks passed. No existing database or external provider used.");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) { throw new Exception("FAIL Achievement: " + description); }
        Console.WriteLine("PASS Achievement: " + description);
    }

    private sealed record AchievementsResponseWrapper(CodyPlus.DAL.DTOs.Achievements.AchievementsResponse Response)
    {
        public bool Has(AchievementCode code) => Response.Achievements.Any(row => row.Code == code.ToString() && row.IsEarned);
    }

    private sealed class NoEmail : IEmailSender
    {
        public Task SendEmailAsync(string recipientEmail, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("Real email must not be used by achievement checks.");
        }
    }
}
