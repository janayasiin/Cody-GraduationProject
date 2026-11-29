namespace CodyPlus.DAL.Models;

public sealed class UserLessonVideoProgress
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    public int ActivityId { get; set; }
    public Activity Activity { get; set; } = null!;
    public string YouTubeVideoId { get; set; } = string.Empty;
    public string WatchedRangesJson { get; set; } = "[]";
    public byte[] RowVersion { get; set; } = [];
}
