namespace CodyPlus.DAL.Models;

public class Stage
{
    public int Id { get; set; }
    public int Order { get; set; }
    public ICollection<Activity> Activities { get; set; } = new List<Activity>();
}
