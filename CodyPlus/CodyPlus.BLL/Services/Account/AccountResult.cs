using CodyPlus.DAL.DTOs.Account;

namespace CodyPlus.BLL.Services.Account;

public enum AccountStatus
{
    Success,
    AccountNotFound,
    ValidationFailed,
    Conflict
}

public sealed record AccountResult(AccountStatus Status, AccountResponse? Account = null);
