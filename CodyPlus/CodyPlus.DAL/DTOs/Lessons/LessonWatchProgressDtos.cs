using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace CodyPlus.DAL.DTOs.Lessons;

public sealed class LessonWatchRangeRequest
{
    [Required] public decimal? StartSeconds { get; init; }
    [Required] public decimal? EndSeconds { get; init; }
}

public sealed class SaveLessonWatchProgressRequest
{
    [Required, StringLength(11, MinimumLength = 11), JsonPropertyName("youtubeVideoId")]
    public string YouTubeVideoId { get; init; } = string.Empty;
    [Required, MinLength(1), MaxLength(100)] public List<LessonWatchRangeRequest>? Ranges { get; init; }
}

public sealed class LessonWatchProgressResponse
{
    public int ActivityId { get; init; }
    public int StageId { get; init; }
    [JsonPropertyName("youtubeVideoId")]
    public string YouTubeVideoId { get; init; } = string.Empty;
    public decimal DurationSeconds { get; init; }
    public decimal WatchedSeconds { get; init; }
    public decimal WatchedPercentage { get; init; }
    public int RequiredPercentage { get; init; } = 90;
    public bool CanComplete { get; init; }
    public bool IsCompleted { get; init; }
}

public sealed class LessonVideoStatusResponse
{
    public string Status { get; init; } = string.Empty;
}
