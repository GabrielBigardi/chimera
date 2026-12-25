namespace Chimera.Compiler;

public sealed partial class Binder
{
    private readonly HashSet<(SourceText Source, SourceSpan Span, string Message)> warnings = [];
    // An expression can be bound twice, as when its type decides a type argument, but its warnings are
    // given once.
    private void Warn(SourceText source, string code, SourceSpan span, string message, string help)
    {
        if (warnings.Add((source, span, message))) { Diagnostics.Add(new(new(code, span, message, help), source)); }
    }
    private void ReportWarnings()
    {
        static bool Correct(string name, bool pascal) => name.Length != 0 && (pascal ? char.IsAsciiLetterUpper(name[0]) : char.IsAsciiLetterLower(name[0])) &&
            name.All(char.IsAsciiLetterOrDigit);
        void Name(SourceText source, string name, SourceSpan span, bool pascal)
        {
            // `_` discards a value, and names starting with `$` are the compiler's own (8.4).
            if (name == "_" || name.StartsWith('$')) { return; }
            if (!Correct(name, pascal)) { Warn(source, "CHI0300", span, $"name \u0060{name}\u0060 breaks Chimera's naming convention", pascal ? "use PascalCase" : "use camelCase"); }
        }
        foreach (var item in Modules.Where(item => !item.Syntax.Standard))
        {
            var source = item.Syntax.Source;
            if (item.Name.Split('.').Any(part => part.Length == 0 || !char.IsAsciiLetterLower(part[0]) || part.Any(character => !char.IsAsciiLetterLower(character) && !char.IsAsciiDigit(character) && character != '_')))
            { Warn(source, "CHI0300", new(0, 0), $"module name \u0060{item.Name}\u0060 breaks Chimera's naming convention", "use lowercase file and directory names, joining words with underscores"); }
            foreach (var declaration in item.Syntax.Declarations)
            {
                if (declaration is FunctionDeclaration external && external.Attributes.Any(attribute => attribute.Name == "extern") && !Correct(declaration.Name, false))
                {
                    Warn(source, "CHI0300", declaration.Span, $"name \u0060{declaration.Name}\u0060 breaks Chimera's naming convention",
                        $"use camelCase, and name the C function with \u0060@extern(\"C\", \"{declaration.Name}\")\u0060");
                }
                else if (declaration is not ExtensionDeclaration)
                { Name(source, declaration.Name, declaration.Span, declaration is StructDeclaration or EnumDeclaration or InterfaceDeclaration); }
                IEnumerable<FunctionDeclaration> members = declaration switch
                {
                    StructDeclaration type => type.Members, EnumDeclaration type => type.Members, InterfaceDeclaration type => type.Members,
                    ExtensionDeclaration type => type.Members, _ => []
                };
                foreach (var member in members.Where(member => member.Kind is FunctionKind.Method or FunctionKind.Property)) { Name(source, member.Name, member.Span, false); }
                if (declaration is StructDeclaration structure)
                {
                    foreach (var field in structure.Fields) { Name(source, field.Name, field.Span, false); }
                    foreach (var variable in structure.Statics) { Name(source, variable.Name, variable.Span, false); }
                }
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
                { Warn(source, "CHI0301", import.Span, $"import \u0060{import.Module}\u0060 isn't used", "remove the unused import"); }
            }
        }
        foreach (var variable in variables.Where(variable => !variable.Captured && !variable.IsThis && variable.Module?.Syntax.Standard != true && variable.Name != "(tuple)"))
        {
            var source = variable.Module!.Syntax.Source;
            if (!variable.Global) { Name(source, variable.Name, variable.Span, false); }
            if (!variable.Used && !variable.Exported && variable.Name != "_")
            { Warn(source, "CHI0302", variable.Span, $"variable \u0060{variable.Name}\u0060 isn't used", "remove it, or use \u0060_\u0060 to discard an evaluated value"); }
        }
        if (Main is { Errors.Count: > 0 })
        { Warn(Main.Module.Syntax.Source, "CHI0400", Main.Span, "these error types can escape main: " + string.Join(", ", Main.Errors.Select(Display).Order(StringComparer.Ordinal)), "catch them, or allow them to end the program with exit code 1"); }
    }
}
