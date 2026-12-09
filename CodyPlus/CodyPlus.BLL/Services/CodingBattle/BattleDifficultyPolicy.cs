using System.Text.Json;

namespace CodyPlus.BLL.Services.CodingBattle;

// Reviewed semantics, never model labels or source keyword counts. Called after safe rendering.
public static class BattleDifficultyPolicy
{
    public static BattleDifficulty? Level(string templateId) => templateId switch
    {
        "print-parts-v1" or "print-lines-v1" or "print-number-v1" or "array-direct-v1" => BattleDifficulty.VeryEasy,
        "rectangle-v1" or "copied-product-v1" or "if-else-v1" or "inverse-if-v1" or "for-repeat-v1" or "array-index-v1" => BattleDifficulty.Easy,
        "reassigned-sum-v1" or "branch-value-v1" or "for-counter-v1" or "for-after-v1" => BattleDifficulty.Medium,
        "array-copy-v1" or "for-accumulate-v1" => BattleDifficulty.Hard,
        "sequential-branches-v1" or "array-branch-total-v1" => BattleDifficulty.VeryHard,
        _ => null
    };
    public static string Constraints(string id) => id switch
    {
        "rectangle-v1" => "Both length and width must be at least 2; tracing a real multiplication, not multiplication by one.",
        "copied-product-v1" => "Both a and b must be at least 2.",
        "reassigned-sum-v1" => "delta and b must both be nonzero: the mutation and following addition must affect the result.",
        "for-repeat-v1" => "count must be 2 or 3: short constant-output repetition.",
        "for-counter-v1" or "for-after-v1" => "count must be between 3 and 5 inclusive: trace several counter updates.",
        "array-direct-v1" => "The five array values must not all be identical.",
        "array-index-v1" => "values[base] must differ from values[base+1], so the computed index matters.",
        "array-copy-v1" => "index and next must differ, and the two selected array values must differ; preserve the old copy while changing the index.",
        "for-accumulate-v1" => "Trace 3 or 4 iterations adding a different positive counter value to the running total each time.",
        "sequential-branches-v1" => "Execute two sequential comparisons; the second uses the changed x and updates y. Both changes affect the printed state.",
        "array-branch-total-v1" => "a, b and c must be distinct; at least one is below threshold and at least one is at or above it. Trace all three indexed iterations and both branch outcomes.",
        _ => "Use the reviewed compact template exactly; do not add statements or enlarge numbers to claim extra difficulty."
    };
    public static BattleParameter Parameter(string id, string name, BattleParameter original) => (id, name) switch
    {
        ("rectangle-v1", "length" or "width") or ("copied-product-v1", "a" or "b") => original with { Minimum = 2 },
        ("for-repeat-v1", "count") => original with { Minimum = 2, Maximum = 3 },
        ("for-counter-v1" or "for-after-v1", "count") => original with { Minimum = 3 },
        _ => original
    };
    public static bool Matches(BattleQuestionCandidate candidate, BattleDifficulty difficulty)
    {
        if (Level(candidate.TemplateId) != difficulty) return false;
        try
        {
            int N(string name) => candidate.Parameters.GetProperty(name).GetInt32();
            int[] Array() => new[] { N("a"), N("b"), N("c"), N("d"), N("e") };
            return candidate.TemplateId switch
            {
                "rectangle-v1" => N("length") >= 2 && N("width") >= 2,
                "copied-product-v1" => N("a") >= 2 && N("b") >= 2,
                "reassigned-sum-v1" => N("delta") != 0 && N("b") != 0,
                "for-repeat-v1" => N("count") is >= 2 and <= 3,
                "for-counter-v1" or "for-after-v1" => N("count") is >= 3 and <= 5,
                "array-direct-v1" => Array().Distinct().Count() > 1,
                "array-index-v1" => Array()[N("base")] != Array()[N("base") + 1],
                "array-copy-v1" => N("index") != N("next") && Array()[N("index")] != Array()[N("next")],
                "array-branch-total-v1" => new[] { N("a"), N("b"), N("c") } is var values
                    && values.Distinct().Count() == 3 && values.Any(v => v < N("threshold")) && values.Any(v => v >= N("threshold")),
                _ => true // Other reviewed families have nondegenerate bounds in their definitions.
            };
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException)
        { return false; }
    }
    public static string ChoiceSet(BattleVerifiedQuestion question) => JsonSerializer.Serialize(
        question.Choices.Select(BattleQuestionJson.Normalize).Order(StringComparer.Ordinal));
    public static bool Distinct(IReadOnlyList<BattleVerifiedQuestion> questions) =>
        questions.Select(q => q.Rendered.SourceCode).Distinct(StringComparer.Ordinal).Count() == questions.Count
        && questions.Select(q => q.Rendered.TemplateId).Distinct(StringComparer.Ordinal).Count() == questions.Count
        && questions.Select(ChoiceSet).Distinct(StringComparer.Ordinal).Count() == questions.Count;
}
