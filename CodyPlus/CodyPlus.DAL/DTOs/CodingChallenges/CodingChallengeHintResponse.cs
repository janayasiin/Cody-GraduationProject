namespace CodyPlus.DAL.DTOs.CodingChallenges;

public class CodingChallengeHintResponse
{
    public string Hint { get; set; } = string.Empty;
    public int HintNumber { get; set; }
    public int HintsUsed { get; set; }
    public int HintsRemaining { get; set; }
    public Guid RequestId { get; set; }
}
