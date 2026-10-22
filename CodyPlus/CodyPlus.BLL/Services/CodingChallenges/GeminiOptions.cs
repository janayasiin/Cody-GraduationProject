namespace CodyPlus.BLL.Services.CodingChallenges;

public sealed class GeminiOptions
{
    public const string SectionName = "CodingChallenges:Gemini";
    public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta/";
    public string Model { get; set; } = "gemini-3.5-flash-lite";
    public string? ApiKey { get; set; }
    public int RequestTimeoutSeconds { get; set; } = 45;
    public int MaxOutputTokens { get; set; } = 160;
    public int MaxHintCharacters { get; set; } = 1200;
}
