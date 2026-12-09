using System.ComponentModel.DataAnnotations;

namespace CodyPlus.DAL.DTOs.Authentication;

public class RegisterRequest
{
    [Required, StringLength(100)]
    public string FullName { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    [StringLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(1024)]
    public string Password { get; set; } = string.Empty;

    [Required, StringLength(1024)]
    [Compare(nameof(Password), ErrorMessage = "Password and ConfirmPassword must match.")]
    public string ConfirmPassword { get; set; } = string.Empty;
}
