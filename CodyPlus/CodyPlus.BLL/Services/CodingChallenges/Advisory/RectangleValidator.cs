namespace CodyPlus.BLL.Services.CodingChallenges.Advisory;

internal sealed record Result(CodingChallengeAdvisoryVerdict Verdict, string Reason, int? Offset = null);

internal static class RectangleValidator
{
    public const int MaxCharacters = 20_000;

    public static Result Analyze(string source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > MaxCharacters)
        {
            return new(CodingChallengeAdvisoryVerdict.Inconclusive, "Source exceeds the character limit.", MaxCharacters);
        }

        try
        {
            return new RectangleParser(new Lexer(source).Read(cancellationToken), cancellationToken).Analyze();
        }
        catch (UnsupportedSyntax exception)
        {
            return new(CodingChallengeAdvisoryVerdict.Inconclusive, exception.Message, exception.Offset);
        }
        catch (OverflowException)
        {
            return new(CodingChallengeAdvisoryVerdict.Inconclusive, "Integer arithmetic exceeds the supported range.");
        }
    }
}

internal sealed class RectangleParser(List<Token> tokens, CancellationToken cancellationToken)
{
    private const int MaxDepth = 64;
    private static readonly HashSet<string> NumericTypes = ["int", "double", "float", "long", "short"];
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "alignas", "alignof", "and", "and_eq", "asm", "auto", "bitand", "bitor", "break", "case", "catch",
        "char8_t", "char16_t", "char32_t", "class", "compl", "concept", "const", "const_cast", "consteval",
        "constexpr", "constinit", "continue", "co_await", "co_return", "co_yield", "decltype", "default",
        "delete", "do", "dynamic_cast", "else", "enum", "explicit", "export", "extern", "false", "for",
        "friend", "goto", "if", "inline", "mutable", "namespace", "new", "noexcept", "not", "not_eq",
        "nullptr", "operator", "or", "or_eq", "private", "protected", "public", "register",
        "reinterpret_cast", "requires", "return", "signed", "sizeof", "static", "static_assert",
        "static_cast", "struct", "switch", "template", "this", "thread_local", "throw", "true", "try",
        "typedef", "typeid", "typename", "union", "unsigned", "using", "virtual", "void", "volatile",
        "wchar_t", "while", "xor", "xor_eq"
    };

    private sealed class Binding(string name, string type, bool isConst, Value? initializer)
    {
        public string Name { get; } = name;
        public string Type { get; } = type;
        public bool IsConst { get; } = isConst;
        public int? InitialNumber { get; } = initializer?.Number;
        public bool UnknownInitialization { get; } = initializer is { Number: null };
        public Value? Current { get; set; } = initializer;

    }

    private enum DimensionOrigin { None, Length, Width }

    private sealed record Value(
        int? Number, Binding? Reference = null, bool RectangleProduct = false,
        bool WrongDimensionType = false, bool UnmodeledProductFlow = false,
        DimensionOrigin Origin = DimensionOrigin.None);
    private readonly List<Dictionary<string, Binding>> _scopes = [];
    private readonly List<(Value Value, int Offset)> _outputs = [];
    private int _position;
    private int _depth;
    private bool _usingStd;
    private bool _usingCout;
    private bool _returned;
    private Token Current => tokens[_position];

    public Result Analyze()
    {
        var hasIostream = false;
        while (Current.Kind == TokenKind.Include)
        {
            hasIostream |= Current.Text == "<iostream>";
            _position++;
        }
        if (Take("using"))
        {
            _usingStd = Take("namespace");
            Expect("std");
            if (!_usingStd)
            {
                Expect("::");
                Expect("cout");
                _usingCout = true;
            }
            Expect(";");
        }
        Expect("int");
        Expect("main");
        Expect("(");
        Expect(")");
        ReadBlock();
        if (Current.Kind != TokenKind.End)
        {
            throw Error("Only a single main definition is supported.");
        }
        if (!hasIostream)
        {
            throw Error("The supported program requires an iostream include.");
        }
        if (_outputs.Count != 1)
        {
            return new(CodingChallengeAdvisoryVerdict.Rejected, "Print the calculated area once without extra text.");
        }
        var (value, offset) = _outputs[0];
        if (value.Reference is { Name: "area", Type: "int" } && !value.WrongDimensionType &&
            (value.Number is null || (value.Number == 24 && value.UnmodeledProductFlow)))
        {
            return new(CodingChallengeAdvisoryVerdict.Inconclusive, "The printed area depends on arithmetic or conversions outside the supported subset.", offset);
        }
        if (value.Reference is not { Name: "area", Type: "int" } ||
            !value.RectangleProduct || value.Number != 24)
        {
            return new(CodingChallengeAdvisoryVerdict.Rejected,
                "Print the int area whose value comes from multiplying int length initialized to 6 by int width initialized to 4.",
                offset);
        }
        return new(CodingChallengeAdvisoryVerdict.Accepted, "The printed area has the required scoped value and multiplication provenance.", offset);
    }

    private void ReadBlock()
    {
        Enter();
        Expect("{");
        _scopes.Add(new(StringComparer.Ordinal));
        while (!Take("}"))
        {
            if (_returned)
            {
                throw Error("Statements after return are outside the supported subset.");
            }
            ReadStatement();
        }
        _scopes.RemoveAt(_scopes.Count - 1);
        _depth--;
    }

    private void ReadStatement()
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Current.Text == "{")
        {
            ReadBlock();
        }
        else if (Take(";"))
        {
            return;
        }
        else if (Take("return"))
        {
            Expect("0");
            Expect(";");
            _returned = true;
        }
        else if (Take("const"))
        {
            Expect("int");
            ReadDeclarations("int", isConst: true);
        }
        else if (NumericTypes.Contains(Current.Text))
        {
            ReadDeclarations(tokens[_position++].Text);
        }
        else if (Current.Text is "std" or "cout")
        {
            ReadOutput();
        }
        else
        {
            var name = ReadIdentifier();
            var target = Resolve(name);
            if (target.IsConst)
            {
                throw new UnsupportedSyntax("Assignment to a const binding.", name.Offset);
            }
            Expect("=");
            target.Current = StoreValue(target.Type, ReadExpression());

            Expect(";");
        }
    }

    private void ReadDeclarations(string type, bool isConst = false)
    {
        do
        {
            var name = ReadIdentifier();
            var scope = _scopes[^1];
            // The declaration starts hiding outer bindings before its initializer.
            if (!scope.TryAdd(name.Text, new Binding(name.Text, type, isConst, null)))
            {
                throw new UnsupportedSyntax("Redeclaration in the same scope.", name.Offset);
            }
            var initializer = ReadInitializer(type);
            if (isConst && initializer is null)
            {
                throw new UnsupportedSyntax("A const int requires an initializer.", name.Offset);
            }
            scope[name.Text] = new Binding(name.Text, type, isConst, initializer);
        } while (Take(","));
        Expect(";");
    }

    private Value? ReadInitializer(string type)
    {
        var copyInitialization = Take("=");
        if (type == "int" && Take("{"))
        {
            var value = ReadExpression();
            Expect("}");
            return StoreValue(type, value);
        }
        if (type == "int" && !copyInitialization && Take("("))
        {
            var value = ReadExpression();
            Expect(")");
            return StoreValue(type, value);
        }
        return copyInitialization ? StoreValue(type, ReadExpression()) : null;
    }

    private static Value StoreValue(string type, Value value)
    {
        // Copy the value as it is now. A later write or shadow declaration cannot change it.
        // Only int-to-int transfers are modeled for the required product.
        return value with
        {
            Reference = null,
            RectangleProduct = type == "int" && value.RectangleProduct,
            Origin = type == "int" ? value.Origin : DimensionOrigin.None
        };
    }

    private void ReadOutput()
    {
        var offset = Current.Offset;
        ReadStreamName("cout");
        Expect("<<");
        ReadOutputValue(offset);
        while (Take("<<"))
        {
            if (Current.Text is "std" or "endl")
            {
                ReadStreamName("endl");
            }
            else if (Current.Kind == TokenKind.Literal && Current.Text is "'\\n'" or "\"\\n\"")
            {
                _position++;
            }
            else
            {
                ReadOutputValue(Current.Offset);
            }
        }
        Expect(";");
    }

    private void ReadOutputValue(int offset)
    {
        if (Current.Kind == TokenKind.Literal && Current.Text == "\"\"" &&
            tokens[_position + 1].Text is "<<" or ";")
        {
            _position++;
            return;
        }
        _outputs.Add((ReadExpression(), offset));
    }

    private void ReadStreamName(string name)
    {
        if (Take("std"))
        {
            Expect("::");
        }
        else if (!_usingStd && !(name == "cout" && _usingCout))
        {
            throw Error("Use a std-qualified stream name or using namespace std.");
        }
        Expect(name);
    }

    private Value ReadExpression()
    {
        Enter();
        var value = ReadProduct();
        while (Current.Text is "+" or "-")
        {
            var op = tokens[_position++].Text;
            var right = ReadProduct();
            var preservesProduct = (value.RectangleProduct && right.Number == 0)
                || (op == "+" && right.RectangleProduct && value.Number == 0);
            value = new(op == "+" ? checked(value.Number + right.Number) : checked(value.Number - right.Number),
                RectangleProduct: preservesProduct,
                UnmodeledProductFlow: !preservesProduct &&
                    !(op == "-" && value.RectangleProduct && right.RectangleProduct) &&
                    HasProductFlow(value, right));
        }
        _depth--;
        return value;
    }

    private Value ReadProduct()
    {
        var value = ReadOperand();
        while (Take("*"))
        {
            var right = ReadOperand();
            if (IsUnknownDimension(value) || IsUnknownDimension(right))
            {
                throw Error("A dimension initializer uses an unsupported value or conversion.");
            }
            var correctOperands = (value.Origin, right.Origin) is
                (DimensionOrigin.Length, DimensionOrigin.Width) or (DimensionOrigin.Width, DimensionOrigin.Length);
            var preservesProduct = (value.RectangleProduct && right.Number == 1)
                || (right.RectangleProduct && value.Number == 1);
            var wrongDimensionType = value.Reference is { Name: "length" } length
                && right.Reference is { Name: "width" } width && (length.Type != "int" || width.Type != "int")
                || value.Reference is { Name: "width" } reversedWidth
                && right.Reference is { Name: "length" } reversedLength
                && (reversedWidth.Type != "int" || reversedLength.Type != "int");
            value = new(checked(value.Number * right.Number),
                RectangleProduct: correctOperands || preservesProduct, WrongDimensionType: wrongDimensionType,
                UnmodeledProductFlow: !correctOperands && !preservesProduct &&
                    value.Number != 0 && right.Number != 0 && HasProductFlow(value, right));
        }
        return value;
    }

    private static bool HasProductFlow(Value left, Value right) =>
        left.RectangleProduct || right.RectangleProduct || left.UnmodeledProductFlow || right.UnmodeledProductFlow;

    private static bool IsUnknownDimension(Value operand) =>
        operand.Reference is { Type: "int", UnknownInitialization: true, Name: "length" or "width" };

    private static DimensionOrigin ReadOrigin(Binding binding, Value stored)
    {
        // A qualifying read starts provenance. A copy keeps the provenance it already has,
        // even if the original binding is assigned again or goes out of scope.
        if (binding.Type != "int")
        {
            return DimensionOrigin.None;
        }
        return (binding.Name, binding.InitialNumber, stored.Number) switch
        {
            ("length", 6, 6) => DimensionOrigin.Length,
            ("width", 4, 4) => DimensionOrigin.Width,
            _ => stored.Origin
        };
    }

    private Value ReadOperand()
    {
        if (Take("("))
        {
            var value = ReadExpression();
            Expect(")");
            return value;
        }
        if (Current.Kind == TokenKind.Literal)
        {
            _position++;
            return new(null);
        }
        if (Current.Kind == TokenKind.Number)
        {
            var number = Current;
            if (number.Text.Length > 1 && number.Text.StartsWith('0') ||
                !int.TryParse(number.Text, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var value))
            {
                throw Error("Only plain decimal integer literals are supported.");
            }
            _position++;
            return new(value);
        }

        var name = ReadIdentifier();
        var binding = Resolve(name);
        if (binding.Current is not { } stored)
        {
            throw new UnsupportedSyntax("Read of an uninitialized variable.", name.Offset);
        }

        return new(binding.Type == "int" ? stored.Number : null,
            Reference: binding, RectangleProduct: stored.RectangleProduct, WrongDimensionType: stored.WrongDimensionType,
            UnmodeledProductFlow: stored.UnmodeledProductFlow, Origin: ReadOrigin(binding, stored));
    }

    private Token ReadIdentifier()
    {
        if (Current.Kind != TokenKind.Word || NumericTypes.Contains(Current.Text) || Reserved.Contains(Current.Text)
            || Current.Text is "std" or "cout" or "endl" or "main")
        {
            throw Error("Expected a supported local variable name or statement.");
        }
        return tokens[_position++];
    }

    private Binding Resolve(Token name)
    {
        for (var index = _scopes.Count - 1; index >= 0; index--)
        {
            if (_scopes[index].TryGetValue(name.Text, out var binding))
            {
                return binding;
            }
        }
        throw new UnsupportedSyntax("Unresolved local variable.", name.Offset);
    }

    private void Enter()
    {
        if (++_depth > MaxDepth)
        {
            throw Error("Syntax nesting exceeds the analysis limit.");
        }
    }

    private bool Take(string text)
    {
        if (Current.Text != text)
        {
            return false;
        }
        _position++;
        return true;
    }

    private void Expect(string text)
    {
        if (!Take(text))
        {
            throw Error($"Expected '{text}' in the supported subset.");
        }
    }

    private UnsupportedSyntax Error(string reason) => new(reason, Current.Offset);
}
