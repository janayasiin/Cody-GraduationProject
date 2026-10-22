namespace CodyPlus.DAL.Models;

public class CodingChallengeTestCase
{
    public int Id { get; set; }
    public int CodingChallengeId { get; set; }
    public CodingChallenge CodingChallenge { get; set; } = null!;
    public int Order { get; set; }
    public string Input { get; set; } = string.Empty;
    public string ExpectedOutput { get; set; } = string.Empty;
    public bool IsHidden { get; set; }
}
