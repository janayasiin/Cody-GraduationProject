namespace CodyPlus.BLL.Services.CodingChallenges.Advisory;

public sealed class CodingChallengeAdvisoryOptions
{
    public const string SectionName = "CodingChallenges:AdvisoryValidation";
    public bool Enabled { get; set; }
    public bool MandatoryEnabled { get; set; }
    public bool Stage3MandatoryEnabled { get; set; }
    public bool Stage4MandatoryEnabled { get; set; }
    public bool Stage5MandatoryEnabled { get; set; }
    public int Stage2ActivityId { get; set; } = 9;
    public int Stage3ActivityId { get; set; } = 14;
    public int Stage4ActivityId { get; set; } = 19;
    public int Stage5ActivityId { get; set; } = 24;
}

public enum CodingChallengeAdvisoryVerdict
{
    Accepted,
    Rejected,
    Inconclusive
}

public interface ICodingChallengeAdvisoryValidator
{
    CodingChallengeAdvisoryVerdict Analyze(string sourceCode, CancellationToken cancellationToken);
}

public sealed class Stage2CodingChallengeAdvisoryValidator : ICodingChallengeAdvisoryValidator
{
    public CodingChallengeAdvisoryVerdict Analyze(string sourceCode, CancellationToken cancellationToken) =>
        RectangleValidator.Analyze(sourceCode, cancellationToken).Verdict;
}

public static class Stage3ConditionsValidator
{
    public static CodingChallengeAdvisoryVerdict Analyze(string source, CancellationToken token) => StageConceptValidator.Analyze(source, token, 3);
}
public static class Stage4LoopsValidator
{
    public static CodingChallengeAdvisoryVerdict Analyze(string source, CancellationToken token) => Stage4LoopConceptValidator.Analyze(source, token);
}
public static class Stage5ArraysValidator
{
    public static CodingChallengeAdvisoryVerdict Analyze(string source, CancellationToken token) => Stage5ArrayConceptValidator.Analyze(source, token);
}

internal static class StageConceptValidator
{
    public static CodingChallengeAdvisoryVerdict Analyze(string source, CancellationToken token, int stage)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(source) || source.Length > 20_000) return CodingChallengeAdvisoryVerdict.Inconclusive;
        try
        {
            var t = new Lexer(source).Read(token).Where(x => x.Kind is not (TokenKind.Include or TokenKind.End)).Select(x => x.Text).ToArray();
            var couts = Enumerable.Range(0, t.Length).Where(i => t[i] == "cout" || (t[i] == "std" && i + 3 < t.Length && t[i + 1] == ":" && t[i + 2] == ":" && t[i + 3] == "cout")).ToArray();
            if (stage == 3)
            {
                return AnalyzeConditions(t, couts);
            }
            return CodingChallengeAdvisoryVerdict.Inconclusive;
        }
        catch (UnsupportedSyntax) { return CodingChallengeAdvisoryVerdict.Inconclusive; }
    }

    private static CodingChallengeAdvisoryVerdict AnalyzeConditions(string[] t, int[] couts)
    {
        if (couts.Length != 2) return CodingChallengeAdvisoryVerdict.Rejected;
        // This recognizer only models one top-level if/else. Nested or alternate flow,
        // and output APIs it does not model, must not be accepted as proof of execution.
        if (t.Count(token => token == "if") != 1
            || t.Any(token => token is "for" or "while" or "do" or "switch" or "goto"
                or "?" or "&&" or "||")
            || HasUnsupportedOutputPath(t))
            return CodingChallengeAdvisoryVerdict.Inconclusive;
        var valueDeclarations = Enumerable.Range(0, Math.Max(0, t.Length - 3))
            .Where(index => t[index] == "int" && IsIdentifier(t[index + 1])
                && t[index + 2] == "=" && t[index + 3] == "70")
            .ToArray();
        // A second 70-valued binding makes the required threshold source ambiguous:
        // otherwise a disconnected variable can satisfy the same pattern.
        if (valueDeclarations.Length != 1) return CodingChallengeAdvisoryVerdict.Rejected;
        foreach (var declaration in valueDeclarations)
        {
            var points = t[declaration + 1];
            for (var condition = declaration + 4; condition + 5 < t.Length; condition++)
            {
                if (BraceDepthAt(t, condition) != 1 || t.Take(condition).Contains("return", StringComparer.Ordinal))
                    continue;
                var normal = t[condition] == "if" && t[condition + 1] == "(" && t[condition + 2] == points
                    && t[condition + 3] == ">=" && t[condition + 4] == "50" && t[condition + 5] == ")";
                var equivalent = t[condition] == "if" && t[condition + 1] == "(" && t[condition + 2] == "50"
                    && t[condition + 3] == "<=" && t[condition + 4] == points && t[condition + 5] == ")";
                var inverse = t[condition] == "if" && t[condition + 1] == "(" && t[condition + 2] == points
                    && t[condition + 3] == "<" && t[condition + 4] == "50" && t[condition + 5] == ")";
                var inverseEquivalent = t[condition] == "if" && t[condition + 1] == "(" && t[condition + 2] == "50"
                    && t[condition + 3] == ">" && t[condition + 4] == points && t[condition + 5] == ")";
                if (!normal && !equivalent && !inverse && !inverseEquivalent) continue;
                var thenOpen = condition + 6;
                if (thenOpen >= t.Length || t[thenOpen] != "{") continue;
                var thenClose = FindMatchingBrace(t, thenOpen);
                if (thenClose < 0 || thenClose + 2 >= t.Length || t[thenClose + 1] != "else" || t[thenClose + 2] != "{") continue;
                var elseOpen = thenClose + 2;
                var elseClose = FindMatchingBrace(t, elseOpen);
                if (elseClose < 0) continue;
                var goldIsInThenBranch = normal || equivalent;
                var thenOutput = goldIsInThenBranch ? "Gold" : "Bronze";
                var elseOutput = goldIsInThenBranch ? "Bronze" : "Gold";
                if (IsOnlyExpectedBranchOutput(t, thenOpen, thenClose, couts, thenOutput)
                    && IsOnlyExpectedBranchOutput(t, elseOpen, elseClose, couts, elseOutput))
                    return CodingChallengeAdvisoryVerdict.Accepted;
            }
        }
        return CodingChallengeAdvisoryVerdict.Rejected;
    }

    private static bool HasUnsupportedOutputPath(string[] tokens) => tokens.Any(token => token is
        "wcout" or "wcerr" or "wclog" or "printf" or "fprintf" or "vprintf" or "vfprintf"
        or "puts" or "putchar" or "putc" or "fputs" or "fputc" or "fwrite" or "write" or "stdout");

    private static int BraceDepthAt(string[] tokens, int position)
    {
        var depth = 0;
        for (var index = 0; index < position; index++)
        {
            if (tokens[index] == "{") depth++;
            else if (tokens[index] == "}") depth--;
        }
        return depth;
    }

    private static bool IsOnlyExpectedBranchOutput(string[] t, int open, int close, int[] allCouts, string expected)
    {
        var branchCouts = allCouts.Where(index => index >= open && index < close).ToArray();
        if (branchCouts.Length != 1) return false;
        var output = branchCouts[0];
        if (t[output] == "std") output += 3;
        return output + 2 < close && t[output] == "cout" && t[output + 1] == "<<"
            && t[output + 2] == "\"" + expected + "\"" && t[output + 3] == ";"
            && allCouts.Count(index => index >= open && index < close) == 1;
    }

    private static int FindMatchingBrace(string[] tokens, int opening)
    {
        var depth = 0;
        for (var index = opening; index < tokens.Length; index++)
        {
            if (tokens[index] == "{") depth++;
            else if (tokens[index] == "}" && --depth == 0) return index;
        }
        return -1;
    }

    private static bool IsIdentifier(string value) => value.Length > 0
        && (char.IsAsciiLetter(value[0]) || value[0] == '_')
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
}
