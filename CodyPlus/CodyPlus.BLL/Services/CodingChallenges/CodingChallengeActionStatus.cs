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
    AlreadyCompleted,
    HintLimitReached,
    HintGenerationInProgress,
    HintReservationUnavailable,
    StructuralInconclusive
}

public sealed class CodingChallengeResult<T>
{
    public CodingChallengeActionStatus Status { get; init; }
    public T? Response { get; init; }
    public int? HintsUsed { get; init; }
    public int? HintsRemaining { get; init; }
}
