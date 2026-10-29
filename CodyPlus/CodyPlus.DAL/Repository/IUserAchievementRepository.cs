using CodyPlus.DAL.Models;

namespace CodyPlus.DAL.Repository;

public interface IUserAchievementRepository : IGenericRepository<UserAchievement>
{
    Task<List<UserAchievement>> GetForUserAsync(string userId, CancellationToken cancellationToken = default);
    Task AddIfMissingAsync(string userId, AchievementCode code, DateTimeOffset earnedAt, CancellationToken cancellationToken = default);
}
