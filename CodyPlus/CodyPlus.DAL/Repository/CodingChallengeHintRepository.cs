using System.Data;
using System.Security.Cryptography;
using System.Text;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.Repository;

public sealed class CodingChallengeHintRepository : ICodingChallengeHintRepository
{
    private readonly ApplicationDbContext _context;

    public CodingChallengeHintRepository(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<CodingChallengeHintReservation> ReserveAsync(string userId, int activityId, Guid requestId,
        DateTimeOffset now, DateTimeOffset expiresAt, Guid reservationId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable,
            cancellationToken);
        var acquiringApplicationLock = true;
        try
        {
            await AcquireReservationLockAsync(userId, activityId, cancellationToken);
            acquiringApplicationLock = false;
            var sameRequest = await _context.CodingChallengeHints.SingleOrDefaultAsync(item =>
                item.UserId == userId && item.ActivityId == activityId && item.RequestId == requestId,
                cancellationToken);
            if (sameRequest?.Status == CodingChallengeHintStatus.Generated)
            {
                return new(CodingChallengeHintReservationStatus.ExistingGenerated, sameRequest);
            }
            if (sameRequest?.Status == CodingChallengeHintStatus.Pending
                && sameRequest.ReservationExpiresAt > now)
            {
                return new(CodingChallengeHintReservationStatus.ExistingPending, sameRequest);
            }

            var pending = await _context.CodingChallengeHints.SingleOrDefaultAsync(item =>
                item.UserId == userId && item.ActivityId == activityId
                && item.Status == CodingChallengeHintStatus.Pending, cancellationToken);
            if (pending != null && pending.ReservationExpiresAt > now)
            {
                return new(CodingChallengeHintReservationStatus.ExistingPending, pending);
            }

            var generatedCount = await _context.CodingChallengeHints.CountAsync(item =>
                item.UserId == userId && item.ActivityId == activityId
                && item.Status == CodingChallengeHintStatus.Generated, cancellationToken);
            if (generatedCount >= 3)
            {
                await transaction.CommitAsync(cancellationToken);
                return new(CodingChallengeHintReservationStatus.LimitReached, null);
            }

            if (pending != null)
            {
                pending.HintNumber = generatedCount + 1;
                pending.RequestId = requestId;
                pending.ReservationId = reservationId;
                pending.CreatedAt = now;
                pending.ReservationExpiresAt = expiresAt;
                pending.HintText = null;
                pending.GeneratedAt = null;
                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new(CodingChallengeHintReservationStatus.Reserved, pending);
            }

            var hint = new CodingChallengeHint
            {
                UserId = userId,
                ActivityId = activityId,
                HintNumber = generatedCount + 1,
                Status = CodingChallengeHintStatus.Pending,
                RequestId = requestId,
                ReservationId = reservationId,
                CreatedAt = now,
                ReservationExpiresAt = expiresAt
            };
            _context.CodingChallengeHints.Add(hint);
            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(CodingChallengeHintReservationStatus.Reserved, hint);
        }
        catch (SqlException exception) when (acquiringApplicationLock && exception.Number == 51000)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            return new(CodingChallengeHintReservationStatus.LockUnavailable, null);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            var existing = await _context.CodingChallengeHints.AsNoTracking().SingleOrDefaultAsync(item =>
                item.UserId == userId && item.ActivityId == activityId
                && (item.RequestId == requestId || item.Status == CodingChallengeHintStatus.Pending),
                cancellationToken);
            if (existing != null)
            {
                return new(existing.Status == CodingChallengeHintStatus.Generated
                    ? CodingChallengeHintReservationStatus.ExistingGenerated
                    : CodingChallengeHintReservationStatus.ExistingPending, existing);
            }
            var count = await _context.CodingChallengeHints.CountAsync(item => item.UserId == userId
                && item.ActivityId == activityId && item.Status == CodingChallengeHintStatus.Generated,
                cancellationToken);
            if (count >= 3)
            {
                return new(CodingChallengeHintReservationStatus.LimitReached, null);
            }
            throw;
        }
    }

    private Task AcquireReservationLockAsync(string userId, int activityId, CancellationToken cancellationToken)
    {
        if (!_context.Database.IsSqlServer())
        {
            return Task.CompletedTask;
        }
        var lockKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userId + ":" + activityId)));
        var resource = "CodyPlus:HintReservation:" + lockKey;
        return _context.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive',
                @LockOwner='Transaction', @LockTimeout=10000;
            IF @result = -1 THROW 51000, 'Hint reservation lock acquisition timed out.', 1;
            IF @result < 0 THROW 51001, 'Hint reservation lock acquisition failed.', 1;
            """, cancellationToken);
    }

    public Task<List<CodingChallengeHint>> GetGeneratedAsync(string userId, int activityId,
        CancellationToken cancellationToken = default)
    {
        return _context.CodingChallengeHints.AsNoTracking()
            .Where(item => item.UserId == userId && item.ActivityId == activityId
                && item.Status == CodingChallengeHintStatus.Generated)
            .OrderBy(item => item.HintNumber).ToListAsync(cancellationToken);
    }

    public Task<bool> HasActiveReservationAsync(string userId, int activityId, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        return HasActiveReservationCoreAsync(userId, activityId, now, cancellationToken);
    }

    private async Task<bool> HasActiveReservationCoreAsync(string userId, int activityId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var pending = await _context.CodingChallengeHints.AsNoTracking().SingleOrDefaultAsync(item =>
            item.UserId == userId && item.ActivityId == activityId
            && item.Status == CodingChallengeHintStatus.Pending, cancellationToken);
        return pending?.ReservationExpiresAt > now;
    }

    public async Task<CodingChallengeHint?> CompleteReservationAsync(int hintId, Guid reservationId,
        string userId, int activityId, Guid requestId, string hintText, DateTimeOffset generatedAt,
        CancellationToken cancellationToken = default)
    {
        var hint = await _context.CodingChallengeHints.SingleOrDefaultAsync(item => item.Id == hintId
            && item.ReservationId == reservationId && item.Status == CodingChallengeHintStatus.Pending,
            cancellationToken);
        if (hint == null)
        {
            return await GetGeneratedForRequestAsync(userId, activityId, requestId, cancellationToken);
        }
        hint.Status = CodingChallengeHintStatus.Generated;
        hint.HintText = hintText;
        hint.GeneratedAt = generatedAt;
        hint.ReservationExpiresAt = null;
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            return hint;
        }
        catch (DbUpdateConcurrencyException)
        {
            _context.Entry(hint).State = EntityState.Detached;
            return await GetGeneratedForRequestAsync(userId, activityId, requestId, cancellationToken);
        }
    }

    private Task<CodingChallengeHint?> GetGeneratedForRequestAsync(string userId, int activityId, Guid requestId,
        CancellationToken cancellationToken)
    {
        return _context.CodingChallengeHints.AsNoTracking().SingleOrDefaultAsync(item =>
            item.UserId == userId && item.ActivityId == activityId && item.RequestId == requestId
            && item.Status == CodingChallengeHintStatus.Generated, cancellationToken);
    }

    public async Task ReleaseReservationAsync(int hintId, Guid reservationId,
        CancellationToken cancellationToken = default)
    {
        var hint = await _context.CodingChallengeHints.SingleOrDefaultAsync(item => item.Id == hintId
            && item.ReservationId == reservationId && item.Status == CodingChallengeHintStatus.Pending,
            cancellationToken);
        if (hint == null)
        {
            return;
        }
        _context.CodingChallengeHints.Remove(hint);
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            _context.Entry(hint).State = EntityState.Detached;
        }
    }
}
