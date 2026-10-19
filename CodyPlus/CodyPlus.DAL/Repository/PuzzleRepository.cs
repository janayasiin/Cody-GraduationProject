using System.Security.Cryptography;
using System.Text;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.Repository;

public class PuzzleRepository : GenericRepository<PuzzleQuestion>, IPuzzleRepository
{
    private readonly ApplicationDbContext _context;

    public PuzzleRepository(ApplicationDbContext context) : base(context)
    {
        _context = context;
    }

    public Task<List<PuzzleQuestion>> GetQuestionsAsync(int activityId, CancellationToken cancellationToken)
    {
        return _context.PuzzleQuestions.AsNoTracking().Where(question => question.ActivityId == activityId)
            .Include(question => question.Blocks).OrderBy(question => question.Order).ToListAsync(cancellationToken);
    }

    public async Task<HashSet<int>> GetSolvedQuestionIdsAsync(string userId, int activityId, CancellationToken cancellationToken)
    {
        return (await _context.UserPuzzleQuestionProgresses.AsNoTracking()
            .Where(progress => progress.UserId == userId && progress.PuzzleQuestion.ActivityId == activityId)
            .Select(progress => progress.PuzzleQuestionId).ToListAsync(cancellationToken)).ToHashSet();
    }

    public async Task AddSolutionAsync(string userId, int questionId, CancellationToken cancellationToken)
    {
        _context.UserPuzzleQuestionProgresses.Add(new UserPuzzleQuestionProgress
        {
            UserId = userId, PuzzleQuestionId = questionId, SolvedAt = DateTimeOffset.UtcNow
        });
        await _context.SaveChangesAsync(cancellationToken);
    }

    // A transaction-owned SQL Server application lock serializes submissions across processes.
    // The BLL callback owns grading/completion decisions; all scoped repositories share this transaction.
    public async Task<T> WithSubmissionLockAsync<T>(string userId, int activityId,
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await LockAsync("CodyPlus:PuzzleCatalog", "Shared", cancellationToken);
            var userHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userId)));
            await LockAsync($"CodyPlus:Puzzle:{activityId}:{userHash}", "Exclusive", cancellationToken);
            var result = await action(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            // A rolled-back insertion must not be retried by a later SaveChanges on this scope.
            _context.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task ImportAsync(List<PuzzleQuestion> questions, CancellationToken cancellationToken)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync("CodyPlus:PuzzleCatalog", "Exclusive", cancellationToken);
        var additions = new List<PuzzleQuestion>();
        foreach (var group in questions.GroupBy(question => question.ActivityId))
        {
            var existing = await GetQuestionsAsync(group.Key, cancellationToken);
            var incoming = group.OrderBy(question => question.Order).ToList();
            // The full existing sequence must be an unchanged prefix of the import.
            if (incoming.Count < existing.Count || !Equivalent(existing, incoming.Take(existing.Count).ToList()))
            {
                throw new InvalidOperationException("Existing puzzle questions cannot be edited, replaced, removed, or reordered.");
            }
            if (incoming.Count == existing.Count)
            {
                // Identical imports remain valid even after student progress.
                continue;
            }
            if (await _context.UserPuzzleQuestionProgresses.AnyAsync(
                    progress => progress.PuzzleQuestion.ActivityId == group.Key, cancellationToken)
                || await _context.UserActivityProgresses.AnyAsync(progress => progress.ActivityId == group.Key, cancellationToken))
            {
                throw new InvalidOperationException("Cannot add puzzle questions after successful student progress has been recorded.");
            }
            additions.AddRange(incoming.Skip(existing.Count));
        }
        // Validate every activity before tracking any inserts, so a rejected batch leaves no pending writes.
        _context.PuzzleQuestions.AddRange(additions);
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private Task LockAsync(string resource, string mode, CancellationToken cancellationToken)
    {
        return _context.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource={resource}, @LockMode={mode},
                @LockOwner='Transaction', @LockTimeout=15000;
            IF @result < 0 THROW 51000, 'Puzzle operation could not acquire its transaction lock.', 1;
            """, cancellationToken);
    }

    private static bool Equivalent(List<PuzzleQuestion> left, List<PuzzleQuestion> right)
    {
        return left.Count == right.Count && left.Zip(right).All(pair =>
            pair.First.SourceId == pair.Second.SourceId && pair.First.Order == pair.Second.Order
            && pair.First.Title == pair.Second.Title
            && pair.First.Blocks.OrderBy(block => block.CorrectOrder).Select(block => (block.SourceId, block.Code, block.CorrectOrder))
                .SequenceEqual(pair.Second.Blocks.OrderBy(block => block.CorrectOrder).Select(block => (block.SourceId, block.Code, block.CorrectOrder))));
    }
}
