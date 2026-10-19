using System.Text.Json;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;

namespace CodyPlus.BLL.Services.Puzzles;

// Accepts a JSON export of the frontend array, never executable JavaScript or an HTTP upload.
public class PuzzleContentImporter
{
    private readonly IStageRepository _stageRepository;
    private readonly IPuzzleRepository _puzzleRepository;

    public PuzzleContentImporter(IStageRepository stageRepository, IPuzzleRepository puzzleRepository)
    {
        _stageRepository = stageRepository;
        _puzzleRepository = puzzleRepository;
    }

    public async Task ImportAsync(Stream json, CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(json, cancellationToken: cancellationToken);
        var stages = await _stageRepository.GetWithActivitiesAsync(cancellationToken);
        var questions = new List<PuzzleQuestion>();
        if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("Puzzle import must contain a nonempty JSON array.");
        }
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var stageValue = item.GetProperty("stage");
            // Only the supplied 'basics' slug is confirmed. Future exports can use numeric Stage.Order 1..5.
            var stageOrder = stageValue.ValueKind == JsonValueKind.Number ? stageValue.GetInt32()
                : stageValue.GetString() == "basics" ? 1 : 0;
            var activity = stages.SingleOrDefault(stage => stage.Order == stageOrder)?.Activities
                .SingleOrDefault(activity => activity.Type == ActivityType.Puzzle && activity.Order == 2);
            if (activity == null || activity.XpReward != 15 || item.GetProperty("type").GetString() != "ordering")
            {
                throw new InvalidOperationException("Puzzle import has an unsupported stage/type or no matching 15 XP Puzzle activity.");
            }
            var title = item.GetProperty("title").GetString();
            if (string.IsNullOrWhiteSpace(title) || title.Length > 500)
            {
                throw new InvalidOperationException("Puzzle title must contain 1 to 500 characters.");
            }
            var answer = item.GetProperty("correctOrder").EnumerateArray().Select(ReadId).ToList();
            var blocks = item.GetProperty("blocks").EnumerateArray().ToList();
            var blockIds = blocks.Select(block => ReadId(block.GetProperty("id"))).ToList();
            if (blocks.Count is < 2 or > 100 || blockIds.Distinct().Count() != blocks.Count
                || answer.Count != blocks.Count || answer.Distinct().Count() != answer.Count || !answer.ToHashSet().SetEquals(blockIds))
            {
                throw new InvalidOperationException("Puzzle answer must contain every distinct block ID exactly once.");
            }
            var question = new PuzzleQuestion
            {
                SourceId = ReadId(item.GetProperty("id")), ActivityId = activity.Id,
                Order = questions.Count(question => question.ActivityId == activity.Id) + 1, Title = title
            };
            foreach (var block in blocks)
            {
                var code = block.GetProperty("code").GetString();
                if (string.IsNullOrWhiteSpace(code) || code.Length > 10000)
                {
                    throw new InvalidOperationException("Puzzle code block must contain 1 to 10000 characters.");
                }
                var sourceId = ReadId(block.GetProperty("id"));
                question.Blocks.Add(new PuzzleCodeBlock { SourceId = sourceId, Code = code, CorrectOrder = answer.IndexOf(sourceId) + 1 });
            }
            questions.Add(question);
        }
        if (questions.GroupBy(question => (question.ActivityId, question.SourceId)).Any(group => group.Count() > 1))
        {
            throw new InvalidOperationException("Puzzle source question IDs must be unique within an activity.");
        }
        await _puzzleRepository.ImportAsync(questions, cancellationToken);
    }

    private static string ReadId(JsonElement value)
    {
        var id = value.ValueKind == JsonValueKind.String ? value.GetString()
            : value.ValueKind == JsonValueKind.Number ? value.GetRawText() : null;
        // Canonical ASCII IDs avoid case, accent, and trailing-space collisions under SQL Server collations.
        // Reject noncanonical input rather than silently renaming an existing source ID.
        if (string.IsNullOrWhiteSpace(id) || id.Length > 100
            || id.Any(character => !(character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))
        {
            throw new InvalidOperationException("Puzzle source IDs must contain 1 to 100 lowercase ASCII letters, digits, hyphens, or underscores.");
        }
        return id;
    }
}
