using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.DTOs.Authentication;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class AuthenticationSecurityChecks
{
    public static async Task CheckLockoutAsync(IServiceProvider services)
    {
        const string email = "lockout@example.invalid";
        const string password = "Isolated1!Password";
        async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action)
        {
            await using var scope = services.CreateAsyncScope();
            return await action(scope.ServiceProvider);
        }
        async Task<LoginResult> Login(string value, string address = email)
        {
            return await InScope(sp => sp.GetRequiredService<IAuthenticationService>()
                .LoginAsync(new() { Email = address, Password = value }));
        }
        await InScope(async sp =>
        {
            var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            Check(manager.Options.Lockout.MaxFailedAccessAttempts == 5
                && manager.Options.Lockout.DefaultLockoutTimeSpan == TimeSpan.FromMinutes(15)
                && manager.Options.Lockout.AllowedForNewUsers, "Identity lockout configuration");
            var user = new ApplicationUser { UserName = email, Email = email, FullName = "Lockout fixture", EmailConfirmed = true };
            Check((await manager.CreateAsync(user, password)).Succeeded && user.LockoutEnabled, "new account supports lockout");
            return true;
        });
        const string unlockedEmail = "lockout-disabled@example.invalid";
        await InScope(async sp =>
        {
            var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = unlockedEmail,
                Email = unlockedEmail,
                FullName = "Lockout disabled fixture",
                EmailConfirmed = true
            };
            Check((await manager.CreateAsync(user, password)).Succeeded, "lockout-disabled account fixture created");
            Check((await manager.SetLockoutEnabledAsync(user, false)).Succeeded, "lockout disabled after Identity account creation");
            return true;
        });
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var result = await Login("Wrong1!Password", unlockedEmail);
            Check(result.Session == null && result.Code == AuthenticationCodes.InvalidCredentials,
                "lockout-disabled account still receives generic failure");
        }
        await InScope(async sp =>
        {
            var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await manager.FindByEmailAsync(unlockedEmail))!;
            Check(!await manager.GetLockoutEnabledAsync(user) && user.AccessFailedCount == 0 && user.LockoutEnd == null,
                "lockout-disabled account does not accumulate lockout state");
            return true;
        });
        Check((await Login(password, unlockedEmail)).Session != null,
            "lockout-disabled account can authenticate with correct credentials");
        const string persistenceEmail = "session-persistence@example.invalid";
        await InScope(async sp =>
        {
            var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser { UserName = persistenceEmail, Email = persistenceEmail,
                FullName = "Persistence fixture", EmailConfirmed = true };
            Check((await manager.CreateAsync(user, password)).Succeeded, "session-persistence fixture created");
            await manager.AccessFailedAsync(user);
            await manager.AccessFailedAsync(user);
            var db = sp.GetRequiredService<CodyPlus.DAL.Data.ApplicationDbContext>();
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectRefreshToken BEFORE INSERT ON RefreshTokens BEGIN SELECT RAISE(FAIL, 'test session persistence failure'); END;");
            return true;
        });
        var persistenceFailed = false;
        try
        {
            await Login(password, persistenceEmail);
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            persistenceFailed = true;
        }
        Check(persistenceFailed, "simulated refresh-token persistence failure reaches caller");
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<CodyPlus.DAL.Data.ApplicationDbContext>();
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectRefreshToken;");
            var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await manager.FindByEmailAsync(persistenceEmail))!;
            Check(user.AccessFailedCount == 2, "failed session persistence does not reset failed-attempt count");
            return true;
        });
        Check((await Login(password, persistenceEmail)).Session != null,
            "successful session persistence after failure succeeds");
        await InScope(async sp =>
        {
            var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await manager.FindByEmailAsync(persistenceEmail))!;
            Check(user.AccessFailedCount == 0, "failed-attempt count resets after persisted session succeeds");
            return true;
        });
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var result = await Login("Wrong1!Password");
            Check(result.Session == null && result.Code == AuthenticationCodes.InvalidCredentials
                && result.Error == "Invalid email or password.", "wrong password returns generic failure");
            await InScope(async sp =>
            {
                var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
                var user = (await manager.FindByEmailAsync(email))!;
                Check(await manager.IsLockedOutAsync(user) == (attempt == 5), $"lockout threshold attempt {attempt}");
                Check(user.AccessFailedCount == (attempt == 5 ? 0 : attempt), "Identity failed-attempt count persisted");
                if (attempt == 5)
                {
                    Check(user.LockoutEnd > DateTimeOffset.UtcNow.AddMinutes(14), "15-minute lockout persisted");
                }
                return true;
            });
        }
        var locked = await Login(password);
        var unknown = await Login(password, "unknown-lockout@example.invalid");
        Check(locked.Session == null && unknown.Session == null && locked.Code == unknown.Code
            && locked.Error == unknown.Error, "locked correct password and unknown account have identical failures");
        await InScope(async sp =>
        {
            var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await manager.FindByEmailAsync(email))!;
            Check((await manager.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(-1))).Succeeded, "simulate lockout expiry in isolated fixture");
            return true;
        });
        await Login("Wrong1!Password");
        await Login("Wrong1!Password");
        Check((await Login(password)).Session != null, "correct password succeeds after lockout expiry");
        await InScope(async sp =>
        {
            var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            Check((await manager.FindByEmailAsync(email))!.AccessFailedCount == 0, "successful authentication resets failed attempts");
            return true;
        });
        await Login("Wrong1!Password");
        await InScope(async sp =>
        {
            var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            Check((await manager.FindByEmailAsync(email))!.AccessFailedCount == 1, "failures restart at one after successful login");
            return true;
        });
    }

    public static async Task CheckRateLimitsAsync(X509Certificate2 certificate)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AuthenticationRateLimits:LoginPermitLimit"] = "30",
            ["AuthenticationRateLimits:RegisterPermitLimit"] = "30",
            ["AuthenticationRateLimits:LoginWindowMinutes"] = "1",
            ["AuthenticationRateLimits:RegisterWindowMinutes"] = "10"
        });
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSpaAntiforgery();
        builder.Services.AddAuthenticationRateLimiting(builder.Configuration);
        builder.Services.AddSingleton<IAuthenticationService, ThrowingAuthenticationService>();
        builder.Services.AddControllers().AddAuthenticationResponseCodes().AddApplicationPart(typeof(AuthController).Assembly);
        await using var app = builder.Build();
        app.UseRouting();
        app.UseRateLimiter();
        app.MapControllers();
        await app.StartAsync();
        try
        {
            using var handler = new HttpClientHandler
            {
                CookieContainer = new CookieContainer(),
                ServerCertificateCustomValidationCallback = (_, remote, _, _) => remote?.Thumbprint == certificate.Thumbprint
            };
            using var http = new HttpClient(handler)
            {
                BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
            };
            var csrf = await http.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
            var token = csrf.GetProperty("requestToken").GetString()!;
            for (var attempt = 1; attempt <= 31; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { }) };
                if (attempt != 1)
                {
                    request.Headers.Add("X-CSRF-TOKEN", token);
                }
                request.Headers.Add("X-Forwarded-For", $"192.0.2.{attempt}");
                request.Headers.Add("Forwarded", $"for=192.0.2.{attempt}");
                using var response = await http.SendAsync(request);
                Check(response.StatusCode == (attempt <= 30 ? HttpStatusCode.BadRequest : HttpStatusCode.TooManyRequests),
                    $"login rate limit request {attempt}, spoofed forwarding headers ignored");
            }
            for (var attempt = 1; attempt <= 31; attempt++)
            {
                using var response = await http.PostAsJsonAsync("/api/auth/register", new { });
                Check(response.StatusCode == (attempt <= 30 ? HttpStatusCode.BadRequest : HttpStatusCode.TooManyRequests),
                    $"independent registration quota request {attempt}");
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static void Check(bool condition, string label)
    {
        if (!condition)
        {
            throw new Exception("FAIL: " + label);
        }
        Console.WriteLine("PASS: " + label);
    }
}
