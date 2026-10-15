namespace CodyPlus.DAL.DTOs.StudentProgress;

public class StudentProgressResponse
{
    public int TotalXp { get; set; }
    public int CompletedActivitiesCount { get; set; }
    public List<StageProgressResponse> Stages { get; set; } = [];
}
