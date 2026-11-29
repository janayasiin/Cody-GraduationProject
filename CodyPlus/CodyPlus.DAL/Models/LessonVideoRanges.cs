using System.Text.Json;

namespace CodyPlus.DAL.Models;

public sealed record LessonVideoRange(decimal StartSeconds, decimal EndSeconds);

public static class LessonVideoRanges
{
    public const int MaxBatchRanges = 100;
    public const int MaxStoredRanges = 1000;
    public const int MaxStoredJsonLength = 65536;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static bool Valid(IEnumerable<LessonVideoRange> ranges, decimal duration) =>
        duration > 0 && ranges.All(range => range.StartSeconds >= 0
            && range.StartSeconds < range.EndSeconds && range.EndSeconds <= duration);

    public static List<LessonVideoRange> Merge(IEnumerable<LessonVideoRange> ranges)
    {
        var merged = new List<LessonVideoRange>();
        foreach (var range in ranges.OrderBy(range => range.StartSeconds).ThenBy(range => range.EndSeconds))
        {
            if (merged.Count == 0 || range.StartSeconds > merged[^1].EndSeconds)
                merged.Add(range);
            else if (range.EndSeconds > merged[^1].EndSeconds)
                merged[^1] = merged[^1] with { EndSeconds = range.EndSeconds };
        }
        return merged;
    }

    public static List<LessonVideoRange> Read(string json, decimal duration)
    {
        if (json.Length > MaxStoredJsonLength)
            throw new InvalidOperationException("Stored lesson coverage is invalid.");
        List<LessonVideoRange>? ranges;
        try { ranges = JsonSerializer.Deserialize<List<LessonVideoRange>>(json, JsonOptions); }
        catch (JsonException) { throw new InvalidOperationException("Stored lesson coverage is invalid."); }
        if (ranges is null || ranges.Count > MaxStoredRanges || ranges.Any(range => range is null)
            || !Valid(ranges, duration))
            throw new InvalidOperationException("Stored lesson coverage is invalid.");
        return Merge(ranges);
    }

    public static string Write(List<LessonVideoRange> ranges) => JsonSerializer.Serialize(ranges, JsonOptions);
    public static decimal Watched(IEnumerable<LessonVideoRange> ranges) => ranges.Sum(range => range.EndSeconds - range.StartSeconds);
    public static bool MeetsRequirement(decimal watched, decimal duration) => watched * 10 >= duration * 9;
}
