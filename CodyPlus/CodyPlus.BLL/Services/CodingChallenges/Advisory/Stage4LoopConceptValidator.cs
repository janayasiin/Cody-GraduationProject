namespace CodyPlus.BLL.Services.CodingChallenges.Advisory;

internal static class Stage4LoopConceptValidator
{
    private const int MaximumSourceLength = 20_000;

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
            // The bounded loop recognizer cannot prove reachability through other control
            // flow or account for output APIs other than cout. Treat either as unresolved.
            if (tokens.Any(token => token is "if" or "while" or "do" or "switch" or "goto"
                    or "?" or "&&" or "||")
                || HasUnsupportedOutputPath(tokens))
                return CodingChallengeAdvisoryVerdict.Inconclusive;
            var loops = Enumerable.Range(0, tokens.Length).Where(index => tokens[index] == "for").ToArray();
            if (loops.Length != 1)
                return CodingChallengeAdvisoryVerdict.Rejected;
            if (BraceDepthAt(tokens, loops[0]) != 1 || tokens.Take(loops[0]).Contains("return", StringComparer.Ordinal))
                return CodingChallengeAdvisoryVerdict.Inconclusive;
            if (!TryGetFiveIterationLoop(tokens, loops[0], out var bodyOpen, out var bodyClose))
                return CodingChallengeAdvisoryVerdict.Rejected;

            var couts = Enumerable.Range(0, tokens.Length).Where(index => tokens[index] == "cout").ToArray();
            if (couts.Length != 1 || !IsGoldLineOutput(tokens, bodyOpen + 1, bodyClose))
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

    private static bool TryGetFiveIterationLoop(string[] tokens, int loopIndex, out int bodyOpen, out int bodyClose)
    {
        bodyOpen = bodyClose = -1;
        var headerOpen = loopIndex + 1;
        if (headerOpen >= tokens.Length || tokens[headerOpen] != "(") return false;
        var headerClose = FindMatching(tokens, headerOpen, "(", ")");
        if (headerClose < 0 || headerClose + 1 >= tokens.Length || tokens[headerClose + 1] != "{") return false;

        var firstSemicolon = -1;
        var secondSemicolon = -1;
        var nestedParens = 0;
        for (var index = headerOpen + 1; index < headerClose; index++)
        {
            if (tokens[index] == "(") nestedParens++;
            else if (tokens[index] == ")") nestedParens--;
            else if (tokens[index] == ";" && nestedParens == 0)
            {
                if (firstSemicolon < 0) firstSemicolon = index;
                else if (secondSemicolon < 0) secondSemicolon = index;
                else return false;
            }
        }
        if (firstSemicolon < 0 || secondSemicolon < 0) return false;

        string variable;
        int start;
        if (tokens[headerOpen + 1] == "int")
        {
            if (headerOpen + 5 > firstSemicolon) return false;
            variable = tokens[headerOpen + 2];
            if (!IsIdentifier(variable) || tokens[headerOpen + 3] != "="
                || !TryReadInteger(tokens[headerOpen + 4], out start)
                || headerOpen + 5 != firstSemicolon)
                return false;
        }
        else if (firstSemicolon == headerOpen + 1
            && TryReadPredeclaredCounter(tokens, loopIndex, out variable, out start))
        {
            // Support the beginner-friendly form `int i = 0; for (; i < 5; ++i)`.
            // Requiring the declaration immediately before the loop rules out intervening
            // assignments or unrelated statements that could change the simulated start.
        }
        else
        {
            return false;
        }

        if (!TryReadCondition(tokens, firstSemicolon + 1, secondSemicolon, variable, out var operation, out var bound)
            || !TryReadStep(tokens, secondSemicolon + 1, headerClose, variable, out var step)
            || !RunsExactlyFiveTimes(start, operation, bound, step))
            return false;

        bodyOpen = headerClose + 1;
        bodyClose = FindMatching(tokens, bodyOpen, "{", "}");
        return bodyClose > bodyOpen;
    }

    private static bool TryReadPredeclaredCounter(string[] tokens, int loopIndex, out string variable, out int start)
    {
        variable = string.Empty;
        start = 0;
        var declaration = loopIndex - 5;
        if (declaration < 0 || tokens[declaration] != "int" || !IsIdentifier(tokens[declaration + 1])
            || tokens[declaration + 2] != "=" || !TryReadInteger(tokens[declaration + 3], out start)
            || tokens[declaration + 4] != ";")
            return false;

        variable = tokens[declaration + 1];
        return true;
    }

    private static bool TryReadCondition(string[] tokens, int start, int end, string variable,
        out string operation, out int bound)
    {
        operation = string.Empty;
        bound = 0;
        if (end - start != 3) return false;

        if (tokens[start] == variable && TryReadInteger(tokens[start + 2], out bound))
        {
            operation = tokens[start + 1];
        }
        else if (tokens[start + 2] == variable && TryReadInteger(tokens[start], out bound))
        {
            operation = tokens[start + 1] switch
            {
                "<" => ">",
                "<=" => ">=",
                ">" => "<",
                ">=" => "<=",
                "!=" => "!=",
                _ => string.Empty
            };
        }

        return operation is "<" or "<=" or ">" or ">=" or "!=";
    }

    private static bool TryReadStep(string[] tokens, int start, int end, string variable, out int step)
    {
        step = 0;
        if (end - start == 2)
        {
            if (tokens[start] == variable && tokens[start + 1] == "++"
                || tokens[start] == "++" && tokens[start + 1] == variable)
            {
                step = 1;
                return true;
            }
            if (tokens[start] == variable && tokens[start + 1] == "--"
                || tokens[start] == "--" && tokens[start + 1] == variable)
            {
                step = -1;
                return true;
            }
        }

        if (end - start == 3 && tokens[start] == variable && tokens[start + 2] == "1")
        {
            if (tokens[start + 1] == "+=") { step = 1; return true; }
            if (tokens[start + 1] == "-=") { step = -1; return true; }
        }

        if (end - start == 5 && tokens[start] == variable && tokens[start + 1] == "="
            && tokens[start + 2] == variable && tokens[start + 4] == "1")
        {
            if (tokens[start + 3] == "+") { step = 1; return true; }
            if (tokens[start + 3] == "-") { step = -1; return true; }
        }

        return false;
    }

    private static bool RunsExactlyFiveTimes(int start, string operation, int bound, int step)
    {
        if (step == 0 || (step > 0 && operation is not ("<" or "<=" or "!="))
            || (step < 0 && operation is not (">" or ">=" or "!=")))
            return false;

        long value = start;
        var iterations = 0;
        while (IsConditionTrue(value, operation, bound))
        {
            if (++iterations > 5) return false;
            value += step;
            if (value is < int.MinValue or > int.MaxValue) return false;
        }
        return iterations == 5;
    }

    private static bool IsConditionTrue(long value, string operation, int bound) => operation switch
    {
        "<" => value < bound,
        "<=" => value <= bound,
        ">" => value > bound,
        ">=" => value >= bound,
        "!=" => value != bound,
        _ => false
    };

    private static bool IsGoldLineOutput(string[] tokens, int start, int end)
    {
        // The loop body is intentionally restricted to one direct output statement.
        // Judge0 separately verifies that this produces the exact five-line output.
        var body = tokens[start..end];
        return Matches(body, ["cout", "<<", "\"Gold\"", "<<", "endl", ";"])
            || Matches(body, ["std", "::", "cout", "<<", "\"Gold\"", "<<", "endl", ";"])
            || Matches(body, ["cout", "<<", "\"Gold\"", "<<", "std", "::", "endl", ";"])
            || Matches(body, ["std", "::", "cout", "<<", "\"Gold\"", "<<", "std", "::", "endl", ";"])
            || Matches(body, ["cout", "<<", "\"Gold\"", "<<", "'\\n'", ";"])
            || Matches(body, ["std", "::", "cout", "<<", "\"Gold\"", "<<", "'\\n'", ";"])
            || Matches(body, ["cout", "<<", "\"Gold\\n\"", ";"])
            || Matches(body, ["std", "::", "cout", "<<", "\"Gold\\n\"", ";"])
            || Matches(body, ["cout", "<<", "\"Gold\"", "<<", "\"\\n\"", ";"])
            || Matches(body, ["std", "::", "cout", "<<", "\"Gold\"", "<<", "\"\\n\"", ";"]);
    }

    private static bool Matches(string[] actual, string[] expected) => actual.SequenceEqual(expected, StringComparer.Ordinal);

    private static int FindMatching(string[] tokens, int opening, string open, string close)
    {
        var depth = 0;
        for (var index = opening; index < tokens.Length; index++)
        {
            if (tokens[index] == open) depth++;
            else if (tokens[index] == close && --depth == 0) return index;
        }
        return -1;
    }

    private static bool TryReadInteger(string token, out int value) => int.TryParse(token, out value);

    private static bool IsIdentifier(string value) => value.Length > 0
        && (char.IsAsciiLetter(value[0]) || value[0] == '_')
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
}
