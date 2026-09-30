namespace CodyPlus.DAL.Models;

// One current reset flow per user; resend replaces this flow, including any authorization.
public class PasswordResetChallenge
{
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    public string CodeHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public int FailedAttempts { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
    public string? AuthorizationTokenHash { get; set; }
    public DateTimeOffset? AuthorizationExpiresAt { get; set; }
    public string SecurityStamp { get; set; } = string.Empty;
    public Guid Version { get; set; } = Guid.NewGuid();
}
