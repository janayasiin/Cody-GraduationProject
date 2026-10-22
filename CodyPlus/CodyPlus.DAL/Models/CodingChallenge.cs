namespace CodyPlus.DAL.Models;

public class CodingChallenge
{
    public int Id { get; set; }
    public int ActivityId { get; set; }
    public Activity Activity { get; set; } = null!;
    public string Topic { get; set; } = string.Empty;
    public string ProblemStatement { get; set; } = string.Empty;
    public string? StarterCode { get; set; }
    public ICollection<CodingChallengeTestCase> TestCases { get; set; } = new List<CodingChallengeTestCase>();
}
