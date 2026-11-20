using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.Authentication;
using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using CodyPlus.BLL.Services.Email;
using CodyPlus.BLL.Services.Email.Templates;
using System.Text;

namespace CodyPlus.BLL.Services.Authentication;

public partial class AuthenticationService : IAuthenticationService
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly CodyPlus.DAL.Repository.IUserLoginDayRepository _loginDays;
    private readonly CodyPlus.BLL.Services.Achievements.IAchievementService _achievements;
    private readonly ApplicationDbContext _dbContext;
    private readonly ITokenService _tokenService;
    private readonly JwtOptions _jwtOptions;
    private readonly IEmailSender _emailSender;
    private readonly EmailConfirmationOptions _emailConfirmationOptions;
    private readonly ILogger<AuthenticationService> _logger;
    private readonly ConfirmationEmailResendCooldown _confirmationEmailResendCooldown;

    public AuthenticationService(UserManager<ApplicationUser> userManager, ApplicationDbContext dbContext,
        ITokenService tokenService, IOptions<JwtOptions> jwtOptions,
        IEmailSender emailSender, IOptions<EmailConfirmationOptions> emailConfirmationOptions,
        ILogger<AuthenticationService> logger, ConfirmationEmailResendCooldown confirmationEmailResendCooldown,
        CodyPlus.DAL.Repository.IUserLoginDayRepository loginDays,
        CodyPlus.BLL.Services.Achievements.IAchievementService achievements)
    {
        _userManager = userManager;
        _loginDays = loginDays;
        _achievements = achievements;
        _dbContext = dbContext;
        _tokenService = tokenService;
        _jwtOptions = jwtOptions.Value;
        _emailSender = emailSender;
        _emailConfirmationOptions = emailConfirmationOptions.Value;
        _logger = logger;
        _confirmationEmailResendCooldown = confirmationEmailResendCooldown;
    }

    public async Task<RegisterResult> RegisterAsync(RegisterRequest request)
    {
        if (await _userManager.FindByEmailAsync(request.Email) is not null)
        {
            return new(null, ["An account with this email already exists."])
            { ErrorCodes = [AuthenticationCodes.EmailAlreadyExists] };
        }

        // Identity's EF stores share this scoped context. Both writes commit together.
        // Disposing an uncommitted transaction rolls back creation if role assignment fails.
        var user = new ApplicationUser
        {
            FullName = request.FullName,
            Email = request.Email,
            UserName = request.Email,
            CreatedAt = DateTimeOffset.UtcNow
        };

        await using (var transaction = await _dbContext.Database.BeginTransactionAsync())
        {
            var createResult = await _userManager.CreateAsync(user, request.Password);
            if (!createResult.Succeeded)
            {
                return new(null, createResult.Errors.Select(ToClientError).Distinct().ToArray())
                { ErrorCodes = createResult.Errors.Select(ToClientErrorCode).Distinct().ToArray() };
            }

            // Public registration always assigns User, regardless of extra client JSON fields.
            var roleResult = await _userManager.AddToRoleAsync(user, "User");
            if (!roleResult.Succeeded)
            {
                throw new InvalidOperationException("Registration role assignment failed.");
            }

            await transaction.CommitAsync();
        }

        // SMTP is external: the committed account remains saved if delivery fails.
        var emailSent = await SendConfirmationEmailAsync(user);

        return new(new RegisterResponse
        {
            Id = user.Id,
            FullName = user.FullName,
            Email = user.Email!,
            ConfirmationEmailSent = emailSent,
            Message = emailSent
                ? "Registration successful. Please check your email and verify it before signing in."
                : "Registration successful. Email verification is required, but the email could not be sent."
        }, []);
    }

    public async Task<LoginResult> LoginAsync(LoginRequest request)
    {
        var user = await _userManager.FindByEmailAsync(request.Email);
        if (user is null || user.IsDeactivated || await _userManager.IsLockedOutAsync(user))
        {
            return new() { Error = "Invalid email or password.", Code = AuthenticationCodes.InvalidCredentials };
        }

        if (!await _userManager.CheckPasswordAsync(user, request.Password))
        {
            // Identity persists the count and sets LockoutEnd when the threshold is reached.
            // A failed update (including a concurrency conflict) must never issue a session.
            if (await _userManager.GetLockoutEnabledAsync(user))
            {
                await _userManager.AccessFailedAsync(user);
            }
            return new() { Error = "Invalid email or password.", Code = AuthenticationCodes.InvalidCredentials };
        }

        // Check only after password verification; incorrect credentials keep the same generic error.
        if (!await _userManager.IsEmailConfirmedAsync(user))
            return new() { Error = "Please verify your email before signing in.", Code = AuthenticationCodes.EmailNotVerified };

        var session = await CreateSessionAsync(user);
        // Identity shares this context: session persistence and counter reset commit together.
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync();
            try
            {
                _dbContext.RefreshTokens.Add(CreateRefreshToken(user.Id, session));
                await _dbContext.SaveChangesAsync();
                if (await _userManager.GetLockoutEnabledAsync(user))
                {
                    var resetResult = await _userManager.ResetAccessFailedCountAsync(user);
                    if (!resetResult.Succeeded)
                    {
                        await transaction.RollbackAsync();
                        _dbContext.ChangeTracker.Clear();
                        return new() { Error = "Invalid email or password.", Code = AuthenticationCodes.InvalidCredentials };
                    }
                }
                await _loginDays.RecordAsync(user.Id, DateTimeOffset.UtcNow);
                await transaction.CommitAsync();
            }
            catch
            {
                await transaction.RollbackAsync();
                _dbContext.ChangeTracker.Clear();
                throw;
            }
        }
        try
        {
            await _achievements.AwardEligibleAsync(user.Id);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Achievement evaluation failed after successful login; a later login or completion will retry.");
        }
        return new() { Session = session };
    }

    public async Task<bool> ConfirmEmailAsync(string? userId, string? token)
    {
        if (string.IsNullOrWhiteSpace(userId) || userId.Length > 450
            || string.IsNullOrWhiteSpace(token) || token.Length > 4096)
            return false;

        string decodedToken;
        try
        {
            decodedToken = new UTF8Encoding(false, true).GetString(Base64UrlEncoder.DecodeBytes(token));
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            return false;
        }

        var user = await _userManager.FindByIdAsync(userId);
        if (user is null || user.EmailConfirmed)
            return false;

        var result = await _userManager.ConfirmEmailAsync(user, decodedToken);
        return result.Succeeded;
    }

    public async Task ResendConfirmationEmailAsync(string email)
    {
        var normalizedEmail = _userManager.NormalizeEmail(email);
        if (!_confirmationEmailResendCooldown.TryAcquire(normalizedEmail))
        {
            return;
        }

        var user = await _userManager.FindByEmailAsync(email);
        if (user == null || await _userManager.IsEmailConfirmedAsync(user))
        {
            return;
        }

        await SendConfirmationEmailAsync(user);
    }

    private async Task<bool> SendConfirmationEmailAsync(ApplicationUser user)
    {
        try
        {
            var token = await _userManager.GenerateEmailConfirmationTokenAsync(user);
            var encodedToken = Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(token));
            var url = _emailConfirmationOptions.PublicBaseUrl.TrimEnd('/') + "/api/auth/confirm-email"
                + $"?userId={Uri.EscapeDataString(user.Id)}&token={Uri.EscapeDataString(encodedToken)}";
            await _emailSender.SendEmailAsync(user.Email!, "Verify your CodyPlus email",
                EmailConfirmationTemplate.Render(user.FullName, url));
            return true;
        }
        catch (Exception)
        {
            // Do not log the token, URL, message body, recipient, or SMTP exception details.
            _logger.LogWarning("Confirmation email could not be sent.");
            return false;
        }
    }

    public async Task<AuthenticationSession?> RefreshAsync(string rawRefreshToken)
    {
        if (string.IsNullOrWhiteSpace(rawRefreshToken) || rawRefreshToken.Length != 86)
            return null;

        var hash = _tokenService.HashOpaqueToken(rawRefreshToken);
        var now = DateTimeOffset.UtcNow;
        var stored = await _dbContext.RefreshTokens.AsNoTracking()
            .SingleOrDefaultAsync(token => token.TokenHash == hash);
        if (stored is null || stored.RevokedAt is not null || stored.ExpiresAt <= now)
            return null;

        var user = await _userManager.FindByIdAsync(stored.UserId);
        if (user is null || user.IsDeactivated || !user.EmailConfirmed || await _userManager.IsLockedOutAsync(user))
            return null;

        var session = await CreateSessionAsync(user);
        var replacement = CreateRefreshToken(user.Id, session);
        await using var transaction = await _dbContext.Database.BeginTransactionAsync();

        // Atomic compare-and-update: only one concurrent request can consume this token.
        var consumed = await _dbContext.RefreshTokens
            .Where(token => token.Id == stored.Id && token.RevokedAt == null && token.ExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(token => token.RevokedAt, (DateTimeOffset?)now)
                .SetProperty(token => token.ReplacedByTokenHash, replacement.TokenHash));
        if (consumed != 1)
            return null;

        _dbContext.RefreshTokens.Add(replacement);
        await _dbContext.SaveChangesAsync();
        await transaction.CommitAsync();
        return session;
    }

    public async Task LogoutAsync(string? rawRefreshToken)
    {
        if (string.IsNullOrWhiteSpace(rawRefreshToken) || rawRefreshToken.Length != 86)
            return;

        var hash = _tokenService.HashOpaqueToken(rawRefreshToken);
        await _dbContext.RefreshTokens
            .Where(token => token.TokenHash == hash && token.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, (DateTimeOffset?)DateTimeOffset.UtcNow));
    }

    private async Task<AuthenticationSession> CreateSessionAsync(ApplicationUser user) => new()
    {
        Response = _tokenService.CreateAccessToken(user, await _userManager.GetRolesAsync(user)),
        RawRefreshToken = _tokenService.GenerateOpaqueToken(),
        RefreshTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(_jwtOptions.RefreshTokenDays)
    };

    private RefreshToken CreateRefreshToken(string userId, AuthenticationSession session) => new()
    {
        UserId = userId,
        TokenHash = _tokenService.HashOpaqueToken(session.RawRefreshToken),
        CreatedAt = DateTimeOffset.UtcNow,
        ExpiresAt = session.RefreshTokenExpiresAt
    };

    private static string ToClientError(IdentityError error) => error.Code switch
    {
        "DuplicateEmail" or "DuplicateUserName" => "An account with this email already exists.",
        "InvalidEmail" or "InvalidUserName" => "Please provide a valid email address.",
        "PasswordTooShort" or "PasswordRequiresNonAlphanumeric" or "PasswordRequiresDigit"
            or "PasswordRequiresLower" or "PasswordRequiresUpper" or "PasswordRequiresUniqueChars"
            => error.Description,
        _ => "Registration could not be completed. Please check your details."
    };

    // Allowlist public validation codes; never forward arbitrary Identity codes.
    private static string ToClientErrorCode(IdentityError error) => error.Code switch
    {
        "DuplicateEmail" or "DuplicateUserName" => AuthenticationCodes.EmailAlreadyExists,
        "InvalidEmail" or "InvalidUserName" => AuthenticationCodes.InvalidEmail,
        "PasswordTooShort" => AuthenticationCodes.PasswordTooShort,
        "PasswordRequiresNonAlphanumeric" => AuthenticationCodes.PasswordRequiresNonAlphanumeric,
        "PasswordRequiresDigit" => AuthenticationCodes.PasswordRequiresDigit,
        "PasswordRequiresLower" => AuthenticationCodes.PasswordRequiresLower,
        "PasswordRequiresUpper" => AuthenticationCodes.PasswordRequiresUpper,
        "PasswordRequiresUniqueChars" => AuthenticationCodes.PasswordRequiresUniqueChars,
        _ => AuthenticationCodes.OperationFailed
    };
}
