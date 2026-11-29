using System.Text.RegularExpressions;

namespace CodyPlus.BLL.Services.Lessons;

public sealed class LessonVideoOptions
{
    public Dictionary<int, LessonVideoDefinition> Stages { get; set; } = [];

    public bool TryGet(int stageOrder, out LessonVideoDefinition video)
    {
        video = null!;
        if (Stages is null || !Stages.TryGetValue(stageOrder, out var configured) || configured is null
            || configured.DurationSeconds is <= 0 or > 86400 || configured.YouTubeVideoId is null || configured.YouTubeVideoId.Length != 11
            || !Regex.IsMatch(configured.YouTubeVideoId, "^[A-Za-z0-9_-]{11}$")) return false;
        video = configured;
        return true;
    }
}

public sealed class LessonVideoDefinition
{
    public string YouTubeVideoId { get; set; } = string.Empty;
    public decimal DurationSeconds { get; set; }
}
