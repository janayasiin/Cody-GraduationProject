using System.Text.Json;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;

namespace CodyPlus.BLL.Services.CodingChallenges;

public sealed class CodingChallengeContentImporter
{
    private const long MaximumImportBytes = 4 * 1024 * 1024;
    private readonly IStageRepository _stageRepository;
    private readonly ICodingChallengeRepository _codingChallengeRepository;

    public CodingChallengeContentImporter(IStageRepository stageRepository,
        ICodingChallengeRepository codingChallengeRepository)
    {
        _stageRepository = stageRepository;
        _codingChallengeRepository = codingChallengeRepository;
    }

    public async Task ImportAsync(Stream json, CancellationToken cancellationToken)
    {
        if (json.CanSeek && json.Length > MaximumImportBytes)
        {
            throw new InvalidOperationException("Coding Challenge import exceeds the 4 MiB file limit.");
        }
        using var document = await JsonDocument.ParseAsync(json,
            new JsonDocumentOptions { MaxDepth = 32 }, cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array
            || document.RootElement.GetArrayLength() is < 1 or > 5)
        {
            throw new InvalidOperationException("Coding Challenge import must contain one to five challenge records.");
        }

        var stages = await _stageRepository.GetWithActivitiesAsync(cancellationToken);
        var incoming = new List<CodingChallenge>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var stageOrder = ReadRequiredInt(item, "stageOrder");
            if (stageOrder is < 1 or > 5)
            {
                throw new InvalidOperationException("Coding Challenge stageOrder must be between 1 and 5.");
            }
            var activity = stages.SingleOrDefault(stage => stage.Order == stageOrder)?.Activities
                .SingleOrDefault(activity => activity.Type == ActivityType.CodingChallenge && activity.Order == 4);
            if (activity == null || activity.XpReward != 25)
            {
                throw new InvalidOperationException("The selected stage has no existing 25 XP Coding Challenge activity.");
            }

            var topic = ReadRequiredString(item, "topic", 200);
            var statement = ReadRequiredString(item, "problemStatement", 12000);
            var starterCode = ReadOptionalString(item, "starterCode", 20000);
            if (!item.TryGetProperty("testCases", out var testCasesElement)
                || testCasesElement.ValueKind != JsonValueKind.Array
                || testCasesElement.GetArrayLength() is < 1 or > 20)
            {
                throw new InvalidOperationException("Each Coding Challenge requires one to twenty ordered test cases.");
            }

            var challenge = new CodingChallenge
            {
                ActivityId = activity.Id,
                Topic = topic,
                ProblemStatement = statement,
                StarterCode = starterCode
            };
            var testCases = testCasesElement.EnumerateArray().ToList();
            for (var index = 0; index < testCases.Count; index++)
            {
                var testCase = testCases[index];
                if (ReadRequiredInt(testCase, "order") != index + 1)
                {
                    throw new InvalidOperationException("Coding Challenge test case orders must start at one and be consecutive.");
                }
                if (!testCase.TryGetProperty("isHidden", out var hiddenElement)
                    || hiddenElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw new InvalidOperationException("Each test case must specify isHidden as a Boolean.");
                }
                var input = ReadRequiredText(testCase, "input", 4000);
                var expectedOutput = ReadRequiredText(testCase, "expectedOutput", 10000);
                challenge.TestCases.Add(new CodingChallengeTestCase
                {
                    Order = index + 1,
                    Input = input,
                    ExpectedOutput = expectedOutput,
                    IsHidden = hiddenElement.GetBoolean()
                });
            }
            incoming.Add(challenge);
        }

        if (incoming.Select(challenge => challenge.ActivityId).Distinct().Count() != incoming.Count)
        {
            throw new InvalidOperationException("A Coding Challenge activity may appear only once in an import file.");
        }
        await _codingChallengeRepository.ImportAsync(incoming, cancellationToken);
    }

    private static int ReadRequiredInt(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value) || !value.TryGetInt32(out var result))
        {
            throw new InvalidOperationException($"Coding Challenge import field '{propertyName}' must be an integer.");
        }
        return result;
    }

    private static string ReadRequiredString(JsonElement element, string propertyName, int maximumLength)
    {
        var value = ReadOptionalString(element, propertyName, maximumLength);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"Coding Challenge import field '{propertyName}' is required.");
        }
        return value;
    }

    private static string? ReadOptionalString(JsonElement element, string propertyName, int maximumLength)
    {
        if (!element.TryGetProperty(propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException($"Coding Challenge import field '{propertyName}' must be text.");
        }
        var result = value.GetString() ?? string.Empty;
        if (result.Length > maximumLength)
        {
            throw new InvalidOperationException($"Coding Challenge import field '{propertyName}' exceeds its size limit.");
        }
        return result;
    }

    private static string ReadRequiredText(JsonElement element, string propertyName, int maximumLength)
    {
        if (!element.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException($"Coding Challenge import field '{propertyName}' must be text.");
        }
        var result = value.GetString() ?? string.Empty;
        if (result.Length > maximumLength)
        {
            throw new InvalidOperationException($"Coding Challenge import field '{propertyName}' exceeds its size limit.");
        }
        return result;
    }
}
