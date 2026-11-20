using CodyPlus.DAL.DTOs.Account;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.BLL.Services.Account;

public class AccountService : IAccountService
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ApplicationDbContext _dbContext;

    public AccountService(UserManager<ApplicationUser> userManager, ApplicationDbContext dbContext)
    {
        _userManager = userManager;
        _dbContext = dbContext;
    }

    public async Task<AccountResult> GetAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        cancellationToken.ThrowIfCancellationRequested();
        var user = await _userManager.FindByIdAsync(userId);
        if (user == null)
        {
            return new AccountResult(AccountStatus.AccountNotFound);
        }
        return new AccountResult(AccountStatus.Success, await CreateResponseAsync(user));
    }

    public async Task<AccountResult> UpdateAsync(string userId, UpdateAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var fullName = request.FullName?.Trim();
        var bio = string.IsNullOrWhiteSpace(request.Bio) ? null : request.Bio.Trim();
        if (string.IsNullOrWhiteSpace(fullName) || fullName.Length > 100 || bio?.Length > 200)
        {
            return new AccountResult(AccountStatus.ValidationFailed);
        }
        var user = await _userManager.FindByIdAsync(userId);
        if (user == null)
        {
            return new AccountResult(AccountStatus.AccountNotFound);
        }
        user.FullName = fullName;
        user.Bio = bio;
        cancellationToken.ThrowIfCancellationRequested();
        // Identity owns persistence, validation, and optimistic concurrency for user records.
        var result = await _userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure)))
            {
                return new AccountResult(AccountStatus.Conflict);
            }
            return new AccountResult(AccountStatus.ValidationFailed);
        }
        return new AccountResult(AccountStatus.Success, await CreateResponseAsync(user));
    }

    public async Task<PasswordChangeStatus> ChangePasswordAsync(string userId, string currentPassword,
        string newPassword, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        cancellationToken.ThrowIfCancellationRequested();
        var user = await _userManager.FindByIdAsync(userId);
        if (user is null) return PasswordChangeStatus.AccountNotFound;
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
        var result = await _userManager.ChangePasswordAsync(user, currentPassword, newPassword);
        if (result.Succeeded)
        {
            var now = DateTimeOffset.UtcNow;
            await _dbContext.RefreshTokens.Where(token => token.UserId == userId && token.RevokedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, (DateTimeOffset?)now), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return PasswordChangeStatus.Success;
        }
        if (result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure)))
            return PasswordChangeStatus.Conflict;
        if (result.Errors.Any(error => error.Code == "PasswordMismatch"))
            return PasswordChangeStatus.CurrentPasswordInvalid;
        return PasswordChangeStatus.NewPasswordInvalid;
    }

    private async Task<AccountResponse> CreateResponseAsync(ApplicationUser user)
    {
        var roles = await _userManager.GetRolesAsync(user);
        return new AccountResponse
        {
            Id = user.Id, FullName = user.FullName, Bio = user.Bio,
            Email = user.Email ?? string.Empty, Roles = roles.ToArray()
        };
    }
}
