using System.Text;

namespace Chimera.Compiler;

// `chi doc` (22.1): Markdown pages for every module's exported declarations, from their `///`
// comments (3.3). Signatures are the declarations' own source lines.
public static class Documentation
{
    public static IEnumerable<(string Name, string Text)> Generate(PackageInput input)
    {
        var index = new StringBuilder($"# {input.Name}\n\n");
        var pages = new List<(string, string)>();
        foreach (var module in input.Modules.Where(module => module.EntryPackage && !module.Standard).OrderBy(module => module.Name, StringComparer.Ordinal))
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
            var first = summary.Split('\n')[0];
            index.Append(first.Length > 0 ? " — " + first + "\n" : "\n");
        }
        pages.Insert(0, ("index.md", index.ToString()));
        return pages;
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

    internal static string Signature(SourceText source, SourceSpan span)
    {
        var text = source.GetLine(span).Text.Trim();
        if (text.EndsWith('{')) { text = text[..^1].TrimEnd(); }
        var arrow = text.IndexOf(" => ", StringComparison.Ordinal);
        if (arrow > 0 && !text.StartsWith("export var", StringComparison.Ordinal)) { text = text[..arrow]; }
        return text.Replace("`", "\\`", StringComparison.Ordinal);
    }

    private static void AppendComment(StringBuilder page, SourceText source, SourceSpan span)
    {
        var comment = Comment(source, span);
        if (comment.Length > 0) { page.Append('\n').Append(comment).Append('\n'); }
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
