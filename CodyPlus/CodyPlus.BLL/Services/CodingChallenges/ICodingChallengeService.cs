using CodyPlus.DAL.DTOs.CodingChallenges;

namespace CodyPlus.BLL.Services.CodingChallenges;

public interface ICodingChallengeService
{
    Task<CodingChallengeResult<CodingChallengeResponse>> GetAsync(string userId, int activityId, CancellationToken cancellationToken);
    Task<CodingChallengeResult<CodeRunResponse>> RunAsync(string userId, int activityId, RunCodeRequest request, CancellationToken cancellationToken);
    Task<CodingChallengeResult<CodingChallengeEvaluationResponse>> EvaluateAsync(string userId, int activityId, EvaluateCodingChallengeRequest request, CancellationToken cancellationToken);
    Task<CodingChallengeResult<CodingChallengeHintResponse>> GetHintAsync(string userId, int activityId, CodingChallengeHintRequest request, CancellationToken cancellationToken);
    Task<CodingChallengeResult<CodingChallengeHintHistoryResponse>> GetHintHistoryAsync(string userId, int activityId, CancellationToken cancellationToken);
}
