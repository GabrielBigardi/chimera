namespace Chimera.Compiler;

public sealed partial class Binder
{
    private void ReportWarnings(bool includeTests)
    {
        void Report(SourceText source, string code, SourceSpan span, string message, string help) =>
            Diagnostics.Add(new(new(code, span, message, help), source));
        void Name(SourceText source, string name, SourceSpan span, bool pascal)
        {
            if (name == "_") { return; }
            var correct = name.Length != 0 && (pascal ? char.IsAsciiLetterUpper(name[0]) : char.IsAsciiLetterLower(name[0])) &&
                name.All(char.IsAsciiLetterOrDigit);
            if (!correct) { Report(source, "CHI0300", span, $"name \u0060{name}\u0060 breaks Chimera's naming convention", pascal ? "use PascalCase" : "use camelCase"); }
        }
        foreach (var item in Modules)
        {
            var source = item.Syntax.Source;
            if (item.Name.Split('.').Any(part => part.Length == 0 || !char.IsAsciiLetterLower(part[0]) || part.Any(character => !char.IsAsciiLetterLower(character) && !char.IsAsciiDigit(character) && character != '_')))
            { Report(source, "CHI0300", new(0, 0), $"module name \u0060{item.Name}\u0060 breaks Chimera's naming convention", "use lowercase file and directory names, joining words with underscores"); }
            foreach (var declaration in item.Syntax.Declarations)
            {
                Name(source, declaration.Name, declaration.Span, declaration is StructDeclaration or EnumDeclaration);
                if (declaration is StructDeclaration structure)
                { foreach (var field in structure.Fields) { Name(source, field.Name, field.Span, false); } }
                if (declaration is EnumDeclaration enumeration)
                {
                    foreach (var value in enumeration.Cases)
                    {
                        Name(source, value.Name, value.Span, true);
                        foreach (var field in value.Fields) { Name(source, field.Name, field.Span, false); }
                    }
                }
            }
            foreach (var import in item.Syntax.Imports)
            {
                var names = import.Names.Count == 0 ? [import.Alias ?? import.Module.Split('.').Last()] : import.Names.Select(name => name.Text).ToArray();
                if (names.All(name => !item.UsedImports.Contains(name)))
                { Report(source, "CHI0301", import.Span, $"import \u0060{import.Module}\u0060 isn't used", "remove the unused import"); }
            }
        }
        foreach (var variable in variables.Where(variable => !variable.Captured))
        {
            var source = variable.Module!.Syntax.Source;
            if (!variable.Global) { Name(source, variable.Name, variable.Span, false); }
            if (!variable.Used && !variable.Exported && variable.Name != "_")
            { Report(source, "CHI0302", variable.Span, $"variable \u0060{variable.Name}\u0060 isn't used", "remove it, or use \u0060_\u0060 to discard an evaluated value"); }
        }
        if (!includeTests && Main is { Errors.Count: > 0 })
        { Report(Main.Module.Syntax.Source, "CHI0400", Main.Span, "these error types can escape main: " + string.Join(", ", Main.Errors.Select(Display).Order(StringComparer.Ordinal)), "catch them, or allow them to end the program with exit code 1"); }
    }
}
