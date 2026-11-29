using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using CodyPlus.BLL.Services.Account;
using CodyPlus.BLL.Services.Admin;
using CodyPlus.BLL.Services.Achievements;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.Email;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.Authentication;
using CodyPlus.DAL.DTOs.Admin;
using CodyPlus.DAL.Models;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static class AdminStudentChecks
{
    public static async Task RunAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["Jwt:Issuer"] = "AdminChecks", ["Jwt:Audience"] = "AdminChecks"
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connection));
        // SQLite cannot translate DateTimeOffset ordering without the test-only converter used by the shared auth checks.
        builder.Services.AddScoped<ApplicationDbContext>(provider =>
            new VerificationDbContext(provider.GetRequiredService<DbContextOptions<ApplicationDbContext>>()));
        builder.Services.AddIdentityServices();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));
        builder.Services.Configure<EmailConfirmationOptions>(options => options.PublicBaseUrl = "https://localhost");
        var mail = new CapturedAdminEmail();
        builder.Services.AddSingleton<IEmailSender>(mail);
        builder.Services.AddRepositories();
        LessonVideoTestFixtures.Register(builder.Services);
        builder.Services.AddScoped<StudentProgressService>();
        builder.Services.AddScoped<IAchievementService, AchievementService>();
        builder.Services.AddScoped<ITokenService, TokenService>();
        builder.Services.AddScoped<AuthenticationService>();
        builder.Services.AddScoped<IAuthenticationService>(provider => provider.GetRequiredService<AuthenticationService>());
        builder.Services.AddSingleton<ConfirmationEmailResendCooldown>();
        builder.Services.AddScoped<IAdminStudentService, AdminStudentService>();
        builder.Services.AddScoped<IAdminDashboardService, AdminDashboardService>();
        builder.Services.AddScoped<AccountService>();
        builder.Services.AddScoped<IAccountService, AccountService>();
        builder.Services.AddEmailConfirmationRateLimiting();
        builder.Services.AddJwtAuthentication(builder.Configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(AdminStudentsController).Assembly);

        await using var app = builder.Build();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            await roles.CreateAsync(new IdentityRole("User"));
            await roles.CreateAsync(new IdentityRole("Admin"));
            ActivityType[] activityTypes =
            [ActivityType.Lesson, ActivityType.Puzzle, ActivityType.Game, ActivityType.CodingChallenge, ActivityType.Quiz];
            for (var stageOrder = 1; stageOrder <= 5; stageOrder++)
            {
                var stage = new Stage { Order = stageOrder };
                for (var activityOrder = 1; activityOrder <= activityTypes.Length; activityOrder++)
                    stage.Activities.Add(new Activity
                    { Order = activityOrder, Type = activityTypes[activityOrder - 1], XpReward = 25 });
                db.Stages.Add(stage);
            }
            await db.SaveChangesAsync();

            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await AddUser(manager, "admin", "admin@example.invalid", "Admin", "Admin");
            await AddUser(manager, "student-a", "a@example.invalid", "Alpha Student", "User", historical: true);
            await AddUser(manager, "student-b", "b@example.invalid", "Beta Student", "User");
            var completed = await db.Activities.Where(activity => activity.StageId == 1).ToListAsync();
            db.UserActivityProgresses.AddRange(completed.Select(activity => new UserActivityProgress
            { UserId = "student-a", ActivityId = activity.Id, CompletedAt = DateTimeOffset.UtcNow }));
            db.UserAchievements.Add(new UserAchievement
            { UserId = "student-a", Code = AchievementCode.StageOneComplete, EarnedAt = DateTimeOffset.UtcNow });
            db.RefreshTokens.Add(new RefreshToken
            {
                UserId = "student-a", TokenHash = new string('A', 64), CreatedAt = DateTimeOffset.UtcNow,
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(1)
            });
            await db.SaveChangesAsync();
        }

        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapGet("/__admin-check/protected", () => Results.Ok()).RequireAuthorization();
        await app.StartAsync();
        try
        {
            using var http = new HttpClient
            {
                BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
                    .Features.Get<IServerAddressesFeature>()!.Addresses.Single())
            };
            var tokens = new TokenService(app.Services.GetRequiredService<IOptions<JwtOptions>>());
            async Task<string> Token(string id, string role)
            {
                await using var scope = app.Services.CreateAsyncScope();
                var user = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(id)
                    ?? throw new InvalidOperationException("Isolated fixture user is missing.");
                return tokens.CreateAccessToken(user, [role]).AccessToken;
            }
            async Task<HttpResponseMessage> Send(HttpMethod method, string url, string? token = null, object? body = null)
            {
                using var request = new HttpRequestMessage(method, url);
                if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (body is not null) request.Content = JsonContent.Create(body);
                return await http.SendAsync(request);
            }
            string SafeBodySnippet(string body)
            {
                var redacted = System.Text.RegularExpressions.Regex.Replace(body,
                    @"""(?:password|temporaryPassword|accessToken|refreshToken|token)""\s*:\s*""(?:\\.|[^""\\])*""",
                    "\"[REDACTED]\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var flattened = string.Concat(redacted.Select(character => char.IsControl(character) ? ' ' : character));
                return flattened.Length <= 320 ? flattened : flattened[..320] + "…";
            }
            async Task<T> ReadJson<T>(HttpResponseMessage response, string endpoint, HttpStatusCode expectedStatus)
            {
                var responseBody = await response.Content.ReadAsStringAsync();
                var safeBody = string.IsNullOrWhiteSpace(responseBody) ? "<empty>" : SafeBodySnippet(responseBody);
                if (response.StatusCode != expectedStatus)
                    throw new InvalidOperationException($"Unexpected HTTP response from {endpoint}: expected {(int)expectedStatus}, "
                        + $"received {(int)response.StatusCode} ({response.StatusCode}); body: {safeBody}");
                try
                {
                    var parsed = JsonSerializer.Deserialize<T>(responseBody, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    return parsed is null ? throw new JsonException("The response JSON was null.") : parsed;
                }
                catch (JsonException)
                {
                    throw new InvalidOperationException($"Invalid JSON from {endpoint}: HTTP {(int)response.StatusCode} "
                        + $"({response.StatusCode}); body: {safeBody}");
                }
            }
            void Check(bool condition, string label)
            {
                if (!condition) throw new InvalidOperationException("FAIL: " + label);
                Console.WriteLine("PASS: " + label);
            }

            var adminToken = await Token("admin", "Admin");
            var studentToken = await Token("student-a", "User");
            using (var anonymous = await Send(HttpMethod.Get, "/api/admin/students"))
                Check(anonymous.StatusCode == HttpStatusCode.Unauthorized, "Admin endpoints reject anonymous requests");
            using (var student = await Send(HttpMethod.Get, "/api/admin/students", studentToken))
                Check(student.StatusCode == HttpStatusCode.Forbidden, "User role cannot access Admin endpoints");
            using (var anonymousDashboard = await Send(HttpMethod.Get, "/api/admin/dashboard"))
                Check(anonymousDashboard.StatusCode == HttpStatusCode.Unauthorized, "Dashboard rejects anonymous requests");
            using (var studentDashboard = await Send(HttpMethod.Get, "/api/admin/dashboard", studentToken))
                Check(studentDashboard.StatusCode == HttpStatusCode.Forbidden, "Dashboard rejects the User role");
            using (var protectedBefore = await Send(HttpMethod.Get, "/__admin-check/protected", studentToken))
                Check(protectedBefore.StatusCode == HttpStatusCode.OK, "active student JWT is accepted");

            using (var list = await Send(HttpMethod.Get, "/api/admin/students?page=1&pageSize=1", adminToken))
            {
                var page = await ReadJson<AdminStudentListResponse>(list, "GET /api/admin/students?page=1&pageSize=1", HttpStatusCode.OK);
                Check(page.TotalCount == 2 && page.Students.Count == 1
                    && page.Page == 1 && page.PageSize == 1 && page.Students[0].Id == "student-a"
                    && page.Students[0].CurrentStage == 2 && page.Students[0].TotalXp == 125
                    && page.Students[0].CompletedActivitiesCount == 5,
                    "student list is paginated, excludes Admin accounts, and calculates sequential progress and XP");
            }
            using (var search = await Send(HttpMethod.Get, "/api/admin/students?search=b%40example.invalid", adminToken))
            {
                var page = await ReadJson<AdminStudentListResponse>(search,
                    "GET /api/admin/students?search=b%40example.invalid", HttpStatusCode.OK);
                Check(page!.Students.Single().Email == "b@example.invalid", "student search matches email");
            }
            using (var detail = await Send(HttpMethod.Get, "/api/admin/students/student-a", adminToken))
            {
                var student = await ReadJson<AdminStudentDetailsResponse>(detail,
                    "GET /api/admin/students/student-a", HttpStatusCode.OK);
                var body = await detail.Content.ReadAsStringAsync();
                Check(student.CurrentStage == 2 && student.TotalXp == 125
                    && student.CompletedActivitiesCount == 5 && student.CompletedStagesCount == 1
                    && student.Stages[1].IsUnlocked && student.CreatedAt is null,
                    "details reuse sequential progress and leave unknown legacy registration date null");
                Check(!body.Contains("passwordHash", StringComparison.OrdinalIgnoreCase)
                    && !body.Contains("securityStamp", StringComparison.OrdinalIgnoreCase),
                    "student details omit sensitive Identity fields");
            }

            using (var duplicate = await Send(HttpMethod.Post, "/api/admin/students", adminToken,
                       new AdminCreateStudentRequest { FullName = "Duplicate", Email = "a@example.invalid", TemporaryPassword = "AdminTemp1!" }))
                Check(duplicate.StatusCode == HttpStatusCode.Conflict, "duplicate email is rejected");
            using var created = await Send(HttpMethod.Post, "/api/admin/students", adminToken,
                new AdminCreateStudentRequest { FullName = "New Student", Email = "new@example.invalid", TemporaryPassword = "Welcome1!Temp" });
            var createdPayload = await ReadJson<System.Text.Json.JsonElement>(created,
                "POST /api/admin/students", HttpStatusCode.Created);
            var createdJson = await created.Content.ReadAsStringAsync();
            var createdId = createdPayload.GetProperty("studentId").GetString()!;
            Check(created.StatusCode == HttpStatusCode.Created && createdPayload.GetProperty("status").GetString() == "ActivationEmailSent"
                && mail.Count == 1 && mail.Body.Contains("/api/auth/confirm-email", StringComparison.Ordinal)
                && !createdJson.Contains("Welcome1!Temp", StringComparison.Ordinal)
                && !createdPayload.TryGetProperty("temporaryPassword", out _),
                "Admin creation sends the existing email confirmation link without returning the supplied password");
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var newUser = await manager.FindByIdAsync(createdId);
                Check(newUser is { EmailConfirmed: false, CreatedAt: not null } && await manager.IsInRoleAsync(newUser, "User")
                    && !await manager.IsInRoleAsync(newUser, "Admin") && await manager.CheckPasswordAsync(newUser, "Welcome1!Temp")
                    && newUser.PasswordHash != "Welcome1!Temp",
                    "created account uses the supplied Identity-hashed password, remains unconfirmed, and is User-only");
            }
            string activationToken;
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var newUser = (await manager.FindByIdAsync(createdId))!;
                activationToken = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(
                    System.Text.Encoding.UTF8.GetBytes(await manager.GenerateEmailConfirmationTokenAsync(newUser)));
            }
            using (var confirmation = await http.GetAsync($"/api/auth/confirm-email?userId={Uri.EscapeDataString(createdId)}&token={Uri.EscapeDataString(activationToken)}"))
                Check(confirmation.StatusCode == HttpStatusCode.OK, "Admin-created student email is confirmed through the existing confirmation endpoint");
            AuthenticationSession newStudentSession;
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var authentication = scope.ServiceProvider.GetRequiredService<IAuthenticationService>();
                var login = await authentication.LoginAsync(new LoginRequest
                { Email = "new@example.invalid", Password = "Welcome1!Temp" });
                newStudentSession = login.Session
                    ?? throw new InvalidOperationException("Confirmed Admin-created student could not sign in with the provided temporary password.");
            }
            using (var firstPasswordChange = await Send(HttpMethod.Post, "/api/account/change-password",
                       newStudentSession.Response.AccessToken,
                       new { currentPassword = "Welcome1!Temp", newPassword = "Welcome2!Student" }))
                Check(firstPasswordChange.StatusCode == HttpStatusCode.OK,
                    "student can voluntarily change the Admin-provided temporary password after confirmation");
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var authentication = scope.ServiceProvider.GetRequiredService<IAuthenticationService>();
                var newUser = (await manager.FindByIdAsync(createdId))!;
                Check(!await manager.CheckPasswordAsync(newUser, "Welcome1!Temp")
                    && await manager.CheckPasswordAsync(newUser, "Welcome2!Student"),
                    "voluntary password change replaces the temporary password");
                var oldPasswordLogin = await authentication.LoginAsync(new LoginRequest
                { Email = "new@example.invalid", Password = "Welcome1!Temp" });
                Check(oldPasswordLogin.Session is null, "replaced temporary password can no longer authenticate");
            }
            using (var weakPassword = await Send(HttpMethod.Post, "/api/admin/students", adminToken,
                       new AdminCreateStudentRequest { FullName = "Weak Password", Email = "weak@example.invalid", TemporaryPassword = "weak" }))
            {
                var response = await ReadJson<System.Text.Json.JsonElement>(weakPassword,
                    "POST /api/admin/students (weak password)", HttpStatusCode.BadRequest);
                Check(response.GetProperty("status").GetString() == "PasswordPolicyFailed",
                    "Admin student creation enforces the Identity password policy");
                await using var scope = app.Services.CreateAsyncScope();
                Check(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync("weak@example.invalid") is null,
                    "weak temporary password creates no unusable account");
            }
            mail.Fail = true;
            using (var deliveryFailed = await Send(HttpMethod.Post, "/api/admin/students", adminToken,
                       new AdminCreateStudentRequest { FullName = "Retry Student", Email = "retry@example.invalid", TemporaryPassword = "RetryTemp1!" }))
            {
                var payload = await ReadJson<System.Text.Json.JsonElement>(deliveryFailed,
                    "POST /api/admin/students (activation delivery failure)", HttpStatusCode.Created);
                var retryId = payload.GetProperty("studentId").GetString()!;
                Check(payload.GetProperty("status").GetString() == "ActivationEmailUnavailable",
                    "failed activation delivery leaves an explicit retryable account");
                mail.Fail = false;
                using var resend = await Send(HttpMethod.Post, $"/api/admin/students/{retryId}/resend-activation", adminToken);
                var resendPayload = await ReadJson<System.Text.Json.JsonElement>(resend,
                    $"POST /api/admin/students/{retryId}/resend-activation", HttpStatusCode.Accepted);
                Check(resendPayload.GetProperty("status").GetString() == "ActivationEmailSent",
                    "activation email can be safely resent after delivery failure");
            }
            using (var badPage = await Send(HttpMethod.Get, "/api/admin/students?page=1&pageSize=1000000", adminToken))
                Check(badPage.StatusCode == HttpStatusCode.BadRequest, "page size is bounded");

            using (var updated = await Send(HttpMethod.Put, "/api/admin/students/student-a", adminToken,
                       new AdminUpdateStudentRequest { FullName = "Alpha Updated", Email = "new-a@example.invalid" }))
                Check(updated.StatusCode == HttpStatusCode.OK, "student name and pending email update accepted");
            using (var invalidUpdate = await Send(HttpMethod.Put, "/api/admin/students/student-a", adminToken,
                       new AdminUpdateStudentRequest { FullName = " ", Email = "not-an-email" }))
                Check(invalidUpdate.StatusCode == HttpStatusCode.BadRequest, "invalid Admin update is rejected by request validation");
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var current = await manager.FindByIdAsync("student-a");
                if (current is null || string.IsNullOrWhiteSpace(current.PendingEmail))
                    throw new InvalidOperationException("The test student or pending email was not available.");
                Check(current.Email == "a@example.invalid" && current.PendingEmail == "new-a@example.invalid",
                    "verified email remains active until change confirmation");
                var token = await manager.GenerateChangeEmailTokenAsync(current, current.PendingEmail);
                var encodedToken = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(
                    System.Text.Encoding.UTF8.GetBytes(token));
                using var page = await http.GetAsync($"/api/auth/confirm-admin-email?userId={Uri.EscapeDataString(current.Id)}&token={Uri.EscapeDataString(encodedToken)}");
                Check(page.StatusCode == HttpStatusCode.OK && page.Content.Headers.ContentType?.MediaType == "text/html",
                    "email-change confirmation link displays a non-mutating confirmation form");
                using var confirmation = await http.PostAsync("/api/auth/confirm-admin-email",
                    new FormUrlEncodedContent(new Dictionary<string, string> { ["UserId"] = current.Id, ["Token"] = encodedToken }));
                Check(confirmation.StatusCode == HttpStatusCode.OK,
                    "email-change confirmation form applies the Identity token");
            }
            studentToken = await Token("student-a", "User");
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var current = await manager.FindByIdAsync("student-a");
                Check(current!.Email == "new-a@example.invalid" && current.UserName == current.Email
                    && current.EmailConfirmed && current.PendingEmail is null, "confirmed email and username update together");
            }
            using (var wrongCurrentPassword = await Send(HttpMethod.Post, "/api/account/change-password", studentToken,
                       new { currentPassword = "wrong", newPassword = "NewFixture2!Password" }))
                Check(wrongCurrentPassword.StatusCode == HttpStatusCode.BadRequest,
                    "student password change requires the correct current password");
            using (var weakNewPassword = await Send(HttpMethod.Post, "/api/account/change-password", studentToken,
                       new { currentPassword = "Fixture1!Password", newPassword = "weak" }))
                Check(weakNewPassword.StatusCode == HttpStatusCode.BadRequest,
                    "student password change enforces Identity password policy");
            using (var changedPassword = await Send(HttpMethod.Post, "/api/account/change-password", studentToken,
                       new { currentPassword = "Fixture1!Password", newPassword = "NewFixture2!Password" }))
            {
                var body = await ReadJson<System.Text.Json.JsonElement>(changedPassword,
                    "POST /api/account/change-password", HttpStatusCode.OK);
                Check(body.GetProperty("status").GetString() == "PasswordChanged",
                    "student can change password through the authenticated account endpoint");
            }
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Check(await db.RefreshTokens.Where(refresh => refresh.UserId == "student-a")
                    .AllAsync(refresh => refresh.RevokedAt != null),
                    "password change revokes existing refresh-token sessions");
            }
            using (var invalidated = await Send(HttpMethod.Get, "/__admin-check/protected", studentToken))
                Check(invalidated.StatusCode == HttpStatusCode.Unauthorized,
                    "password change invalidates the previous JWT");
            studentToken = await Token("student-a", "User");
            AuthenticationSession session;
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var authentication = scope.ServiceProvider.GetRequiredService<IAuthenticationService>();
                var login = await authentication.LoginAsync(new LoginRequest
                { Email = "new-a@example.invalid", Password = "NewFixture2!Password" });
                session = login.Session ?? throw new InvalidOperationException("Active student could not sign in in isolated fixture.");
                var consumedToken = session.RawRefreshToken;
                var rotated = await authentication.RefreshAsync(consumedToken);
                if (rotated is null || string.Equals(rotated.RawRefreshToken, consumedToken, StringComparison.Ordinal))
                    throw new InvalidOperationException("Refresh did not rotate the active student's token.");
                Check(true, "active student refresh rotates to a distinct token");
                var tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();
                var oldTokenHash = tokenService.HashOpaqueToken(consumedToken);
                var newTokenHash = tokenService.HashOpaqueToken(rotated.RawRefreshToken);
                async Task VerifyPersistedRotation(string phase)
                {
                    // ExecuteUpdate bypasses the tracker; login's inserted token remains tracked in the service scope.
                    await using var verification = app.Services.CreateAsyncScope();
                    var db = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    var consumedRecord = await db.RefreshTokens.AsNoTracking()
                        .SingleOrDefaultAsync(token => token.TokenHash == oldTokenHash);
                    var replacementRecord = await db.RefreshTokens.AsNoTracking()
                        .SingleOrDefaultAsync(token => token.TokenHash == newTokenHash);
                    var consumedExists = consumedRecord is not null;
                    var consumedRevoked = consumedRecord?.RevokedAt is not null;
                    var replacementLinkMatches = consumedRecord?.ReplacedByTokenHash == newTokenHash;
                    var replacementExists = replacementRecord is not null;
                    var replacementActive = replacementRecord is not null && replacementRecord.RevokedAt is null;
                    var sameStudent = consumedRecord?.UserId == "student-a" && replacementRecord?.UserId == "student-a";
                    Check(consumedExists && consumedRevoked && replacementLinkMatches && replacementExists
                        && replacementActive && sameStudent,
                        $"persisted refresh rotation {phase}: consumedExists={consumedExists}, consumedRevoked={consumedRevoked}, "
                        + $"replacementLinkMatches={replacementLinkMatches}, replacementExists={replacementExists}, "
                        + $"replacementActive={replacementActive}, sameStudent={sameStudent}");
                }
                await VerifyPersistedRotation("before replay");
                Check(await authentication.RefreshAsync(consumedToken) is null,
                    "an already-consumed refresh token is rejected on replay");
                await VerifyPersistedRotation("after replay");
                session = rotated;
            }
            studentToken = session.Response.AccessToken;

            using (var deleteAdmin = await Send(HttpMethod.Delete, "/api/admin/students/admin", adminToken))
                Check(deleteAdmin.StatusCode == HttpStatusCode.NotFound, "Admin-only account cannot be deactivated as a student");
            using (var deactivated = await Send(HttpMethod.Delete, "/api/admin/students/student-a", adminToken))
                Check(deactivated.StatusCode == HttpStatusCode.NoContent, "student deactivation succeeds without hard deletion");
            using (var protectedAfter = await Send(HttpMethod.Get, "/__admin-check/protected", studentToken))
                Check(protectedAfter.StatusCode == HttpStatusCode.Unauthorized, "deactivation blocks an already-issued access JWT");
            using (var hidden = await Send(HttpMethod.Get, "/api/admin/students", adminToken))
            {
                var page = await ReadJson<AdminStudentListResponse>(hidden,
                    "GET /api/admin/students", HttpStatusCode.OK);
                Check(page.Students.All(student => student.Id != "student-a"), "default list omits deactivated accounts");
            }
            using (var included = await Send(HttpMethod.Get, "/api/admin/students?includeDeactivated=true", adminToken))
            {
                var page = await ReadJson<AdminStudentListResponse>(included,
                    "GET /api/admin/students?includeDeactivated=true", HttpStatusCode.OK);
                Check(page.Students.Single(student => student.Id == "student-a").AccountStatus == "Deactivated",
                    "optional list includes deactivated status");
            }
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Check(await db.RefreshTokens.Where(token => token.UserId == "student-a").AllAsync(token => token.RevokedAt != null),
                    "deactivation revokes outstanding refresh tokens");
                Check(await db.UserActivityProgresses.CountAsync(progress => progress.UserId == "student-a") == 5
                    && await db.UserAchievements.AnyAsync(award => award.UserId == "student-a"),
                    "deactivation preserves activity progress and achievements");
                var authentication = scope.ServiceProvider.GetRequiredService<IAuthenticationService>();
                var blockedLogin = await authentication.LoginAsync(new LoginRequest
                { Email = "new-a@example.invalid", Password = "NewFixture2!Password" });
                var blockedRefresh = await authentication.RefreshAsync(session.RawRefreshToken);
                Check(blockedLogin.Session is null && blockedRefresh is null,
                    "deactivated account cannot log in or refresh an existing session");
            }
            using (var reactivated = await Send(HttpMethod.Post, "/api/admin/students/student-a/reactivate", adminToken))
                Check(reactivated.StatusCode == HttpStatusCode.NoContent, "student reactivation is repeat-safe");
            using (var oldToken = await Send(HttpMethod.Get, "/__admin-check/protected", studentToken))
                Check(oldToken.StatusCode == HttpStatusCode.Unauthorized, "security-stamp rotation also invalidates old JWT after reactivation");
            using (var newToken = await Send(HttpMethod.Get, "/__admin-check/protected", await Token("student-a", "User")))
                Check(newToken.StatusCode == HttpStatusCode.OK, "reactivated student can use a fresh JWT");
            using (var repeat = await Send(HttpMethod.Post, "/api/admin/students/student-a/reactivate", adminToken))
                Check(repeat.StatusCode == HttpStatusCode.NoContent, "repeated reactivation is safe");
            using (var repeatedDelete = await Send(HttpMethod.Delete, "/api/admin/students/student-a", adminToken))
                Check(repeatedDelete.StatusCode == HttpStatusCode.NoContent, "repeated deactivation is safe");

            // Dashboard boundary fixtures are added after Phase 1 assertions so their populations do not interfere.
            // All changes below affect only this isolated in-memory SQLite database.
            await using (var setup = app.Services.CreateAsyncScope())
            {
                var db = setup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var students = await db.Users.Where(user => user.Id != "admin").ToListAsync();
                foreach (var student in students) student.IsDeactivated = true;
                await db.SaveChangesAsync();
            }
            using (var emptyDashboard = await Send(HttpMethod.Get, "/api/admin/dashboard", adminToken))
            {
                var dashboard = await ReadJson<AdminDashboardResponse>(emptyDashboard, "GET /api/admin/dashboard (zero students)", HttpStatusCode.OK);
                Check(dashboard.TotalStudents == 0 && dashboard.NotStartedStudents == 0
                    && dashboard.StudentsCompletedAtLeastOneStage == 0,
                    "Dashboard handles zero active students and excludes Admin-only and deactivated accounts");
                Check(dashboard.StageDistribution.Count == 5 && dashboard.StageDistribution.All(stage => stage.StudentCount == 0),
                    "empty Dashboard returns all five zero-count stage buckets");
                Check(emptyDashboard.Headers.CacheControl?.NoStore == true, "Dashboard response is not cached");
            }
            var dashboardFixtures = new[]
            {
                (Id: "dashboard-new", Completed: 0, CurrentStage: 1),
                (Id: "dashboard-partial", Completed: 2, CurrentStage: 1),
                (Id: "dashboard-one", Completed: 5, CurrentStage: 2),
                (Id: "dashboard-multiple", Completed: 10, CurrentStage: 3),
                (Id: "dashboard-all", Completed: 25, CurrentStage: 5)
            };
            await using (var setup = app.Services.CreateAsyncScope())
            {
                var manager = setup.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var db = setup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var orderedActivities = await db.Activities.OrderBy(activity => activity.Stage.Order)
                    .ThenBy(activity => activity.Order).ToListAsync();
                foreach (var fixture in dashboardFixtures)
                {
                    await AddUser(manager, fixture.Id, fixture.Id + "@example.invalid", fixture.Id, "User");
                    db.UserActivityProgresses.AddRange(orderedActivities.Take(fixture.Completed).Select(activity =>
                        new UserActivityProgress { UserId = fixture.Id, ActivityId = activity.Id, CompletedAt = DateTimeOffset.UtcNow }));
                }
                var nonStudent = new ApplicationUser
                { Id = "dashboard-no-role", UserName = "norole@example.invalid", Email = "norole@example.invalid", FullName = "Non student" };
                Check((await manager.CreateAsync(nonStudent, "Fixture1!Password")).Succeeded,
                    "Dashboard non-student fixture created without a role");
                await AddUser(manager, "dashboard-dual-role", "dual@example.invalid", "Admin with User role", "Admin");
                var dualRole = (await manager.FindByIdAsync("dashboard-dual-role"))!;
                Check((await manager.AddToRoleAsync(dualRole, "User")).Succeeded,
                    "Dashboard mixed-role fixture uses the existing Admin student exclusion rule");
                await db.SaveChangesAsync();
                var progress = setup.ServiceProvider.GetRequiredService<StudentProgressService>();
                foreach (var fixture in dashboardFixtures)
                {
                    var summary = await progress.GetProgressAsync(fixture.Id);
                    var current = summary.Stages.FirstOrDefault(stage => stage.IsUnlocked
                        && stage.CompletedActivitiesCount < stage.Activities.Count)?.Order ?? summary.Stages.Last().Order;
                    Check(current == fixture.CurrentStage, "Dashboard fixture agrees with Student Progress: " + fixture.Id);
                }
            }
            using (var populated = await Send(HttpMethod.Get, "/api/admin/dashboard", adminToken))
            {
                var dashboard = await ReadJson<AdminDashboardResponse>(populated, "GET /api/admin/dashboard", HttpStatusCode.OK);
                Check(dashboard.TotalStudents == 5, "Dashboard counts only active User students");
                Check(dashboard.NotStartedStudents == 1, "Dashboard not-started count uses persisted activity completions");
                Check(dashboard.StudentsCompletedAtLeastOneStage == 3,
                    "Dashboard counts full-stage students once, excluding partial completion");
                Check(dashboard.StageDistribution.Select(stage => stage.StudentCount).SequenceEqual([2, 1, 1, 0, 1]),
                    "Dashboard places new, partial, one-stage, multi-stage and all-stage students in the correct buckets");
                Check(dashboard.StageDistribution.Select(stage => stage.StageName).SequenceEqual(
                    ["المقدمة والتعليمات", "المتغيرات", "الشروط", "الحلقات التكرارية", "المصفوفات"]),
                    "Dashboard returns all five stage names in catalog order");
                await using var verification = app.Services.CreateAsyncScope();
                var db = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var stageIds = await db.Stages.OrderBy(stage => stage.Order).Select(stage => stage.Id).ToListAsync();
                Check(dashboard.StageDistribution.Select(stage => stage.StageId).SequenceEqual(stageIds),
                    "Dashboard stage IDs come from the server catalog");
                Check(dashboard.StageDistribution.Sum(stage => stage.StudentCount) == dashboard.TotalStudents,
                    "Dashboard stage buckets contain every active student exactly once");
            }

            Console.WriteLine("Admin student offline checks passed using isolated SQLite and captured email only.");
        }
        finally
        {
            await app.StopAsync();
            SqliteConnection.ClearAllPools();
        }
    }

    private static async Task AddUser(UserManager<ApplicationUser> manager, string id, string email, string name, string role,
        bool historical = false)
    {
        var user = new ApplicationUser
        {
            Id = id, UserName = email, Email = email, FullName = name, EmailConfirmed = true,
            CreatedAt = historical ? null : DateTimeOffset.UtcNow
        };
        if (!(await manager.CreateAsync(user, "Fixture1!Password")).Succeeded
            || !(await manager.AddToRoleAsync(user, role)).Succeeded)
            throw new InvalidOperationException("Could not create isolated Admin test identity.");
    }

    private sealed class CapturedAdminEmail : IEmailSender
    {
        public int Count { get; private set; }
        public string Body { get; private set; } = string.Empty;
        public bool Fail { get; set; }
        public Task SendEmailAsync(string recipientEmail, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            if (Fail) throw new InvalidOperationException("simulated email delivery failure");
            Count++;
            Body = htmlBody;
            return Task.CompletedTask;
        }
    }
}
