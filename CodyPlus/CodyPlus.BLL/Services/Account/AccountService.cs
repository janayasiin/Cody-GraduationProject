using CodyPlus.DAL.DTOs.Account;
using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;

namespace CodyPlus.BLL.Services.Account;

public class AccountService : IAccountService
{
    private readonly UserManager<ApplicationUser> _userManager;

    public AccountService(UserManager<ApplicationUser> userManager)
    {
        _userManager = userManager;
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
