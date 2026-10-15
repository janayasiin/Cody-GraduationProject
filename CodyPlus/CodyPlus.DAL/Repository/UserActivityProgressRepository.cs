using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;

namespace CodyPlus.DAL.Repository;

public class UserActivityProgressRepository : GenericRepository<UserActivityProgress>, IUserActivityProgressRepository
{
    private readonly ApplicationDbContext _context;

    public UserActivityProgressRepository(ApplicationDbContext context) : base(context)
    {
        _context = context;
    }

    // False means this exact user/activity completion already exists.
    public async Task<bool> TryCreateAsync(UserActivityProgress progress, CancellationToken cancellationToken = default)
    {
        try
        {
            await CreateAsync(progress, cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            _context.Entry(progress).State = EntityState.Detached;
            if (await HasCompletedActivityAsync(progress.UserId, progress.ActivityId, cancellationToken))
            {
                return false;
            }

            throw;
        }
    }

    public Task<List<UserActivityProgress>> GetCompletedActivitiesAsync(string userId, CancellationToken cancellationToken = default) =>
        _context.UserActivityProgresses.AsNoTracking()
            .Where(progress => progress.UserId == userId)
            .Include(progress => progress.Activity)
                .ThenInclude(activity => activity.Stage)
            .OrderBy(progress => progress.Activity.Stage.Order)
            .ThenBy(progress => progress.Activity.Order)
            .ToListAsync(cancellationToken);

    public Task<bool> HasCompletedActivityAsync(string userId, int activityId, CancellationToken cancellationToken = default) =>
        _context.UserActivityProgresses.AsNoTracking()
            .AnyAsync(progress => progress.UserId == userId && progress.ActivityId == activityId, cancellationToken);
}
