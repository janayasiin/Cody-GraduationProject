using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.Repository;

public sealed class LessonVideoProgressRepository(ApplicationDbContext db) : ILessonVideoProgressRepository
{
    public Task<UserLessonVideoProgress?> GetAsync(string userId, int activityId, CancellationToken cancellationToken = default) =>
        db.UserLessonVideoProgresses.AsNoTracking().SingleOrDefaultAsync(
            row => row.UserId == userId && row.ActivityId == activityId, cancellationToken);

    public async Task<(LessonVideoSaveStatus Status, UserLessonVideoProgress? Progress)> MergeAsync(
        string userId, int activityId, string videoId, decimal duration, IReadOnlyList<LessonVideoRange> ranges,
        CancellationToken cancellationToken = default)
    {
        if (ranges.Count is < 1 or > LessonVideoRanges.MaxBatchRanges || !LessonVideoRanges.Valid(ranges, duration))
            return (LessonVideoSaveStatus.InvalidRanges, null);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = await GetAsync(userId, activityId, cancellationToken);
            if (row is not null && !string.Equals(row.YouTubeVideoId, videoId, StringComparison.Ordinal))
                return (LessonVideoSaveStatus.VideoMismatch, null);
            var merged = LessonVideoRanges.Merge((row is null ? [] : LessonVideoRanges.Read(row.WatchedRangesJson, duration)).Concat(ranges));
            var json = LessonVideoRanges.Write(merged);
            if (merged.Count > LessonVideoRanges.MaxStoredRanges || json.Length > LessonVideoRanges.MaxStoredJsonLength)
                return (LessonVideoSaveStatus.InvalidRanges, null);
            if (row is not null && row.WatchedRangesJson == json)
                return (LessonVideoSaveStatus.Success, row);
            if (row is null)
            {
                row = new UserLessonVideoProgress { UserId = userId, ActivityId = activityId, YouTubeVideoId = videoId, WatchedRangesJson = json };
                db.UserLessonVideoProgresses.Add(row);
            }
            else
            {
                db.Attach(row);
                row.WatchedRangesJson = json;
                db.Entry(row).Property(item => item.WatchedRangesJson).IsModified = true;
            }
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                db.Entry(row).State = EntityState.Detached;
                return (LessonVideoSaveStatus.Success, row);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.Entry(row).State = EntityState.Detached;
            }
            catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
            {
                db.Entry(row).State = EntityState.Detached;
                // Only this user's concurrent initial insertion is retryable.
                if (await GetAsync(userId, activityId, cancellationToken) is null) throw;
            }
        }
        return (LessonVideoSaveStatus.ConcurrencyConflict, null);
    }
}
