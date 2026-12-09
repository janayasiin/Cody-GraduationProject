using System.ComponentModel.DataAnnotations;

namespace CodyPlus.DAL.DTOs.Account;

public sealed class ChangePasswordRequest
{
    [Required, StringLength(1024)]
    public string CurrentPassword { get; init; } = string.Empty;

    [Required, StringLength(1024)]
    public string NewPassword { get; init; } = string.Empty;
}
