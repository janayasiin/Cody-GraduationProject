using CodyPlus.DAL.Models;

namespace CodyPlus.DAL.Repository;

public enum LessonVideoSaveStatus { Success, VideoMismatch, InvalidRanges, ConcurrencyConflict }

public interface ILessonVideoProgressRepository
{
    Task<UserLessonVideoProgress?> GetAsync(string userId, int activityId, CancellationToken cancellationToken = default);
    Task<(LessonVideoSaveStatus Status, UserLessonVideoProgress? Progress)> MergeAsync(
        string userId, int activityId, string videoId, decimal duration, IReadOnlyList<LessonVideoRange> ranges,
        CancellationToken cancellationToken = default);
}
