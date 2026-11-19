using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.DTOs.StudentProgress;
using Microsoft.Extensions.Logging;

namespace CodyPlus.BLL.Services.Achievements;

// Decorates only completion calls; the original progress calculation remains unchanged.
public class AchievementProgressService : IStudentProgressService
{
    private readonly StudentProgressService _inner;
    private readonly IAchievementService _achievements;
    private readonly ILogger<AchievementProgressService> _logger;

    public AchievementProgressService(StudentProgressService inner, IAchievementService achievements,
        ILogger<AchievementProgressService> logger)
    {
        _inner = inner;
        _achievements = achievements;
        _logger = logger;
    }

    public Task<StudentProgressResponse> GetProgressAsync(string userId, CancellationToken cancellationToken = default)
    {
        return _inner.GetProgressAsync(userId, cancellationToken);
    }

    public async Task<LessonCompletionStatus> CompleteLessonAsync(string userId, int activityId, CancellationToken cancellationToken = default)
    {
        var result = await _inner.CompleteLessonAsync(userId, activityId, cancellationToken);
        if (result is LessonCompletionStatus.Completed or LessonCompletionStatus.AlreadyCompleted)
        {
            await AwardAsync(userId);
        }
        return result;
    }

    public async Task<PuzzleCompletionStatus> CompletePuzzleAsync(string userId, int activityId, CancellationToken cancellationToken = default)
    {
        var result = await _inner.CompletePuzzleAsync(userId, activityId, cancellationToken);
        if (result is PuzzleCompletionStatus.Completed or PuzzleCompletionStatus.AlreadyCompleted)
        {
            await AwardAsync(userId);
        }
        return result;
    }

    public async Task<GameCompletionStatus> CompleteGameAsync(string userId, int activityId, CancellationToken cancellationToken = default)
    {
        var result = await _inner.CompleteGameAsync(userId, activityId, cancellationToken);
        if (result is GameCompletionStatus.Completed or GameCompletionStatus.AlreadyCompleted)
        {
            await AwardAsync(userId);
        }
        return result;
    }

    public async Task<QuizCompletionStatus> CompleteQuizAsync(string userId, int activityId, CancellationToken cancellationToken = default)
    {
        var result = await _inner.CompleteQuizAsync(userId, activityId, cancellationToken);
        if (result is QuizCompletionStatus.Completed or QuizCompletionStatus.AlreadyCompleted)
        {
            await AwardAsync(userId);
        }
        return result;
    }

    public async Task<CodingChallengeCompletionStatus> CompleteCodingChallengeAsync(string userId, int activityId,
        CancellationToken cancellationToken = default)
    {
        var result = await _inner.CompleteCodingChallengeAsync(userId, activityId, cancellationToken);
        if (result is CodingChallengeCompletionStatus.Completed or CodingChallengeCompletionStatus.AlreadyCompleted)
        {
            await AwardAsync(userId);
        }
        return result;
    }

    private async Task AwardAsync(string userId)
    {
        try
        {
            // Completion already committed. A disconnected client must not suppress evaluation.
            await _achievements.AwardEligibleAsync(userId);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Achievement evaluation failed after saved completion; a later completion or login will retry.");
        }
    }
}
