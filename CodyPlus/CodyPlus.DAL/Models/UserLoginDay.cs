namespace CodyPlus.DAL.Models;

public class UserLoginDay
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    public DateOnly Date { get; set; }
    public DateTimeOffset FirstSuccessfulLoginAt { get; set; }
}
