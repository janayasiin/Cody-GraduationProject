using CodyPlus.DAL.DTOs.Account;

namespace CodyPlus.BLL.Services.Account;

public interface IAccountService
{
    Task<AccountResult> GetAsync(string userId, CancellationToken cancellationToken = default);
    Task<AccountResult> UpdateAsync(string userId, UpdateAccountRequest request, CancellationToken cancellationToken = default);
    Task<PasswordChangeStatus> ChangePasswordAsync(string userId, string currentPassword, string newPassword,
        CancellationToken cancellationToken = default);
}
