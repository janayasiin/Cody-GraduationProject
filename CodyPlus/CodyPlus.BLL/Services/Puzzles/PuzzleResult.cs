namespace CodyPlus.BLL.Services.Puzzles;

public enum PuzzleStatus
{
    Success, ActivityNotFound, NotPuzzle, Locked, NotConfigured, QuestionNotFound, InvalidBlocks
}

public class PuzzleResult<T>
{
    public PuzzleStatus Status { get; set; }
    public T? Response { get; set; }
}
