using System.ComponentModel.DataAnnotations;

namespace CodyPlus.DAL.DTOs.Account;

public sealed class ChangePasswordRequest
{
    [Required]
    public string CurrentPassword { get; init; } = string.Empty;

    [Required]
    public string NewPassword { get; init; } = string.Empty;
}
