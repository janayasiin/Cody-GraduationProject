using CodyPlus.DAL.DTOs.Puzzles;

namespace CodyPlus.BLL.Services.Puzzles;

public interface IPuzzleService
{
    Task<PuzzleResult<PuzzleResponse>> GetAsync(string userId, int activityId, CancellationToken cancellationToken);
    Task<PuzzleResult<PuzzleSubmissionResponse>> SubmitAsync(string userId, int activityId, int questionId,
        SubmitPuzzleRequest request, CancellationToken cancellationToken);
}
