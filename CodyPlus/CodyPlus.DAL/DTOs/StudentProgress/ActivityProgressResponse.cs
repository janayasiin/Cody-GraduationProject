using System.Text.Json.Serialization;
using CodyPlus.DAL.Models;

namespace CodyPlus.DAL.DTOs.StudentProgress;

public class ActivityProgressResponse
{
    public int ActivityId { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter<ActivityType>))]
    public ActivityType Type { get; set; }
    public int XpReward { get; set; }
    public bool IsCompleted { get; set; }
    public bool IsUnlocked { get; set; }
}
