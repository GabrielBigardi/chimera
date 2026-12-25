using System.Globalization;
using System.Text;

namespace Chimera.Compiler;

public sealed class Lexer(SourceText source)
{
    private int position;
    private int nesting;
    private string Text => source.Text;
    private static readonly string[] Operators =
    [
        "===", "!==", "<<=", ">>=", "??=", "..<", "..=", ":=", "=>", "&+", "&-", "&*",
        "==", "!=", "<=", ">=", "&&", "||", "??", "?.", "<<", ">>", "+=", "-=", "*=",
        "/=", "%=", "&=", "|=", "^=", ".."
    ];

    // With `recover`, a lexical error is recorded in `Errors` and the rest of its line is
    // skipped; without it, the first error is thrown.
    public List<Diagnostic> Errors { get; } = [];

    public IReadOnlyList<Token> Lex(bool recover = false)
    {
        var result = new List<Token>();
        while (position < Text.Length)
        {
            var start = position;
            var depth = nesting;
            try
            {
                var token = ReadToken();
                if (token is not null) { result.Add(token); }
            }
            catch (CompilationException error) when (recover)
            {
                Errors.Add(error.Diagnostic);
                nesting = depth;
                var lineEnd = Text.IndexOf('\n', start);
                position = Math.Max(position, lineEnd < 0 ? Text.Length : Math.Max(lineEnd, start + 1));
            }
        }
        result.Add(new(TokenKind.End, "", new(position, 0)));
        return result;
    }

    private Token? ReadToken()
    {
        var start = position;
        var current = Text[position];
        if (current is ' ' or '\t' or '\r') { position++; return null; }
        if (Text.AsSpan(position).StartsWith("//"))
        {
            while (position < Text.Length && Text[position] != '\n') { position++; }
            return null;
        }
        if (Text.AsSpan(position).StartsWith("/*")) { ReadComment(); return null; }
        if (char.IsAsciiLetter(current) || current == '_')
        {
            while (position < Text.Length && (char.IsAsciiLetterOrDigit(Text[position]) || Text[position] == '_')) { position++; }
            return new(TokenKind.Identifier, Text[start..position], new(start, position - start));
        }
        if (char.IsAsciiDigit(current))
        {
            var prefixed = Text.AsSpan(position).StartsWith("0x") || Text.AsSpan(position).StartsWith("0b") || Text.AsSpan(position).StartsWith("0o");
            if (prefixed)
            {
                while (position < Text.Length && (char.IsAsciiLetterOrDigit(Text[position]) || Text[position] == '_')) { position++; }
                return new(TokenKind.Integer, Text[start..position], new(start, position - start));
            }
            while (position < Text.Length && (char.IsAsciiDigit(Text[position]) || Text[position] == '_')) { position++; }
            var isFloat = false;
            if (position < Text.Length && Text[position] == '.' && position + 1 < Text.Length && char.IsAsciiDigit(Text[position + 1]))
            {
                isFloat = true;
                position++;
                while (position < Text.Length && (char.IsAsciiDigit(Text[position]) || Text[position] == '_')) { position++; }
            }
            if (position < Text.Length && Text[position] is 'e' or 'E')
            {
                isFloat = true;
                position++;
                if (position < Text.Length && Text[position] is '+' or '-') { position++; }
                while (position < Text.Length && (char.IsAsciiLetterOrDigit(Text[position]) || Text[position] == '_')) { position++; }
            }
            while (position < Text.Length && (char.IsAsciiLetterOrDigit(Text[position]) || Text[position] == '_')) { position++; }
            return new(isFloat ? TokenKind.Float : TokenKind.Integer, Text[start..position], new(start, position - start));
        }
        if (current == '"') { return Text.AsSpan(position).StartsWith("\"\"\"") ? ReadRawString() : ReadString(false); }
        if (current == '\'') { return ReadString(true); }
        foreach (var op in Operators)
        {
            if (!Text.AsSpan(position).StartsWith(op, StringComparison.Ordinal)) { continue; }
            position += op.Length;
            return new(TokenKind.Symbol, op, new(start, op.Length));
        }
        var kind = current switch
        {
            '(' => TokenKind.LeftParen, ')' => TokenKind.RightParen,
            '{' => TokenKind.LeftBrace, '}' => TokenKind.RightBrace,
            ':' => TokenKind.Colon, '-' => TokenKind.Minus,
            '\n' => TokenKind.Newline, ';' => TokenKind.Semicolon,
            '=' or '+' or '*' or '/' or '%' or '&' or '|' or '^' or '~' or '<' or '>' or
                '!' or '?' or '[' or ']' or ',' or '.' or '@' => TokenKind.Symbol,
            _ => throw Error(start, CharacterLength(start), $"unexpected character \u0060{Text.Substring(start, CharacterLength(start))}\u0060", "use the syntax described in chimera-spec.md")
        };
        position++;
        return new(kind, Text[start..position], new(start, 1));
    }

    private void ReadComment()
    {
        var start = position;
        position += 2;
        var depth = 1;
        while (position < Text.Length && depth > 0)
        {
            if (Text.AsSpan(position).StartsWith("/*")) { depth++; position += 2; }
            else if (Text.AsSpan(position).StartsWith("*/")) { depth--; position += 2; }
            else { position++; }
        }
        if (depth != 0) { throw Error(start, 2, "block comment isn't closed", "add \u0060*/\u0060 to close the comment"); }
    }

    private Token ReadString(bool character)
    {
        if (++nesting > 256) { throw Error(position, 1, "string nesting is too deep", "split the expression into smaller expressions"); }
        var start = position++;
        var quote = character ? '\'' : '"';
        var textStart = position;
        var value = new StringBuilder();
        var pieces = new List<StringPiece>();
        while (position < Text.Length && Text[position] != quote)
        {
            var current = Text[position++];
            if (current is '\n' or '\r') { throw Error(start, 1, "a regular string can't contain a line break", "use \u0060\\n\u0060 or a raw string"); }
            if (!character && current == '{')
            {
                pieces.Add(new(value.ToString(), null, new(textStart, position - 1 - textStart)));
                value.Clear();
                var expressionStart = position;
                var tokens = new List<Token>();
                var depth = 1;
                while (position < Text.Length && depth > 0)
                {
                    var token = ReadToken();
                    if (token is null) { continue; }
                    if (token.Text == "{") { depth++; }
                    if (token.Text == "}" && --depth == 0) { break; }
                    tokens.Add(token);
                }
                if (depth != 0) { throw Error(expressionStart - 1, 1, "interpolation isn't closed", "add \u0060}\u0060 to close the expression"); }
                tokens.Add(new(TokenKind.End, "", new(position - 1, 0)));
                pieces.Add(new(null, tokens, new(expressionStart, position - 1 - expressionStart)));
                textStart = position;
                continue;
            }
            if (!character && current == '}') { throw Error(position - 1, 1, "a literal closing brace must be escaped", "write \u0060\\}\u0060"); }
            if (current != '\\') { value.Append(current); continue; }
            if (position >= Text.Length) { break; }
            var escaped = Text[position++];
            if (escaped == 'u') { value.Append(ReadUnicodeEscape()); continue; }
            value.Append(escaped switch
            {
                '\\' => '\\', '"' => '"', '\'' => '\'', '{' => '{', '}' => '}',
                'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0',
                _ => throw Error(position - 2, 1 + CharacterLength(position - 1), "unknown string escape", "use an escape listed in section 3.6 of chimera-spec.md")
            });
        }
        if (position >= Text.Length || Text[position] != quote) { throw Error(start, 1, character ? "character isn't closed" : "string isn't closed", "add the closing quote"); }
        position++;
        nesting--;
        if (character && (value.ToString().EnumerateRunes().Count() != 1 || !Rune.TryGetRuneAt(value.ToString(), 0, out _)))
        {
            throw Error(start, position - start, "a character must contain one Unicode scalar value", "use a string for more than one character");
        }
        if (pieces.Count > 0) { pieces.Add(new(value.ToString(), null, new(textStart, position - 1 - textStart))); }
        return new(character ? TokenKind.Character : TokenKind.String, Text[start..position], new(start, position - start),
            value.ToString(), pieces.Count == 0 ? null : pieces);
    }

    // `"""` and three or more quotes start a raw string: on one line, the content runs to the same
    // number of quotes; otherwise the content starts on the next line and ends at a line that starts
    // with the quotes (3.6). Raw strings have no escapes and no interpolation.
    private Token ReadRawString()
    {
        var start = position;
        while (position < Text.Length && Text[position] == '"') { position++; }
        var quotes = position - start;
        var delimiter = new string('"', quotes);
        if (position < Text.Length && Text[position] is not ('\n' or '\r'))
        {
            var contentStart = position;
            while (position < Text.Length && Text[position] is not ('\n' or '\r'))
            {
                if (Text[position] != '"') { position++; continue; }
                var run = position;
                while (position < Text.Length && Text[position] == '"') { position++; }
                // A longer run of quotes ends the string with its last ones, so the content can end in a quote.
                if (position - run >= quotes)
                {
                    return new(TokenKind.String, Text[start..position], new(start, position - start), Text[contentStart..(position - quotes)]);
                }
            }
            throw Error(start, quotes, "a one-line raw string must end on its line", $"close it with {quotes} quotes, or start the content on the next line");
        }
        if (position >= Text.Length || Text[position++] != '\n') { throw Error(start, quotes, "a raw string must start with a line break", "put its content on the next line"); }
        var firstLine = position;
        while (position < Text.Length)
        {
            var lineStart = position;
            var end = Text.IndexOf('\n', position);
            if (end < 0) { end = Text.Length; }
            var line = Text[lineStart..end];
            var trimmed = line.TrimStart(' ', '\t');
            if (trimmed.StartsWith(delimiter, StringComparison.Ordinal))
            {
                var indent = line[..(line.Length - trimmed.Length)];
                var raw = Text[firstLine..lineStart];
                if (raw.EndsWith('\n')) { raw = raw[..^1]; }
                var lines = raw.Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(lines[i])) { lines[i] = ""; }
                    else if (lines[i].StartsWith(indent, StringComparison.Ordinal)) { lines[i] = lines[i][indent.Length..]; }
                    else { throw Error(firstLine, 1, "raw string content has less indentation than its closing delimiter", "align the content with the closing delimiter"); }
                }
                position = lineStart + indent.Length + quotes;
                return new(TokenKind.String, Text[start..position], new(start, position - start), string.Join('\n', lines));
            }
            position = end < Text.Length ? end + 1 : end;
        }
        throw Error(start, quotes, "raw string isn't closed", $"add {quotes} closing quotes on a line of their own");
    }

    private string ReadUnicodeEscape()
    {
        var start = position - 2;
        if (position >= Text.Length || Text[position++] != '{') { throw Error(start, 2, "invalid Unicode escape", "write \u0060\\u{1F600}\u0060"); }
        var digitsStart = position;
        while (position < Text.Length && char.IsAsciiHexDigit(Text[position])) { position++; }
        var digits = Text[digitsStart..position];
        if (digits.Length is < 1 or > 6 || position >= Text.Length || Text[position++] != '}' ||
            !int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var codePoint) || !Rune.IsValid(codePoint))
        {
            throw Error(start, Math.Max(2, position - start), "invalid Unicode scalar value", "use 1 to 6 hex digits representing a Unicode scalar value");
        }
        return new Rune(codePoint).ToString();
    }

    // How much of the text the character at `index` takes: two `char`s for an emoji, for example.
    private int CharacterLength(int index) => char.IsSurrogatePair(Text, index) ? 2 : 1;

    private CompilationException Error(int start, int length, string message, string help) =>
        new(new("CHI0099", new(start, length), message, help), source);
}
