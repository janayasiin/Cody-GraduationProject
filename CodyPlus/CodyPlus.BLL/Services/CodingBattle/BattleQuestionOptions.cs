namespace CodyPlus.BLL.Services.CodingBattle;

public sealed class BattleQuestionOptions
{
    public int GeminiConcurrency { get; set; } = 1;
    public int Judge0Concurrency { get; set; } = 2;
    public int MinimumFallbackQuestions { get; set; } = 10;
    public BattleGeminiLimits Gemini { get; set; } = new();
    public BattleQuestionLimits Questions { get; set; } = new();
    public bool IsValid => GeminiConcurrency == 1 && Judge0Concurrency is >= 1 and <= 2
        && MinimumFallbackQuestions is >= 10 and <= 30 && Gemini is not null && Questions is not null
        && Gemini.RequestTimeoutSeconds is >= 1 and <= 15 && Gemini.MaxOutputTokens is >= 256 and <= 4096
        && Gemini.MaximumResponseBytes is >= 1024 and <= 65536
        && Questions.MaxSourceCodeCharacters is >= 300 and <= 2000 && Questions.MaxPromptCharacters is >= 30 and <= 400
        && Questions.MaxChoiceCharacters is >= 32 and <= 128 && Questions.MaxExplanationCharacters is >= 100 and <= 800
        && Questions.MaxOutputCharacters is >= 32 and <= 128 && Questions.MaxLoopIterations is >= 5 and <= 10;
}
public sealed class BattleGeminiLimits
{
    public int RequestTimeoutSeconds { get; set; } = 15;
    public int MaxOutputTokens { get; set; } = 4096;
    public int MaximumResponseBytes { get; set; } = 65536;
}
public sealed class BattleQuestionLimits
{
    public int MaxSourceCodeCharacters { get; set; } = 2000;
    public int MaxPromptCharacters { get; set; } = 400;
    public int MaxChoiceCharacters { get; set; } = 128;
    public int MaxExplanationCharacters { get; set; } = 800;
    public int MaxOutputCharacters { get; set; } = 128;
    public int MaxLoopIterations { get; set; } = 10;
}
