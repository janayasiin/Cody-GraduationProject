namespace CodyPlus.DAL.Models;

public class Activity
{
    public int Id { get; set; }
    public int StageId { get; set; }
    public Stage Stage { get; set; } = null!;
    public ActivityType Type { get; set; }
    public int Order { get; set; }
    public int XpReward { get; set; }
}
