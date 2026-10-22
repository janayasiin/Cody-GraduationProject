using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.Repository;

public class CodingChallengeRepository : GenericRepository<CodingChallenge>, ICodingChallengeRepository
{
    private readonly ApplicationDbContext _context;

    public CodingChallengeRepository(ApplicationDbContext context) : base(context)
    {
        _context = context;
    }

    public async Task<CodingChallenge?> GetByActivityIdAsync(int activityId, CancellationToken cancellationToken = default)
    {
        var challenge = await _context.CodingChallenges.AsNoTracking()
            .Include(item => item.TestCases.OrderBy(testCase => testCase.Order))
            .SingleOrDefaultAsync(item => item.ActivityId == activityId, cancellationToken);
        if (challenge != null)
        {
            challenge.TestCases = challenge.TestCases.OrderBy(testCase => testCase.Order).ToList();
        }
        return challenge;
    }

    public async Task ImportAsync(List<CodingChallenge> challenges, CancellationToken cancellationToken = default)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (_context.Database.IsSqlServer())
            {
                await LockCatalogAsync(cancellationToken);
            }

            var additions = new List<CodingChallenge>();
            foreach (var incoming in challenges)
            {
                var existing = await GetByActivityIdAsync(incoming.ActivityId, cancellationToken);
                if (existing != null)
                {
                    if (!Equivalent(existing, incoming))
                    {
                        throw new InvalidOperationException(
                            "Existing Coding Challenge content cannot be edited, replaced, removed, or reordered by import.");
                    }
                    continue;
                }

                var validActivity = await _context.Activities.AsNoTracking().AnyAsync(activity =>
                    activity.Id == incoming.ActivityId && activity.Type == ActivityType.CodingChallenge
                    && activity.XpReward == 25, cancellationToken);
                if (!validActivity)
                {
                    throw new InvalidOperationException("Coding Challenge content must target an existing 25 XP Coding Challenge activity.");
                }

                if (await _context.UserActivityProgresses.AsNoTracking()
                    .AnyAsync(progress => progress.ActivityId == incoming.ActivityId, cancellationToken))
                {
                    throw new InvalidOperationException(
                        "Coding Challenge content cannot be added after student completion has been recorded.");
                }
                additions.Add(incoming);
            }

            if (additions.Count > 0)
            {
                _context.CodingChallenges.AddRange(additions);
                await _context.SaveChangesAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            throw;
        }
    }

    private Task LockCatalogAsync(CancellationToken cancellationToken)
    {
        var resource = "CodyPlus:CodingChallengeCatalog";
        return _context.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive',
                @LockOwner='Transaction', @LockTimeout=15000;
            IF @result < 0 THROW 51000, 'Coding Challenge catalog import could not acquire its transaction lock.', 1;
            """, cancellationToken);
    }

    private static bool Equivalent(CodingChallenge left, CodingChallenge right)
    {
        return left.ActivityId == right.ActivityId && left.Topic == right.Topic
            && left.ProblemStatement == right.ProblemStatement && left.StarterCode == right.StarterCode
            && left.TestCases.OrderBy(item => item.Order).Select(ToTuple)
                .SequenceEqual(right.TestCases.OrderBy(item => item.Order).Select(ToTuple));
    }

    private static (int Order, string Input, string ExpectedOutput, bool IsHidden) ToTuple(CodingChallengeTestCase item)
    {
        return (item.Order, item.Input, item.ExpectedOutput, item.IsHidden);
    }
}
