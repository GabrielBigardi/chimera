using System.Text;

namespace Chimera.Compiler;

// `chi fmt` (22.4): one canonical style. Braces that open a scope go on their own lines, four
// spaces per level, no semicolons at line ends, one space around binary operators and after
// commas, one blank line between top-level declarations, imports first and sorted. Comments and
// raw strings are kept as written. The result must lex to the same tokens as the input, so
// formatting can never change what a program means.
public static class Formatter
{
    private enum Kind { Word, Number, Text, Comment, Symbol, Newline }
    private sealed record Piece(Kind Kind, string Text, bool SpaceBefore, bool Multiline = false);

    private static readonly HashSet<string> ControlKeywords = ["if", "for", "while", "switch", "catch", "lock"];
    private static readonly HashSet<string> BlockKeywords = ["else", "try", "finally", "do", "unsafe", "defer"];
    private static readonly HashSet<string> BinaryOperators =
    [
        "+", "-", "*", "/", "%", "&+", "&-", "&*", "&", "|", "^", "<<", ">>", "==", "!=", "===", "!==", "<=", ">=", "<", ">",
        "&&", "||", "??", "..<", "..=", "=", ":=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<=", ">>=", "??=", "=>"
    ];
    private static readonly string[] Operators =
    [
        "===", "!==", "<<=", ">>=", "??=", "..<", "..=", ":=", "=>", "&+", "&-", "&*", "==", "!=", "<=", ">=", "&&", "||",
        "??", "?.", "<<", ">>", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^="
    ];

    public static string Format(string path, string text)
    {
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\t", "    ", StringComparison.Ordinal);
        // Only valid source is formatted; syntax errors are reported as diagnostics.
        var parsed = new Parser(new SourceText(path, text)).ParseModule(Path.GetFileNameWithoutExtension(path));
        if (parsed.Errors.Count > 0) { throw new CompilationException(parsed.Errors[0], parsed.Source) { Errors = parsed.Errors.Select(error => new DiagnosticWithSource(error, parsed.Source)).ToArray() }; }
        var pieces = Scan(text);
        var formatted = Layout(pieces);
        // Wrapping long lines decides only where lines break; laying the result out again gives the
        // new lines their canonical indentation, which can make another line too long.
        for (var round = 0; round < 3; round++)
        {
            var wrapped = Wrap(formatted);
            if (wrapped == formatted) { break; }
            var relaid = Layout(Scan(wrapped));
            if (relaid == formatted || new Parser(new SourceText(path, relaid)).ParseModule(Path.GetFileNameWithoutExtension(path)).Errors.Count > 0) { break; }
            formatted = relaid;
        }
        Verify(path, text, formatted);
        return formatted;
    }

    private const int LineLimit = 100;

    // A code line longer than 100 characters puts the items of its outermost bracketed list
    // with commas on lines of their own, each with a trailing comma, which formatting keeps.
    // Lines in comments and raw strings, and the text of strings, are never changed.
    private static string Wrap(string text)
    {
        var output = new List<string>();
        var raw = false;
        var commentDepth = 0;
        foreach (var line in text.Split('\n'))
        {
            var code = !raw && commentDepth == 0 && !line.Contains("\"\"\"", StringComparison.Ordinal) && !line.Contains("/*", StringComparison.Ordinal);
            for (var index = 0; index < line.Length; index++)
            {
                if (raw) { if (string.CompareOrdinal(line, index, "\"\"\"", 0, 3) == 0) { raw = false; index += 2; } continue; }
                if (commentDepth > 0)
                {
                    if (string.CompareOrdinal(line, index, "/*", 0, 2) == 0) { commentDepth++; index++; }
                    else if (string.CompareOrdinal(line, index, "*/", 0, 2) == 0) { commentDepth--; index++; }
                    continue;
                }
                if (string.CompareOrdinal(line, index, "//", 0, 2) == 0) { break; }
                if (string.CompareOrdinal(line, index, "/*", 0, 2) == 0) { commentDepth++; index++; }
                else if (string.CompareOrdinal(line, index, "\"\"\"", 0, 3) == 0) { raw = true; index += 2; }
                else if (line[index] is '"' or '\'') { index = SkipQuoted(line, index) - 1; }
            }
            if (code) { output.AddRange(WrapLine(line)); } else { output.Add(line); }
        }
        return string.Join('\n', output);
    }

    private static IEnumerable<string> WrapLine(string line)
    {
        if (line.Length <= LineLimit) { yield return line; yield break; }
        var indent = new string(' ', line.Length - line.TrimStart(' ').Length);
        var open = new Stack<(int Index, List<int> Commas)>();
        (int Open, int Close, List<int> Commas, int Depth)? best = null;
        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (string.CompareOrdinal(line, index, "//", 0, 2) == 0) { break; }
            if (character is '"' or '\'') { index = SkipQuoted(line, index) - 1; }
            // Canonical style spaces comparisons, so `<` right after a name opens type arguments,
            // whose commas don't separate items.
            else if (character == '<' && index > 0 && (char.IsLetterOrDigit(line[index - 1]) || line[index - 1] == '_')) { open.Push((-1, [])); }
            else if (character == '>' && open.Count > 0 && open.Peek().Index == -1 && line[index - 1] != ' ' && line[index - 1] != '=') { open.Pop(); }
            else if (character is '(' or '[') { open.Push((index, [])); }
            else if (character is ')' or ']' && open.Count > 0)
            {
                while (open.Count > 0 && open.Peek().Index == -1) { open.Pop(); }
                if (open.Count == 0) { continue; }
                var (start, commas) = open.Pop();
                var depth = open.Count(entry => entry.Index != -1);
                if (commas.Count > 0 && (best is null || depth < best.Value.Depth)) { best = (start, index, commas, depth); }
            }
            else if (character == ',' && open.Count > 0 && open.Peek().Index != -1) { open.Peek().Commas.Add(index); }
        }
        var continuation = indent + "    ";
        // A declaration's expression body moves to the next line after its `=>`, when the
        // declaration itself fits on its line.
        if (BodyArrow(line) is { } arrow && arrow + 3 <= LineLimit)
        {
            foreach (var wrapped in WrapLine(line[..(arrow + 3)].TrimEnd())) { yield return wrapped; }
            foreach (var wrapped in WrapLine(continuation + line[(arrow + 4)..].Trim())) { yield return wrapped; }
            yield break;
        }
        // A chain of `&&`, `||` or `??` breaks after its operators, packing as much as fits on each line.
        if (ChainBreaks(line) is { Count: > 0 } breaks)
        {
            var lines = new List<string>();
            var text = line[..breaks[0]].TrimEnd();
            for (var piece = 0; piece < breaks.Count; piece++)
            {
                var operand = line[breaks[piece]..(piece + 1 < breaks.Count ? breaks[piece + 1] : line.Length)].Trim();
                if (text.Length + 1 + operand.Length <= LineLimit) { text += " " + operand; continue; }
                lines.Add(text);
                text = continuation + operand;
            }
            lines.Add(text);
            if (lines.Count > 1)
            {
                foreach (var item in lines) { foreach (var wrapped in WrapLine(item)) { yield return wrapped; } }
                yield break;
            }
        }
        // A method chain puts each call after the first on a line of its own, starting with `.`.
        if (ChainedCalls(line) is { Count: > 0 } calls)
        {
            foreach (var wrapped in WrapLine(line[..calls[0]].TrimEnd())) { yield return wrapped; }
            for (var call = 0; call < calls.Count; call++)
            {
                var part = line[calls[call]..(call + 1 < calls.Count ? calls[call + 1] : line.Length)].Trim();
                foreach (var wrapped in WrapLine(continuation + part)) { yield return wrapped; }
            }
            yield break;
        }
        if (best is not { } list) { yield return line; yield break; }
        yield return line[..(list.Open + 1)].TrimEnd();
        var bounds = new[] { list.Open }.Concat(list.Commas).Append(list.Close).ToArray();
        for (var item = 0; item + 1 < bounds.Length; item++)
        {
            var text = line[(bounds[item] + 1)..bounds[item + 1]].Trim();
            if (text.Length == 0) { continue; }
            foreach (var wrapped in WrapLine(indent + "    " + text + ",")) { yield return wrapped; }
        }
        foreach (var wrapped in WrapLine(indent + line[list.Close..].TrimStart())) { yield return wrapped; }
    }

    // Each character of a line's code, outside strings and comments, with the number of brackets
    // around it and the index of the innermost one (-1 at the top).
    private static IEnumerable<(int Index, int Depth, int Owner)> Code(string line)
    {
        var open = new Stack<int>();
        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (string.CompareOrdinal(line, index, "//", 0, 2) == 0) { yield break; }
            if (character is '"' or '\'')
            {
                yield return (index, open.Count, open.Count > 0 ? open.Peek() : -1);
                index = SkipQuoted(line, index) - 1;
                continue;
            }
            if (character is ')' or ']' or '}' && open.Count > 0) { open.Pop(); }
            yield return (index, open.Count, open.Count > 0 ? open.Peek() : -1);
            if (character is '(' or '[' or '{') { open.Push(index); }
        }
    }

    // The `=>` of a function, method or property declared with an expression body, at the top
    // of the line. Switch arms, which also use `=>`, start with a pattern instead.
    private static int? BodyArrow(string line)
    {
        var trimmed = line.TrimStart();
        var declaration = trimmed.StartsWith("function ", StringComparison.Ordinal) || trimmed.StartsWith("export function ", StringComparison.Ordinal) ||
            trimmed.StartsWith("private ", StringComparison.Ordinal) || trimmed.StartsWith("static ", StringComparison.Ordinal) ||
            System.Text.RegularExpressions.Regex.IsMatch(trimmed, "^[a-z][A-Za-z0-9]*(\\(|: )");
        if (!declaration) { return null; }
        foreach (var (index, depth, _) in Code(line))
        {
            if (depth == 0 && string.CompareOrdinal(line, index, " => ", 0, 4) == 0) { return index; }
        }
        return null;
    }

    // Where a long line can break after `&&`, `||` or `??`: after the operators of a chain at the
    // top of the line, or in the condition of `if` or `while`. An operator inside an argument list
    // stays, since the list itself breaks between its items.
    private static List<int>? ChainBreaks(string line)
    {
        var trimmed = line.TrimStart();
        var condition = -1;
        foreach (var keyword in new[] { "if (", "else if (", "while (", "} while (" })
        {
            if (trimmed.StartsWith(keyword, StringComparison.Ordinal)) { condition = line.Length - trimmed.Length + keyword.Length - 1; break; }
        }
        var breaks = new List<int>();
        foreach (var (index, _, owner) in Code(line))
        {
            if (owner != -1 && owner != condition) { continue; }
            foreach (var op in new[] { " && ", " || ", " ?? " })
            {
                if (string.CompareOrdinal(line, index, op, 0, op.Length) == 0) { breaks.Add(index + op.Length - 1); break; }
            }
        }
        // The top level and a condition don't mix: a condition's chain is the one to break.
        if (condition != -1 && breaks.Count > 0)
        {
            var inside = Code(line).Where(item => item.Owner == condition).Select(item => item.Index).ToHashSet();
            breaks.RemoveAll(position => !inside.Contains(position - 3));
        }
        return breaks;
    }

    // The `.` of each call chained on another call's result, as in `items.map(f).filter(g)`, at the
    // top of the line. A module or type name before the first call isn't split off.
    private static List<int> ChainedCalls(string line)
    {
        var calls = new List<int>();
        foreach (var (index, depth, _) in Code(line))
        {
            if (depth == 0 && line[index] == '.' && index > 0 && line[index - 1] is ')' or ']' && index + 1 < line.Length && char.IsAsciiLetter(line[index + 1]))
            { calls.Add(index); }
        }
        return calls;
    }

    // The index after a string or character literal that starts at `start`, through any interpolations.
    private static int SkipQuoted(string line, int start)
    {
        var quote = line[start];
        for (var index = start + 1; index < line.Length; index++)
        {
            if (line[index] == '\\') { index++; continue; }
            if (line[index] == quote) { return index + 1; }
            if (quote == '"' && line[index] == '{')
            {
                var depth = 1;
                for (index++; index < line.Length && depth > 0; index++)
                {
                    if (line[index] is '"' or '\'') { index = SkipQuoted(line, index) - 1; }
                    else if (line[index] == '{') { depth++; }
                    else if (line[index] == '}') { depth--; }
                }
                index--;
            }
        }
        return line.Length;
    }

    // Formatting may only change layout: the real lexer must see the same tokens, apart from
    // line breaks, semicolons and trailing commas.
    private static void Verify(string path, string original, string formatted)
    {
        // Imports may be reordered: compare them as a sorted set, then the rest token by token.
        static IEnumerable<string> Significant(string path, string text)
        {
            var tokens = new Lexer(new SourceText(path, text)).Lex();
            var imports = new List<string>();
            var start = 0;
            while (true)
            {
                while (start < tokens.Count && tokens[start].Kind is TokenKind.Newline or TokenKind.Semicolon) { start++; }
                if (start >= tokens.Count || tokens[start].Text != "import") { break; }
                var end = start;
                while (end < tokens.Count && tokens[end].Kind is not (TokenKind.Newline or TokenKind.Semicolon or TokenKind.End)) { end++; }
                imports.Add(string.Join(" ", tokens.Skip(start).Take(end - start).Select(token => token.Text)));
                start = end;
            }
            imports.Sort(StringComparer.Ordinal);
            foreach (var item in imports) { yield return item; }
            var depth = 0;
            for (var index = start; index < tokens.Count; index++)
            {
                var token = tokens[index];
                if (token.Text is "(" or "[") { depth++; }
                else if (token.Text is ")" or "]") { depth--; }
                if (token.Kind is TokenKind.Newline or TokenKind.Semicolon or TokenKind.End) { continue; }
                // Outside brackets, a comma may be dropped after a switch arm or enum case, and in an
                // object literal a line break may take its place or join it.
                if (token.Text == "," && depth == 0) { continue; }
                if (token.Text == ",")
                {
                    var next = index + 1;
                    while (next < tokens.Count && tokens[next].Kind is TokenKind.Newline or TokenKind.Semicolon) { next++; }
                    if (next < tokens.Count && tokens[next].Text is ")" or "]" or "}") { continue; }
                }
                yield return token.Kind == TokenKind.String && token.Pieces is { } parts
                    ? string.Concat(parts.Select(part => part.Text ?? "{" + string.Join(" ", part.Tokens!.Select(item => item.Text)) + "}"))
                    : token.Value ?? token.Text;
            }
        }
        // Where lines break matters too, so the result must still be valid.
        var result = new SourceText(path, formatted);
        if (new Parser(result).ParseModule("main").Errors is { Count: > 0 } errors) { throw Refused(result.GetLine(errors[0].Span).Text.Trim()); }
        var before = Significant(path, original).ToArray();
        string[] after;
        try { after = Significant(path, formatted).ToArray(); }
        catch (CompilationException) { after = []; }
        if (!before.SequenceEqual(after))
        {
            var index = 0;
            while (index < before.Length && index < after.Length && before[index] == after[index]) { index++; }
            var near = index < before.Length ? before[index] : "the end of the file";
            if (Environment.GetEnvironmentVariable("CHIMERA_FORMAT_DEBUG") == "1") { Console.Error.WriteLine(formatted); }
            throw Refused(near);
        }
        InvalidOperationException Refused(string near) => new($"{path}: the formatter couldn't keep this file's meaning near `{near}`; it was left unchanged");
    }

    private static List<Piece> Scan(string text)
    {
        var result = new List<Piece>();
        var position = 0;
        var space = false;
        while (position < text.Length)
        {
            var current = text[position];
            if (current is ' ' or '\r') { space = true; position++; continue; }
            var start = position;
            if (current == '\n') { result.Add(new(Kind.Newline, "\n", false)); position++; space = false; continue; }
            if (text.AsSpan(position).StartsWith("//"))
            {
                while (position < text.Length && text[position] != '\n') { position++; }
                result.Add(new(Kind.Comment, text[start..position].TrimEnd(), space));
            }
            else if (text.AsSpan(position).StartsWith("/*"))
            {
                var depth = 0;
                while (position < text.Length)
                {
                    if (text.AsSpan(position).StartsWith("/*")) { depth++; position += 2; }
                    else if (text.AsSpan(position).StartsWith("*/")) { depth--; position += 2; if (depth == 0) { break; } }
                    else { position++; }
                }
                var comment = text[start..position];
                result.Add(new(Kind.Comment, comment, space, comment.Contains('\n')));
            }
            else if (text.AsSpan(position).StartsWith("\"\"\""))
            {
                while (position < text.Length && text[position] == '"') { position++; }
                var quotes = position - start;
                var delimiter = new string('"', quotes);
                if (position < text.Length && text[position] is not ('\n' or '\r'))
                {
                    // A one-line raw string ends at a run of as many quotes on its line.
                    while (position < text.Length && text[position] is not ('\n' or '\r'))
                    {
                        if (text[position] != '"') { position++; continue; }
                        var run = position;
                        while (position < text.Length && text[position] == '"') { position++; }
                        if (position - run >= quotes) { break; }
                    }
                    result.Add(new(Kind.Text, text[start..position], space));
                    space = false;
                    continue;
                }
                while (position < text.Length)
                {
                    var lineEnd = text.IndexOf('\n', position);
                    if (lineEnd < 0) { lineEnd = text.Length; }
                    var line = text[position..lineEnd];
                    if (line.TrimStart().StartsWith(delimiter, StringComparison.Ordinal) && position > start + quotes)
                    {
                        position += line.Length - line.TrimStart().Length + quotes;
                        break;
                    }
                    position = Math.Min(lineEnd + 1, text.Length);
                }
                result.Add(new(Kind.Text, text[start..position], space, true));
            }
            else if (current is '"' or '\'')
            {
                position = SkipString(text, position);
                result.Add(new(Kind.Text, text[start..position], space));
            }
            else if (char.IsAsciiLetter(current) || current == '_')
            {
                while (position < text.Length && (char.IsAsciiLetterOrDigit(text[position]) || text[position] == '_')) { position++; }
                result.Add(new(Kind.Word, text[start..position], space));
            }
            else if (char.IsAsciiDigit(current))
            {
                while (position < text.Length && (char.IsAsciiLetterOrDigit(text[position]) || text[position] == '_' ||
                    text[position] == '.' && position + 1 < text.Length && char.IsAsciiDigit(text[position + 1]) ||
                    text[position] is '+' or '-' && text[position - 1] is 'e' or 'E' && !text[start..position].StartsWith("0x", StringComparison.Ordinal)))
                { position++; }
                result.Add(new(Kind.Number, text[start..position], space));
            }
            else
            {
                var op = Operators.FirstOrDefault(item => text.AsSpan(position).StartsWith(item, StringComparison.Ordinal)) ?? current.ToString();
                position += op.Length;
                result.Add(new(Kind.Symbol, op, space));
            }
            space = false;
        }
        return result;
    }
    private static int SkipString(string text, int position)
    {
        var quote = text[position++];
        while (position < text.Length && text[position] != quote && text[position] != '\n')
        {
            if (text[position] == '\\') { position += 2; continue; }
            if (quote == '"' && text[position] == '{')
            {
                var depth = 1;
                position++;
                while (position < text.Length && depth > 0)
                {
                    if (text[position] is '"' or '\'') { position = SkipString(text, position); continue; }
                    if (text[position] == '{') { depth++; }
                    else if (text[position] == '}') { depth--; }
                    position++;
                }
                continue;
            }
            position++;
        }
        return Math.Min(position + 1, text.Length);
    }

    private enum Group { Block, Literal, Paren, Bracket }

    private static string Layout(List<Piece> pieces)
    {
        // Split into lines, deciding which braces open scopes and moving those onto their own lines.
        var lines = new List<List<Piece>>();
        var line = new List<Piece>();
        var groups = new Stack<Group>();
        var pendingBlock = false;
        var forced = false;
        void EndLine(bool force = false)
        {
            lines.Add(line);
            line = [];
            forced = force;
        }
        // Whether a line ends after the brace before `index`: not when a list goes on after it, nor when
        // the expression it's in does on the same line, as in `switch (n) { ... } + 1`.
        bool EndsLine(int index)
        {
            var after = pieces.Skip(index).FirstOrDefault(item => item.Kind != Kind.Newline);
            if (after is null || after.Text is ")" or "," or "]") { return false; }
            var following = pieces[index];
            return !(following.Kind == Kind.Symbol && (BinaryOperators.Contains(following.Text) || following.Text is "." or "?." or "?" or ":" or "[" or "(") ||
                following.Kind == Kind.Word && following.Text is "with" or "as" or "is");
        }
        Piece? Previous() => line.Count > 0 ? line[^1] : lines.LastOrDefault(item => item.Count > 0)?.LastOrDefault();
        for (var index = 0; index < pieces.Count; index++)
        {
            var piece = pieces[index];
            var next = pieces.Skip(index + 1).FirstOrDefault(item => item.Kind != Kind.Newline);
            switch (piece.Text)
            {
                case "\n" when piece.Kind == Kind.Newline:
                    // A line already ended at a brace doesn't end again at its line break.
                    if (line.Count == 0 && forced) { forced = false; continue; }
                    EndLine();
                    continue;
                case ";" when piece.Kind == Kind.Symbol && (groups.Count == 0 || groups.Peek() is Group.Block or Group.Literal):
                    if (line.Count > 0) { EndLine(true); }
                    continue;
                case "{" when piece.Kind == Kind.Symbol:
                {
                    var previous = Previous();
                    var block = IsBlockBrace(previous, pendingBlock, groups);
                    groups.Push(block ? Group.Block : Group.Literal);
                    if (block)
                    {
                        var empty = next?.Text == "}" && !pieces.Skip(index + 1).TakeWhile(item => item.Text != "}").Any(item => item.Kind == Kind.Comment);
                        // `_ => { }` keeps an empty arm on one line (9.3).
                        if (line.Count > 0 && !(empty && previous?.Text == "=>")) { EndLine(); }
                        if (empty)
                        {
                            line.Add(new(Kind.Symbol, "{ }", line.Count > 0));
                            groups.Pop();
                            index = pieces.IndexOf(next!, index + 1);
                            if (EndsLine(index + 1)) { EndLine(true); }
                            continue;
                        }
                        line.Add(piece with { SpaceBefore = false });
                        EndLine(true);
                        pendingBlock = false;
                        continue;
                    }
                    line.Add(piece);
                    continue;
                }
                case "}" when piece.Kind == Kind.Symbol:
                {
                    var kind = groups.Count > 0 ? groups.Pop() : Group.Block;
                    if (kind == Group.Block)
                    {
                        if (line.Count > 0) { EndLine(); }
                        line.Add(piece with { SpaceBefore = false });
                        if (EndsLine(index + 1)) { EndLine(true); }
                        continue;
                    }
                    line.Add(piece);
                    continue;
                }
                case "(" when piece.Kind == Kind.Symbol: groups.Push(Group.Paren); break;
                case "[" when piece.Kind == Kind.Symbol: groups.Push(Group.Bracket); break;
                case ")" or "]" when piece.Kind == Kind.Symbol && groups.Count > 0 && groups.Peek() is Group.Paren or Group.Bracket: groups.Pop(); break;
            }
            if (piece.Kind == Kind.Word && piece.Text is "struct" or "class" or "enum" or "interface" or "extension" or "function" or "test" ||
                piece.Kind == Kind.Word && BlockKeywords.Contains(piece.Text) || piece.Kind == Kind.Word && ControlKeywords.Contains(piece.Text))
            { pendingBlock = true; }
            line.Add(piece);
        }
        if (line.Count > 0) { lines.Add(line); }
        return Render(lines);
    }

    private static bool IsBlockBrace(Piece? previous, bool pendingBlock, Stack<Group> groups)
    {
        if (previous is null) { return true; }
        if (previous.Text == "=>") { return true; }
        if (previous.Kind == Kind.Word && BlockKeywords.Contains(previous.Text)) { return true; }
        if (previous.Text is "{" or "}" || previous.Kind == Kind.Comment) { return groups.Count == 0 || groups.Peek() == Group.Block; }
        if (previous.Text is "=" or ":=" or "(" or "," or ":" or "[" or "return" or "??" or "?" or "with") { return false; }
        return pendingBlock && (groups.Count == 0 || groups.Peek() == Group.Block);
    }

    // Each bracket remembers the indentation of the line that opened it: lines inside are one level
    // deeper, the closing line goes back to it, and a scope brace lines up with its statement.
    private static string Render(List<List<Piece>> lines)
    {
        var output = new List<string>();
        var stack = new Stack<(bool Block, bool Switch, int Indent, bool Unsafe)>();
        var statementIndent = 0;
        var previousEndsOperator = false;
        var previousHasSwitch = false;
        var previousIsUnsafe = false;
        var topLevelEnded = false;
        foreach (var items in lines)
        {
            if (items.Count == 0)
            {
                if (output.Count > 0 && output[^1].Length != 0 && !output[^1].EndsWith('{')) { output.Add(""); }
                continue;
            }
            var pieces = items.ToList();
            // A comma ending a switch arm or enum case is dropped, but not one inside a list this line opened.
            if (pieces.Count > 1 && pieces[^1].Text == "," && stack.Count > 0 && stack.Peek().Block && Balanced(pieces.Take(pieces.Count - 1)))
            { pieces.RemoveAt(pieces.Count - 1); }
            var first = pieces[0];
            var closing = first.Kind == Kind.Symbol && first.Text is "}" or ")" or "]";
            var blockBrace = pieces.Count == 1 && first.Text is "{" or "{ }";
            int indent;
            if (closing)
            {
                indent = stack.Count > 0 ? stack.Peek().Indent : 0;
                // `): Type` ends a split list, so a block that follows lines up with this line.
                if (first.Text is ")" or "]") { statementIndent = indent; }
            }
            else if (blockBrace) { indent = statementIndent; }
            else
            {
                var baseIndent = stack.Count == 0 ? 0 : stack.Peek().Indent + 1;
                var inSwitch = stack.Count > 0 && stack.Peek().Switch;
                var armStart = inSwitch && first.Text == "." && HasArmArrow(pieces);
                // Inside `unsafe`, a line starting with `*` writes through a pointer (3.2).
                var dereferences = first.Text == "*" && stack.Count > 0 && stack.Peek().Unsafe;
                var continuation = !armStart && (previousEndsOperator || first.Text is "." or "?." ||
                    first.Kind == Kind.Symbol && BinaryOperators.Contains(first.Text) && first.Text is not ("=" or ":=" or "=>") && !dereferences);
                indent = baseIndent + (continuation && (stack.Count == 0 || stack.Peek().Block) ? 1 : 0);
                if (!continuation) { statementIndent = indent; }
            }
            var exportsVariable = first.Text == "export" && pieces.Count > 1 && pieces[1].Text is "var" or "mut";
            var startsDeclaration = stack.Count == 0 && !closing && first.Kind == Kind.Word && !exportsVariable && first.Text is "function" or "struct" or "class" or "shared" or "enum" or "interface" or "extension" or "test" or "export" ||
                stack.Count == 0 && (first.Text == "@" || first.Kind == Kind.Comment);
            // Comments and attributes stay attached to the declaration below them.
            var previousIsPreamble = output.Count > 0 && (output[^1].StartsWith('@') || output[^1].StartsWith("//", StringComparison.Ordinal) || output[^1].StartsWith("/*", StringComparison.Ordinal));
            if (stack.Count == 0 && (topLevelEnded || startsDeclaration && !previousIsPreamble) && !closing && output.Count > 0 && output[^1].Length != 0 &&
                !output[^1].StartsWith("import ", StringComparison.Ordinal) | first.Text != "import")
            { output.Add(""); }
            if (output.Count > 0 && output[^1].Length == 0 && (closing || output.Count > 1 && output[^2].EndsWith('{'))) { output.RemoveAt(output.Count - 1); }
            var text = new StringBuilder(new string(' ', Math.Max(0, indent) * 4));
            var angles = TypeArgumentBrackets(pieces);
            for (var index = 0; index < pieces.Count; index++)
            {
                if (index > 0 && Space(pieces, index, angles)) { text.Append(' '); }
                text.Append(pieces[index].Text);
            }
            output.Add(text.ToString().TrimEnd());
            foreach (var piece in pieces)
            {
                if (piece.Kind != Kind.Symbol) { continue; }
                switch (piece.Text)
                {
                    case "{": stack.Push((blockBrace, blockBrace && previousHasSwitch, indent, blockBrace && (previousIsUnsafe || stack.Count > 0 && stack.Peek().Unsafe))); break;
                    case "(": case "[": stack.Push((false, false, indent, stack.Count > 0 && stack.Peek().Unsafe)); break;
                    case "}" or ")" or "]": if (stack.Count > 0) { stack.Pop(); } break;
                }
            }
            var last = pieces[^1];
            // A `*` right after a type, as in `: u8*`, ends a pointer type, not a multiplication.
            var pointerType = last.Text == "*" && !last.SpaceBefore;
            previousEndsOperator = last.Kind == Kind.Symbol && !angles.Contains(pieces.Count - 1) && (BinaryOperators.Contains(last.Text) && !pointerType || last.Text is "." or "?." or ":" || last.Text == "?" && last.SpaceBefore) ||
                last.Kind == Kind.Word && last.Text is "as" or "is" or "in";
            if (!blockBrace)
            {
                previousHasSwitch = pieces.Any(piece => piece.Kind == Kind.Word && piece.Text == "switch");
                previousIsUnsafe = pieces.Count == 1 && first.Kind == Kind.Word && first.Text == "unsafe";
            }
            topLevelEnded = stack.Count == 0 && closing && first.Text == "}";
        }
        while (output.Count > 0 && output[^1].Length == 0) { output.RemoveAt(output.Count - 1); }
        while (output.Count > 0 && output[0].Length == 0) { output.RemoveAt(0); }
        return SortImports(output) + "\n";
    }
    private static bool Balanced(IEnumerable<Piece> pieces)
    {
        var depth = 0;
        foreach (var piece in pieces.Where(piece => piece.Kind == Kind.Symbol))
        {
            if (piece.Text is "(" or "[" or "{") { depth++; }
            else if (piece.Text is ")" or "]" or "}") { depth--; }
        }
        return depth == 0;
    }

    // Inside a switch, a line starting with `.` begins a new arm when it has `=>` or `when` outside brackets (9.4).
    private static bool HasArmArrow(List<Piece> pieces)
    {
        var depth = 0;
        foreach (var piece in pieces)
        {
            if (piece.Text is "(" or "[") { depth++; }
            else if (piece.Text is ")" or "]") { depth--; }
            else if (depth == 0 && piece.Text is "=>" or "when") { return true; }
        }
        return false;
    }

    private static string SortImports(List<string> lines)
    {
        var imports = lines.TakeWhile(line => line.StartsWith("import ", StringComparison.Ordinal)).ToList();
        if (imports.Count < 2) { return string.Join('\n', lines); }
        imports.Sort(StringComparer.Ordinal);
        return string.Join('\n', imports.Concat(lines.Skip(imports.Count)));
    }

    // One space around binary operators and after commas; none inside brackets or before calls.
    // Finds the `<` and `>` that enclose type arguments, as in `Map<string, int>` or `largest<T impl A>(`.
    private static HashSet<int> TypeArgumentBrackets(List<Piece> pieces)
    {
        var result = new HashSet<int>();
        var open = new Stack<int>();
        for (var index = 0; index < pieces.Count; index++)
        {
            var piece = pieces[index];
            if (piece.Text == "<" && index > 0 && pieces[index - 1].Kind == Kind.Word && !piece.SpaceBefore) { open.Push(index); continue; }
            if (piece.Text is ">" or ">>" && open.Count > 0)
            {
                for (var count = piece.Text.Length; count > 0 && open.Count > 0; count--) { result.Add(open.Pop()); }
                result.Add(index);
                continue;
            }
            if (open.Count > 0 && !(piece.Kind is Kind.Word or Kind.Number || piece.Text is "," or "." or "?" or "[" or "]" or "*" or "(" or ")" or "=>" or "&" or ":"))
            { open.Clear(); }
        }
        return result;
    }
    private static bool Space(List<Piece> pieces, int index, HashSet<int> angles)
    {
        if (angles.Contains(index)) { return false; }
        if (angles.Contains(index - 1)) { return pieces[index - 1].Text != "<" && pieces[index].Kind is Kind.Word or Kind.Text or Kind.Number && pieces[index].SpaceBefore ||
                pieces[index].Text is "=" or ":=" or "{" or "or" or "=>" || pieces[index - 1].Text != "<" && pieces[index].SpaceBefore && BinaryOperators.Contains(pieces[index].Text); }
        var left = pieces[index - 1];
        var right = pieces[index];
        if (right.Kind == Kind.Comment) { return true; }
        if (left.Text is "(" or "[" or "." or "?." or "@" or "!" or "~" or "..<" or "..=") { return false; }
        if (right.Text == "." && right.SpaceBefore) { return true; }
        if (right.Text is ")" or "]" or "," or "." or "?." or "..<" or "..=") { return false; }
        if (right.Text == "*" && IsPointerSuffix(pieces, index)) { return false; }
        if (left.Text == "*" && IsPointerSuffix(pieces, index - 1)) { return right.Text is not ("?" or "[" or "*"); }
        if (right.Text == "[" && left.Text == ">" && !left.SpaceBefore) { return false; }
        if (right.Text == ";") { return false; }
        if (left.Text == ",") { return true; }
        if (left.Text == "?" && !left.SpaceBefore) { return right.SpaceBefore; }
        if (right.Text == "(")
        {
            if (IsUnary(pieces, index - 1)) { return false; }
            if (left.Kind == Kind.Word && ControlKeywords.Contains(left.Text)) { return true; }
            if (left.Kind == Kind.Word && left.Text is "return" or "throw" or "await" or "spawn" or "in" or "as" or "is" or "and" or "or" or "when" or "else" or "var" or "from" or "import") { return true; }
            if (left.Kind == Kind.Symbol && BinaryOperators.Contains(left.Text)) { return true; }
            if (left.Text is "?" or ":" or "{") { return true; }
            return false;
        }
        if (right.Text == "[") { return left.Kind is not (Kind.Word or Kind.Text) && left.Text is not (")" or "]" or "?") || left.Text == "?" && left.SpaceBefore || left.Kind == Kind.Word && left.Text is "in" or "return" or "throw" or "await" or "when"; }
        if (right.Text == ":") { return right.SpaceBefore || IsTernaryColon(pieces, index); }
        if (left.Text == ":") { return true; }
        if (right.Text == "{" || left.Text == "{") { return true; }
        if (right.Text == "}") { return true; }
        if (right.Text is "?" && right.SpaceBefore is false) { return false; }
        if (left.Text == "?" && !left.SpaceBefore) { return right.Kind is Kind.Word or Kind.Number or Kind.Text && right.SpaceBefore; }
        if (IsUnary(pieces, index - 1)) { return false; }
        if (right.Kind == Kind.Symbol && right.Text is "-" or "*" or "&" or "!" or "~" && IsUnary(pieces, index)) { return true; }
        if (right.Kind == Kind.Symbol && (BinaryOperators.Contains(right.Text) || right.Text == "?")) { return true; }
        if (left.Kind == Kind.Symbol && (BinaryOperators.Contains(left.Text) || left.Text == "?")) { return true; }
        if (left.Text == "@") { return false; }
        if (right.Text == "*" && !right.SpaceBefore) { return false; }
        return left.Kind is Kind.Word or Kind.Number or Kind.Text || left.Text is ")" or "]" or "}" or "{ }" ? right.Kind is Kind.Word or Kind.Number or Kind.Text || right.Text == "{ }" : right.SpaceBefore;
    }
    // `T*` in a type: written against the type name and followed by the end of the type.
    private static bool IsPointerSuffix(List<Piece> pieces, int index)
    {
        if (index == 0 || pieces[index].SpaceBefore) { return false; }
        var left = pieces[index - 1];
        if (left.Kind != Kind.Word && left.Text is not (">" or "]" or "*" or "?")) { return false; }
        if (index + 1 >= pieces.Count) { return true; }
        return pieces[index + 1].Text is ")" or "," or "=" or ">" or "?" or "[" or "*" or "{" or ":=" or "=>" or "or" or ":" or "==" or "!=" or "&&" or "||" or "??" ||
            pieces[index + 1].Kind == Kind.Comment;
    }
    private static bool IsUnary(List<Piece> pieces, int index)
    {
        var piece = pieces[index];
        if (piece.Kind != Kind.Symbol || piece.Text is not ("-" or "+" or "!" or "~" or "&" or "*")) { return false; }
        if (index == 0) { return true; }
        var before = pieces[index - 1];
        if (piece.Text == "*" && before.Kind == Kind.Word && !pieces[index].SpaceBefore && (index + 1 >= pieces.Count || !pieces[index + 1].SpaceBefore && pieces[index + 1].Kind != Kind.Word)) { return false; }
        return before.Kind == Kind.Symbol && before.Text is not (")" or "]" or "}") || before.Kind == Kind.Word && before.Text is "return" or "throw" or "in" or "await" or "spawn" or "when" or "or" or "is";
    }
    private static bool IsTernaryColon(List<Piece> pieces, int index)
    {
        var depth = 0;
        for (var position = index - 1; position >= 0; position--)
        {
            var text = pieces[position].Text;
            if (text is ")" or "]" or "}") { depth++; }
            else if (text is "(" or "[" or "{") { if (depth == 0) { return false; } depth--; }
            else if (depth == 0 && text == "?" && pieces[position].SpaceBefore) { return true; }
            else if (depth == 0 && text == ",") { return false; }
        }
        return false;
    }
}
