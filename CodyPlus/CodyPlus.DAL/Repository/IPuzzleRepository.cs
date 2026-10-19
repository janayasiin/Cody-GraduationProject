using CodyPlus.DAL.Models;

namespace CodyPlus.DAL.Repository;

public interface IPuzzleRepository : IGenericRepository<PuzzleQuestion>
{
    Task<List<PuzzleQuestion>> GetQuestionsAsync(int activityId, CancellationToken cancellationToken);
    Task<HashSet<int>> GetSolvedQuestionIdsAsync(string userId, int activityId, CancellationToken cancellationToken);
    Task AddSolutionAsync(string userId, int questionId, CancellationToken cancellationToken);
    Task<T> WithSubmissionLockAsync<T>(string userId, int activityId,
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken);
    Task ImportAsync(List<PuzzleQuestion> questions, CancellationToken cancellationToken);
}
