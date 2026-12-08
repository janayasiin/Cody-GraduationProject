namespace CodyPlus.BLL.Services.CodingChallenges;

public enum Judge0ExecutionStatus
{
    Accepted,
    WrongAnswer,
    CompilationError,
    TimeLimitExceeded,
    RuntimeError,
    ProviderError
}

public sealed record Judge0ExecutionResult(
    Judge0ExecutionStatus Status,
    string? Stdout = null,
    string? Stderr = null,
    string? CompileOutput = null,
    string? ExecutionTime = null,
    int? MemoryKb = null)
{
    // Internal execution metadata, never part of the public Run/Evaluate DTOs.
    public bool StdoutTruncated { get; init; }
}

public sealed class CodingChallengeProviderException : Exception
{
    public CodingChallengeProviderException(string providerName) : base($"{providerName} is unavailable.")
    {
        ProviderName = providerName;
    }

    public string ProviderName { get; }
}
