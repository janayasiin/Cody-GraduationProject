using Microsoft.AspNetCore.Identity;

namespace CodyPlus.DAL.Models;

public class ApplicationUser : IdentityUser
{
    public string FullName { get; set; } = string.Empty;
    public string? Bio { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public bool IsDeactivated { get; set; }
    public string? PendingEmail { get; set; }
    public DateTimeOffset? PendingEmailExpiresAt { get; set; }
}
