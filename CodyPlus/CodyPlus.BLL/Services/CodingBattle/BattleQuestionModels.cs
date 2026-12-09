using System.Security.Cryptography;
using System.Text.Json;

namespace CodyPlus.BLL.Services.CodingBattle;

// Private generation/validation types: never Hub event DTOs.
public sealed record BattleQuestionCandidate(string TemplateId, JsonElement Parameters, string Prompt,
    IReadOnlyList<string> Choices);
public enum BattleDifficulty { VeryEasy = 1, Easy, Medium, Hard, VeryHard }
public sealed record BattleTemplatePlan(string Concept, string TemplateId, BattleDifficulty? Difficulty = null);
public sealed record BattleRenderedQuestion(string TemplateId, string Concept, string SourceCode, string ExpectedOutput,
    string Explanation, string Fingerprint);
public sealed record BattleVerifiedQuestion(BattleRenderedQuestion Rendered, IReadOnlyList<string> Choices, int CorrectIndex);
public interface IBattleGeminiClient
{
    Task<IReadOnlyList<BattleQuestionCandidate>> GenerateAsync(IReadOnlyList<BattleTemplatePlan> plans, CancellationToken cancellationToken);
}
public interface IBattleRandom { int Next(int exclusiveMax); }
public sealed class BattleCryptoRandom : IBattleRandom { public int Next(int exclusiveMax) => RandomNumberGenerator.GetInt32(exclusiveMax); }
public sealed class BattleQuestionUnavailableException() : Exception("Battle question preparation is unavailable.");
public static class BattleQuestionJson
{
    public static bool Keys(JsonElement element, params string[] keys) => element.ValueKind == JsonValueKind.Object
        && element.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).SequenceEqual(keys.Order(StringComparer.Ordinal));
    public static bool TryCandidate(JsonElement value, out BattleQuestionCandidate candidate)
    {
        candidate = null!;
        if (!Keys(value, "templateId", "parameters", "prompt", "choices")
            || value.GetProperty("templateId").ValueKind != JsonValueKind.String || value.GetProperty("prompt").ValueKind != JsonValueKind.String
            || value.GetProperty("parameters").ValueKind != JsonValueKind.Object || value.GetProperty("choices").ValueKind != JsonValueKind.Array
            || value.GetProperty("choices").GetArrayLength() != 4 || value.GetProperty("choices").EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String)) return false;
        candidate = new(value.GetProperty("templateId").GetString()!, value.GetProperty("parameters").Clone(),
            value.GetProperty("prompt").GetString()!, value.GetProperty("choices").EnumerateArray().Select(v => v.GetString()!).ToArray());
        return true;
    }
    public static string Normalize(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd();
}
