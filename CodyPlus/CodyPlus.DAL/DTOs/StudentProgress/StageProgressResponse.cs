namespace CodyPlus.DAL.DTOs.StudentProgress;

public class StageProgressResponse
{
    public int StageId { get; set; }
    public int Order { get; set; }
    public int CompletedActivitiesCount { get; set; }
    public int ProgressPercentage { get; set; }
    public bool IsUnlocked { get; set; }
    public List<ActivityProgressResponse> Activities { get; set; } = [];
}
