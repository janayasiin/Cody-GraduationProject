using System.ComponentModel.DataAnnotations;

namespace CodyPlus.DAL.DTOs.Authentication;

public class VerifyPasswordResetCodeRequest
{
    [Required, EmailAddress, StringLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required, RegularExpression(@"^[0-9]{6}$", ErrorMessage = "Enter a six-digit verification code.")]
    public string Code { get; set; } = string.Empty;
}
