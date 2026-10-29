namespace CodyPlus.DAL.DTOs.Achievements;

public class AchievementsResponse
{
    public int EarnedCount { get; set; }
    public List<AchievementResponse> Achievements { get; set; } = [];
}

public class AchievementResponse
{
    public string Code { get; set; } = string.Empty;
    public bool IsEarned { get; set; }
    public DateTimeOffset? EarnedAt { get; set; }
}
