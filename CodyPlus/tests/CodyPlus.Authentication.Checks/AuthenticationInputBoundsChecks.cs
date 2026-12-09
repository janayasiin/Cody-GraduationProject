using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.DAL.DTOs.Account;
using CodyPlus.DAL.DTOs.Authentication;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

// HTTP model-binding/body limits only; the existing authentication suite exercises real Identity/SQL behavior.
internal static class AuthenticationInputBoundsChecks
{
    public static async Task RunAsync()
    {
        var checks = 0;
        void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException("FAIL auth input bounds: " + label);
            checks++;
            Console.WriteLine("PASS auth input bounds: " + label);
        }
        bool Valid(object value) => Validator.TryValidateObject(value, new ValidationContext(value), [], true);
        var password = "Aa1!" + new string('p', 1020);
        var email = new string('a', 244) + "@example.org"; // exactly 256 characters
        Check(Valid(new RegisterRequest { FullName = new string('N', 100), Email = email, Password = password, ConfirmPassword = password }),
            "registration accepts the maximum name, email and password lengths");
        Check(Valid(new LoginRequest { Email = email, Password = password }), "login accepts the maximum supported lengths");
        Check(Valid(new ChangePasswordRequest { CurrentPassword = password, NewPassword = password }), "password change accepts the same maximum lengths");
        Check(!Valid(new ChangePasswordRequest { CurrentPassword = password + "x", NewPassword = password }), "password change rejects oversized current password");
        Check(!Valid(new ChangePasswordRequest { CurrentPassword = password, NewPassword = password + "x" }), "password change rejects oversized new password");
        Check(Valid(new LoginRequest { Email = "legacy@example.invalid", Password = "short" }), "login does not impose the new-password minimum policy on existing accounts");
        Check(Valid(new RegisterRequest { FullName = "Example", Email = "user@example.invalid", Password = "weak", ConfirmPassword = "weak" }),
            "Identity retains responsibility for new-password strength");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null);
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate)));
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSpaAntiforgery();
        builder.Services.AddControllers().AddApplicationPart(typeof(AuthController).Assembly).AddAuthenticationResponseCodes();
        builder.Services.AddExceptionHandler<CodyPlus.PL.ExceptionHandling.GlobalExceptionHandler>();
        builder.Services.AddProblemDetails();
        var probe = new InputProbe();
        builder.Services.AddSingleton<IAuthenticationService>(probe);
        builder.Services.AddRateLimiter(o =>
        {
            foreach (var policy in new[] { AuthenticationRateLimitExtensions.RegisterPolicy, AuthenticationRateLimitExtensions.LoginPolicy,
                "password-reset", "email-confirmation-resend" })
                o.AddPolicy(policy, _ => RateLimitPartition.GetNoLimiter("input-validation"));
        });
        await using var app = builder.Build();
        app.UseExceptionHandler();
        app.UseRouting();
        app.UseRateLimiter();
        app.MapControllers();
        await app.StartAsync();
        try
        {
            using var handler = new HttpClientHandler { UseProxy = false, CookieContainer = new CookieContainer(),
                ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert?.Thumbprint == certificate.Thumbprint };
            using var http = new HttpClient(handler) { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single()), Timeout = TimeSpan.FromSeconds(15) };
            using var csrf = await http.GetAsync("/api/auth/csrf");
            using var tokens = JsonDocument.Parse(await csrf.Content.ReadAsStringAsync());
            http.DefaultRequestHeaders.Add("X-CSRF-TOKEN", tokens.RootElement.GetProperty("requestToken").GetString());
            async Task Invalid(string route, object body)
            {
                var before = probe.Calls;
                using var response = await http.PostAsJsonAsync("/api/auth/" + route, body);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Check(response.StatusCode == HttpStatusCode.BadRequest && probe.Calls == before
                    && json.RootElement.GetProperty("code").GetString() == AuthenticationCodes.ValidationFailed
                    && json.RootElement.TryGetProperty("errors", out _), route + " rejects invalid fields before service work with existing validation shape");
            }
            const string normalEmail = "fictional@example.invalid", normalPassword = "Example1!Password";
            await Invalid("register", new { fullName = new string('n', 101), email = normalEmail, password = normalPassword, confirmPassword = normalPassword });
            await Invalid("register", new { fullName = " ", email = normalEmail, password = normalPassword, confirmPassword = normalPassword });
            await Invalid("register", new { fullName = "Example", email = email + "x", password = normalPassword, confirmPassword = normalPassword });
            await Invalid("register", new { fullName = "Example", email = normalEmail, password = password + "x", confirmPassword = password + "x" });
            await Invalid("register", new { fullName = "Example", email = normalEmail, password = normalPassword, confirmPassword = "different" });
            await Invalid("login", new { email = email + "x", password = normalPassword });
            await Invalid("login", new { email = normalEmail, password = password + "x" });
            await Invalid("login", new { email = "invalid", password = normalPassword });
            await Invalid("login", new { email = normalEmail, password = (string?)null });
            foreach (var route in new[] { "forgot-password", "resend-password-reset-code", "resend-confirmation-email" })
                await Invalid(route, new { email = email + "x" });
            await Invalid("verify-password-reset-code", new { email = email + "x", code = "123456" });
            await Invalid("verify-password-reset-code", new { email = normalEmail, code = "1234567" });
            await Invalid("reset-password", new { resetToken = new string('t', 87), newPassword = normalPassword });
            await Invalid("reset-password", new { resetToken = new string('t', 86), newPassword = password + "x" });

            var valid = new (string Route, object Body, HttpStatusCode Status)[]
            {
                ("register", new { fullName = new string('N', 100), email, password, confirmPassword = password }, HttpStatusCode.Created),
                ("login", new { email, password }, HttpStatusCode.Unauthorized), // Probe has no account: valid input reaches service.
                ("forgot-password", new { email }, HttpStatusCode.OK),
                ("resend-password-reset-code", new { email }, HttpStatusCode.OK),
                ("resend-confirmation-email", new { email }, HttpStatusCode.OK),
                ("verify-password-reset-code", new { email, code = "123456" }, HttpStatusCode.OK),
                ("reset-password", new { resetToken = new string('t', 86), newPassword = password }, HttpStatusCode.OK)
            };
            foreach (var test in valid)
            {
                var before = probe.Calls;
                using var response = await http.PostAsJsonAsync("/api/auth/" + test.Route, test.Body);
                Check(response.StatusCode == test.Status && probe.Calls == before + 1, test.Route + " accepts boundary values without changing response conventions");
            }
            using (var malformed = await http.PostAsync("/api/auth/register", new StringContent("{", Encoding.UTF8, "application/json")))
                Check(malformed.StatusCode == HttpStatusCode.BadRequest, "malformed JSON returns 400");
            foreach (var route in new[] { "register", "login", "forgot-password", "resend-password-reset-code", "resend-confirmation-email", "verify-password-reset-code", "reset-password" })
            {
                var before = probe.Calls;
                using var response = await http.PostAsJsonAsync("/api/auth/" + route, new { padding = new string('p', 20000) });
                Check(response.StatusCode == HttpStatusCode.RequestEntityTooLarge && probe.Calls == before,
                    route + " rejects bodies exceeding 16 KiB with 413 before service work");
            }
            // These contracts use only cookies/CSRF, not a new JSON token request.
            using (var refresh = await http.PostAsync("/api/auth/refresh", null))
                Check(refresh.StatusCode == HttpStatusCode.Unauthorized, "bodyless refresh without a session remains 401");
            handler.CookieContainer.Add(http.BaseAddress, new Cookie("codyplus_refresh_token", new string('r', 86), "/api/auth") { Secure = true, HttpOnly = true });
            var refreshBefore = probe.Calls;
            using (var refresh = await http.PostAsync("/api/auth/refresh", null))
                Check(refresh.StatusCode == HttpStatusCode.Unauthorized && probe.Calls == refreshBefore + 1, "cookie refresh reaches the existing service");
            using (var logout = await http.PostAsync("/api/auth/logout", null))
                Check(logout.StatusCode == HttpStatusCode.NoContent, "bodyless logout remains 204");
            using (var noCsrf = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { email = normalEmail, password = normalPassword }) })
            {
                http.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
                using var response = await http.SendAsync(noCsrf);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Check(response.StatusCode == HttpStatusCode.BadRequest && json.RootElement.GetProperty("code").GetString() == AuthenticationCodes.InvalidCsrfToken,
                    "CSRF validation remains required");
            }
        }
        finally { await app.StopAsync(); }
        Console.WriteLine($"Authentication input bounds checks passed: {checks} assertions.");
    }

    private sealed class InputProbe : IAuthenticationService
    {
        public int Calls { get; private set; }
        public Task<RegisterResult> RegisterAsync(RegisterRequest r) { Calls++; return Task.FromResult(new RegisterResult(new RegisterResponse { Id = "fixture", FullName = r.FullName, Email = r.Email }, [])); }
        public Task<LoginResult> LoginAsync(LoginRequest r) { Calls++; return Task.FromResult(new LoginResult()); }
        public Task<bool> ConfirmEmailAsync(string? id, string? token) { Calls++; return Task.FromResult(false); }
        public Task ResendConfirmationEmailAsync(string email) { Calls++; return Task.CompletedTask; }
        public Task<AuthenticationSession?> RefreshAsync(string token) { Calls++; return Task.FromResult<AuthenticationSession?>(null); }
        public Task LogoutAsync(string? token) { Calls++; return Task.CompletedTask; }
        public Task SendPasswordResetCodeAsync(string email) { Calls++; return Task.CompletedTask; }
        public Task<VerifyPasswordResetCodeResponse?> VerifyPasswordResetCodeAsync(VerifyPasswordResetCodeRequest r)
        { Calls++; return Task.FromResult<VerifyPasswordResetCodeResponse?>(new() { ResetToken = new string('t', 86), ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10) }); }
        public Task<PasswordResetResult> ResetPasswordAsync(ResetPasswordRequest r) { Calls++; return Task.FromResult(new PasswordResetResult(true, [])); }
    }
}
