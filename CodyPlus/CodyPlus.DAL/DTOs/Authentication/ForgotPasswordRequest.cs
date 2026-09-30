using System.ComponentModel.DataAnnotations;

namespace CodyPlus.DAL.DTOs.Authentication;

// Shared by forgot-password and resend-password-reset-code.
public class ForgotPasswordRequest
{
    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;
}
