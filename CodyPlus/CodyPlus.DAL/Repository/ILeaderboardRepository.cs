using CodyPlus.DAL.Models;

namespace CodyPlus.DAL.Repository;

public interface ILeaderboardRepository : IGenericRepository<ApplicationUser>
{
    Task<List<LeaderboardRow>> GetRankedAsync(string userId, int limit, CancellationToken cancellationToken = default);
}

// Internal data projection for BLL mapping; not an EF entity or public API contract.
public class LeaderboardRow
{
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public int TotalXp { get; set; }
    public int EarnedAchievementsCount { get; set; }
    public long Rank { get; set; }
    public long Position { get; set; }
}
