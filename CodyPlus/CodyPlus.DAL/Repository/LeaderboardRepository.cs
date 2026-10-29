using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.Repository;

public class LeaderboardRepository : GenericRepository<ApplicationUser>, ILeaderboardRepository
{
    private readonly ApplicationDbContext _context;

    public LeaderboardRepository(ApplicationDbContext context) : base(context)
    {
        _context = context;
    }

    public Task<List<LeaderboardRow>> GetRankedAsync(string userId, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (limit < 3 || limit > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }
        // One parameterized read. RANK uses XP alone; ROW_NUMBER only orders/bounds tied entries.
        // Separate aggregates avoid multiplying XP when a user has multiple achievement rows.
        // SqlQuery maps an untracked projection without adding a model/table or a migration.
        return _context.Database.SqlQuery<LeaderboardRow>($"""
            WITH CompletedActivities AS (
                SELECT DISTINCT p.UserId, p.ActivityId
                FROM UserActivityProgresses p
                INNER JOIN Activities a ON a.Id = p.ActivityId
                INNER JOIN Stages s ON s.Id = a.StageId
            ), XpTotals AS (
                SELECT c.UserId, SUM(a.XpReward) AS TotalXp
                FROM CompletedActivities c
                INNER JOIN Activities a ON a.Id = c.ActivityId
                GROUP BY c.UserId
            ), AwardCounts AS (
                SELECT UserId, COUNT(*) AS EarnedAchievementsCount
                FROM UserAchievements
                GROUP BY UserId
            ), EligibleStudents AS (
                SELECT u.Id AS UserId, u.FullName AS DisplayName,
                       COALESCE(x.TotalXp, 0) AS TotalXp,
                       COALESCE(b.EarnedAchievementsCount, 0) AS EarnedAchievementsCount
                FROM Users u
                LEFT JOIN XpTotals x ON x.UserId = u.Id
                LEFT JOIN AwardCounts b ON b.UserId = u.Id
                WHERE u.EmailConfirmed = 1
                  AND EXISTS (SELECT 1 FROM UserRoles ur INNER JOIN Roles r ON r.Id = ur.RoleId
                              WHERE ur.UserId = u.Id AND r.NormalizedName = 'USER')
                  AND NOT EXISTS (SELECT 1 FROM UserRoles ur INNER JOIN Roles r ON r.Id = ur.RoleId
                                  WHERE ur.UserId = u.Id AND r.NormalizedName = 'ADMIN')
            ), RankedStudents AS (
                SELECT UserId, DisplayName, TotalXp, EarnedAchievementsCount,
                       RANK() OVER (ORDER BY TotalXp DESC) AS [Rank],
                       ROW_NUMBER() OVER (ORDER BY TotalXp DESC, UserId ASC) AS Position
                FROM EligibleStudents
            )
            SELECT UserId, DisplayName, TotalXp, EarnedAchievementsCount, [Rank], Position
            FROM RankedStudents
            WHERE Position <= {limit} OR UserId = {userId}
            ORDER BY Position
            """).ToListAsync(cancellationToken);
    }
}
