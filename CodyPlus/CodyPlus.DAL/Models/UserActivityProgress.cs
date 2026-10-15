namespace CodyPlus.DAL.Models;

public class UserActivityProgress
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    public int ActivityId { get; set; }
    public Activity Activity { get; set; } = null!;
    public DateTimeOffset CompletedAt { get; set; } = DateTimeOffset.UtcNow;
}
