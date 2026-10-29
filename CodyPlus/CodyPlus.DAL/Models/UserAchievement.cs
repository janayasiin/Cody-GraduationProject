namespace CodyPlus.DAL.Models;

public enum AchievementCode
{
    FirstGame = 1,
    FirstCodingChallenge = 2,
    StageOneComplete = 3,
    ThreeQualifyingDays = 4,
    Halfway = 5,
    CodyPlusLegend = 6
}

public class UserAchievement
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    public AchievementCode Code { get; set; }
    public DateTimeOffset EarnedAt { get; set; }
}
