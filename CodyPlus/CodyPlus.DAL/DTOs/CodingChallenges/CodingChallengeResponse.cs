namespace CodyPlus.DAL.DTOs.CodingChallenges;

public class CodingChallengeResponse
{
    public int ActivityId { get; set; }
    public string Topic { get; set; } = string.Empty;
    public string ProblemStatement { get; set; } = string.Empty;
    public string? StarterCode { get; set; }
    public List<CodingChallengeExampleResponse> PublicExamples { get; set; } = [];
}
