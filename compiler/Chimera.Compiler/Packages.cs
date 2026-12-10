using System.Text;
using System.Text.RegularExpressions;
using Tomlyn;
using Tomlyn.Model;

namespace Chimera.Compiler;

public sealed record PackageInput(string Name, string Directory, string? ManifestPath, IReadOnlyList<ModuleSyntax> Modules)
{
    public CompilationUnit Bind(bool requireMain = false, bool includeTests = false) => new(Modules, requireMain, includeTests);
}

public static partial class Packages
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")] private static partial Regex Identifier();
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]*$")] private static partial Regex PackageName();
    [GeneratedRegex("^[0-9]+\\.[0-9]+\\.[0-9]+(?:-[0-9A-Za-z.-]+)?(?:\\+[0-9A-Za-z.-]+)?$")] private static partial Regex Version();

    private sealed class Node(string directory, string name, int id)
    {
        public string Directory { get; } = directory;
        public string Name { get; } = name;
        public int Id { get; } = id;
        public Dictionary<string, Node> Dependencies { get; } = new(StringComparer.Ordinal);
        public List<ModuleSyntax> Modules { get; } = [];
        public string Key(string name) => Id == 0 ? name : $"package{Id}.{name}";
    }

    public static PackageInput Load(string? path = null)
    {
        var fullPath = Path.GetFullPath(path ?? Environment.CurrentDirectory);
        var file = File.Exists(fullPath) && Path.GetExtension(fullPath) == ".chi";
        if (path is not null && !file && !System.IO.Directory.Exists(fullPath) && Path.GetFileName(fullPath) != "chimera.toml")
        { throw new ArgumentException("pass a .chi file, a package directory, or chimera.toml"); }
        var manifest = FindManifest(file || Path.GetFileName(fullPath) == "chimera.toml" ? Path.GetDirectoryName(fullPath)! : fullPath);
        if (manifest is null)
        {
            if (!file) { throw new FileNotFoundException("no chimera.toml was found in this directory or its parents"); }
            var document = ReadSource(fullPath);
            var module = new Parser(new SourceText(path ?? fullPath, document.Text)).ParseModule(Path.GetFileNameWithoutExtension(fullPath));
            return new(Path.GetFileNameWithoutExtension(fullPath), Path.GetDirectoryName(fullPath)!, null, [module]);
        }
        var graph = new Dictionary<string, Node>(PathComparer);
        Node ReadPackage(string directory)
        {
            directory = CanonicalDirectory(directory);
            if (graph.TryGetValue(directory, out var existing)) { return existing; }
            var model = ReadManifest(Path.Combine(directory, "chimera.toml"));
            var package = (TomlTable)model["package"];
            var node = new Node(directory, (string)package["name"], graph.Count);
            graph.Add(directory, node); // Insert before following dependencies: cycles are finite.
            var src = Path.Combine(directory, "src");
            if (!System.IO.Directory.Exists(src)) { throw new DirectoryNotFoundException($"package {node.Name} has no src directory: {src}"); }
            foreach (var sourcePath in System.IO.Directory.EnumerateFiles(src, "*.chi", new EnumerationOptions
                { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false, MatchCasing = MatchCasing.CaseSensitive })
                .OrderBy(path => Path.GetRelativePath(src, path).Replace('\\', '/'), StringComparer.Ordinal))
            {
                var parts = Path.ChangeExtension(Path.GetRelativePath(src, sourcePath), null).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Any(part => !Identifier().IsMatch(part))) { throw new ArgumentException($"module paths must contain identifiers: {sourcePath}"); }
                var name = string.Join('.', parts);
                node.Modules.Add(new Parser(ReadSource(sourcePath)).ParseModule(name) with { Key = node.Key(name), EntryPackage = node.Id == 0 });
            }
            if (model.TryGetValue("dependencies", out var dependencies))
            {
                if (dependencies is not TomlTable table) { throw new ArgumentException($"{directory}/chimera.toml: dependencies must be a table"); }
                foreach (var (alias, value) in table.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    if (!Identifier().IsMatch(alias) || alias == "std") { throw new ArgumentException($"invalid dependency alias: {alias}"); }
                    if (value is not TomlTable dependency || !dependency.TryGetValue("path", out var location) || location is not string localPath || localPath.Length == 0 || dependency.Count != 1)
                    { throw new ArgumentException($"dependency {alias} must use {{ path = \"../package\" }}; this compiler supports local path dependencies"); }
                    node.Dependencies.Add(alias, ReadPackage(Path.GetFullPath(localPath, directory)));
                }
            }
            return node;
        }
        var root = ReadPackage(Path.GetDirectoryName(manifest)!);
        var modules = new List<ModuleSyntax>();
        foreach (var node in graph.Values.OrderBy(node => node.Id))
        {
            foreach (var syntax in node.Modules)
            {
                var imports = syntax.Imports.Select(import =>
                {
                    if (import.Module == "std" || import.Module.StartsWith("std.", StringComparison.Ordinal)) { return import with { ResolvedModule = import.Module }; }
                    // An exact module in this package takes precedence over a dependency prefix.
                    if (node.Modules.Any(module => module.Name == import.Module)) { return import with { ResolvedModule = node.Key(import.Module) }; }
                    var firstDot = import.Module.IndexOf('.');
                    var alias = firstDot < 0 ? import.Module : import.Module[..firstDot];
                    if (node.Dependencies.TryGetValue(alias, out var dependency))
                    {
                        var name = firstDot < 0 ? "main" : import.Module[(firstDot + 1)..];
                        return import with { ResolvedModule = dependency.Key(name) };
                    }
                    return import with { ResolvedModule = node.Key(import.Module) };
                }).ToArray();
                modules.Add(syntax with { Imports = imports, Tests = node.Id == 0 ? syntax.Tests : [] });
            }
        }
        if (root.Modules.Count == 0) { throw new ArgumentException($"package {root.Name} has no .chi source files under src"); }
        return new(root.Name, root.Directory, manifest, modules);
    }

    public static SourceText ReadSource(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
        { throw new ArgumentException($"{path}: Chimera source files must be UTF-8 without a byte-order mark"); }
        return new(path, Utf8.GetString(bytes));
    }
    public static string? FindManifest(string directory)
    {
        for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
        {
            var path = Path.Combine(current.FullName, "chimera.toml");
            if (File.Exists(path)) { return path; }
        }
        return null;
    }
    private static string CanonicalDirectory(string directory)
    {
        var info = new DirectoryInfo(directory);
        if (!info.Exists) { throw new DirectoryNotFoundException($"local dependency directory was not found: {directory}"); }
        return Path.TrimEndingDirectorySeparator(info.ResolveLinkTarget(true)?.FullName ?? info.FullName);
    }
    public static TomlTable ReadManifest(string path)
    {
        var text = File.ReadAllText(path, Utf8);
        var syntax = Toml.Parse(text, path);
        if (syntax.HasErrors) { throw new ArgumentException($"invalid package manifest:\n{syntax.Diagnostics}"); }
        var model = Toml.ToModel(text);
        if (!model.TryGetValue("package", out var value) || value is not TomlTable package ||
            !package.TryGetValue("name", out var name) || name is not string packageName || !PackageName().IsMatch(packageName) ||
            !package.TryGetValue("version", out var version) || version is not string packageVersion || !Version().IsMatch(packageVersion))
        { throw new ArgumentException($"{path}: [package] needs an identifier name and a semantic version, for example 0.1.0"); }
        if (!package.TryGetValue("edition", out var edition) || edition is not string || (string)edition != "2026")
        { throw new ArgumentException($"{path}: this compiler supports edition = \"2026\""); }
        return model;
    }
    public static string Create(string name)
    {
        if (!PackageName().IsMatch(name)) { throw new ArgumentException("package names must start with a letter or underscore and contain letters, digits, underscores or hyphens"); }
        var directory = Path.GetFullPath(name);
        if (System.IO.Directory.Exists(directory) || File.Exists(directory)) { throw new IOException($"{directory} already exists"); }
        System.IO.Directory.CreateDirectory(Path.Combine(directory, "src"));
        File.WriteAllText(Path.Combine(directory, "chimera.toml"), $"[package]\nname = \"{name}\"\nversion = \"0.1.0\"\nedition = \"2026\"\n\n[dependencies]\n", Utf8);
        File.WriteAllText(Path.Combine(directory, "src", "main.chi"), "function main()\n{\n    print(\"Hello, Chimera!\")\n}\n\n" +
            "test \"arithmetic\"\n{\n    assertEqual(1 + 1, 2)\n}\n", Utf8);
        return directory;
    }
    public static void Add(string alias, string localPath)
    {
        if (!Identifier().IsMatch(alias) || alias == "std") { throw new ArgumentException("dependency aliases must be identifiers other than std"); }
        var manifest = FindManifest(Environment.CurrentDirectory) ?? throw new FileNotFoundException("no chimera.toml was found");
        var directory = Path.GetDirectoryName(manifest)!;
        var dependency = CanonicalDirectory(Path.GetFullPath(localPath, Environment.CurrentDirectory));
        _ = ReadManifest(Path.Combine(dependency, "chimera.toml"));
        if (PathComparer.Equals(dependency, directory)) { throw new ArgumentException("a package can't add itself as a dependency"); }
        var model = ReadManifest(manifest);
        if (!model.TryGetValue("dependencies", out var value)) { value = new TomlTable(); model.Add("dependencies", value); }
        if (value is not TomlTable dependencies) { throw new ArgumentException("dependencies must be a TOML table"); }
        if (dependencies.ContainsKey(alias)) { throw new ArgumentException($"dependency {alias} already exists"); }
        dependencies.Add(alias, new TomlTable { ["path"] = Path.GetRelativePath(directory, dependency).Replace('\\', '/') });
        File.WriteAllText(manifest, Toml.FromModel(model), Utf8);
    }
}
