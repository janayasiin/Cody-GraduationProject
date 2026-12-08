using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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

// Authentication-only takes precedence so no unrelated SQL or live selector can run.
if (!args.Contains("--authentication-only", StringComparer.OrdinalIgnoreCase))
{
    if (args.Contains("--offline-provider-logging-checks", StringComparer.OrdinalIgnoreCase))
    {
        await ExecutionProviderLoggingChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-auth-input-bounds-checks", StringComparer.OrdinalIgnoreCase))
    {
        await AuthenticationInputBoundsChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-coding-battle-authentication-checks", StringComparer.OrdinalIgnoreCase))
    {
        await CodingBattleAuthenticationChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-coding-battle-token-checks", StringComparer.OrdinalIgnoreCase))
    {
        await CodingBattleTokenChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-coding-battle-retention-checks", StringComparer.OrdinalIgnoreCase))
    {
        await CodingBattleChecks.RunRetentionChecksAsync();
        return;
    }
    if (args.Contains("--offline-coding-battle-question-checks", StringComparer.OrdinalIgnoreCase))
    {
        await CodingBattleProviderChecks.RunQuestionChecksAsync();
        return;
    }
    if (args.Contains("--offline-coding-battle-release-checks", StringComparer.OrdinalIgnoreCase))
    {
        await CodingBattleReleaseChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-coding-battle-provider-checks", StringComparer.OrdinalIgnoreCase))
    {
        await CodingBattleProviderChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-coding-battle-hub-checks", StringComparer.OrdinalIgnoreCase))
    {
        await CodingBattleHubChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-coding-battle-core-checks", StringComparer.OrdinalIgnoreCase))
    {
        await CodingBattleChecks.RunAsync();
        return;
    }
    if (args.Contains("--lesson-video-offline-checks", StringComparer.OrdinalIgnoreCase))
    {
        LessonVideoProgressChecks.RunOffline();
        return;
    }
    if (args.Contains("--learning-sql-regressions", StringComparer.OrdinalIgnoreCase))
    {
        CodyPlus.BLL.Mapping.MapsterConfig.RegisterMappings();
        await LessonCompletionChecks.RunAsync();
        await PuzzleChecks.RunAsync();
        await PuzzleCompletionChecks.RunAsync();
        await GameCompletionChecks.RunAsync();
        await CodingChallengeSqlChecks.RunAsync();
        return;
    }
    if (args.Contains("--lesson-video-sql-checks", StringComparer.OrdinalIgnoreCase))
    {
        await LessonVideoProgressChecks.RunSqlAsync();
        return;
    }
    if (args.Contains("--offline-refresh-logout-checks", StringComparer.OrdinalIgnoreCase)
        || args.Contains("--localdb-refresh-logout-checks", StringComparer.OrdinalIgnoreCase))
    {
        await RefreshLogoutChecks.RunAsync(args.Contains("--localdb-refresh-logout-checks", StringComparer.OrdinalIgnoreCase));
        return;
    }
    if (args.Contains("--coding-challenge-content-json-only", StringComparer.OrdinalIgnoreCase))
    {
        CodingChallengeChecks.RunContentJsonOnly();
        return;
    }
    if (args.Contains("--offline-quiz-service-checks", StringComparer.OrdinalIgnoreCase)
        || args.Contains("--offline-quiz-checks", StringComparer.OrdinalIgnoreCase))
    {
        await StudentProgressChecks.RunAsync();
        await QuizCompletionChecks.RunAsync();
        await AchievementChecks.RunAsync();
        if (args.Contains("--offline-quiz-checks", StringComparer.OrdinalIgnoreCase))
        {
            await StudentProgressApiChecks.RunAsync();
        }
        return;
    }
    if (args.Contains("--offline-leaderboard-checks", StringComparer.OrdinalIgnoreCase))
    {
        await LeaderboardChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-leaderboard-api-checks", StringComparer.OrdinalIgnoreCase))
    {
        await LeaderboardApiChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-achievement-api-checks", StringComparer.OrdinalIgnoreCase))
    {
        await AchievementApiChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-achievement-checks", StringComparer.OrdinalIgnoreCase))
    {
        await AchievementChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-account-service-checks", StringComparer.OrdinalIgnoreCase))
    {
        await AccountChecks.RunAsync(serviceOnly: true);
        return;
    }
    if (args.Contains("--offline-account-checks", StringComparer.OrdinalIgnoreCase))
    {
        await AccountChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-admin-openapi-checks", StringComparer.OrdinalIgnoreCase))
    {
        await AdminOpenApiChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-certificate-checks", StringComparer.OrdinalIgnoreCase))
    {
        await CertificateChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-admin-student-checks", StringComparer.OrdinalIgnoreCase))
    {
        await AdminStudentChecks.RunAsync();
        return;
    }
    if (args.Contains("--offline-jwt-authorization-checks", StringComparer.OrdinalIgnoreCase))
    {
        await StudentProgressApiChecks.RunAsync();
        await CodingChallengeApiChecks.RunAsync();
        await JwtOwnershipChecks.RunAsync();
        return;
    }
    if (args.Contains("--coding-challenge-hints-sql-only", StringComparer.OrdinalIgnoreCase))
    {
        await CodingChallengeHintSqlChecks.RunAsync(args);
        return;
    }
    if (args.Contains("--coding-challenge-hints-migrations-sql-only", StringComparer.OrdinalIgnoreCase))
    {
        await CodingChallengeHintSqlChecks.RunMigrationChainAsync(args);
        return;
    }
    if (args.Contains("--offline-coding-challenge-checks", StringComparer.OrdinalIgnoreCase))
    {
        CodingChallengeHintSqlChecks.RunOfflineTargetChecks();
        await CodingChallengeChecks.RunAsync();
        await CodingChallengeApiChecks.RunAsync();
        return;
    }
    if (args.Contains("--live-judge0", StringComparer.OrdinalIgnoreCase))
    {
        await CodingChallengeChecks.RunLiveJudge0Async();
        return;
    }
    if (args.Contains("--live-coding-challenge-evaluate", StringComparer.OrdinalIgnoreCase))
    {
        await CodingChallengeChecks.RunLiveEvaluateAsync();
        return;
    }
    if (args.Contains("--live-gemini-hint", StringComparer.OrdinalIgnoreCase))
    {
        await CodingChallengeChecks.RunLiveGeminiHintAsync();
        return;
    }

    await StudentProgressChecks.RunAsync();
    await QuizCompletionChecks.RunAsync();
    await StudentProgressApiChecks.RunAsync();
    await CodingChallengeChecks.RunAsync();
    await CodingChallengeApiChecks.RunAsync();
    await PuzzleImportCommandChecks.RunAsync();
    if (args.Contains("--lesson-sql-checks"))
    {
        await LessonCompletionChecks.RunAsync();
    }
    if (args.Contains("--puzzle-sql-checks"))
    {
        await PuzzleChecks.RunAsync();
        await PuzzleCompletionChecks.RunAsync();
    }
    if (args.Contains("--game-sql-checks"))
    {
        await GameCompletionChecks.RunAsync();
    }
    if (args.Contains("--coding-challenge-sql-checks"))
    {
        await CodingChallengeSqlChecks.RunAsync();
    }
}

// Isolated HTTP + real Identity/relational EF checks. No production settings, Gmail, or real accounts.
var path = Path.Combine(Path.GetTempPath(), $"CodyPlus-reset-{Guid.NewGuid():N}.db");
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
builder.Logging.ClearProviders();
using var certificateKey = RSA.Create(2048);
var certificateRequest = new CertificateRequest("CN=localhost", certificateKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
using var generatedCertificate = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
// Reload so Windows Schannel can use the private key during TLS handshakes.
using var certificate = X509CertificateLoader.LoadPkcs12(generatedCertificate.Export(X509ContentType.Pfx), null);
builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseSqlite($"Data Source={path}"));
builder.Services.AddScoped<ApplicationDbContext>(sp => new VerificationDbContext(sp.GetRequiredService<DbContextOptions<ApplicationDbContext>>()));
builder.Services.AddIdentityServices();
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.Configure<JwtOptions>(o => { o.Issuer = "Test"; o.Audience = "Test"; o.Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)); });
builder.Services.Configure<EmailConfirmationOptions>(o => o.PublicBaseUrl = "https://localhost:7219");
var mail = new CapturedEmail();
builder.Services.AddSingleton<IEmailSender>(mail);
builder.Services.AddScoped<ITokenService, TokenService>();
var failAuthentication = false;
builder.Services.AddScoped<AuthenticationService>();
builder.Services.AddRepositories();
LessonVideoTestFixtures.Register(builder.Services);
builder.Services.AddScoped<CodyPlus.BLL.Services.StudentProgress.StudentProgressService>();
builder.Services.AddScoped<CodyPlus.BLL.Services.Achievements.IAchievementService, CodyPlus.BLL.Services.Achievements.AchievementService>();
builder.Services.AddSingleton<ConfirmationEmailResendCooldown>();
builder.Services.AddScoped<IAuthenticationService>(sp => failAuthentication
    ? new ThrowingAuthenticationService()
    : sp.GetRequiredService<AuthenticationService>());
builder.Services.AddExceptionHandler<CodyPlus.PL.ExceptionHandling.GlobalExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddPasswordResetRateLimiting();
builder.Services.AddEmailConfirmationRateLimiting();
// Dedicated security checks exercise the real quotas; this broad contract suite
// intentionally sends many requests from one loopback client.
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy(AuthenticationRateLimitExtensions.LoginPolicy, _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("contracts"));
    options.AddPolicy(AuthenticationRateLimitExtensions.RegisterPolicy, _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("contracts"));
});
builder.Services.AddSpaAntiforgery();
builder.Services.AddFrontendCors();
builder.Services.AddControllers().AddAuthenticationResponseCodes().AddApplicationPart(typeof(AuthController).Assembly);
await using var app = builder.Build();
app.UseExceptionHandler();
app.UseRouting();
app.UseCors(CorsExtensions.FrontendPolicy);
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
    await AuthenticationSecurityChecks.CheckLockoutAsync(app.Services);
    await AuthenticationSecurityChecks.CheckRateLimitsAsync(certificate);
    await app.StartAsync();
    using var handler = new HttpClientHandler
    {
        CookieContainer = new CookieContainer(),
        // Trust only this test run's ephemeral HTTPS certificate.
        ServerCertificateCustomValidationCallback = (_, remote, _, _) => remote?.Thumbprint == certificate.Thumbprint
    };
    using var http = new HttpClient(handler) { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    var csrfResponse = await http.GetAsync("/api/auth/csrf");
    var csrf = (await csrfResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestToken").GetString()!;
    var csrfCookie = csrfResponse.Headers.GetValues("Set-Cookie").Single();
    Check(csrfResponse.StatusCode == HttpStatusCode.OK && !string.IsNullOrWhiteSpace(csrf)
        && handler.CookieContainer.GetCookies(http.BaseAddress)["__Host-codyplus_csrf"] is not null
        && csrfResponse.Headers.CacheControl!.NoStore
        && csrfCookie.Contains("httponly", StringComparison.OrdinalIgnoreCase)
        && csrfCookie.Contains("secure", StringComparison.OrdinalIgnoreCase)
        && csrfCookie.Contains("samesite=none", StringComparison.OrdinalIgnoreCase), "CSRF bootstrap 200, no-store, HttpOnly Secure SameSite=None cookie");
    async Task<HttpResponseMessage> Post(string route, object data)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/" + route) { Content = JsonContent.Create(data) };
        if (route is "login" or "refresh" or "logout") request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await http.SendAsync(request);
    }
    async Task CheckCode(HttpResponseMessage response, HttpStatusCode status, string code, params string[] errorCodes)
    {
        var json = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
        Check(response.StatusCode == status && json.GetProperty("code").GetString() == code,
            $"contract {code}: HTTP {(int)status}");
        if (errorCodes.Length > 0)
        {
            var actual = json.GetProperty("errorCodes").EnumerateArray().Select(value => value.GetString()).ToArray();
            Check(errorCodes.All(actual.Contains) && json.TryGetProperty("errors", out _), "structured validation codes and legacy errors retained");
        }
    }
    foreach (var origin in new[] { "http://localhost:5173", "https://untrusted.example" })
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/auth/refresh");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "X-CSRF-TOKEN,Content-Type");
        var response = await http.SendAsync(request);
        Check(response.Headers.Contains("Access-Control-Allow-Origin") == (origin == "http://localhost:5173"), "CORS allowlist: " + origin);
        if (origin == "http://localhost:5173")
            Check(response.StatusCode == HttpStatusCode.NoContent
                && response.Headers.GetValues("Access-Control-Allow-Origin").Single() == origin
                && response.Headers.GetValues("Access-Control-Allow-Credentials").Single() == "true",
                "allowed preflight HTTP 204, exact origin, Allow-Credentials=true");
        else
            Check(!response.Headers.Contains("Access-Control-Allow-Credentials"), "unrelated preflight has no credentials permission");
    }
    await ResendConfirmationChecks.RunAsync(http, mail, app.Services);
    var registration = await Post("register", new RegisterRequest { Email = email, FullName = "Student <script>", Password = password, ConfirmPassword = password });
    Check(registration.StatusCode == HttpStatusCode.Created, "Register HTTP 201");
    var registered = (await registration.Content.ReadFromJsonAsync<RegisterResponse>())!;
    userId = registered.Id;
    Check(registered.ConfirmationEmailSent && !string.IsNullOrEmpty(registered.Message), "registration reports delivery and retains message");
    Check(await InScope(async sp =>
    {
        var created = await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(userId);
        var at = created?.CreatedAt;
        return at.HasValue && at.Value.Offset == TimeSpan.Zero
            && at.Value >= DateTimeOffset.UtcNow.AddMinutes(-1) && at.Value <= DateTimeOffset.UtcNow;
    }), "public registration stores a UTC CreatedAt timestamp");
    await CheckCode(await Post("register", new RegisterRequest { Email = email, FullName = "Student", Password = password, ConfirmPassword = password }),
        HttpStatusCode.BadRequest, AuthenticationCodes.ValidationFailed, AuthenticationCodes.EmailAlreadyExists);
    await CheckCode(await Post("register", new RegisterRequest { Email = "weak@example.invalid", FullName = "Student", Password = "weak", ConfirmPassword = "weak" }),
        HttpStatusCode.BadRequest, AuthenticationCodes.ValidationFailed, AuthenticationCodes.PasswordTooShort,
        AuthenticationCodes.PasswordRequiresDigit, AuthenticationCodes.PasswordRequiresUpper, AuthenticationCodes.PasswordRequiresNonAlphanumeric);
    await CheckCode(await Post("login", new { email = "invalid" }), HttpStatusCode.BadRequest, AuthenticationCodes.ValidationFailed);
    using (var malformed = await http.PostAsync("/api/auth/register", new StringContent("{", System.Text.Encoding.UTF8, "application/json")))
        await CheckCode(malformed, HttpStatusCode.BadRequest, AuthenticationCodes.ValidationFailed);
    await CheckCode(await Post("login", new { email, password }), HttpStatusCode.Unauthorized, AuthenticationCodes.EmailNotVerified);
    var wrongLogin = await Post("login", new { email, password = "Wrong1!Password" });
    var unknownLogin = await Post("login", new { email = "unknown@example.invalid", password });
    await CheckCode(wrongLogin, HttpStatusCode.Unauthorized, AuthenticationCodes.InvalidCredentials);
    await CheckCode(unknownLogin, HttpStatusCode.Unauthorized, AuthenticationCodes.InvalidCredentials);
    var wrongJson = await wrongLogin.Content.ReadFromJsonAsync<JsonElement>();
    var unknownJson = await unknownLogin.Content.ReadFromJsonAsync<JsonElement>();
    Check(wrongJson.GetProperty("title").GetString() == unknownJson.GetProperty("title").GetString(), "unknown and wrong password keep generic legacy title");
    await InScope(async sp =>
    {
        var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await manager.FindByIdAsync(userId))!;
        await manager.SetLockoutEnabledAsync(user, true);
        await manager.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(5));
        return true;
    });
    await CheckCode(await Post("login", new { email, password }), HttpStatusCode.Unauthorized, AuthenticationCodes.InvalidCredentials);
    await InScope(async sp =>
    {
        var manager = sp.GetRequiredService<UserManager<ApplicationUser>>();
        await manager.SetLockoutEndDateAsync((await manager.FindByIdAsync(userId))!, null);
        return true;
    });
    Check((await Post("register", new RegisterRequest { Email = email, FullName = "Student", Password = password, ConfirmPassword = password })).StatusCode == HttpStatusCode.BadRequest, "duplicate Register HTTP 400");
    Check((await Post("login", new LoginRequest { Email = email, Password = password })).StatusCode == HttpStatusCode.Unauthorized, "unconfirmed Login HTTP 401");
    var link = WebUtility.HtmlDecode(Regex.Match(mail.Body, "href=\"([^\"]+)\"").Groups[1].Value);
    Check((await http.GetAsync(new Uri(link).PathAndQuery)).StatusCode == HttpStatusCode.OK, "confirm-email HTTP 200");
    mail.Fail = true;
    var deliveryFailed = await Post("register", new RegisterRequest { Email = "delivery-failed@example.invalid", FullName = "Student", Password = password, ConfirmPassword = password });
    var deliveryResult = (await deliveryFailed.Content.ReadFromJsonAsync<RegisterResponse>())!;
    Check(deliveryFailed.StatusCode == HttpStatusCode.Created && !deliveryResult.ConfirmationEmailSent
        && !string.IsNullOrEmpty(deliveryResult.Message), "failed confirmation delivery retains 201/account and reports false");
    await CheckCode(await Post("login", new { email = "delivery-failed@example.invalid", password }), HttpStatusCode.Unauthorized, AuthenticationCodes.EmailNotVerified);
    mail.Fail = false;
    var loginResponse = await Post("login", new LoginRequest { Email = email, Password = password });
    Check(loginResponse.StatusCode == HttpStatusCode.OK, "confirmed Login HTTP 200");
    var loginSession = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!;
    Check(!string.IsNullOrWhiteSpace(loginSession.AccessToken), "login returns access token");
    var cookieUri = new Uri(http.BaseAddress, "/api/auth/refresh");
    var oldRefresh = handler.CookieContainer.GetCookies(cookieUri)["codyplus_refresh_token"]!.Value;
    var refreshCookie = loginResponse.Headers.GetValues("Set-Cookie").Single();
    Check(refreshCookie.Contains("samesite=none", StringComparison.OrdinalIgnoreCase)
        && refreshCookie.Contains("httponly", StringComparison.OrdinalIgnoreCase)
        && refreshCookie.Contains("secure", StringComparison.OrdinalIgnoreCase)
        && refreshCookie.Contains("path=/api/auth") && refreshCookie.Contains("expires="), "refresh cookie flags, path and expiry preserved");
    foreach (var route in new[] { "login", "refresh", "logout" })
    {
        await CheckCode(await http.PostAsJsonAsync("/api/auth/" + route, new { email, password }), HttpStatusCode.BadRequest, AuthenticationCodes.InvalidCsrfToken);
        using var bad = new HttpRequestMessage(HttpMethod.Post, "/api/auth/" + route) { Content = JsonContent.Create(new { email, password }) };
        bad.Headers.Add("X-CSRF-TOKEN", "invalid");
        Check((await http.SendAsync(bad)).StatusCode == HttpStatusCode.BadRequest, "tampered CSRF blocks " + route + " HTTP 400");
    }
    using var otherHandler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, remote, _, _) => remote?.Thumbprint == certificate.Thumbprint };
    using var otherBrowser = new HttpClient(otherHandler) { BaseAddress = http.BaseAddress };
    var otherToken = (await otherBrowser.GetFromJsonAsync<JsonElement>("/api/auth/csrf")).GetProperty("requestToken").GetString()!;
    using var mismatch = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
    mismatch.Headers.Add("X-CSRF-TOKEN", otherToken);
    Check((await http.SendAsync(mismatch)).StatusCode == HttpStatusCode.BadRequest, "other browser CSRF token rejected HTTP 400");
    using var noCookieHandler = new HttpClientHandler { UseCookies = false, ServerCertificateCustomValidationCallback = (_, remote, _, _) => remote?.Thumbprint == certificate.Thumbprint };
    using var noCookieBrowser = new HttpClient(noCookieHandler) { BaseAddress = http.BaseAddress };
    noCookieBrowser.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf);
    Check((await noCookieBrowser.PostAsJsonAsync("/api/auth/refresh", new { })).StatusCode == HttpStatusCode.BadRequest, "request token without CSRF cookie rejected HTTP 400");
    async Task<HttpResponseMessage> SessionPost(string route)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/" + route);
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("Origin", "http://localhost:5173");
        return await http.SendAsync(request); // No request body; cookies supplied by CookieContainer.
    }
    var renewedResponse = await SessionPost("refresh");
    Check(renewedResponse.StatusCode == HttpStatusCode.OK, "bodyless refresh with CSRF/cookies HTTP 200");
    var renewedSession = (await renewedResponse.Content.ReadFromJsonAsync<RefreshTokenResponse>())!;
    Check(!string.IsNullOrWhiteSpace(renewedSession.AccessToken) && renewedSession.AccessToken != loginSession.AccessToken,
        "refresh returns a new access token");
    Check(renewedResponse.Headers.GetValues("Access-Control-Allow-Origin").Single() == "http://localhost:5173"
        && renewedResponse.Headers.GetValues("Access-Control-Allow-Credentials").Single() == "true",
        "actual refresh response allows exact frontend origin and credentials");
    var rotatedRefresh = handler.CookieContainer.GetCookies(cookieUri)["codyplus_refresh_token"]!.Value;
    Check(rotatedRefresh != oldRefresh, "refresh cookie rotated");
    using var replay = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
    replay.Headers.Add("Cookie", "__Host-codyplus_csrf=" + handler.CookieContainer.GetCookies(http.BaseAddress)["__Host-codyplus_csrf"]!.Value
        + "; codyplus_refresh_token=" + oldRefresh);
    Check((await noCookieBrowser.SendAsync(replay)).StatusCode == HttpStatusCode.Unauthorized, "old refresh token replay with valid CSRF HTTP 401");
    var loggedOut = await SessionPost("logout");
    Check(loggedOut.StatusCode == HttpStatusCode.NoContent, "valid CSRF logout HTTP 204");
    var deletion = loggedOut.Headers.GetValues("Set-Cookie").Single();
    Check(deletion.StartsWith("codyplus_refresh_token=;") && deletion.Contains("1970")
        && deletion.Contains("path=/api/auth") && handler.CookieContainer.GetCookies(cookieUri)["codyplus_refresh_token"] is null,
        "logout expires refresh cookie and client removes it");
    Check(await InScope(async sp =>
    {
        var hash = sp.GetRequiredService<ITokenService>().HashOpaqueToken(rotatedRefresh);
        return await sp.GetRequiredService<ApplicationDbContext>().RefreshTokens.AnyAsync(t => t.TokenHash == hash && t.RevokedAt != null);
    }), "logout revoked the rotated refresh token in database");
    await CheckCode(await SessionPost("refresh"), HttpStatusCode.Unauthorized, AuthenticationCodes.InvalidSession);
    using var revokedReplay = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
    revokedReplay.Headers.Add("Cookie", "__Host-codyplus_csrf=" + handler.CookieContainer.GetCookies(http.BaseAddress)["__Host-codyplus_csrf"]!.Value
        + "; codyplus_refresh_token=" + rotatedRefresh);
    Check((await noCookieBrowser.SendAsync(revokedReplay)).StatusCode == HttpStatusCode.Unauthorized, "revoked cookie replay after logout HTTP 401");
    Check(await InScope(async sp => await sp.GetRequiredService<UserManager<ApplicationUser>>().IsInRoleAsync((await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(userId))!, "User")), "Register still assigns User");
    var known = await Post("forgot-password", new { email });
    await CheckCode(known, HttpStatusCode.OK, AuthenticationCodes.PasswordResetRequested);
    var code = mail.Code;
    var count = mail.Count;
    var unknown = await Post("forgot-password", new { email = "unknown@example.invalid" });
    Check(known.StatusCode == HttpStatusCode.OK && unknown.StatusCode == HttpStatusCode.OK
        && await known.Content.ReadAsStringAsync() == await unknown.Content.ReadAsStringAsync() && mail.Count == count, "known/unknown forgot HTTP 200 with identical body; only known gets mail");
    Check(Regex.IsMatch(code, "^[0-9]{6}$") && mail.Body.Contains("&lt;script&gt;") && mail.Body.Contains("10 minutes"), "six numeric digits and encoded branded email");
    Check(await InScope(async sp => { var row = await sp.GetRequiredService<ApplicationDbContext>().PasswordResetChallenges.SingleAsync(); return row.CodeHash != code && row.CodeHash.Length > 80 && row.ExpiresAt - row.CreatedAt == TimeSpan.FromMinutes(10); }), "salted hash persisted, no raw OTP, 10 minute expiry");
    Check((await Post("verify-password-reset-code", new { email, code = "abc123" })).StatusCode == HttpStatusCode.BadRequest, "malformed OTP HTTP 400");
    var wrong = code == "000000" ? "000001" : "000000";
    await CheckCode(await Post("verify-password-reset-code", new { email, code = wrong }), HttpStatusCode.BadRequest, AuthenticationCodes.InvalidResetCode);
    var verified = await Post("verify-password-reset-code", new { email, code });
    Check(verified.StatusCode == HttpStatusCode.OK, "correct OTP HTTP 200");
    var authorization = (await verified.Content.ReadFromJsonAsync<VerifyPasswordResetCodeResponse>())!;
    Check((await Post("verify-password-reset-code", new { email, code })).StatusCode == HttpStatusCode.BadRequest, "used OTP HTTP 400");
    Check((await Login(password)).Session is not null, "verification alone does not change password");
    Check(await InScope(async sp => { var row = await sp.GetRequiredService<ApplicationDbContext>().PasswordResetChallenges.SingleAsync(); return row.AuthorizationTokenHash!.Length == 64 && row.AuthorizationTokenHash != authorization.ResetToken; }), "only reset authorization SHA256 hash stored");
    await CheckCode(await Post("reset-password", new { resetToken = new string('x', 86), newPassword }), HttpStatusCode.BadRequest, AuthenticationCodes.ValidationFailed, AuthenticationCodes.InvalidResetAuthorization);
    await CheckCode(await Post("reset-password", new { resetToken = authorization.ResetToken, newPassword = "weak" }), HttpStatusCode.BadRequest, AuthenticationCodes.ValidationFailed, AuthenticationCodes.PasswordTooShort, AuthenticationCodes.PasswordRequiresUpper, AuthenticationCodes.PasswordRequiresDigit, AuthenticationCodes.PasswordRequiresNonAlphanumeric);
    var reset = await Post("reset-password", new { resetToken = authorization.ResetToken, newPassword });
    await CheckCode(reset, HttpStatusCode.OK, AuthenticationCodes.PasswordResetCompleted);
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
    failAuthentication = true;
    handler.CookieContainer.Add(http.BaseAddress, new Cookie("codyplus_refresh_token", "test-only-cookie", "/api/auth") { Secure = true });
    var unexpectedRequests = new (string Route, object Body)[]
    {
        ("register", new RegisterRequest { FullName = "Test", Email = email, Password = password, ConfirmPassword = password }),
        ("login", new LoginRequest { Email = email, Password = password }),
        ("refresh", new { }),
        ("logout", new { }),
        ("verify-password-reset-code", new VerifyPasswordResetCodeRequest { Email = email, Code = "123456" }),
        ("reset-password", new ResetPasswordRequest { ResetToken = new string('x', 86), NewPassword = newPassword })
    };
    foreach (var (route, body) in unexpectedRequests)
    {
        var response = await Post(route, body);
        await CheckCode(response, HttpStatusCode.InternalServerError, AuthenticationCodes.OperationFailed);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var text = await response.Content.ReadAsStringAsync();
        Check(response.Content.Headers.ContentType?.MediaType == "application/problem+json"
            && json.GetProperty("title").GetString() == "An unexpected error occurred."
            && json.TryGetProperty("traceId", out _)
            && !text.Contains("PRIVATE_FAILURE") && !text.Contains("stackTrace")
            && response.Headers.CacheControl?.NoStore == true,
            route + " unexpected exception reaches global handler with safe 500 and no-store");
    }
    var failedConfirmation = await http.GetAsync("/api/auth/confirm-email?userId=test&token=test");
    Check(failedConfirmation.StatusCode == HttpStatusCode.BadRequest
        && failedConfirmation.Content.Headers.ContentType?.MediaType == "text/html"
        && !((await failedConfirmation.Content.ReadAsStringAsync()).Contains("PRIVATE_FAILURE"))
        && failedConfirmation.Headers.Contains("Content-Security-Policy"),
        "confirmation exception retains safe HTML failure page and security headers");
    foreach (var route in new[] { "forgot-password", "resend-password-reset-code" })
    {
        var knownFailure = await Post(route, new { email });
        var unknownFailure = await Post(route, new { email = "unknown@example.invalid" });
        Check(knownFailure.StatusCode == HttpStatusCode.OK && unknownFailure.StatusCode == HttpStatusCode.OK
            && await knownFailure.Content.ReadAsStringAsync() == await unknownFailure.Content.ReadAsStringAsync(),
            route + " service exceptions retain identical 200 responses");
    }
    failAuthentication = false;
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

// SQLite cannot compare DateTimeOffset directly. Only this test model converts refresh expiry;
// production keeps its existing SQL Server mapping and migration unchanged.
sealed class VerificationDbContext(DbContextOptions<ApplicationDbContext> options) : ApplicationDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<RefreshToken>().Property(token => token.ExpiresAt).HasConversion<long>();
    }
}

// Fault injection exists only in this isolated test host.
sealed class ThrowingAuthenticationService : IAuthenticationService
{
    public Task<RegisterResult> RegisterAsync(RegisterRequest request) => throw new InvalidOperationException("PRIVATE_FAILURE");
    public Task<LoginResult> LoginAsync(LoginRequest request) => throw new InvalidOperationException("PRIVATE_FAILURE");
    public Task<bool> ConfirmEmailAsync(string? userId, string? token) => throw new InvalidOperationException("PRIVATE_FAILURE");
    public Task ResendConfirmationEmailAsync(string email) => throw new InvalidOperationException("PRIVATE_FAILURE");
    public Task<AuthenticationSession?> RefreshAsync(string rawRefreshToken) => throw new InvalidOperationException("PRIVATE_FAILURE");
    public Task LogoutAsync(string? rawRefreshToken) => throw new InvalidOperationException("PRIVATE_FAILURE");
    public Task SendPasswordResetCodeAsync(string email) => throw new InvalidOperationException("PRIVATE_FAILURE");
    public Task<VerifyPasswordResetCodeResponse?> VerifyPasswordResetCodeAsync(VerifyPasswordResetCodeRequest request) => throw new InvalidOperationException("PRIVATE_FAILURE");
    public Task<PasswordResetResult> ResetPasswordAsync(ResetPasswordRequest request) => throw new InvalidOperationException("PRIVATE_FAILURE");
}
