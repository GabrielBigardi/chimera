using System.Text;
using System.Text.RegularExpressions;

namespace Chimera.Compiler;

// `chi doc` (22.1): Markdown pages for every module's exported declarations, from their `///`
// comments (3.3). Signatures are the declarations' own source lines; `chi doc --std` documents
// the standard library the same way.
public static class Documentation
{
    public static IEnumerable<(string Name, string Text)> Generate(PackageInput input) =>
        Pages($"# {input.Name}\n\n", input.Modules.Where(module => module.EntryPackage && !module.Standard));

    // The standard library's reference: a page per module, and an index that also links the
    // built-in types' page, which is written by hand because those types live in the compiler.
    public static IEnumerable<(string Name, string Text)> GenerateStandardLibrary() =>
        Pages("# The standard library\n\nModules are imported by name, as in `import std.fs`, and used through it: `fs.read(path)`. " +
            "`std.prelude` is always available. Strings, numbers, lists, maps and the other built-in types are described in " +
            "[Built-in types and functions](builtins.md).\n\n",
            StandardLibrary.ModuleNames.Select(StandardLibrary.Parse));

    private static IEnumerable<(string Name, string Text)> Pages(string heading, IEnumerable<ModuleSyntax> modules)
    {
        var index = new StringBuilder(heading);
        var pages = new List<(string, string)>();
        foreach (var module in modules.OrderBy(module => module.Name, StringComparer.Ordinal))
        {
            var exported = module.Declarations.Where(declaration => declaration.Exported).ToArray();
            var page = new StringBuilder($"# Module `{module.Name}`\n");
            var summary = ModuleSummary(module.Source);
            if (summary.Length > 0) { page.Append('\n').Append(summary).Append('\n'); }
            foreach (var declaration in exported) { Describe(page, module.Source, declaration); }
            if (exported.Length == 0) { page.Append("\nThis module exports nothing.\n"); }
            var file = module.Name + ".md";
            pages.Add((file, page.ToString()));
            index.Append($"- [`{module.Name}`]({file})");
            var first = FirstSentence(summary);
            index.Append(first.Length > 0 ? " — " + first + "\n" : "\n");
        }
        pages.Insert(0, ("index.md", index.ToString()));
        return pages;
    }

    // A summary's first sentence, on one line, for an index.
    private static string FirstSentence(string summary)
    {
        var text = summary.Replace('\n', ' ');
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        return end < 0 ? text : text[..(end + 1)];
    }

    private static void Describe(StringBuilder page, SourceText source, Declaration declaration)
    {
        page.Append($"\n## `{Signature(source, declaration.Span)}`\n");
        AppendComment(page, source, declaration.Span);
        IEnumerable<(SourceSpan Span, bool Private)> members = declaration switch
        {
            StructDeclaration structure => structure.Fields.Select(field => (field.Span, field.Private))
                .Concat(structure.Members.Select(member => (member.Span, member.Private)))
                .Concat(structure.Statics.Select(variable => (variable.Span, variable.Private))),
            EnumDeclaration enumeration => enumeration.Cases.Select(item => (item.Span, false))
                .Concat(enumeration.Members.Select(member => (member.Span, member.Private)))
                .Concat(enumeration.Statics.Select(variable => (variable.Span, variable.Private))),
            InterfaceDeclaration contract => contract.Members.Select(member => (member.Span, false)).Concat(contract.Properties.Select(property => (property.Span, false))),
            ExtensionDeclaration extension => extension.Members.Select(member => (member.Span, member.Private)),
            _ => []
        };
        var visible = members.Where(member => !member.Private).OrderBy(member => member.Span.Start).ToArray();
        if (visible.Length == 0) { return; }
        page.Append('\n');
        foreach (var (span, _) in visible)
        {
            page.Append($"- `{Signature(source, span)}`");
            var comment = Comment(source, span);
            page.Append(comment.Length > 0 ? ": " + comment.Replace("\n", " ", StringComparison.Ordinal) + "\n" : "\n");
        }
    }

    // A declaration's head, from its source: parameters written over several lines are joined,
    // and a function marked `@property` reads as the property it is, such as `os: string`.
    internal static string Signature(SourceText source, SourceSpan span)
    {
        var lines = source.Text.Split('\n');
        var line = source.GetLine(span).Line - 1;
        var text = lines[line].Trim();
        var depth = OpenParentheses(text);
        while (depth > 0 && line + 1 < lines.Length)
        {
            var next = lines[++line].Trim();
            text += (text.EndsWith('(') || next.StartsWith(')') ? "" : " ") + next;
            depth += OpenParentheses(next);
        }
        text = Regex.Replace(text, @",\s*\)", ")");
        var body = BodyStart(text);
        if (body > 0 && !text.StartsWith("export var", StringComparison.Ordinal)) { text = text[..body].TrimEnd(); }
        if (IsProperty(source, span) && Regex.Match(text, @"function (\w+)\(\): (.+)$") is { Success: true } property)
        { text = $"{property.Groups[1].Value}: {property.Groups[2].Value}"; }
        return text.Replace("`", "\\`", StringComparison.Ordinal);
    }

    private static void AppendComment(StringBuilder page, SourceText source, SourceSpan span)
    {
        var comment = Comment(source, span);
        if (comment.Length > 0) { page.Append('\n').Append(comment).Append('\n'); }
    }

    // How many parentheses a line leaves open, not counting those in its texts and characters.
    private static int OpenParentheses(string text)
    {
        var (open, quote) = (0, '\0');
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (quote != '\0')
            {
                if (character == '\\') { index++; }
                else if (character == quote) { quote = '\0'; }
            }
            else if (character is '"' or '\'') { quote = character; }
            else { open += character == '(' ? 1 : character == ')' ? -1 : 0; }
        }
        return open;
    }
    // Where a declaration's body starts on its line: a `=>` or a `{` outside parentheses, brackets
    // and strings, so a function type's own `=>` and an object-literal default stay in.
    private static int BodyStart(string text)
    {
        var depth = 0;
        var quoted = false;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (quoted)
            {
                if (character == '\\') { index++; }
                else if (character == '"') { quoted = false; }
                continue;
            }
            switch (character)
            {
                case '"': quoted = true; break;
                case '(' or '[': depth++; break;
                case ')' or ']': depth--; break;
                case '=' when depth == 0 && index + 1 < text.Length && text[index + 1] == '>' && index > 0 && text[index - 1] == ' ':
                    return index;
                case '{' when depth == 0 && index > 0 && text[index - 1] == ' ' && !text[..index].TrimEnd().EndsWith('='):
                    return index;
            }
        }
        return -1;
    }

    private static bool IsProperty(SourceText source, SourceSpan span)
    {
        var lines = source.Text.Split('\n');
        for (var line = source.GetLine(span).Line - 2; line >= 0 && lines[line].TrimStart().StartsWith('@'); line--)
        {
            if (lines[line].Trim() == "@property") { return true; }
        }
        return false;
    }

    // The `///` lines directly above a declaration, skipping its attributes.
    internal static string Comment(SourceText source, SourceSpan span)
    {
        var lines = source.Text.Split('\n');
        var line = source.GetLine(span).Line - 2;
        while (line >= 0 && lines[line].TrimStart().StartsWith('@')) { line--; }
        var result = new List<string>();
        while (line >= 0 && lines[line].TrimStart().StartsWith("///", StringComparison.Ordinal))
        {
            var text = lines[line].TrimStart()[3..];
            result.Insert(0, text.StartsWith(' ') ? text[1..] : text);
            line--;
        }
        return string.Join('\n', result).Trim();
    }

    // A `///` block at the very start of a file describes the module.
    internal static string ModuleSummary(SourceText source)
    {
        var lines = source.Text.Split('\n');
        var result = new List<string>();
        var index = 0;
        while (index < lines.Length && lines[index].StartsWith("///", StringComparison.Ordinal))
        {
            var text = lines[index][3..];
            result.Add(text.StartsWith(' ') ? text[1..] : text);
            index++;
        }
        return index < lines.Length && lines[index].Trim().Length == 0 ? string.Join('\n', result).Trim() : "";
    }
}
