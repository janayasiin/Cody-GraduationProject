namespace CodyPlus.BLL.Services.CodingChallenges;

public interface IGeminiHintClient
{
    Task<string> GetHintAsync(string topic, string problemStatement, string sourceCode, CancellationToken cancellationToken);
}
