using CodyPlus.DAL.DTOs.Leaderboard;

namespace CodyPlus.BLL.Services.Leaderboard;

public interface ILeaderboardService
{
    Task<LeaderboardResponse> GetAsync(string userId, int limit = 20, CancellationToken cancellationToken = default);
}
