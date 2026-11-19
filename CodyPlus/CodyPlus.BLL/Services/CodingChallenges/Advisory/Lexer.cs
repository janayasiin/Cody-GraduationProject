namespace CodyPlus.BLL.Services.CodingChallenges.Advisory;

internal enum TokenKind { Word, Number, Literal, Symbol, Include, End }
internal readonly record struct Token(TokenKind Kind, string Text, int Offset);

internal sealed class UnsupportedSyntax(string reason, int offset) : Exception(reason)
{
    public int Offset { get; } = offset;
}

internal sealed class Lexer(string source)
{
    private static readonly string[] RawPrefixes = ["u8R\"", "uR\"", "UR\"", "LR\"", "R\""];
    private static readonly string[] QuotedPrefixes = ["u8", "u", "U", "L", ""];
    private static readonly string[] Operators =
        ["<<=", ">>=", "++", "--", "<<", ">>", "<=", ">=", "==", "!=", "&&", "||", "+=", "-=", "*=", "/=", "%=", "::"];
    private int _position;

    public List<Token> Read(CancellationToken cancellationToken)
    {
        // C++ removes line splices before comments and tokens are recognized.
        // Reject these translation-phase features rather than interpreting a different program.
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] == '\\' && i + 1 < source.Length && source[i + 1] is '\r' or '\n')
                throw new UnsupportedSyntax("Line splicing is outside the supported subset.", i);
        }

        var tokens = new List<Token>();
        while (_position < source.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = _position;
            var c = source[start];
            if (char.IsWhiteSpace(c)) { _position++; continue; }
            if (At("//"))
            {
                while (_position < source.Length && source[_position] is not ('\r' or '\n')) _position++;
                continue;
            }
            if (At("/*"))
            {
                var end = source.IndexOf("*/", start + 2, StringComparison.Ordinal);
                if (end < 0) throw new UnsupportedSyntax("Unclosed block comment.", start);
                _position = end + 2;
                continue;
            }

            if (c == '#')
            {
                tokens.Add(ReadInclude());
                continue;
            }

            if (ReadLiteral())
            {
                tokens.Add(new(TokenKind.Literal, source[start.._position], start));
                continue;
            }

            if (IsWordStart(c))
            {
                _position++;
                while (_position < source.Length && (IsWordStart(source[_position]) || char.IsAsciiDigit(source[_position])))
                    _position++;
                tokens.Add(new(TokenKind.Word, source[start.._position], start));
                continue;
            }

            if (char.IsAsciiDigit(c))
            {
                _position++;
                while (_position < source.Length && char.IsAsciiDigit(source[_position])) _position++;
                if (_position < source.Length && source[_position] == '.')
                {
                    _position++;
                    while (_position < source.Length && char.IsAsciiDigit(source[_position])) _position++;
                }
                tokens.Add(new(TokenKind.Number, source[start.._position], start));
                continue;
            }

            var op = Operators.FirstOrDefault(At);
            if (op != null)
            {
                _position += op.Length;
                tokens.Add(new(TokenKind.Symbol, op, start));
                continue;
            }
            if ("{}()[];,=+-*/%<>&|^!~?:".Contains(c))
            {
                _position++;
                tokens.Add(new(TokenKind.Symbol, c.ToString(), start));
                continue;
            }
            throw new UnsupportedSyntax("Unsupported source character.", start);
        }

        tokens.Add(new(TokenKind.End, "<end>", source.Length));
        return tokens;
    }

    private Token ReadInclude()
    {
        var start = _position;
        for (var i = start - 1; i >= 0 && source[i] is not ('\r' or '\n'); i--)
        {
            if (source[i] is not (' ' or '\t'))
                throw new UnsupportedSyntax("Unsupported directive placement.", start);
        }
        while (_position < source.Length && source[_position] is not ('\r' or '\n')) _position++;
        var directive = source[(start + 1).._position].Trim();
        if (!directive.StartsWith("include ", StringComparison.Ordinal) && !directive.StartsWith("include<", StringComparison.Ordinal) && !directive.StartsWith("include	", StringComparison.Ordinal)
            || directive[7..].Trim() is not ("<iostream>" or "<string>"))
            throw new UnsupportedSyntax("Only literal iostream and string includes are supported.", start);
        return new Token(TokenKind.Include, directive[7..].Trim(), start);
    }

    private bool ReadLiteral()
    {
        var start = _position;
        foreach (var prefix in RawPrefixes)
        {
            if (!At(prefix)) continue;
            var delimiterStart = start + prefix.Length;
            var open = delimiterStart;
            while (open < source.Length && source[open] != '(' && open - delimiterStart <= 16)
            {
                var c = source[open++];
                if (c <= ' ' || c > '~' || c is ')' or '\\')
                    throw new UnsupportedSyntax("Invalid raw-string delimiter.", start);
            }
            if (open >= source.Length || source[open] != '(' || open - delimiterStart > 16)
                throw new UnsupportedSyntax("Invalid raw-string delimiter.", start);
            var close = ")" + source[delimiterStart..open] + "\"";
            var end = source.IndexOf(close, open + 1, StringComparison.Ordinal);
            if (end < 0) throw new UnsupportedSyntax("Unclosed raw string.", start);
            _position = end + close.Length;
            return true;
        }

        foreach (var prefix in QuotedPrefixes)
        {
            var quotePosition = start + prefix.Length;
            if (!At(prefix) || quotePosition >= source.Length || source[quotePosition] is not ('\'' or '"'))
                continue;
            var quote = source[quotePosition];
            _position = quotePosition + 1;
            while (_position < source.Length)
            {
                var c = source[_position++];
                if (c == quote) return true;
                if (c is '\r' or '\n') break;
                if (c == '\\' && _position < source.Length) _position++;
            }
            throw new UnsupportedSyntax("Unclosed quoted literal.", start);
        }
        return false;
    }

    private bool At(string text) => source.AsSpan(_position).StartsWith(text, StringComparison.Ordinal);
    private static bool IsWordStart(char c) => char.IsAsciiLetter(c) || c == '_';
}
