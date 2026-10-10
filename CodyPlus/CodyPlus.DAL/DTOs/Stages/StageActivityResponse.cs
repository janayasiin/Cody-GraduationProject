using System.Text.Json.Serialization;
using CodyPlus.DAL.Models;

namespace CodyPlus.DAL.DTOs.Stages;

public class StageActivityResponse
{
    public int Id { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter<ActivityType>))]
    public ActivityType Type { get; set; }
    public int Order { get; set; }
    public int XpReward { get; set; }
}
