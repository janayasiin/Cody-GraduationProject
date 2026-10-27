namespace CodyPlus.BLL.Services.CodingChallenges;

public interface IGeminiHintClient
{
    Task<string> GetHintAsync(string topic, string problemStatement, string sourceCode, int hintNumber,
        IReadOnlyList<string> previousHints, CancellationToken cancellationToken);
}
