using CodyPlus.DAL.DTOs.Leaderboard;
using CodyPlus.DAL.Repository;

namespace CodyPlus.BLL.Services.Leaderboard;

public class LeaderboardService : ILeaderboardService
{
    private readonly ILeaderboardRepository _leaderboardRepository;

    public LeaderboardService(ILeaderboardRepository leaderboardRepository)
    {
        _leaderboardRepository = leaderboardRepository;
    }

    public async Task<LeaderboardResponse> GetAsync(string userId, int limit = 20, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (limit < 3 || limit > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }
        var rows = await _leaderboardRepository.GetRankedAsync(userId, limit, cancellationToken);
        var response = new LeaderboardResponse();
        foreach (var row in rows)
        {
            var entry = new LeaderboardEntryResponse
            {
                Rank = row.Rank, DisplayName = row.DisplayName, TotalXp = row.TotalXp,
                EarnedAchievementsCount = row.EarnedAchievementsCount, IsCurrentUser = row.UserId == userId
            };
            if (row.Position <= limit)
            {
                response.Entries.Add(entry);
            }
            if (entry.IsCurrentUser)
            {
                response.CurrentStudent = entry;
            }
        }
        return response;
    }
}
