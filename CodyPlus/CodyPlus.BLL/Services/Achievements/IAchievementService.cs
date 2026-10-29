using CodyPlus.DAL.DTOs.Achievements;

namespace CodyPlus.BLL.Services.Achievements;

public interface IAchievementService
{
    Task<AchievementsResponse> GetAsync(string userId, CancellationToken cancellationToken = default);
    Task AwardEligibleAsync(string userId, CancellationToken cancellationToken = default);
}
