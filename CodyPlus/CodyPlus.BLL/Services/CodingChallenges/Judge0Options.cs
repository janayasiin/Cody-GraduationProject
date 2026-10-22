namespace CodyPlus.BLL.Services.CodingChallenges;

public sealed class Judge0Options
{
    public const string SectionName = "CodingChallenges:Judge0";
    public string BaseUrl { get; set; } = "https://ce.judge0.com/";
    public int LanguageId { get; set; } = 54;
    public string? ApiKey { get; set; }
    public string ApiKeyHeaderName { get; set; } = "X-Auth-Token";
    public int RequestTimeoutSeconds { get; set; } = 45;
    public int PollIntervalMilliseconds { get; set; } = 500;
    public int MaxPollAttempts { get; set; } = 40;
    public decimal CpuTimeLimitSeconds { get; set; } = 2;
    public decimal CpuExtraTimeSeconds { get; set; } = 1;
    public int MemoryLimitKb { get; set; } = 131072;
    public int MaxSourceCodeCharacters { get; set; } = 20000;
    public int MaxInputCharacters { get; set; } = 4000;
    public int MaxOutputCharacters { get; set; } = 8000;
    public int MaxCompileOutputCharacters { get; set; } = 4000;
    public int MaxTestCases { get; set; } = 20;
}
