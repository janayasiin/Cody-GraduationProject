namespace CodyPlus.DAL.Models;

public enum CodingChallengeHintStatus
{
    Pending = 1,
    Generated = 2
}

public sealed class CodingChallengeHint
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    public int ActivityId { get; set; }
    public Activity Activity { get; set; } = null!;
    public int HintNumber { get; set; }
    public CodingChallengeHintStatus Status { get; set; }
    public string? HintText { get; set; }
    public Guid RequestId { get; set; }
    public Guid ReservationId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? GeneratedAt { get; set; }
    public DateTimeOffset? ReservationExpiresAt { get; set; }
}
