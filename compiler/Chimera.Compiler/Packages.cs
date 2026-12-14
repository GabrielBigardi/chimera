using System.Text;
using System.Text.RegularExpressions;
using Tomlyn;
using Tomlyn.Model;

namespace Chimera.Compiler;

public sealed record PackageInput(string Name, string Directory, string? ManifestPath, IReadOnlyList<ModuleSyntax> Modules)
{
    public NativeOptions Native { get; init; } = NativeOptions.None;
    // `target` decides what std.c's C types are; the machine's own by default.
    public CompilationUnit Bind(bool requireMain = false, bool includeTests = false, TargetPlatform? target = null) => new(Modules, requireMain, includeTests, target);
}

// What the `[native]` tables of a package and its dependencies ask the linker for, on this
// operating system: C libraries, the directories to search for them, macOS frameworks, the
// Windows subsystem of the program, and whether it uses the DLL C runtime on Windows.
public sealed record NativeOptions(IReadOnlyList<string> Libraries, IReadOnlyList<string> LibraryPaths, IReadOnlyList<string> Frameworks, string Subsystem,
    bool DynamicCRuntime = false)
{
    public static NativeOptions None { get; } = new([], [], [], "console");
}

public static partial class Packages
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")] private static partial Regex Identifier();
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]*$")] private static partial Regex PackageName();
    [GeneratedRegex("^[0-9]+\\.[0-9]+\\.[0-9]+(?:-[0-9A-Za-z.-]+)?(?:\\+[0-9A-Za-z.-]+)?$")] private static partial Regex Version();
    [GeneratedRegex("^[A-Za-z0-9_+][A-Za-z0-9_+.-]*$")] private static partial Regex LibraryName();
    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9_ .-]*$")] private static partial Regex FrameworkName();

    private sealed class Node(string directory, string name, int id)
    {
        public string Directory { get; } = directory;
        public string Name { get; } = name;
        public int Id { get; } = id;
        public Dictionary<string, Node> Dependencies { get; } = new(StringComparer.Ordinal);
        public List<ModuleSyntax> Modules { get; } = [];
        public List<string> Libraries { get; } = [];
        public List<string> LibraryPaths { get; } = [];
        public List<string> Frameworks { get; } = [];
        public string? Subsystem { get; set; }
        public bool ChoosesSubsystem { get; set; }
        public bool DynamicCRuntime { get; set; }
        public string Key(string name) => Id == 0 ? name : $"package{Id}.{name}";
    }

    // `overlay` holds unsaved editor text by full path; other sources are read from disk. Git
    // dependencies are fetched when `fetch` is set (the language server only uses what's there),
    // and `update` resolves them again instead of using chimera.lock.
    // `system` chooses the `[native.<system>]` sections that apply: "windows", "linux" or "macos",
    // the host's by default.
    public static PackageInput Load(string? path = null, IReadOnlyDictionary<string, string>? overlay = null, bool fetch = true, bool update = false,
        string? system = null)
    {
        system ??= OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
        SourceText Read(string file) => overlay is not null && overlay.TryGetValue(Path.GetFullPath(file), out var text) ? new SourceText(file, text) : ReadSource(file);
        var fullPath = Path.GetFullPath(path ?? Environment.CurrentDirectory);
        var file = File.Exists(fullPath) && Path.GetExtension(fullPath) == ".chi";
        if (path is not null && !file && !System.IO.Directory.Exists(fullPath) && Path.GetFileName(fullPath) != "chimera.toml")
        { throw new ArgumentException("pass a .chi file, a package directory, or chimera.toml"); }
        var manifest = FindManifest(file || Path.GetFileName(fullPath) == "chimera.toml" ? Path.GetDirectoryName(fullPath)! : fullPath);
        if (manifest is null)
        {
            if (!file) { throw new FileNotFoundException("no chimera.toml was found in this directory or its parents"); }
            var document = Read(fullPath);
            var module = new Parser(new SourceText(path ?? fullPath, document.Text)).ParseModule(Path.GetFileNameWithoutExtension(fullPath));
            return new(Path.GetFileNameWithoutExtension(fullPath), Path.GetDirectoryName(fullPath)!, null, [module]);
        }
        var graph = new Dictionary<string, Node>(PathComparer);
        var lockFile = ReadLock(Path.GetDirectoryName(manifest)!);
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
            var sources = System.IO.Directory.EnumerateFiles(src, "*.chi", new EnumerationOptions
                { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false, MatchCasing = MatchCasing.CaseSensitive }).ToList();
            // A new file that an editor hasn't saved yet is part of the package too.
            var root = src + Path.DirectorySeparatorChar;
            sources.AddRange((overlay?.Keys ?? []).Where(file => file.EndsWith(".chi", StringComparison.Ordinal) && file.StartsWith(root, PathComparison) &&
                !sources.Any(existing => PathComparer.Equals(Path.GetFullPath(existing), file))));
            foreach (var sourcePath in sources.OrderBy(path => Path.GetRelativePath(src, path).Replace('\\', '/'), StringComparer.Ordinal))
            {
                var parts = Path.ChangeExtension(Path.GetRelativePath(src, sourcePath), null).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Any(part => !Identifier().IsMatch(part))) { throw new ArgumentException($"module paths must contain identifiers: {sourcePath}"); }
                var name = string.Join('.', parts);
                node.Modules.Add(new Parser(Read(sourcePath)).ParseModule(name) with { Key = node.Key(name), EntryPackage = node.Id == 0 });
            }
            ReadNative(model, node, system);
            if (model.TryGetValue("dependencies", out var dependencies))
            {
                if (dependencies is not TomlTable table) { throw new ArgumentException($"{directory}/chimera.toml: dependencies must be a table"); }
                foreach (var (alias, value) in table.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    if (!Identifier().IsMatch(alias) || alias == "std") { throw new ArgumentException($"invalid dependency alias: {alias}"); }
                    if (value is TomlTable { } source && source.ContainsKey("git"))
                    {
                        var git = ParseGitSource(alias, source, Path.Combine(directory, "chimera.toml"));
                        node.Dependencies.Add(alias, ReadPackage(ResolveGit(alias, git, lockFile, fetch, update)));
                        continue;
                    }
                    if (value is not TomlTable dependency || !dependency.TryGetValue("path", out var location) || location is not string localPath || localPath.Length == 0 || dependency.Count != 1)
                    { throw new ArgumentException($"dependency {alias} must use {{ path = \"../package\" }} or {{ git = \"url\", tag = \"v1.0.0\" }}"); }
                    node.Dependencies.Add(alias, ReadPackage(Path.GetFullPath(localPath, directory)));
                }
            }
            return node;
        }
        var root = ReadPackage(Path.GetDirectoryName(manifest)!);
        if (fetch) { WriteLock(lockFile); }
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
        var nodes = graph.Values.OrderBy(node => node.Id).ToArray();
        if (nodes.Skip(1).FirstOrDefault(node => node.ChoosesSubsystem) is { } library)
        { throw new ArgumentException($"{library.Directory}: only the application package can choose native.windows.subsystem"); }
        // Libraries a later package needs come after it, so static linkers find every symbol.
        static IReadOnlyList<string> Distinct(IEnumerable<string> items, IEqualityComparer<string> comparer) =>
            items.Reverse().Distinct(comparer).Reverse().ToArray();
        var native = new NativeOptions(Distinct(nodes.SelectMany(node => node.Libraries), StringComparer.Ordinal),
            Distinct(nodes.SelectMany(node => node.LibraryPaths), PathComparer), Distinct(nodes.SelectMany(node => node.Frameworks), StringComparer.Ordinal),
            root.Subsystem ?? "console", nodes.Any(node => node.DynamicCRuntime));
        return new(root.Name, root.Directory, manifest, modules) { Native = native };
    }

    // `[native]` lists C libraries for every operating system; `[native.windows]`, `[native.linux]`
    // and `[native.macos]` add to it for one of them.
    private static void ReadNative(TomlTable model, Node node, string host)
    {
        if (!model.TryGetValue("native", out var value)) { return; }
        var manifest = Path.Combine(node.Directory, "chimera.toml");
        if (value is not TomlTable table) { throw new ArgumentException($"{manifest}: native must be a table"); }
        string[] systems = ["windows", "linux", "macos"];
        string[] Strings(TomlTable section, string key, string name)
        {
            if (!section.TryGetValue(key, out var item)) { return []; }
            if (item is not TomlArray array || array.Any(element => element is not string))
            { throw new ArgumentException($"{manifest}: {name}.{key} must be a list of strings"); }
            return array.Cast<string>().ToArray();
        }
        void Apply(TomlTable section, string name, string? system)
        {
            foreach (var key in section.Keys)
            {
                var allowed = key is "libraries" or "library-paths" || key == "frameworks" && system == "macos" || key is "subsystem" or "c-runtime" && system == "windows" ||
                    system is null && systems.Contains(key);
                if (!allowed)
                {
                    throw new ArgumentException($"{manifest}: unknown key {name}.{key}; use libraries and library-paths" +
                        (system is null ? ", or a windows, linux or macos table" : system == "macos" ? ", or frameworks" : system == "windows" ? ", subsystem or c-runtime" : ""));
                }
            }
            var libraries = Strings(section, "libraries", name);
            if (libraries.FirstOrDefault(library => !LibraryName().IsMatch(library)) is { } badLibrary)
            { throw new ArgumentException($"{manifest}: `{badLibrary}` isn't a library name; write the name the linker's -l option takes, such as \"raylib\""); }
            var paths = Strings(section, "library-paths", name);
            if (paths.Any(path => path.Length == 0)) { throw new ArgumentException($"{manifest}: {name}.library-paths can't contain an empty path"); }
            var frameworks = Strings(section, "frameworks", name);
            if (frameworks.FirstOrDefault(framework => !FrameworkName().IsMatch(framework)) is { } badFramework)
            { throw new ArgumentException($"{manifest}: `{badFramework}` isn't a framework name"); }
            string? subsystem = null;
            if (section.TryGetValue("subsystem", out var chosen))
            {
                if (chosen is not ("console" or "windows")) { throw new ArgumentException($"{manifest}: {name}.subsystem must be \"console\" or \"windows\""); }
                subsystem = (string)chosen;
            }
            // Libraries built with MSVC's /MD (most prebuilt ones) need the DLL C runtime.
            var dynamic = false;
            if (section.TryGetValue("c-runtime", out var runtime))
            {
                if (runtime is not ("static" or "dynamic")) { throw new ArgumentException($"{manifest}: {name}.c-runtime must be \"static\" or \"dynamic\""); }
                dynamic = (string)runtime == "dynamic";
            }
            // Checked on every operating system, so a manifest is valid or invalid everywhere.
            node.ChoosesSubsystem |= subsystem is not null;
            if (system is not null && system != host) { return; }
            node.DynamicCRuntime |= dynamic;
            node.Libraries.AddRange(libraries);
            node.LibraryPaths.AddRange(paths.Select(path => Path.GetFullPath(path, node.Directory)));
            node.Frameworks.AddRange(frameworks);
            node.Subsystem = subsystem ?? node.Subsystem;
        }
        Apply(table, "native", null);
        foreach (var system in systems)
        {
            if (!table.TryGetValue(system, out var section)) { continue; }
            if (section is not TomlTable platform) { throw new ArgumentException($"{manifest}: native.{system} must be a table"); }
            Apply(platform, "native." + system, system);
        }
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
    // `chi update`: resolves every git dependency's tag, branch or default branch again and
    // records the commits in chimera.lock.
    public static void Update(string? path = null) => _ = Load(path, update: true);

    // `chi add <alias> --git <url> [--tag|--branch|--rev <name>]`.
    public static void AddGit(string alias, string url, string? kind, string? name)
    {
        if (!Identifier().IsMatch(alias) || alias == "std") { throw new ArgumentException("dependency aliases must be identifiers other than std"); }
        var manifest = FindManifest(Environment.CurrentDirectory) ?? throw new FileNotFoundException("no chimera.toml was found");
        var dependency = new TomlTable { ["git"] = url };
        if (kind is not null) { dependency[kind] = name!; }
        _ = ParseGitSource(alias, dependency, manifest);
        var model = ReadManifest(manifest);
        if (!model.TryGetValue("dependencies", out var value)) { value = new TomlTable(); model.Add("dependencies", value); }
        if (value is not TomlTable dependencies) { throw new ArgumentException("dependencies must be a TOML table"); }
        if (dependencies.ContainsKey(alias)) { throw new ArgumentException($"dependency {alias} already exists"); }
        dependencies.Add(alias, dependency);
        // Fetching it checks the URL and reference; a dependency that can't be fetched isn't added.
        var original = File.ReadAllText(manifest, Utf8);
        File.WriteAllText(manifest, Toml.FromModel(model), Utf8);
        try { _ = Load(manifest); }
        catch
        {
            File.WriteAllText(manifest, original, Utf8);
            throw;
        }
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
