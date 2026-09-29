using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.Authentication;
using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CodyPlus.BLL.Services.Authentication;

public class AuthenticationService : IAuthenticationService
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ApplicationDbContext _dbContext;
    private readonly ITokenService _tokenService;
    private readonly JwtOptions _jwtOptions;

    public AuthenticationService(UserManager<ApplicationUser> userManager, ApplicationDbContext dbContext,
        ITokenService tokenService, IOptions<JwtOptions> jwtOptions)
    {
        _userManager = userManager;
        _dbContext = dbContext;
        _tokenService = tokenService;
        _jwtOptions = jwtOptions.Value;
    }

    public async Task<RegisterResult> RegisterAsync(RegisterRequest request)
    {
        if (await _userManager.FindByEmailAsync(request.Email) is not null)
        {
            return new(null, ["An account with this email already exists."]);
        }

        // Identity's EF stores share this scoped context. Both writes commit together.
        // Disposing an uncommitted transaction rolls back creation if role assignment fails.
        await using var transaction = await _dbContext.Database.BeginTransactionAsync();

        var user = new ApplicationUser
        {
            FullName = request.FullName,
            Email = request.Email,
            UserName = request.Email
        };

        var createResult = await _userManager.CreateAsync(user, request.Password);
        if (!createResult.Succeeded)
        {
            return new(null, createResult.Errors.Select(ToClientError).Distinct().ToArray());
        }

        // Public registration always assigns User, regardless of extra client JSON fields.
        var roleResult = await _userManager.AddToRoleAsync(user, "User");
        if (!roleResult.Succeeded)
        {
            throw new InvalidOperationException("Registration role assignment failed.");
        }

        await transaction.CommitAsync();

        return new(new RegisterResponse
        {
            Id = user.Id,
            FullName = user.FullName,
            Email = user.Email!
        }, []);
    }

    public async Task<AuthenticationSession?> LoginAsync(LoginRequest request)
    {
        var user = await _userManager.FindByEmailAsync(request.Email);
        if (user is null || await _userManager.IsLockedOutAsync(user)
            || !await _userManager.CheckPasswordAsync(user, request.Password))
        {
            return null;
        }

        var session = await CreateSessionAsync(user);
        _dbContext.RefreshTokens.Add(CreateRefreshToken(user.Id, session));
        await _dbContext.SaveChangesAsync();
        return session;
    }

    public async Task<AuthenticationSession?> RefreshAsync(string rawRefreshToken)
    {
        if (string.IsNullOrWhiteSpace(rawRefreshToken) || rawRefreshToken.Length != 86)
            return null;

        var hash = _tokenService.HashRefreshToken(rawRefreshToken);
        var now = DateTimeOffset.UtcNow;
        var stored = await _dbContext.RefreshTokens.AsNoTracking()
            .SingleOrDefaultAsync(token => token.TokenHash == hash);
        if (stored is null || stored.RevokedAt is not null || stored.ExpiresAt <= now)
            return null;

        var user = await _userManager.FindByIdAsync(stored.UserId);
        if (user is null || await _userManager.IsLockedOutAsync(user))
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

        var hash = _tokenService.HashRefreshToken(rawRefreshToken);
        await _dbContext.RefreshTokens
            .Where(token => token.TokenHash == hash && token.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, (DateTimeOffset?)DateTimeOffset.UtcNow));
    }

    private async Task<AuthenticationSession> CreateSessionAsync(ApplicationUser user) => new()
    {
        Response = _tokenService.CreateAccessToken(user, await _userManager.GetRolesAsync(user)),
        RawRefreshToken = _tokenService.GenerateRefreshToken(),
        RefreshTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(_jwtOptions.RefreshTokenDays)
    };

    private RefreshToken CreateRefreshToken(string userId, AuthenticationSession session) => new()
    {
        UserId = userId,
        TokenHash = _tokenService.HashRefreshToken(session.RawRefreshToken),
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
}
