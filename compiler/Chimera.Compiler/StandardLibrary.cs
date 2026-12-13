using System.Reflection;

namespace Chimera.Compiler;

// The `std` package ships inside the compiler. Its modules are parsed on demand: the prelude
// always, other modules only when a program imports them (directly or through std itself).
public static class StandardLibrary
{
    private static readonly Dictionary<string, string> Sources = Load();

    private static Dictionary<string, string> Load()
    {
        var assembly = typeof(StandardLibrary).Assembly;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("std.", StringComparison.Ordinal) && name.EndsWith(".chi", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            result[name[..^4]] = reader.ReadToEnd();
        }
        return result;
    }

    public static bool Exists(string module) => Sources.ContainsKey(module);
    public static IEnumerable<string> ModuleNames => Sources.Keys.Order(StringComparer.Ordinal);

    // One module of std, parsed, such as "std.fs".
    public static ModuleSyntax Parse(string name) =>
        new Parser(new SourceText("<" + name + ">", Sources[name])).ParseModule(name) with { Key = name, EntryPackage = false, Standard = true };

    public static IReadOnlyList<ModuleSyntax> With(IReadOnlyList<ModuleSyntax> modules)
    {
        if (modules.Any(module => module.Syntax().Standard)) { return modules; }
        var result = modules.ToList();
        var pending = new Queue<string>(["std.prelude"]);
        foreach (var module in modules)
        {
            foreach (var import in module.Imports.Where(import => import.Module.StartsWith("std.", StringComparison.Ordinal))) { pending.Enqueue(import.Module); }
        }
        var loaded = new HashSet<string>(StringComparer.Ordinal);
        while (pending.Count > 0)
        {
            var name = pending.Dequeue();
            if (!loaded.Add(name) || !Sources.ContainsKey(name)) { continue; }
            var syntax = Parse(name);
            result.Add(syntax);
            foreach (var import in syntax.Imports.Where(import => import.Module.StartsWith("std.", StringComparison.Ordinal))) { pending.Enqueue(import.Module); }
        }
        return result;
    }
    private static ModuleSyntax Syntax(this ModuleSyntax module) => module;
}
