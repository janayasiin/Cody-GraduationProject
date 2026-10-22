namespace CodyPlus.BLL.Services.CodingChallenges;

public enum CodingChallengeActionStatus
{
    Success,
    ActivityNotFound,
    NotCodingChallenge,
    Locked,
    NotConfigured,
    InvalidRequest,
    ProviderUnavailable,
    CompilationError,
    RuntimeError,
    TimeLimitExceeded,
    Rejected,
    Completed,
    AlreadyCompleted
}

public sealed class CodingChallengeResult<T>
{
    public CodingChallengeActionStatus Status { get; init; }
    public T? Response { get; init; }
}
