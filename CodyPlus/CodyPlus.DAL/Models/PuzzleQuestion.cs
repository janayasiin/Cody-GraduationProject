namespace CodyPlus.DAL.Models;

public class PuzzleQuestion
{
    public int Id { get; set; }
    public string SourceId { get; set; } = string.Empty;
    public int ActivityId { get; set; }
    public Activity Activity { get; set; } = null!;
    public int Order { get; set; }
    public string Title { get; set; } = string.Empty;
    public ICollection<PuzzleCodeBlock> Blocks { get; set; } = new List<PuzzleCodeBlock>();
}
