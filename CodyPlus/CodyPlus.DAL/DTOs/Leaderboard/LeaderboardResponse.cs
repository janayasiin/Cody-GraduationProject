namespace CodyPlus.DAL.DTOs.Leaderboard;

public class LeaderboardResponse
{
    public List<LeaderboardEntryResponse> Entries { get; set; } = [];
    public LeaderboardEntryResponse? CurrentStudent { get; set; }
}

public class LeaderboardEntryResponse
{
    public long Rank { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public int TotalXp { get; set; }
    public int EarnedAchievementsCount { get; set; }
    public bool IsCurrentUser { get; set; }
}
