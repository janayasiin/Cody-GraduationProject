using System.ComponentModel.DataAnnotations;

namespace CodyPlus.DAL.DTOs.Authentication;

public class LoginRequest
{
    [Required, EmailAddress, StringLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(1024)]
    public string Password { get; set; } = string.Empty;
}
