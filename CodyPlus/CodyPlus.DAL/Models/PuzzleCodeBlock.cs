namespace CodyPlus.DAL.Models;

public class PuzzleCodeBlock
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int PuzzleQuestionId { get; set; }
    public PuzzleQuestion PuzzleQuestion { get; set; } = null!;
    public string SourceId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public int CorrectOrder { get; set; }
}
