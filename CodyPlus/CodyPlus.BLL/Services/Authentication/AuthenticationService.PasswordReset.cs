using System.Globalization;
using System.Security.Cryptography;
using CodyPlus.BLL.Services.Email.Templates;
using CodyPlus.DAL.DTOs.Authentication;
using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CodyPlus.BLL.Services.Authentication;

public partial class AuthenticationService
{
    private const string InvalidReset = "Invalid or expired password reset authorization.";
    // Identity's salted PBKDF2 format and constant-time verification, also suitable for OTP hashes.
    private static readonly PasswordHasher<ApplicationUser> CodeHasher = new(Options.Create(
        new PasswordHasherOptions { CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3, IterationCount = 100_000 }));

    public async Task SendPasswordResetCodeAsync(string email)
    {
        var user = await _userManager.FindByEmailAsync(email);
        if (user is null || !user.EmailConfirmed || !await _userManager.HasPasswordAsync(user)
            || await _userManager.IsLockedOutAsync(user))
            return;

        var now = DateTimeOffset.UtcNow;
        var challenge = await _dbContext.PasswordResetChallenges.FindAsync(user.Id);
        // Persisted cooldown applies to both forgot and resend, across app restarts/instances.
        if (challenge is not null && challenge.CreatedAt.AddMinutes(1) > now)
            return;

        string code;
        do
        {
            code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        } while (challenge is not null && CodeHasher.VerifyHashedPassword(user, challenge.CodeHash, code)
            != PasswordVerificationResult.Failed);

        if (challenge is null)
        {
            challenge = new PasswordResetChallenge { UserId = user.Id };
            _dbContext.PasswordResetChallenges.Add(challenge);
        }
        challenge.CodeHash = CodeHasher.HashPassword(user, code);
        challenge.CreatedAt = now;
        challenge.ExpiresAt = now.AddMinutes(10);
        challenge.FailedAttempts = 0;
        challenge.VerifiedAt = null;
        challenge.ConsumedAt = null;
        challenge.AuthorizationTokenHash = null;
        challenge.AuthorizationExpiresAt = null;
        challenge.SecurityStamp = await _userManager.GetSecurityStampAsync(user);
        challenge.Version = Guid.NewGuid();
        await _dbContext.SaveChangesAsync();

        // Never log SMTP exceptions: providers can include the recipient or message content.
        try
        {
            await _emailSender.SendEmailAsync(user.Email!, "CodyPlus password reset code",
                PasswordResetCodeTemplate.Render(user.FullName, code));
        }
        catch (Exception)
        {
            _logger.LogWarning("Password reset email could not be sent.");
        }
    }

    public async Task<VerifyPasswordResetCodeResponse?> VerifyPasswordResetCodeAsync(VerifyPasswordResetCodeRequest request)
    {
        if (request.Code.Length != 6 || request.Code.Any(c => c < '0' || c > '9'))
            return null;
        var user = await _userManager.FindByEmailAsync(request.Email);
        if (user is null || !user.EmailConfirmed || await _userManager.IsLockedOutAsync(user))
            return null;
        var challenge = await _dbContext.PasswordResetChallenges.FindAsync(user.Id);
        var now = DateTimeOffset.UtcNow;
        if (challenge is null || challenge.ExpiresAt <= now || challenge.VerifiedAt is not null
            || challenge.ConsumedAt is not null || challenge.FailedAttempts >= 5
            || challenge.SecurityStamp != await _userManager.GetSecurityStampAsync(user))
            return null;

        var valid = CodeHasher.VerifyHashedPassword(user, challenge.CodeHash, request.Code)
            != PasswordVerificationResult.Failed;
        challenge.Version = Guid.NewGuid();
        string? rawToken = null;
        if (!valid)
            challenge.FailedAttempts++;
        else
        {
            // Random opaque token; reuse established random/hash helpers, never issue a session JWT here.
            rawToken = _tokenService.GenerateOpaqueToken();
            challenge.VerifiedAt = now;
            challenge.AuthorizationTokenHash = _tokenService.HashOpaqueToken(rawToken);
            challenge.AuthorizationExpiresAt = now.AddMinutes(10);
        }
        try
        {
            // Version in the UPDATE predicate prevents concurrent verification/resend from both winning.
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return null;
        }
        return rawToken is null ? null : new()
        {
            ResetToken = rawToken,
            ExpiresAt = challenge.AuthorizationExpiresAt!.Value
        };
    }

    public async Task<PasswordResetResult> ResetPasswordAsync(ResetPasswordRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ResetToken) || request.ResetToken.Length != 86)
            return new(false, [InvalidReset]) { ErrorCodes = [AuthenticationCodes.InvalidResetAuthorization] };
        var hash = _tokenService.HashOpaqueToken(request.ResetToken);
        await using var transaction = await _dbContext.Database.BeginTransactionAsync();
        var challenge = await _dbContext.PasswordResetChallenges.SingleOrDefaultAsync(c => c.AuthorizationTokenHash == hash);
        var now = DateTimeOffset.UtcNow;
        if (challenge is null || challenge.VerifiedAt is null || challenge.ConsumedAt is not null
            || challenge.AuthorizationExpiresAt is null || challenge.AuthorizationExpiresAt <= now)
            return new(false, [InvalidReset]) { ErrorCodes = [AuthenticationCodes.InvalidResetAuthorization] };
        var user = await _userManager.FindByIdAsync(challenge.UserId);
        if (user is null || !user.EmailConfirmed || await _userManager.IsLockedOutAsync(user)
            || challenge.SecurityStamp != await _userManager.GetSecurityStampAsync(user))
            return new(false, [InvalidReset]) { ErrorCodes = [AuthenticationCodes.InvalidResetAuthorization] };

        challenge.ConsumedAt = now;
        challenge.Version = Guid.NewGuid();
        try
        {
            // Claim the flow before modifying Identity. Rollback restores it on policy/infrastructure failure.
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return new(false, [InvalidReset]) { ErrorCodes = [AuthenticationCodes.InvalidResetAuthorization] };
        }
        var identityToken = await _userManager.GeneratePasswordResetTokenAsync(user);
        var result = await _userManager.ResetPasswordAsync(user, identityToken, request.NewPassword);
        if (!result.Succeeded)
            return new(false, result.Errors.Select(error => error.Code.StartsWith("Password", StringComparison.Ordinal)
                ? error.Description : "Password reset could not be completed.").Distinct().ToArray())
            { ErrorCodes = result.Errors.Select(ToClientErrorCode).Distinct().ToArray() };

        await _dbContext.RefreshTokens.Where(token => token.UserId == user.Id && token.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, (DateTimeOffset?)now));
        await transaction.CommitAsync();
        return new(true, []);
    }
}
