using CodyPlus.DAL.Models;

namespace CodyPlus.DAL.Repository;

public interface IUserActivityProgressRepository : IGenericRepository<UserActivityProgress>
{
    Task<List<UserActivityProgress>> GetCompletedActivitiesAsync(string userId, CancellationToken cancellationToken = default);
    Task<bool> HasCompletedActivityAsync(string userId, int activityId, CancellationToken cancellationToken = default);
    Task<bool> TryCreateAsync(UserActivityProgress progress, CancellationToken cancellationToken = default);
}
