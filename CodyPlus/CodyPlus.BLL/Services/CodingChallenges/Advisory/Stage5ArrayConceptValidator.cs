namespace CodyPlus.BLL.Services.CodingChallenges.Advisory;

internal static class Stage5ArrayConceptValidator
{
    private const int MaximumSourceLength = 20_000;
    private static readonly int[] RequiredValues = [5, 10, 15, 20, 25];

    public static CodingChallengeAdvisoryVerdict Analyze(string source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(source) || source.Length > MaximumSourceLength)
            return CodingChallengeAdvisoryVerdict.Inconclusive;

        try
        {
            var tokens = new Lexer(source).Read(cancellationToken)
                .Where(token => token.Kind is not (TokenKind.Include or TokenKind.End))
                .Select(token => token.Text)
                .ToArray();
            // This recognizer proves a straight-line array-to-cout relationship only.
            // Unsupported control flow or output APIs could make that relationship dead
            // or unrelated to the bytes Judge0 observes, so leave those cases unresolved.
            if (tokens.Any(token => token is "if" or "for" or "while" or "do" or "switch" or "goto"
                    or "?" or "&&" or "||")
                || HasUnsupportedOutputPath(tokens))
                return CodingChallengeAdvisoryVerdict.Inconclusive;
            if (!TryGetSingleRequiredArray(tokens, out var arrayName, out var declarationPosition))
                return CodingChallengeAdvisoryVerdict.Rejected;
            if (BraceDepthAt(tokens, declarationPosition) != 1
                || tokens.Take(declarationPosition).Contains("return", StringComparer.Ordinal))
                return CodingChallengeAdvisoryVerdict.Inconclusive;

            var arrayReferences = FindArrayReferences(tokens, arrayName, declarationPosition);
            if (arrayReferences.Count != 1 || arrayReferences[0].Index != 2)
                return CodingChallengeAdvisoryVerdict.Rejected;

            var couts = Enumerable.Range(0, tokens.Length).Where(index => tokens[index] == "cout").ToArray();
            if (couts.Length != 1 || !IsOutputFromRequiredElement(tokens, couts[0], arrayName, arrayReferences[0].Position))
                return CodingChallengeAdvisoryVerdict.Rejected;

            return CodingChallengeAdvisoryVerdict.Accepted;
        }
        catch (UnsupportedSyntax)
        {
            return CodingChallengeAdvisoryVerdict.Inconclusive;
        }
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

    private static bool TryGetSingleRequiredArray(string[] tokens, out string arrayName, out int declarationPosition)
    {
        arrayName = string.Empty;
        declarationPosition = -1;
        var declarations = new List<(int NameIndex, string Name, bool Valid)>();

        for (var index = 0; index < tokens.Length; index++)
        {
            if (tokens[index] == "int" && index > 0 && tokens[index - 1] == "const")
                continue;
            var nameIndex = tokens[index] switch
            {
                "int" when index + 1 < tokens.Length && tokens[index + 1] == "const" => index + 2,
                "int" => index + 1,
                "const" when index + 1 < tokens.Length && tokens[index + 1] == "int" => index + 2,
                _ => -1
            };
            if (nameIndex < 0 || nameIndex + 1 >= tokens.Length || !IsIdentifier(tokens[nameIndex])
                || tokens[nameIndex + 1] != "[")
                continue;

            var name = tokens[nameIndex];
            declarations.Add((nameIndex, name, TryParseArrayDeclaration(tokens, nameIndex, out var values)
                && values.SequenceEqual(RequiredValues)));
        }

        if (declarations.Count != 1 || !declarations[0].Valid) return false;
        arrayName = declarations[0].Name;
        declarationPosition = declarations[0].NameIndex;
        return true;
    }

    private static bool TryParseArrayDeclaration(string[] tokens, int nameIndex, out List<int> values)
    {
        values = [];
        var index = nameIndex + 1;
        if (index >= tokens.Length || tokens[index++] != "[") return false;

        if (index < tokens.Length && tokens[index] != "]")
        {
            if (!int.TryParse(tokens[index], out var size) || size != RequiredValues.Length) return false;
            index++;
        }
        if (index >= tokens.Length || tokens[index++] != "]") return false;
        if (index < tokens.Length && tokens[index] == "=") index++;
        if (index >= tokens.Length || tokens[index++] != "{") return false;

        while (index < tokens.Length && tokens[index] != "}")
        {
            if (!int.TryParse(tokens[index++], out var value)) return false;
            values.Add(value);
            if (index < tokens.Length && tokens[index] == ",")
            {
                index++;
                if (index < tokens.Length && tokens[index] == "}") break; // C++ permits a trailing comma.
            }
            else if (index < tokens.Length && tokens[index] != "}")
            {
                return false;
            }
        }

        if (index >= tokens.Length || tokens[index++] != "}" || values.Count != RequiredValues.Length)
            return false;
        return index < tokens.Length && tokens[index] == ";";
    }

    private static List<(int Position, int Index)> FindArrayReferences(string[] tokens, string arrayName, int declarationPosition)
    {
        var references = new List<(int Position, int Index)>();
        for (var index = 0; index + 3 < tokens.Length; index++)
        {
            if (index == declarationPosition || tokens[index] != arrayName || tokens[index + 1] != "[") continue;
            if (!int.TryParse(tokens[index + 2], out var elementIndex) || tokens[index + 3] != "]")
            {
                references.Add((index, -1));
                continue;
            }
            references.Add((index, elementIndex));
        }
        return references;
    }

    private static bool IsOutputFromRequiredElement(string[] tokens, int coutIndex, string arrayName, int referencePosition)
    {
        var isStdCout = coutIndex >= 2 && tokens[coutIndex - 1] == "::" && tokens[coutIndex - 2] == "std";
        if (coutIndex > 0 && tokens[coutIndex - 1] == "::" && !isStdCout) return false;
        var expressionStart = coutIndex + 2;
        if (coutIndex + 1 >= tokens.Length || tokens[coutIndex + 1] != "<<") return false;
        var semicolon = Array.IndexOf(tokens, ";", expressionStart);
        if (semicolon < 0) return false;
        var expression = tokens[expressionStart..semicolon];
        var direct = expression.SequenceEqual(new[] { arrayName, "[", "2", "]" })
            || HasOptionalLineBreak(expression, [arrayName, "[", "2", "]"]);
        if (direct)
            return referencePosition == expressionStart;

        // Also accept one local int/auto initialized from the same array element and then printed.
        var alias = expression.Length > 0 && IsIdentifier(expression[0])
            && (expression.Length == 1 || HasOptionalLineBreak(expression, [expression[0]])) ? expression[0] : null;
        if (alias is null || referencePosition >= expressionStart) return false;
        // This bounded recognizer does not build a C++ symbol table. Only accept the simple
        // single-binding form: the alias identifier must occur exactly at its declaration
        // and at this output. Any shadowing declaration or later reassignment adds a token
        // occurrence and is rejected instead of being mistaken for the array-derived value.
        if (tokens.Count(token => token == alias) != 2) return false;

        for (var index = 0; index + 6 < tokens.Length; index++)
        {
            if (tokens[index] is not ("int" or "auto")) continue;
            var nameIndex = tokens[index] == "int" && index + 1 < tokens.Length && tokens[index + 1] == "const"
                ? index + 2 : index + 1;
            if (nameIndex + 6 >= tokens.Length || tokens[nameIndex] != alias
                || tokens[nameIndex + 1] != "=" || tokens[nameIndex + 2] != arrayName
                || tokens[nameIndex + 3] != "[" || tokens[nameIndex + 4] != "2"
                || tokens[nameIndex + 5] != "]" || tokens[nameIndex + 6] != ";")
                continue;
            return referencePosition == nameIndex + 2;
        }
        return false;
    }

    private static bool HasOptionalLineBreak(string[] expression, string[] value)
    {
        return expression.SequenceEqual(value.Concat(["<<", "endl"]))
            || expression.SequenceEqual(value.Concat(["<<", "std", "::", "endl"]))
            || expression.SequenceEqual(value.Concat(["<<", "'\\n'"]))
            || expression.SequenceEqual(value.Concat(["<<", "\"\\n\""]));
    }

    private static bool IsIdentifier(string value) => value.Length > 0
        && (char.IsAsciiLetter(value[0]) || value[0] == '_')
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
}
