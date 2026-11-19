using CodyPlus.DAL.DTOs.StudentProgress;

namespace CodyPlus.BLL.Services.StudentProgress;

public interface IStudentProgressService
{
    Task<StudentProgressResponse> GetProgressAsync(string userId, CancellationToken cancellationToken = default);
    Task<PuzzleCompletionStatus> CompletePuzzleAsync(string userId, int activityId, CancellationToken cancellationToken = default);
    Task<QuizCompletionStatus> CompleteQuizAsync(string userId, int activityId, CancellationToken cancellationToken = default);
    Task<GameCompletionStatus> CompleteGameAsync(string userId, int activityId, CancellationToken cancellationToken = default);
    Task<LessonCompletionStatus> CompleteLessonAsync(string userId, int activityId, CancellationToken cancellationToken = default);
    Task<CodingChallengeCompletionStatus> CompleteCodingChallengeAsync(string userId, int activityId, CancellationToken cancellationToken = default);
}
