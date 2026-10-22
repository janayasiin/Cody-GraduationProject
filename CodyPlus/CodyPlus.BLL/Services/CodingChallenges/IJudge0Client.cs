namespace CodyPlus.BLL.Services.CodingChallenges;

public interface IJudge0Client
{
    Task<Judge0ExecutionResult> ExecuteAsync(string sourceCode, string? stdin, CancellationToken cancellationToken);
}
