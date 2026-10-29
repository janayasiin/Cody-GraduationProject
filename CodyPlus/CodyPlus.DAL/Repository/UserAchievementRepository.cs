using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.Repository;

public class UserAchievementRepository : GenericRepository<UserAchievement>, IUserAchievementRepository
{
    private readonly ApplicationDbContext _context;

    public UserAchievementRepository(ApplicationDbContext context) : base(context)
    {
        _context = context;
    }

    public Task<List<UserAchievement>> GetForUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        return _context.Set<UserAchievement>().AsNoTracking().Where(row => row.UserId == userId)
            .OrderBy(row => row.Code).ToListAsync(cancellationToken);
    }

    public Task AddIfMissingAsync(string userId, AchievementCode code, DateTimeOffset earnedAt,
        CancellationToken cancellationToken = default)
    {
        // A single atomic statement preserves existing awards and their original timestamps.
        if (_context.Database.IsSqlServer())
        {
            return _context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO [UserAchievements] ([UserId], [Code], [EarnedAt]) SELECT {userId}, {(int)code}, {earnedAt} WHERE NOT EXISTS (SELECT 1 FROM [UserAchievements] WITH (UPDLOCK, HOLDLOCK) WHERE [UserId] = {userId} AND [Code] = {(int)code})", cancellationToken);
        }
        if (_context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            return _context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO UserAchievements (UserId, Code, EarnedAt) VALUES ({userId}, {(int)code}, {earnedAt}) ON CONFLICT (UserId, Code) DO NOTHING", cancellationToken);
        }
        throw new NotSupportedException("Achievement persistence requires SQL Server or the SQLite test provider.");
    }
}
