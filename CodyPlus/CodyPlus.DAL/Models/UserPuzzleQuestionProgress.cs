namespace CodyPlus.DAL.Models;

public class UserPuzzleQuestionProgress
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    public int PuzzleQuestionId { get; set; }
    public PuzzleQuestion PuzzleQuestion { get; set; } = null!;
    public DateTimeOffset SolvedAt { get; set; }
}
