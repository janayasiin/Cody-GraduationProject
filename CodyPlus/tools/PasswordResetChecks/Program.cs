using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.Email;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.Authentication;
using CodyPlus.DAL.Models;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

// Isolated HTTP + real Identity/relational EF checks. No production settings, Gmail, or real accounts.
var path = Path.Combine(Path.GetTempPath(), $"CodyPlus-reset-{Guid.NewGuid():N}.db");
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseSqlite($"Data Source={path}"));
builder.Services.AddIdentityServices();
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.Configure<JwtOptions>(o => { o.Issuer = "Test"; o.Audience = "Test"; o.Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)); });
builder.Services.Configure<EmailConfirmationOptions>(o => o.PublicBaseUrl = "https://localhost:7219");
var mail = new CapturedEmail();
builder.Services.AddSingleton<IEmailSender>(mail);
builder.Services.AddScoped<ITokenService, TokenService>();
builder.Services.AddScoped<IAuthenticationService, AuthenticationService>();
builder.Services.AddPasswordResetRateLimiting();
builder.Services.AddControllers().AddApplicationPart(typeof(AuthController).Assembly);
await using var app = builder.Build();
app.UseRouting();
app.UseRateLimiter();
app.MapControllers();
const string email = "student@example.invalid", password = "Original1!Password", newPassword = "Changed2!Password";
string userId = "", adminId = "", adminHash = "";
async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action)
{
    await using var scope = app.Services.CreateAsyncScope();
    return await action(scope.ServiceProvider);
}
async Task ChangeFlow(Action<PasswordResetChallenge> change) => await InScope(async sp =>
{
    var db = sp.GetRequiredService<ApplicationDbContext>();
    var row = await db.PasswordResetChallenges.SingleAsync(c => c.UserId == userId);
    change(row); row.Version = Guid.NewGuid(); await db.SaveChangesAsync(); return true;
});
async Task SendCode() => await InScope(async sp => { await sp.GetRequiredService<IAuthenticationService>().SendPasswordResetCodeAsync(email); return true; });
async Task<VerifyPasswordResetCodeResponse?> Verify(string code) => await InScope(sp => sp.GetRequiredService<IAuthenticationService>()
    .VerifyPasswordResetCodeAsync(new() { Email = email, Code = code }));
async Task<PasswordResetResult> Reset(string token, string value) => await InScope(sp => sp.GetRequiredService<IAuthenticationService>()
    .ResetPasswordAsync(new() { ResetToken = token, NewPassword = value }));
async Task<LoginResult> Login(string value) => await InScope(sp => sp.GetRequiredService<IAuthenticationService>()
    .LoginAsync(new() { Email = email, Password = value }));
void Check(bool condition, string label)
{
    if (!condition) throw new Exception("FAIL: " + label);
    Console.WriteLine("PASS: " + label);
}
try
{
    await InScope(async sp =>
    {
        await sp.GetRequiredService<ApplicationDbContext>().Database.EnsureCreatedAsync();
        var roles = sp.GetRequiredService<RoleManager<IdentityRole>>();
        await roles.CreateAsync(new("User")); await roles.CreateAsync(new("Admin"));
        var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var admin = new ApplicationUser { UserName = "admin@example.invalid", Email = "admin@example.invalid", FullName = "Admin", EmailConfirmed = true };
        Check((await manager.CreateAsync(admin, password)).Succeeded, "isolated Admin fixture created");
        await manager.AddToRoleAsync(admin, "Admin"); adminId = admin.Id; adminHash = admin.PasswordHash!;
        return true;
    });
    await app.StartAsync();
    using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    async Task<HttpResponseMessage> Post(string route, object data) => await http.PostAsJsonAsync("/api/auth/" + route, data);
    var registration = await Post("register", new RegisterRequest { Email = email, FullName = "Student <script>", Password = password, ConfirmPassword = password });
    Check(registration.StatusCode == HttpStatusCode.Created, "Register HTTP 201");
    userId = (await registration.Content.ReadFromJsonAsync<RegisterResponse>())!.Id;
    Check((await Post("register", new RegisterRequest { Email = email, FullName = "Student", Password = password, ConfirmPassword = password })).StatusCode == HttpStatusCode.BadRequest, "duplicate Register HTTP 400");
    Check((await Post("login", new LoginRequest { Email = email, Password = password })).StatusCode == HttpStatusCode.Unauthorized, "unconfirmed Login HTTP 401");
    var link = WebUtility.HtmlDecode(Regex.Match(mail.Body, "href=\"([^\"]+)\"").Groups[1].Value);
    Check((await http.GetAsync(new Uri(link).PathAndQuery)).StatusCode == HttpStatusCode.OK, "confirm-email HTTP 200");
    Check((await Post("login", new LoginRequest { Email = email, Password = password })).StatusCode == HttpStatusCode.OK, "confirmed Login HTTP 200");
    Check(await InScope(async sp => await sp.GetRequiredService<UserManager<ApplicationUser>>().IsInRoleAsync((await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(userId))!, "User")), "Register still assigns User");
    var known = await Post("forgot-password", new { email });
    var code = mail.Code;
    var count = mail.Count;
    var unknown = await Post("forgot-password", new { email = "unknown@example.invalid" });
    Check(known.StatusCode == HttpStatusCode.OK && unknown.StatusCode == HttpStatusCode.OK
        && await known.Content.ReadAsStringAsync() == await unknown.Content.ReadAsStringAsync() && mail.Count == count, "known/unknown forgot HTTP 200 with identical body; only known gets mail");
    Check(Regex.IsMatch(code, "^[0-9]{6}$") && mail.Body.Contains("&lt;script&gt;") && mail.Body.Contains("10 minutes"), "six numeric digits and encoded branded email");
    Check(await InScope(async sp => { var row = await sp.GetRequiredService<ApplicationDbContext>().PasswordResetChallenges.SingleAsync(); return row.CodeHash != code && row.CodeHash.Length > 80 && row.ExpiresAt - row.CreatedAt == TimeSpan.FromMinutes(10); }), "salted hash persisted, no raw OTP, 10 minute expiry");
    Check((await Post("verify-password-reset-code", new { email, code = "abc123" })).StatusCode == HttpStatusCode.BadRequest, "malformed OTP HTTP 400");
    var wrong = code == "000000" ? "000001" : "000000";
    Check((await Post("verify-password-reset-code", new { email, code = wrong })).StatusCode == HttpStatusCode.BadRequest, "wrong OTP HTTP 400");
    var verified = await Post("verify-password-reset-code", new { email, code });
    Check(verified.StatusCode == HttpStatusCode.OK, "correct OTP HTTP 200");
    var authorization = (await verified.Content.ReadFromJsonAsync<VerifyPasswordResetCodeResponse>())!;
    Check((await Post("verify-password-reset-code", new { email, code })).StatusCode == HttpStatusCode.BadRequest, "used OTP HTTP 400");
    Check((await Login(password)).Session is not null, "verification alone does not change password");
    Check(await InScope(async sp => { var row = await sp.GetRequiredService<ApplicationDbContext>().PasswordResetChallenges.SingleAsync(); return row.AuthorizationTokenHash!.Length == 64 && row.AuthorizationTokenHash != authorization.ResetToken; }), "only reset authorization SHA256 hash stored");
    Check((await Post("reset-password", new { resetToken = new string('x', 86), newPassword })).StatusCode == HttpStatusCode.BadRequest, "unverified reset HTTP 400");
    Check((await Post("reset-password", new { resetToken = authorization.ResetToken, newPassword = "weak" })).StatusCode == HttpStatusCode.BadRequest, "Identity weak password HTTP 400");
    var reset = await Post("reset-password", new { resetToken = authorization.ResetToken, newPassword });
    Check(reset.StatusCode == HttpStatusCode.OK, "valid reset HTTP 200 after weak-password retry");
    Check((await Post("reset-password", new { resetToken = authorization.ResetToken, newPassword })).StatusCode == HttpStatusCode.BadRequest, "authorization replay HTTP 400");
    Check(await InScope(async sp => !await sp.GetRequiredService<ApplicationDbContext>().RefreshTokens.AnyAsync(t => t.UserId == userId && t.RevokedAt == null)), "existing refresh tokens all revoked");
    Check((await Post("login", new LoginRequest { Email = email, Password = password })).StatusCode == HttpStatusCode.Unauthorized, "old password Login HTTP 401");
    Check((await Post("login", new LoginRequest { Email = email, Password = newPassword })).StatusCode == HttpStatusCode.OK, "new password Login HTTP 200");
    await ChangeFlow(c => c.CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2));
    await SendCode(); code = mail.Code;
    await SendCode(); Check(mail.Code == code, "persistent resend cooldown");
    await ChangeFlow(c => c.CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2));
    Check((await Post("resend-password-reset-code", new { email })).StatusCode == HttpStatusCode.OK, "resend HTTP 200");
    Check(mail.Code != code && await Verify(code) is null, "resend replaces and invalidates old code");
    code = mail.Code;
    await ChangeFlow(c => c.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1));
    Check(await Verify(code) is null, "expired code rejected");
    await ChangeFlow(c => { c.CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2); });
    await SendCode(); code = mail.Code; wrong = code == "000000" ? "000001" : "000000";
    for (var i = 0; i < 5; i++) Check(await Verify(wrong) is null, "wrong guess rejected " + (i + 1));
    Check(await Verify(code) is null, "five failed attempts lock code even with correct value");
    await ChangeFlow(c => c.CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2));
    await SendCode(); var auth = (await Verify(mail.Code))!;
    await ChangeFlow(c => c.AuthorizationExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1));
    Check(!(await Reset(auth.ResetToken, password)).Succeeded, "expired reset authorization rejected");
    await ChangeFlow(c => c.CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2));
    await SendCode(); auth = (await Verify(mail.Code))!;
    await ChangeFlow(c => c.CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2));
    await SendCode(); Check(!(await Reset(auth.ResetToken, password)).Succeeded, "resend also invalidates prior reset authorization");
    mail.Fail = true; await ChangeFlow(c => c.CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2));
    var failedMail = await Post("forgot-password", new { email });
    Check(failedMail.StatusCode == HttpStatusCode.OK && await failedMail.Content.ReadAsStringAsync() == await unknown.Content.ReadAsStringAsync(), "SMTP failure stays generic HTTP 200");
    mail.Fail = false;
    await ChangeFlow(c => c.CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2));
    await SendCode(); code = mail.Code;
    var concurrent = await Task.WhenAll(Verify(code), Verify(code));
    Check(concurrent.Count(result => result is not null) == 1, "concurrent verification issues exactly one authorization");
    var winner = concurrent.Single(result => result is not null)!;
    var concurrentReset = await Task.WhenAll(Reset(winner.ResetToken, newPassword), Reset(winner.ResetToken, newPassword));
    Check(concurrentReset.Count(result => result.Succeeded) == 1, "concurrent reset succeeds exactly once");
    Check(await InScope(async sp => { var manager = sp.GetRequiredService<UserManager<ApplicationUser>>(); var admin = (await manager.FindByIdAsync(adminId))!; var student = (await manager.FindByIdAsync(userId))!; return admin.PasswordHash == adminHash && admin.EmailConfirmed && await manager.CheckPasswordAsync(admin, password) && await manager.IsInRoleAsync(admin, "Admin") && !await manager.IsInRoleAsync(student, "Admin"); }), "Admin fixture unchanged; student never Admin");
    HttpResponseMessage limited = null!;
    for (var i = 0; i < 21; i++) { limited = await Post("forgot-password", new { email = "unknown@example.invalid" }); if ((int)limited.StatusCode == 429) break; }
    Check((int)limited.StatusCode == 429, "reset endpoints per-IP limiter HTTP 429");
    Check((await Post("login", new LoginRequest { Email = email, Password = newPassword })).StatusCode == HttpStatusCode.OK, "reset rate limit does not affect existing Login");
    Console.WriteLine("All isolated password reset checks passed. No real email or existing database used.");
}
finally
{
    await app.StopAsync();
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    if (File.Exists(path)) File.Delete(path);
}

sealed class CapturedEmail : IEmailSender
{
    public string Body { get; private set; } = "";
    public int Count { get; private set; }
    public bool Fail { get; set; }
    public string Code => Regex.Match(Body, @">([0-9]{6})</div>").Groups[1].Value;
    public Task SendEmailAsync(string recipientEmail, string subject, string htmlBody, CancellationToken cancellationToken = default)
    {
        if (Fail) throw new InvalidOperationException("Simulated delivery failure");
        Body = htmlBody; Count++; return Task.CompletedTask;
    }
}
