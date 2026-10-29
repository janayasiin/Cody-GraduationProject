using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.Repository;

public class UserLoginDayRepository : GenericRepository<UserLoginDay>, IUserLoginDayRepository
{
    private readonly ApplicationDbContext _context;

    public UserLoginDayRepository(ApplicationDbContext context) : base(context)
    {
        _context = context;
    }

    public Task<List<DateOnly>> GetDatesAsync(string userId, CancellationToken cancellationToken = default)
    {
        return _context.Set<UserLoginDay>().AsNoTracking().Where(row => row.UserId == userId)
            .OrderBy(row => row.Date).Select(row => row.Date).ToListAsync(cancellationToken);
    }

    public Task RecordAsync(string userId, DateTimeOffset successfulLoginAt, CancellationToken cancellationToken = default)
    {
        var utc = successfulLoginAt.ToUniversalTime();
        var date = DateOnly.FromDateTime(utc.UtcDateTime);
        if (_context.Database.IsSqlServer())
        {
            return _context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO [UserLoginDays] ([UserId], [Date], [FirstSuccessfulLoginAt]) SELECT {userId}, {date}, {utc} WHERE NOT EXISTS (SELECT 1 FROM [UserLoginDays] WITH (UPDLOCK, HOLDLOCK) WHERE [UserId] = {userId} AND [Date] = {date})", cancellationToken);
        }
        if (_context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            return _context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO UserLoginDays (UserId, Date, FirstSuccessfulLoginAt) VALUES ({userId}, {date}, {utc}) ON CONFLICT (UserId, Date) DO NOTHING", cancellationToken);
        }
        throw new NotSupportedException("Login-day persistence requires SQL Server or the SQLite test provider.");
    }
}
