using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.DTOs.Lessons;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.Extensions.Options;

namespace CodyPlus.BLL.Services.Lessons;

public enum LessonVideoStatus { Success, InvalidRanges, NotLesson, ActivityNotFound, Locked, VideoMismatch, ConcurrencyConflict, VideoNotConfigured }
public sealed record LessonVideoResult(LessonVideoStatus Status, LessonWatchProgressResponse? Response = null);

public sealed class LessonVideoProgressService(IStudentProgressService progress, ILessonVideoProgressRepository repository,
    IOptions<LessonVideoOptions> options)
{
    public async Task<LessonVideoResult> GetAsync(string userId, int activityId, CancellationToken cancellationToken = default) =>
        await ExecuteAsync(userId, activityId, null, cancellationToken);

    public async Task<LessonVideoResult> SaveAsync(string userId, int activityId, SaveLessonWatchProgressRequest request,
        CancellationToken cancellationToken = default) => await ExecuteAsync(userId, activityId, request, cancellationToken);

    private async Task<LessonVideoResult> ExecuteAsync(string userId, int activityId, SaveLessonWatchProgressRequest? request,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var summary = await progress.GetProgressAsync(userId, cancellationToken);
        var stage = summary.Stages.SingleOrDefault(stage => stage.Activities.Any(activity => activity.ActivityId == activityId));
        var activity = stage?.Activities.Single(activity => activity.ActivityId == activityId);
        if (activity is null) return new(LessonVideoStatus.ActivityNotFound);
        if (activity.Type != ActivityType.Lesson) return new(LessonVideoStatus.NotLesson);
        if (!activity.IsCompleted && !activity.IsUnlocked) return new(LessonVideoStatus.Locked);
        if (!options.Value.TryGet(stage!.Order, out var video)) return new(LessonVideoStatus.VideoNotConfigured);
        List<LessonVideoRange>? batch = null;
        if (request is not null)
        {
            if (!string.Equals(request.YouTubeVideoId, video.YouTubeVideoId, StringComparison.Ordinal))
                return new(LessonVideoStatus.VideoMismatch);
            if (request.Ranges is null || request.Ranges.Count is < 1 or > LessonVideoRanges.MaxBatchRanges
                || request.Ranges.Any(range => range is null || range.StartSeconds is null || range.EndSeconds is null))
                return new(LessonVideoStatus.InvalidRanges);
            batch = request.Ranges.Select(range => new LessonVideoRange(range.StartSeconds!.Value, range.EndSeconds!.Value)).ToList();
            if (!LessonVideoRanges.Valid(batch, video.DurationSeconds)) return new(LessonVideoStatus.InvalidRanges);
        }
        UserLessonVideoProgress? row;
        if (batch is not null && !activity.IsCompleted)
        {
            var saved = await repository.MergeAsync(userId, activityId, video.YouTubeVideoId, video.DurationSeconds, batch, cancellationToken);
            if (saved.Status != LessonVideoSaveStatus.Success)
                return new(saved.Status switch
                {
                    LessonVideoSaveStatus.InvalidRanges => LessonVideoStatus.InvalidRanges,
                    LessonVideoSaveStatus.VideoMismatch => LessonVideoStatus.VideoMismatch,
                    _ => LessonVideoStatus.ConcurrencyConflict
                });
            row = saved.Progress;
        }
        else row = await repository.GetAsync(userId, activityId, cancellationToken);
        if (row is not null && row.YouTubeVideoId != video.YouTubeVideoId) return new(LessonVideoStatus.VideoMismatch);
        var watched = row is null ? 0m : LessonVideoRanges.Watched(LessonVideoRanges.Read(row.WatchedRangesJson, video.DurationSeconds));
        return new(LessonVideoStatus.Success, new LessonWatchProgressResponse
        {
            ActivityId = activityId, StageId = stage.StageId, YouTubeVideoId = video.YouTubeVideoId,
            DurationSeconds = video.DurationSeconds, WatchedSeconds = watched,
            WatchedPercentage = decimal.Floor(watched / video.DurationSeconds * 10000m) / 100m,
            CanComplete = activity.IsCompleted || LessonVideoRanges.MeetsRequirement(watched, video.DurationSeconds),
            IsCompleted = activity.IsCompleted
        });
    }
}
