namespace CodyPlus.DAL.DTOs.Puzzles;

public class PuzzleResponse
{
    public int ActivityId { get; set; }
    public int XpReward { get; set; }
    public bool IsCompleted { get; set; }
    public List<PuzzleQuestionResponse> Questions { get; set; } = [];
}

public class PuzzleQuestionResponse
{
    public int Id { get; set; }
    public int Order { get; set; }
    public string Type { get; set; } = "ordering";
    public string Title { get; set; } = string.Empty;
    public bool IsSolved { get; set; }
    public List<PuzzleBlockResponse> Blocks { get; set; } = [];
}

public class PuzzleBlockResponse
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
}
