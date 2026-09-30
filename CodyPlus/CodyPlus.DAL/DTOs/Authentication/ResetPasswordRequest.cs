using System.ComponentModel.DataAnnotations;

namespace CodyPlus.DAL.DTOs.Authentication;

public class ResetPasswordRequest
{
    [Required, StringLength(86, MinimumLength = 86)]
    public string ResetToken { get; set; } = string.Empty;

    [Required]
    public string NewPassword { get; set; } = string.Empty;
}
