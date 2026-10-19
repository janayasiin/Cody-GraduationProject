namespace CodyPlus.DAL.DTOs.Puzzles;

public class PuzzleSubmissionResponse
{
    public string Status { get; set; } = string.Empty;
    public int SolvedQuestionsCount { get; set; }
    public int TotalQuestionsCount { get; set; }
    public bool ActivityCompleted { get; set; }
}
