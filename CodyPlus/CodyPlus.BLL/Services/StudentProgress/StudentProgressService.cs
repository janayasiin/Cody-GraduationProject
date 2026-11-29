using CodyPlus.DAL.DTOs.StudentProgress;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Mapster;
using CodyPlus.BLL.Services.Lessons;
using Microsoft.Extensions.Options;

namespace CodyPlus.BLL.Services.StudentProgress;

public class StudentProgressService : IStudentProgressService
{
    private readonly IStageRepository _stageRepository;
    private readonly IUserActivityProgressRepository _userActivityProgressRepository;
    private readonly ILessonVideoProgressRepository _lessonVideos;
    private readonly LessonVideoOptions _lessonVideoOptions;

    public StudentProgressService(IStageRepository stageRepository,
        IUserActivityProgressRepository userActivityProgressRepository,
        ILessonVideoProgressRepository lessonVideos, IOptions<LessonVideoOptions> lessonVideoOptions)
    {
        _stageRepository = stageRepository;
        _userActivityProgressRepository = userActivityProgressRepository;
        _lessonVideos = lessonVideos;
        _lessonVideoOptions = lessonVideoOptions.Value;
    }

    public async Task<StudentProgressResponse> GetProgressAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var stages = await _stageRepository.GetWithActivitiesAsync(cancellationToken);
        if (stages.Count == 0)
        {
            return new StudentProgressResponse();
        }

        stages = stages.OrderBy(stage => stage.Order).ToList();
        ValidateCatalog(stages);
        var orderedActivities = stages.SelectMany(stage => stage.Activities.OrderBy(activity => activity.Order)).ToList();
        var catalogActivityIds = orderedActivities.Select(activity => activity.Id).ToHashSet();
        var completions = await _userActivityProgressRepository.GetCompletedActivitiesAsync(userId, cancellationToken);
        var completedActivityIds = completions.Select(progress => progress.ActivityId)
            .Where(catalogActivityIds.Contains).ToHashSet();
        var response = new StudentProgressResponse
        {
            CompletedActivitiesCount = completedActivityIds.Count,
            TotalXp = orderedActivities.Where(activity => completedActivityIds.Contains(activity.Id))
                .Sum(activity => activity.XpReward)
        };

        var allEarlierActivitiesCompleted = true;
        foreach (var stage in stages)
        {
            var stageResponse = new StageProgressResponse { StageId = stage.Id, Order = stage.Order };
            var activities = stage.Activities.OrderBy(activity => activity.Order).ToList();
            foreach (var activity in activities)
            {
                var activityResponse = activity.Adapt<ActivityProgressResponse>();
                activityResponse.IsCompleted = completedActivityIds.Contains(activity.Id);

                if (activityResponse.IsCompleted)
                {
                    activityResponse.IsUnlocked = true;
                    stageResponse.CompletedActivitiesCount++;
                }
                else
                {
                    activityResponse.IsUnlocked = allEarlierActivitiesCompleted;
                }

                allEarlierActivitiesCompleted = allEarlierActivitiesCompleted && activityResponse.IsCompleted;
                stageResponse.Activities.Add(activityResponse);
            }

            if (activities.Count > 0)
            {
                stageResponse.ProgressPercentage = Math.Min(100,
                    stageResponse.CompletedActivitiesCount * 100 / activities.Count);
            }
            stageResponse.IsUnlocked = stageResponse.Activities.Any(activity => activity.IsUnlocked);
            response.Stages.Add(stageResponse);
        }

        return response;
    }

    public async Task<LessonCompletionStatus> CompleteLessonAsync(string userId, int activityId, CancellationToken cancellationToken = default)
    {
        var progress = await GetProgressAsync(userId, cancellationToken);
        var activity = progress.Stages.SelectMany(stage => stage.Activities)
            .SingleOrDefault(activity => activity.ActivityId == activityId);
        if (activity == null)
        {
            return LessonCompletionStatus.ActivityNotFound;
        }
        if (activity.Type != ActivityType.Lesson)
        {
            return LessonCompletionStatus.NotLesson;
        }
        if (activity.IsCompleted)
        {
            return LessonCompletionStatus.AlreadyCompleted;
        }
        if (!activity.IsUnlocked)
        {
            return LessonCompletionStatus.Locked;
        }

        var stage = progress.Stages.Single(stage => stage.Activities.Any(item => item.ActivityId == activityId));
        if (!_lessonVideoOptions.TryGet(stage.Order, out var video))
            return LessonCompletionStatus.VideoNotConfigured;
        var coverage = await _lessonVideos.GetAsync(userId, activityId, cancellationToken);
        if (coverage is not null && coverage.YouTubeVideoId != video.YouTubeVideoId)
            return LessonCompletionStatus.VideoMismatch;
        var watched = coverage is null ? 0m
            : LessonVideoRanges.Watched(LessonVideoRanges.Read(coverage.WatchedRangesJson, video.DurationSeconds));
        if (!LessonVideoRanges.MeetsRequirement(watched, video.DurationSeconds))
            return LessonCompletionStatus.WatchRequirementNotMet;

        var created = await _userActivityProgressRepository.TryCreateAsync(new UserActivityProgress
        {
            UserId = userId,
            ActivityId = activityId,
            CompletedAt = DateTimeOffset.UtcNow
        }, cancellationToken);
        if (!created)
        {
            return LessonCompletionStatus.AlreadyCompleted;
        }

        return LessonCompletionStatus.Completed;
    }

    public async Task<PuzzleCompletionStatus> CompletePuzzleAsync(string userId, int activityId, CancellationToken cancellationToken = default)
    {
        var progress = await GetProgressAsync(userId, cancellationToken);
        var activity = progress.Stages.SelectMany(stage => stage.Activities)
            .SingleOrDefault(activity => activity.ActivityId == activityId);
        if (activity == null)
        {
            return PuzzleCompletionStatus.ActivityNotFound;
        }
        if (activity.Type != ActivityType.Puzzle)
        {
            return PuzzleCompletionStatus.NotPuzzle;
        }
        if (activity.IsCompleted)
        {
            return PuzzleCompletionStatus.AlreadyCompleted;
        }
        if (!activity.IsUnlocked)
        {
            return PuzzleCompletionStatus.Locked;
        }

        var created = await _userActivityProgressRepository.TryCreateAsync(new UserActivityProgress
        {
            UserId = userId,
            ActivityId = activityId,
            CompletedAt = DateTimeOffset.UtcNow
        }, cancellationToken);
        if (!created)
        {
            return PuzzleCompletionStatus.AlreadyCompleted;
        }

        return PuzzleCompletionStatus.Completed;
    }

    public async Task<GameCompletionStatus> CompleteGameAsync(string userId, int activityId, CancellationToken cancellationToken = default)
    {
        var progress = await GetProgressAsync(userId, cancellationToken);
        var activity = progress.Stages.SelectMany(stage => stage.Activities)
            .SingleOrDefault(activity => activity.ActivityId == activityId);
        if (activity == null)
        {
            return GameCompletionStatus.ActivityNotFound;
        }
        if (activity.Type != ActivityType.Game)
        {
            return GameCompletionStatus.NotGame;
        }
        if (activity.IsCompleted)
        {
            return GameCompletionStatus.AlreadyCompleted;
        }
        if (!activity.IsUnlocked)
        {
            return GameCompletionStatus.Locked;
        }

        var created = await _userActivityProgressRepository.TryCreateAsync(new UserActivityProgress
        {
            UserId = userId,
            ActivityId = activityId,
            CompletedAt = DateTimeOffset.UtcNow
        }, cancellationToken);
        if (!created)
        {
            return GameCompletionStatus.AlreadyCompleted;
        }

        return GameCompletionStatus.Completed;
    }

    public async Task<QuizCompletionStatus> CompleteQuizAsync(string userId, int activityId, CancellationToken cancellationToken = default)
    {
        var progress = await GetProgressAsync(userId, cancellationToken);
        var activity = progress.Stages.SelectMany(stage => stage.Activities)
            .SingleOrDefault(activity => activity.ActivityId == activityId);
        if (activity == null)
        {
            return QuizCompletionStatus.ActivityNotFound;
        }
        if (activity.Type != ActivityType.Quiz)
        {
            return QuizCompletionStatus.NotQuiz;
        }
        if (activity.IsCompleted)
        {
            return QuizCompletionStatus.AlreadyCompleted;
        }
        if (!activity.IsUnlocked)
        {
            return QuizCompletionStatus.Locked;
        }

        var created = await _userActivityProgressRepository.TryCreateAsync(new UserActivityProgress
        {
            UserId = userId,
            ActivityId = activityId,
            CompletedAt = DateTimeOffset.UtcNow
        }, cancellationToken);
        if (!created)
        {
            return QuizCompletionStatus.AlreadyCompleted;
        }

        return QuizCompletionStatus.Completed;
    }

    public async Task<CodingChallengeCompletionStatus> CompleteCodingChallengeAsync(string userId, int activityId,
        CancellationToken cancellationToken = default)
    {
        var progress = await GetProgressAsync(userId, cancellationToken);
        var activity = progress.Stages.SelectMany(stage => stage.Activities)
            .SingleOrDefault(item => item.ActivityId == activityId);
        if (activity == null)
        {
            return CodingChallengeCompletionStatus.ActivityNotFound;
        }
        if (activity.Type != ActivityType.CodingChallenge)
        {
            return CodingChallengeCompletionStatus.NotCodingChallenge;
        }
        if (activity.IsCompleted)
        {
            return CodingChallengeCompletionStatus.AlreadyCompleted;
        }
        if (!activity.IsUnlocked)
        {
            return CodingChallengeCompletionStatus.Locked;
        }
        if (activity.XpReward != 25)
        {
            throw new InvalidOperationException("The Coding Challenge activity reward is incorrectly configured.");
        }

        var created = await _userActivityProgressRepository.TryCreateAsync(new UserActivityProgress
        {
            UserId = userId,
            ActivityId = activityId,
            CompletedAt = DateTimeOffset.UtcNow
        }, cancellationToken);
        if (!created)
        {
            return CodingChallengeCompletionStatus.AlreadyCompleted;
        }
        return CodingChallengeCompletionStatus.Completed;
    }

    private static void ValidateCatalog(List<Stage> stages)
    {
        ActivityType[] expectedTypes =
        [ActivityType.Lesson, ActivityType.Puzzle, ActivityType.Game, ActivityType.CodingChallenge, ActivityType.Quiz];
        const string error = "The learning activity catalog is incomplete or incorrectly configured.";

        if (stages.Count != 5 || stages.Select(stage => stage.Id).Distinct().Count() != 5
            || !stages.Select(stage => stage.Order).SequenceEqual(Enumerable.Range(1, 5)))
        {
            throw new InvalidOperationException(error);
        }

        var activityIds = new HashSet<int>();
        foreach (var stage in stages)
        {
            var activities = stage.Activities.OrderBy(activity => activity.Order).ToList();
            if (activities.Count != 5)
            {
                throw new InvalidOperationException(error);
            }

            for (var index = 0; index < activities.Count; index++)
            {
                var activity = activities[index];
                if (activity.Order != index + 1 || activity.Type != expectedTypes[index]
                    || activity.StageId != stage.Id || activity.XpReward < 0 || !activityIds.Add(activity.Id))
                {
                    throw new InvalidOperationException(error);
                }
            }
        }
    }
}
