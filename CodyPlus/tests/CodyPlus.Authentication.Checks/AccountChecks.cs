using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using CodyPlus.BLL.Services.Account;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.Account;
using CodyPlus.DAL.Models;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.ExceptionHandling;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

internal static class AccountChecks
{
    public static async Task RunAsync(bool serviceOnly = false)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        { ["Jwt:Key"] = key, ["Jwt:Issuer"] = "AccountChecks", ["Jwt:Audience"] = "AccountChecks" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseSqlite(connection));
        builder.Services.AddIdentityServices();
        builder.Services.AddJwtAuthentication(builder.Configuration);
        builder.Services.AddScoped<AccountService>();
        var throwFailure = false;
        builder.Services.AddScoped<IAccountService>(sp => throwFailure ? new ThrowingService() : sp.GetRequiredService<AccountService>());
        builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
        builder.Services.AddProblemDetails();
        builder.Services.AddControllers().AddApplicationPart(typeof(AccountController).Assembly);
        await using var app = builder.Build();
        var securityStamps = new Dictionary<string, string?>();
        string? originalHash;
        string? originalStamp;
        string? originalUsername;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            Check((await roles.CreateAsync(new IdentityRole("User"))).Succeeded, "test role created");
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            foreach (var id in new[] { "a", "b" })
            {
                var user = new ApplicationUser { Id = id, Email = id + "@example.invalid", UserName = id + "@example.invalid",
                    FullName = "Original " + id, EmailConfirmed = true, Bio = id == "b" ? "B biography" : null };
                Check((await manager.CreateAsync(user, "Fixture1!Password")).Succeeded, "isolated user created");
                Check((await manager.AddToRoleAsync(user, "User")).Succeeded, "test role assigned");
            }
            var a = (await manager.FindByIdAsync("a"))!;
            securityStamps["a"] = a.SecurityStamp!;
            securityStamps["b"] = (await manager.FindByIdAsync("b"))!.SecurityStamp!;
            originalHash = a.PasswordHash; originalStamp = a.SecurityStamp; originalUsername = a.UserName;
        }
        if (serviceOnly)
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var service = scope.ServiceProvider.GetRequiredService<IAccountService>();
                Check((await service.GetAsync("missing")).Status == AccountStatus.AccountNotFound, "missing account rejected");
                Check((await service.UpdateAsync("a", new() { FullName = " " })).Status == AccountStatus.ValidationFailed,
                    "service rejects blank name");
                Check((await service.UpdateAsync("a", new() { FullName = new string('a', 101) })).Status == AccountStatus.ValidationFailed,
                    "service rejects oversized name");
                Check((await service.UpdateAsync("a", new() { FullName = "Valid", Bio = new string('b', 201) })).Status == AccountStatus.ValidationFailed,
                    "service rejects oversized bio");
                var saved = await service.UpdateAsync("a", new() { FullName = "  اسم الطالب  ", Bio = "  C++  " });
                Check(saved.Status == AccountStatus.Success && saved.Account!.FullName == "اسم الطالب" && saved.Account.Bio == "C++",
                    "service trims Unicode name and bio");
                Check((await service.UpdateAsync("a", new() { FullName = " " + new string('n', 100) + " ",
                    Bio = " " + new string('b', 200) + " " })).Status == AccountStatus.Success, "normalized boundary lengths accepted");
                foreach (var bio in new string?[] { null, "", "   " })
                {
                    var cleared = await service.UpdateAsync("a", new() { FullName = "Student", Bio = bio });
                    Check(cleared.Status == AccountStatus.Success && cleared.Account!.Bio == null, "service clears blank bio");
                }
                using var cancelled = new CancellationTokenSource();
                cancelled.Cancel();
                var rejected = false;
                try { await service.UpdateAsync("a", new() { FullName = "Cancelled" }, cancelled.Token); }
                catch (OperationCanceledException) { rejected = true; }
                Check(rejected, "cancelled update rejected");
            }
            await using (var stale = app.Services.CreateAsyncScope())
            {
                await stale.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync("a");
                await using (var winner = app.Services.CreateAsyncScope())
                {
                    Check((await winner.ServiceProvider.GetRequiredService<IAccountService>().UpdateAsync("a", new() { FullName = "Winner" }))
                        .Status == AccountStatus.Success, "winner update saved");
                }
                Check((await stale.ServiceProvider.GetRequiredService<IAccountService>().UpdateAsync("a", new() { FullName = "Stale" }))
                    .Status == AccountStatus.Conflict, "real Identity concurrency conflict handled");
            }
            await using (var verification = app.Services.CreateAsyncScope())
            {
                var manager = verification.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var a = (await manager.FindByIdAsync("a"))!;
                var b = (await manager.FindByIdAsync("b"))!;
                Check(a.FullName == "Winner" && a.Bio == null && a.PasswordHash == originalHash && a.SecurityStamp == originalStamp
                    && a.UserName == originalUsername && a.EmailConfirmed && a.Email == "a@example.invalid"
                    && (await manager.GetRolesAsync(a)).SequenceEqual(["User"]), "fresh scope verifies persistence and protected fields");
                Check(b.FullName == "Original b" && b.Bio == "B biography", "other account unchanged");
                var db = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Check(!await db.UserActivityProgresses.AnyAsync() && !await db.RefreshTokens.AnyAsync(), "progress and tokens unchanged");
            }
            Console.WriteLine("Account service checks passed without HTTP or external services.");
            return;
        }
        app.UseExceptionHandler();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
            var tokens = new TokenService(app.Services.GetRequiredService<IOptions<JwtOptions>>());
            string Token(string id) => tokens.CreateAccessToken(new ApplicationUser
            { Id = id, Email = id + "@example.invalid", SecurityStamp = securityStamps.GetValueOrDefault(id) ?? "not-a-real-user" }, ["User"]).AccessToken;
            async Task<HttpResponseMessage> Send(HttpMethod method, object? body = null, string? token = null)
            {
                using var request = new HttpRequestMessage(method, "/api/account/me?userId=b");
                if (token != null) { request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token); }
                if (body != null) { request.Content = JsonContent.Create(body); }
                return await http.SendAsync(request);
            }
            async Task<HttpResponseMessage> ChangePassword(object body, string? token)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/account/change-password")
                { Content = JsonContent.Create(body) };
                if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                return await http.SendAsync(request);
            }
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Put })
            {
                using var anonymous = await Send(method, new { fullName = "Test" });
                Check(anonymous.StatusCode == HttpStatusCode.Unauthorized, "anonymous " + method + " rejected");
                foreach (var invalid in new[] { "invalid-token", Signed([]), Signed([new Claim("sub", " ")]),
                    Signed([new Claim("sub", "a"), new Claim("sub", "b")]), Token("deleted-user") })
                {
                    using var rejected = await Send(method, new { fullName = "Test" }, invalid);
                    Check(rejected.StatusCode == HttpStatusCode.Unauthorized, "invalid/missing account identity rejected");
                }
            }
            string Signed(IEnumerable<Claim> claims) => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                issuer: "AccountChecks", audience: "AccountChecks", claims: claims, expires: DateTime.UtcNow.AddMinutes(5),
                signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(key)), SecurityAlgorithms.HmacSha256)));
            using (var saved = await Send(HttpMethod.Put, new { fullName = "  اسم الطالب  ", bio = "  Learning C++  ",
                userId = "b", email = "changed@example.invalid", roles = new[] { "Admin" }, passwordHash = "bad", xp = 999 }, Token("a")))
            {
                var data = await saved.Content.ReadFromJsonAsync<AccountResponse>();
                Check(saved.StatusCode == HttpStatusCode.OK && data!.Id == "a" && data.FullName == "اسم الطالب"
                    && data.Bio == "Learning C++" && data.Email == "a@example.invalid" && data.Roles.SequenceEqual(["User"]),
                    "normalization, ownership and read-only fields");
                Check(saved.Headers.CacheControl?.NoStore == true, "PUT no-store");
            }
            using (var read = await Send(HttpMethod.Get, token: Token("a")))
            {
                var json = await read.Content.ReadFromJsonAsync<JsonElement>();
                Check(read.StatusCode == HttpStatusCode.OK && json.GetProperty("bio").GetString() == "Learning C++"
                    && json.EnumerateObject().Count() == 5 && read.Headers.CacheControl?.NoStore == true,
                    "fresh request persists data and exposes only five safe fields");
            }
            foreach (var body in new object[] { new { fullName = " " }, new { bio = "missing name" },
                new { fullName = new string('n', 101) }, new { fullName = "Valid", bio = new string('b', 201) } })
            {
                using var invalid = await Send(HttpMethod.Put, body, Token("a"));
                Check(invalid.StatusCode == HttpStatusCode.BadRequest, "invalid lengths/required name return 400");
            }
            using (var boundary = await Send(HttpMethod.Put, new { fullName = " " + new string('n', 100) + " ",
                bio = " " + new string('b', 200) + " " }, Token("a")))
            {
                Check(boundary.StatusCode == HttpStatusCode.OK, "trimmed 100/200 boundaries accepted");
            }
            foreach (var bio in new string?[] { null, "", "   " })
            {
                using var cleared = await Send(HttpMethod.Put, new { fullName = "Student", bio }, Token("a"));
                var data = await cleared.Content.ReadFromJsonAsync<AccountResponse>();
                Check(cleared.StatusCode == HttpStatusCode.OK && data!.Bio == null, "blank bio normalized to null");
            }
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var a = (await manager.FindByIdAsync("a"))!;
                var b = (await manager.FindByIdAsync("b"))!;
                Check(a.PasswordHash == originalHash && a.SecurityStamp == originalStamp && a.UserName == originalUsername
                    && a.EmailConfirmed && a.Email == "a@example.invalid" && await manager.IsInRoleAsync(a, "User")
                    && !await manager.IsInRoleAsync(a, "Admin"), "protected Identity fields preserved");
                Check(b.FullName == "Original b" && b.Bio == "B biography", "other student's data untouched");
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Check(!await db.UserActivityProgresses.AnyAsync() && !await db.RefreshTokens.AnyAsync(), "no progress/token writes");
                var service = scope.ServiceProvider.GetRequiredService<IAccountService>();
                Check((await service.UpdateAsync("a", new() { FullName = " " })).Status == AccountStatus.ValidationFailed,
                    "service independently enforces validation");
            }
            // Force a real Identity optimistic-concurrency conflict using a separately loaded stale user.
            await using (var staleScope = app.Services.CreateAsyncScope())
            {
                var manager = staleScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                await manager.FindByIdAsync("a");
                using var winner = await Send(HttpMethod.Put, new { fullName = "Winner" }, Token("a"));
                Check(winner.StatusCode == HttpStatusCode.OK, "concurrent winner saved");
                var result = await staleScope.ServiceProvider.GetRequiredService<IAccountService>()
                    .UpdateAsync("a", new() { FullName = "Stale" });
                Check(result.Status == AccountStatus.Conflict, "Identity concurrency conflict returns controlled result");
            }
            using (var anonymousPassword = await ChangePassword(new { currentPassword = "Fixture1!Password", newPassword = "Updated2!Password" }, null))
                Check(anonymousPassword.StatusCode == HttpStatusCode.Unauthorized, "password change requires authentication");
            var tokenBeforePasswordChange = Token("a");
            using (var wrongCurrent = await ChangePassword(new { currentPassword = "wrong", newPassword = "Updated2!Password" }, tokenBeforePasswordChange))
            {
                var body = await wrongCurrent.Content.ReadFromJsonAsync<JsonElement>();
                Check(wrongCurrent.StatusCode == HttpStatusCode.BadRequest
                    && body.GetProperty("code").GetString() == "CurrentPasswordInvalid",
                    "password change rejects an incorrect current password");
            }
            using (var weakNew = await ChangePassword(new { currentPassword = "Fixture1!Password", newPassword = "weak" }, tokenBeforePasswordChange))
            {
                var body = await weakNew.Content.ReadFromJsonAsync<JsonElement>();
                Check(weakNew.StatusCode == HttpStatusCode.BadRequest && body.GetProperty("code").GetString() == "NewPasswordInvalid",
                    "password change enforces the existing Identity password policy");
            }
            using (var changed = await ChangePassword(new { currentPassword = "Fixture1!Password", newPassword = "Updated2!Password" }, tokenBeforePasswordChange))
            {
                var body = await changed.Content.ReadFromJsonAsync<JsonElement>();
                Check(changed.StatusCode == HttpStatusCode.OK && body.GetProperty("status").GetString() == "PasswordChanged"
                    && changed.Headers.CacheControl?.NoStore == true,
                    "authenticated student can change password without a forced-first-login flag");
            }
            using (var staleToken = await Send(HttpMethod.Get, token: tokenBeforePasswordChange))
                Check(staleToken.StatusCode == HttpStatusCode.Unauthorized, "password change invalidates the old access JWT");
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var user = (await manager.FindByIdAsync("a"))!;
                securityStamps["a"] = user.SecurityStamp!;
                Check(!await manager.CheckPasswordAsync(user, "Fixture1!Password")
                    && await manager.CheckPasswordAsync(user, "Updated2!Password")
                    && user.PasswordHash != "Updated2!Password",
                    "new password is Identity-hashed and replaces the old password");
            }
            using (var newJwt = await Send(HttpMethod.Get, token: Token("a")))
                Check(newJwt.StatusCode == HttpStatusCode.OK, "fresh JWT works after password change");
            throwFailure = true;
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Put })
            {
                using var failed = await Send(method, new { fullName = "Valid" }, Token("a"));
                var text = await failed.Content.ReadAsStringAsync();
                Check(failed.StatusCode == HttpStatusCode.InternalServerError
                    && failed.Content.Headers.ContentType?.MediaType == "application/problem+json"
                    && !text.Contains("PRIVATE_ACCOUNT_FAILURE"), "unexpected failures use safe global ProblemDetails");
            }
            using (var failedPassword = await ChangePassword(new { currentPassword = "x", newPassword = "y" }, Token("a")))
            {
                var text = await failedPassword.Content.ReadAsStringAsync();
                Check(failedPassword.StatusCode == HttpStatusCode.InternalServerError
                    && !text.Contains("PRIVATE_ACCOUNT_FAILURE"), "unexpected password-change failures use safe ProblemDetails");
            }
        }
        finally { await app.StopAsync(); }
        Console.WriteLine("Account offline checks passed; no SQL Server or external services used.");
    }

    private static void Check(bool value, string message)
    {
        if (!value) { throw new Exception("FAIL Account: " + message); }
        Console.WriteLine("PASS Account: " + message);
    }

    private sealed class ThrowingService : IAccountService
    {
        public Task<AccountResult> GetAsync(string userId, CancellationToken cancellationToken = default) => throw new Exception("PRIVATE_ACCOUNT_FAILURE");
        public Task<AccountResult> UpdateAsync(string userId, UpdateAccountRequest request, CancellationToken cancellationToken = default) => throw new Exception("PRIVATE_ACCOUNT_FAILURE");
        public Task<PasswordChangeStatus> ChangePasswordAsync(string userId, string currentPassword, string newPassword, CancellationToken cancellationToken = default) => throw new Exception("PRIVATE_ACCOUNT_FAILURE");
    }
}
