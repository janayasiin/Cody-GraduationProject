namespace CodyPlus.DAL.DTOs.CodingChallenges;

public sealed class CodingChallengeHintHistoryResponse
{
    public int HintsUsed { get; set; }
    public int HintsRemaining { get; set; }
    public bool GenerationInProgress { get; set; }
    public List<CodingChallengeHintHistoryItemResponse> Hints { get; set; } = [];
}

public sealed class CodingChallengeHintHistoryItemResponse
{
    public int HintNumber { get; set; }
    public string Hint { get; set; } = string.Empty;
    public DateTimeOffset GeneratedAt { get; set; }
}

public sealed class CodingChallengeHintStatusResponse : CodingChallengeStatusResponse
{
    public int HintsUsed { get; set; }
    public int HintsRemaining { get; set; }
}
