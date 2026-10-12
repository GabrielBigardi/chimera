using System.Globalization;
using System.Text;

namespace Chimera.Compiler;

public enum TokenKind
{
    Identifier, Integer, String, LeftParen, RightParen, LeftBrace, RightBrace,
    Colon, Minus, Symbol, Newline, Semicolon, End
}

public sealed record Token(TokenKind Kind, string Text, SourceSpan Span, string? Value = null);
public abstract record Literal;
public sealed record TextLiteral(string Value) : Literal;
public sealed record IntegerLiteral(long Value) : Literal;
public sealed record BooleanLiteral(bool Value) : Literal;
public abstract record Statement;
public sealed record PrintStatement(Literal Value, bool ToStandardError) : Statement;
public sealed record PanicStatement(string Message) : Statement;
public sealed record CompilationUnit(IReadOnlyList<Statement> Statements, long ExitCode);

public sealed class Lexer(SourceText source)
{
    private int position;
    private string Text => source.Text;

    public IReadOnlyList<Token> Lex()
    {
        var tokens = new List<Token>();
        while (position < Text.Length)
        {
            var start = position;
            var current = Text[position];
            if (current is ' ' or '\t' or '\r')
            {
                position++;
                continue;
            }
            if (Text.AsSpan(position).StartsWith("//"))
            {
                while (position < Text.Length && Text[position] != '\n')
                {
                    position++;
                }
                continue;
            }
            if (Text.AsSpan(position).StartsWith("/*"))
            {
                ReadComment();
                continue;
            }
            if (char.IsAsciiLetter(current) || current == '_')
            {
                while (position < Text.Length &&
                    (char.IsAsciiLetterOrDigit(Text[position]) || Text[position] == '_'))
                {
                    position++;
                }
                tokens.Add(new(TokenKind.Identifier, Text[start..position], new(start, position - start)));
                continue;
            }
            if (char.IsAsciiDigit(current))
            {
                while (position < Text.Length &&
                    (char.IsAsciiLetterOrDigit(Text[position]) || Text[position] == '_'))
                {
                    position++;
                }
                tokens.Add(new(TokenKind.Integer, Text[start..position], new(start, position - start)));
                continue;
            }
            if (current == '"')
            {
                tokens.Add(ReadString());
                continue;
            }
            var kind = current switch
            {
                '(' => TokenKind.LeftParen, ')' => TokenKind.RightParen,
                '{' => TokenKind.LeftBrace, '}' => TokenKind.RightBrace,
                ':' => TokenKind.Colon, '-' => TokenKind.Minus,
                '\n' => TokenKind.Newline, ';' => TokenKind.Semicolon,
                '=' or '+' or '*' or '/' or '%' or '&' or '|' or '^' or '~' or '<' or '>' or
                    '!' or '?' or '[' or ']' or ',' or '.' or '@' => TokenKind.Symbol,
                _ => throw Error("CHI0099", start, 1, $"unexpected character `{current}`",
                    "use the syntax described in chimera-spec.md")
            };
            position++;
            tokens.Add(new(kind, Text[start..position], new(start, 1)));
        }
        tokens.Add(new(TokenKind.End, "", new(position, 0)));
        return tokens;
    }

    private void ReadComment()
    {
        var start = position;
        position += 2;
        var depth = 1;
        while (position < Text.Length && depth > 0)
        {
            if (Text.AsSpan(position).StartsWith("/*"))
            {
                depth++;
                position += 2;
            }
            else if (Text.AsSpan(position).StartsWith("*/"))
            {
                depth--;
                position += 2;
            }
            else
            {
                position++;
            }
        }
        if (depth != 0)
        {
            throw Error("CHI0099", start, 2, "block comment isn't closed", "add `*/` to close the comment");
        }
    }

    private Token ReadString()
    {
        var start = position++;
        if (Text.AsSpan(start).StartsWith("\"\"\""))
        {
            throw Error("CHI0098", start, 3, "raw strings aren't implemented in M0",
                "use a regular string until the full lexer is implemented in M1");
        }
        var value = new StringBuilder();
        while (position < Text.Length && Text[position] != '"')
        {
            var current = Text[position++];
            if (current is '\n' or '\r')
            {
                throw Error("CHI0099", start, 1, "a regular string can't contain a line break",
                    "use `\\n` for a line break");
            }
            if (current is '{' or '}')
            {
                throw Error("CHI0098", position - 1, 1, "string interpolation isn't implemented in M0",
                    "escape literal braces with `\\{` and `\\}`; interpolation will be added later");
            }
            if (current != '\\')
            {
                value.Append(current);
                continue;
            }
            if (position == Text.Length)
            {
                break;
            }
            var escaped = Text[position++];
            if (escaped == 'u')
            {
                value.Append(ReadUnicodeEscape());
                continue;
            }
            value.Append(escaped switch
            {
                '\\' => '\\', '"' => '"', '{' => '{', '}' => '}',
                'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0',
                _ => throw Error("CHI0099", position - 2, 2, "unknown string escape",
                    "use an escape listed in section 3.6 of chimera-spec.md")
            });
        }
        if (position >= Text.Length || Text[position] != '"')
        {
            throw Error("CHI0099", start, 1, "string isn't closed", "add a closing double quote");
        }
        position++;
        return new(TokenKind.String, Text[start..position], new(start, position - start), value.ToString());
    }

    private string ReadUnicodeEscape()
    {
        var start = position - 2;
        if (position >= Text.Length || Text[position++] != '{')
        {
            throw Error("CHI0099", start, 2, "invalid Unicode escape", "write `\\u{1F600}` with a Unicode scalar value");
        }
        var digitsStart = position;
        while (position < Text.Length && char.IsAsciiHexDigit(Text[position]))
        {
            position++;
        }
        var digits = Text[digitsStart..position];
        if (digits.Length is < 1 or > 6 || position >= Text.Length || Text[position++] != '}' ||
            !int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var codePoint) ||
            !Rune.IsValid(codePoint))
        {
            throw Error("CHI0099", start, Math.Max(2, position - start), "invalid Unicode scalar value",
                "use 1 to 6 hex digits representing a Unicode scalar value");
        }
        return new Rune(codePoint).ToString();
    }

    private static CompilationException Error(string code, int start, int length, string message, string help) =>
        new(new(code, new(start, length), message, help));
}

// M0 deliberately parses only the native smoke-test subset. Unsupported features
// fail explicitly instead of being given provisional language semantics.
public sealed class Parser(SourceText source)
{
    private readonly IReadOnlyList<Token> tokens = new Lexer(source).Lex();
    private int position;
    private Token Current => tokens[position];

    public CompilationUnit Parse()
    {
        SkipLines();
        RejectForeignKeyword();
        if (Current.Kind == TokenKind.End)
        {
            throw Error("CHI0008", Current.Span, "an executable needs one `main` function",
                "add `function main()` with a body");
        }
        if (Current.Text != "function")
        {
            if (Current.Text is "var" or "mut" or "struct" or "enum" or "class" or "interface" or "import" or "test" or "export")
            {
                throw Unsupported(Current, "this declaration");
            }
            var start = Current.Span.Start;
            var end = source.Text.IndexOf('\n', start);
            throw Error("CHI0006", new(start, (end < 0 ? source.Text.Length : end) - start),
                "code can't run outside a function",
                "move this line into `main`; nothing runs before `main` starts");
        }
        position++;
        var name = Expect(TokenKind.Identifier);
        if (name.Text != "main")
        {
            throw Unsupported(name, "functions other than `main`");
        }
        Expect(TokenKind.LeftParen);
        SkipLines();
        Expect(TokenKind.RightParen);
        var returnsInt = false;
        if (Current.Kind == TokenKind.Colon)
        {
            position++;
            var returnType = Expect(TokenKind.Identifier);
            returnsInt = returnType.Text is "int" or "i64";
            if (!returnsInt && returnType.Text != "void")
            {
                throw Unsupported(returnType, "this return type for `main`");
            }
        }
        SkipLines();
        RejectForeignKeyword();
        Expect(TokenKind.LeftBrace);
        SkipLines();
        var statements = new List<Statement>();
        long exitCode = 0;
        var terminated = false;
        while (Current.Kind != TokenKind.RightBrace)
        {
            RejectForeignKeyword();
            if (terminated)
            {
                throw Unsupported(Current, "statements after `return` or `panic`");
            }
            if (Current.Text == "return")
            {
                position++;
                if (returnsInt)
                {
                    exitCode = ParseInteger();
                }
                terminated = true;
            }
            else if (Current.Text is "print" or "printError" or "panic")
            {
                var call = Current.Text;
                position++;
                Expect(TokenKind.LeftParen);
                SkipLines();
                var literal = ParseLiteral();
                SkipLines();
                Expect(TokenKind.RightParen);
                if (call == "panic")
                {
                    if (literal is not TextLiteral text)
                    {
                        throw Error("CHI0099", Current.Span, "`panic` needs a string", "pass a string message to `panic`");
                    }
                    statements.Add(new PanicStatement(text.Value));
                    terminated = true;
                }
                else
                {
                    statements.Add(new PrintStatement(literal, call == "printError"));
                }
            }
            else
            {
                throw Unsupported(Current, "this statement");
            }
            if (Current.Kind is not (TokenKind.Newline or TokenKind.Semicolon or TokenKind.RightBrace))
            {
                throw Error("CHI0099", Current.Span, "expected the end of a statement",
                    "put the next statement on a new line, or separate it with `;`");
            }
            SkipLines();
        }
        if (returnsInt && !terminated)
        {
            throw Error("CHI0023", name.Span, "`main` can end without returning an `int`",
                "add `return 0` or another exit code");
        }
        position++;
        SkipLines();
        if (Current.Text == "function" && tokens.ElementAtOrDefault(position + 1)?.Text == "main")
        {
            throw Error("CHI0008", tokens[position + 1].Span, "an executable can't have two `main` functions",
                "keep exactly one `main` function");
        }
        if (Current.Kind != TokenKind.End)
        {
            throw Unsupported(Current, "additional declarations");
        }
        return new(statements, exitCode);
    }

    private Literal ParseLiteral()
    {
        if (Current.Kind == TokenKind.String)
        {
            return new TextLiteral(tokens[position++].Value!);
        }
        if (Current.Text is "true" or "false")
        {
            return new BooleanLiteral(tokens[position++].Text == "true");
        }
        if (Current.Kind is TokenKind.Integer or TokenKind.Minus)
        {
            return new IntegerLiteral(ParseInteger());
        }
        throw Unsupported(Current, "non-literal arguments");
    }

    private long ParseInteger()
    {
        var negative = Current.Kind == TokenKind.Minus;
        if (negative)
        {
            position++;
        }
        var token = Expect(TokenKind.Integer);
        var digits = token.Text;
        var radix = 10;
        if (digits.StartsWith("0x", StringComparison.Ordinal)) { radix = 16; digits = digits[2..]; }
        else if (digits.StartsWith("0b", StringComparison.Ordinal)) { radix = 2; digits = digits[2..]; }
        else if (digits.StartsWith("0o", StringComparison.Ordinal)) { radix = 8; digits = digits[2..]; }
        ulong magnitude = 0;
        try
        {
            if (digits.Length == 0 || digits[0] == '_' || digits[^1] == '_' || digits.Contains("__", StringComparison.Ordinal))
            {
                throw new FormatException();
            }
            foreach (var digit in digits.Where(c => c != '_'))
            {
                var value = digit is >= '0' and <= '9' ? digit - '0' :
                    digit is >= 'a' and <= 'f' ? digit - 'a' + 10 :
                    digit is >= 'A' and <= 'F' ? digit - 'A' + 10 : -1;
                if (value < 0 || value >= radix) { throw new FormatException(); }
                magnitude = checked(magnitude * (ulong)radix + (ulong)value);
            }
            if (magnitude > (negative ? 1UL << 63 : long.MaxValue)) { throw new OverflowException(); }
        }
        catch (Exception error) when (error is FormatException or OverflowException)
        {
            throw Error("CHI0099", token.Span, "integer literal is invalid or doesn't fit `int`",
                "use valid digits with separators between them and a value in the signed 64-bit range");
        }
        return negative ? unchecked(-(long)magnitude) : (long)magnitude;
    }

    private Token Expect(TokenKind kind)
    {
        if (Current.Kind != kind)
        {
            throw Error("CHI0099", Current.Span, $"expected {kind}, found `{Current.Text}`",
                "check the function and statement syntax in chimera-spec.md");
        }
        return tokens[position++];
    }

    private void SkipLines()
    {
        while (Current.Kind is TokenKind.Newline or TokenKind.Semicolon)
        {
            position++;
        }
    }

    private void RejectForeignKeyword()
    {
        var (code, message, help) = Current.Text switch
        {
            "let" or "const" => ("CHI0004", $"Chimera doesn't use `{Current.Text}`",
                "use `var` for a value that doesn't change, or `mut var` for one that does"),
            "func" or "fn" or "def" => ("CHI0005", $"Chimera uses `function`, not `{Current.Text}`",
                "write `function main()` with a body"),
            "new" => ("CHI0039", "Chimera doesn't use `new`", "use a constructor call or an object literal"),
            "throws" or "try" => ("CHI0040", "errors are inferred and `try` is only a block",
                "use `or ErrorType` for a contract and a `try` block to handle errors"),
            _ => ("", "", "")
        };
        if (code.Length != 0)
        {
            throw Error(code, Current.Span, message, help);
        }
    }

    private static CompilationException Unsupported(Token token, string feature) =>
        Error("CHI0098", token.Span, $"{feature} aren't implemented in the M0 compiler",
            "M0 supports a single `main`, literal print/printError/panic calls and a literal exit code; see README.md");

    private static CompilationException Error(string code, SourceSpan span, string message, string help) =>
        new(new(code, span, message, help));
}
