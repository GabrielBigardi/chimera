using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Chimera.Compiler;
using Xunit;
using Binder = Chimera.Compiler.Binder;

namespace Chimera.Tests;

// The compiler written in Chimera (selfhost/) must read every source file as this one does: the
// same tokens, trees and errors, on our own sources, on damaged copies of them, and on generated
// programs that mix syntax in ways ours don't.
public sealed class SelfHostTests(SelfHostTests.Compiler compiler) : IClassFixture<SelfHostTests.Compiler>
{
    // The compiler in Chimera, built once for all of these tests.
    public sealed class Compiler : IDisposable
    {
        private readonly TemporaryDirectory folder = new();
        private readonly Lazy<Task<string>> program;
        public Compiler() => program = new(Build);
        public Task<string> Program => program.Value;

        private async Task<string> Build()
        {
            var package = Path.Combine(folder.Path, "selfhost");
            TestSupport.CopyDirectory(Path.Combine(AppContext.BaseDirectory, "selfhost"), package);
            var path = Path.Combine(folder.Path, "selfhost.exe");
            // The largest program that the tests build, by far.
            var build = await TestSupport.Cli(["build", package, "-o", path, .. TestSupport.BuildOptions], seconds: 300);
            Assert.True(build.ExitCode == 0, build.Output + build.Error);
            return path;
        }

        public void Dispose() => folder.Dispose();
    }

    private const int Programs = 150;
    private static readonly string[] SourceFolders = ["run", "compile-fail", "examples", "interop", "std", "benchmarks", "selfhost"];

    [Fact]
    public async Task ReadsTheSameTokens()
    {
        await Compare("tokens", source =>
        {
            var lexer = new Lexer(source);
            var tokens = lexer.Lex(recover: true);
            return new Dictionary<string, object?> { ["tokens"] = tokens, ["errors"] = lexer.Errors };
        });
    }

    [Fact]
    public async Task ReadsTheSameSyntaxTrees()
    {
        // The generated programs are mostly valid, or little of them would be compared.
        var statements = Enumerable.Range(1, Programs).Sum(seed => new Parser(new SourceText("main.chi", Generate(new Random(seed)))).ParseModule("main")
            .Declarations.OfType<FunctionDeclaration>().Where(function => function.Name == "main").Sum(function => function.Body?.Statements.Count ?? 0));
        Assert.True(statements > Programs * 25 / 2, $"only {statements} generated statements parse");
        await Compare("tree", source =>
        {
            var module = new Parser(source).ParseModule("main");
            return new Dictionary<string, object?> { ["imports"] = module.Imports, ["declarations"] = module.Declarations, ["tests"] = module.Tests, ["errors"] = module.Errors };
        });
    }

    [Fact]
    public async Task FormatsTheSame()
    {
        static (string? Text, IReadOnlyList<Diagnostic> Errors, string? Changed) Format(SourceText source)
        {
            try { return (Formatter.Format(source.Path, source.Text), [], null); }
            catch (CompilationException error) { return (null, error.Errors.Select(item => item.Diagnostic).ToArray(), null); }
            catch (InvalidOperationException error)
            {
                var near = error.Message.IndexOf("near `", StringComparison.Ordinal) + 6;
                return (null, [], error.Message[near..error.Message.LastIndexOf("`; it was", StringComparison.Ordinal)]);
            }
        }
        var formatted = 0;
        await Compare("format", source =>
        {
            var (text, errors, changed) = Format(source);
            if (text is not null) { Interlocked.Increment(ref formatted); }
            return new Dictionary<string, object?> { ["text"] = text, ["errors"] = errors, ["changed"] = changed };
        }, (name, text, add) =>
        {
            var random = Seeded(name);
            for (var copy = 1; copy <= 6; copy++) { add($"{name}, messy copy {copy}", Messy(text, random)); }
            add($"{name}, damaged copy", Damage(text, random));
        }, onlyValid: true);
        Assert.True(formatted > 1100, $"only {formatted} sources were formatted");
    }

    // A program's modules, by name. Types, members and signatures must come out the same, and so must
    // what's wrong with them; function bodies aren't bound yet.
    [Fact]
    public async Task BindsTheSameDeclarations() => await CompareBinding("signatures", (text, random) => Rename(text, random), add =>
    {
        for (var seed = 1; seed <= 400; seed++) { add($"generated declarations {seed}", [("main", Declarations(new Random(seed)))]); }
        for (var seed = 1; seed <= 600; seed++) { add($"generated relations {seed}", Relations(new Random(seed))); }
    });

    // What functions do, as typed trees, and what's wrong in them.
    [Fact]
    public async Task BindsTheSameBodies() => await CompareBinding("bodies", Disturb, add =>
    {
        foreach (var (name, modules) in SelfHostPrograms.Written()) { add(name, modules); }
    }, vary: true);

    // What needs the whole program: what functions throw, `mut` access, tasks and warnings.
    [Fact]
    public async Task ChecksTheSame() => await CompareBinding("checks", Disturb, add =>
    {
        foreach (var (name, modules) in SelfHostPrograms.ForChecks()) { add(name, modules); }
    }, vary: true);

    // Generic functions copied for the types they're used with, and the tables of interfaces.
    [Fact]
    public async Task CopiesGenericsTheSame() => await CompareBinding("copies", Disturb, add =>
    {
        foreach (var (name, modules) in SelfHostPrograms.ForCopies()) { add(name, modules); }
    }, vary: true);

    // The LLVM code of whole programs, for each platform's conventions, and of programs that run tests.
    [Theory]
    [InlineData("debug", "win-x64")]
    [InlineData("release", "win-x64")]
    [InlineData("tests", "win-x64")]
    [InlineData("modules", "win-x64")]
    [InlineData("units", "win-x64")]
    [InlineData("units", "linux-x64")]
    [InlineData("debug", "linux-x64")]
    [InlineData("release", "osx-arm64")]
    [InlineData("release", "wasi-wasm")]
    public async Task GeneratesTheSameCode(string mode, string platform) => await CompareBinding(mode, Disturb, add =>
    {
        foreach (var (name, modules) in SelfHostPrograms.ForCode()) { add(name, modules); }
    }, vary: true, platform);

    // The LLVM modules that a debug build is split into, or a release build with units this small, one after another.
    private static string Modules(object program)
    {
        var split = typeof(Binder).Assembly.GetType("Chimera.Compiler.IrPartitioner")!.GetMethod("Split")!;
        var parts = ((System.Collections.IEnumerable)split.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [program, 5_000], null)!).Cast<object>();
        string Read(object part, string name) => (string)part.GetType().GetProperty(name)!.GetValue(part)!;
        return string.Concat(parts.Select(part => $"; {Read(part, "Name")}\n{Read(part, "Text")}"));
    }

    // Compares what the C# compiler generates for a program, or its first error.
    private static string? CodeDifference(ModuleSyntax[] modules, string mode, TargetPlatform target, JsonElement actual, ref int clean)
    {
        string? code = null, error = null;
        try
        {
            var unit = new CompilationUnit(modules, modules[0].Key == "main" && mode != "tests", mode == "tests", target);
            var type = typeof(Binder).Assembly.GetType("Chimera.Compiler.NativeEmitter")!;
            var emitter = Activator.CreateInstance(type, unit, target, mode is "release" or "units", mode == "tests" ? unit.Tests : null);
            var made = type.GetMethod(mode is "modules" or "units" ? "GenerateProgram" : "Generate")!.Invoke(emitter, BindingFlags.DoNotWrapExceptions, null, null, null)!;
            code = (mode is "modules" or "units" ? Modules(made) : (string)made).Replace("\r\n", "\n", StringComparison.Ordinal);
            Interlocked.Increment(ref clean);
        }
        catch (CompilationException problem) { error = problem.Errors[0].Diagnostic.Message; }
        if (actual.GetProperty("error").GetString() is var other && other != error) { return $".error is {other ?? "nothing"} instead of {error ?? "nothing"}"; }
        if (code is null || actual.GetProperty("code").GetString() is var generated && generated == code) { return null; }
        var (mine, theirs) = (generated!.Split('\n'), code.Split('\n'));
        var line = Enumerable.Range(0, Math.Max(mine.Length, theirs.Length)).First(index => index >= mine.Length || index >= theirs.Length || mine[index] != theirs[index]);
        return $".code has {(line < mine.Length ? mine[line] : "nothing")} instead of {(line < theirs.Length ? theirs[line] : "nothing")}";
    }

    private async Task CompareBinding(string command, Func<string, Random, string> disturb, Action<Action<string, (string Key, string Text)[]>> generate, bool vary = false, string? platform = null)
    {
        // Copies with changes are for this computer's kind of program; for others the programs as they are do.
        var copies = platform is "win-x64" or null && command is not ("tests" or "modules" or "units") ? vary ? 4 : 8 : 0;
        using var temporary = new TemporaryDirectory();
        var program = await compiler.Program;
        var programs = new List<(string Name, (string Key, string Path, string Text)[] Modules)>();
        void Add(string name, IEnumerable<(string Key, string Text)> modules)
        {
            var folder = Directory.CreateDirectory(Path.Combine(temporary.Path, "programs", programs.Count.ToString())).FullName;
            programs.Add((name, modules.Select((module, index) =>
            {
                var path = Path.Combine(folder, index + ".chi");
                // Places in trees are bytes there and UTF-16 units here, which other tests convert.
                var text = platform is not null ? module.Text : string.Concat(module.Text.EnumerateRunes().Select(rune => rune.IsAscii ? rune.ToString() : "x"));
                File.WriteAllText(path, text, new UTF8Encoding(false));
                return (module.Key, path, text);
            }).ToArray()));
        }
        void AddVaried(string name, (string Key, string Text)[] modules)
        {
            Add(name, modules);
            var random = Seeded(name);
            for (var copy = 1; copy <= copies; copy++)
            {
                var changed = random.Next(modules.Length);
                Add($"{name}, disturbed copy {copy}", modules.Select((module, index) => index == changed ? (module.Key, disturb(module.Text, random)) : module));
            }
        }
        string Read(string path) => File.ReadAllText(path);
        foreach (var folder in new[] { "run", "compile-fail", "benchmarks" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, folder), "*.chi", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            { AddVaried(Path.GetRelativePath(AppContext.BaseDirectory, file), [(Path.GetFileNameWithoutExtension(file), Read(file))]); }
        }
        foreach (var manifest in new[] { "examples", "interop", "selfhost" }.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, folder), "chimera.toml", SearchOption.AllDirectories)).Order(StringComparer.Ordinal))
        {
            // Imports of other packages are resolved while loading them, which isn't written yet.
            if (Read(manifest).Contains("path =", StringComparison.Ordinal)) { continue; }
            var root = Path.Combine(Path.GetDirectoryName(manifest)!, "src");
            AddVaried(Path.GetRelativePath(AppContext.BaseDirectory, Path.GetDirectoryName(manifest)!), Directory.EnumerateFiles(root, "*.chi", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .Select(file => (Path.ChangeExtension(Path.GetRelativePath(root, file), null).Replace(Path.DirectorySeparatorChar, '.'), Read(file))).ToArray());
        }
        var library = Path.Combine(AppContext.BaseDirectory, "std");
        AddVaried("std", Directory.EnumerateFiles(library, "*.chi").Order(StringComparer.Ordinal).Select(file => ("std." + Path.GetFileNameWithoutExtension(file), Read(file))).ToArray());
        generate(vary ? AddVaried : (name, modules) => Add(name, modules));

        var list = Path.Combine(temporary.Path, "programs.txt");
        await File.WriteAllLinesAsync(list, programs.Select(item => string.Join('\t', item.Modules.Select(module => $"{module.Key}={module.Path}"))));
        var (bound, clean) = (0, 0);
        var differences = await Differences(program, platform is null ? [command, list, library] : [command, list, library, platform], programs.Count, (index, line) =>
        {
            var (name, modules) = programs[index];
            var parsed = modules.Select(module => new Parser(new SourceText(module.Path, module.Text)).ParseModule(module.Key) with
            { Key = module.Key, Standard = module.Key.StartsWith("std.", StringComparison.Ordinal) }).ToArray();
            using var actual = JsonDocument.Parse(line, new() { MaxDepth = 4096 });
            if (parsed.Any(module => module.Errors.Count > 0))
            {
                if (name.StartsWith("generated", StringComparison.Ordinal) || name.StartsWith("written", StringComparison.Ordinal) && !name.Contains("disturbed", StringComparison.Ordinal)) { return $"{name} doesn't parse: {parsed.First(module => module.Errors.Count > 0).Errors[0].Message}"; }
                return actual.RootElement.ValueKind == JsonValueKind.Null ? null : $"{name}: should have syntax errors";
            }
            if (platform is not null)
            {
                Interlocked.Increment(ref bound);
                if (name.StartsWith("written program", StringComparison.Ordinal) && !name.Contains("disturbed", StringComparison.Ordinal) && actual.RootElement.GetProperty("error").GetString() is { } mistake)
                { return $"{name}: .error is {mistake}"; }
                return CodeDifference(parsed, command, TargetPlatform.Get(platform), actual.RootElement, ref clean) is { } problem ? $"{name}: {problem}" : null;
            }
            var outline = new Outline(new Binder(StandardLibrary.With(parsed), TargetPlatform.Get("win-x64")), command);
            Interlocked.Increment(ref bound);
            if (outline.Problems == 0) { Interlocked.Increment(ref clean); }
            else if (name == "written right bodies") { return $"{name} has errors, such as {outline.First}"; }
            return outline.Difference(actual.RootElement) is { } difference ? $"{name}: {difference}" : null;
        });
        Assert.True(differences.IsEmpty, $"{differences.Count} of {programs.Count} programs differ:\n{string.Join("\n", differences.Order(StringComparer.Ordinal)
            .GroupBy(item => System.Text.RegularExpressions.Regex.Replace(item[(item.IndexOf(": .", StringComparison.Ordinal) + 2)..], "[0-9]+", "#")).OrderByDescending(group => group.Count()).Take(12).Select(group => $"{group.Count()} like {group.First()}"))}");
        var (programsBound, withoutErrors, withErrors) = platform is not null ? copies == 0 ? (130, 110, 10) : (480, 170, 250) : command == "copies" ? (300, 100, 100) : (900, 200, 400);
        Assert.True(bound > programsBound && clean > withoutErrors && bound - clean > withErrors, $"{bound} bound, {clean} of them without errors");
    }

    // The same choices for a file every time, and in every run of the tests.
    private static Random Seeded(string name) => new(name.Replace('\\', '/').Aggregate(17, (hash, character) => unchecked(hash * 31 + character)));

    // Reads each source with both compilers. `vary` adds changed copies of one, and by default damaged ones.
    private async Task Compare(string command, Func<SourceText, IReadOnlyDictionary<string, object?>> read,
        Action<string, string, Action<string, string>>? vary = null, bool onlyValid = false)
    {
        vary ??= (name, text, add) =>
        {
            var random = Seeded(name);
            for (var copy = 1; copy <= 6; copy++) { add($"{name}, damaged copy {copy}", Damage(text, random)); }
        };
        using var temporary = new TemporaryDirectory();
        var program = await compiler.Program;

        var sources = new List<(string Name, string Path, string Text)>();
        var folder = Directory.CreateDirectory(Path.Combine(temporary.Path, "sources")).FullName;
        void Add(string name, string text)
        {
            var path = Path.Combine(folder, $"{sources.Count}.chi");
            File.WriteAllText(path, text, new UTF8Encoding(false));
            sources.Add((name, path, text));
        }
        foreach (var file in SourceFolders.SelectMany(name => Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, name), "*.chi", SearchOption.AllDirectories)).Order(StringComparer.Ordinal))
        {
            var text = File.ReadAllText(file);
            var name = Path.GetRelativePath(AppContext.BaseDirectory, file);
            Add(name, text);
            vary(name, text, Add);
        }
        for (var seed = 1; seed <= Programs; seed++) { Add($"generated program {seed}", Generate(new Random(seed), onlyValid)); }
        foreach (var (text, index) in SelfHostPrograms.Deep.Select((text, index) => (text, index))) { Add($"deep source {index}", text + "\nfunction main() { }\n"); }
        Assert.True(sources.Count > 1000, $"only {sources.Count} sources");
        var list = Path.Combine(temporary.Path, "sources.txt");
        await File.WriteAllLinesAsync(list, sources.Select(source => source.Path));
        var differences = await Differences(program, [command, list], sources.Count, (index, line) =>
        {
            var (name, path, text) = sources[index];
            var source = new SourceText(path, text);
            using var actual = JsonDocument.Parse(line, new() { MaxDepth = 4096 });
            // The formatter makes tabs spaces first, so its errors' places count them so.
            var comparison = new Comparison(command == "format" ? source.Text.Replace("\t", "    ", StringComparison.Ordinal) : source.Text);
            try { comparison.Fields(read(source).ToDictionary(item => item.Key, item => (item.Value, item.Value?.GetType() ?? typeof(object))), actual.RootElement, ""); }
            catch (DifferenceException difference) { return $"{name}: {difference.Message}"; }
            return null;
        });
        Assert.True(differences.IsEmpty, $"{differences.Count} of {sources.Count} sources differ:\n{string.Join("\n", differences.Order(StringComparer.Ordinal).Take(8))}");
    }

    // Loading packages: their modules, what each import means, what to link, and what's wrong with a manifest.
    [Theory]
    [InlineData("windows")]
    [InlineData("linux")]
    [InlineData("macos")]
    public async Task LoadsTheSamePackages(string system)
    {
        using var temporary = new TemporaryDirectory();
        var folders = new List<string>();
        string Folder(string name, string manifest, params (string Path, string Text)[] files)
        {
            var folder = Directory.CreateDirectory(Path.Combine(temporary.Path, name)).FullName;
            File.WriteAllText(Path.Combine(folder, "chimera.toml"), manifest);
            foreach (var (path, text) in files)
            {
                var file = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, text);
            }
            return folder;
        }
        foreach (var manifest in new[] { "examples", "interop", "selfhost" }.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, folder), "chimera.toml", SearchOption.AllDirectories)))
        { folders.Add(Path.GetDirectoryName(manifest)!); }
        folders.Add(Path.Combine(AppContext.BaseDirectory, "run", "hello.chi"));
        folders.Add(Path.Combine(temporary.Path, "nowhere"));
        var number = 0;
        foreach (var text in SelfHostPrograms.Manifests)
        {
            var folder = Folder($"{number++}/app", text, ("src/main.chi", "import tools\nimport tools.deep.inner\nimport models\nimport std.fs\nfunction main() { }\ntest \"own\" { }\n"), ("src/models.chi", ""), ("src/b/c.chi", ""), ("src/b.chi", ""));
            Folder($"{number - 1}/tools", "[package]\nname = \"tools\"\nversion = \"1.0.0\"\nedition = \"2026\"\n[dependencies]\nback = { path = \"../app\" }\n[native]\nlibraries = [\"z\", \"m\"]\nlibrary-paths = [\"libs/../lib\"]\n",
                ("src/main.chi", "import back.models\nimport deep.inner\n"), ("src/deep/inner.chi", ""), ("src/notes.txt", "x"));
            Folder($"{number - 1}/chooser", "[package]\nname = \"chooser\"\nversion = \"1.0.0\"\nedition = \"2026\"\n[native.windows]\nsubsystem = \"windows\"\n", ("src/main.chi", ""));
            Folder($"{number - 1}/empty", "[package]\nname = \"empty\"\nversion = \"1.0.0\"\nedition = \"2026\"\n");
            Folder($"{number - 1}/odd", "[package]\nname = \"odd\"\nversion = \"1.0.0\"\nedition = \"2026\"\n", ("src/not-a-name.chi", ""));
            Folder($"{number - 1}/none", "[package]\nname = \"none\"\nversion = \"1.0.0\"\nedition = \"2026\"\n", ("src/notes.txt", ""));
            folders.Add(folder);
        }
        folders.Add(Path.Combine(temporary.Path, "0", "none"));
        folders.Add(Path.Combine(temporary.Path, "0", "app", "src"));
        folders.Add(Path.Combine(temporary.Path, "0", "app", "chimera.toml"));
        folders.Add(Path.Combine(temporary.Path, "0", "app", "src", "main.chi"));
        var list = Path.Combine(temporary.Path, "folders.txt");
        await File.WriteAllLinesAsync(list, folders);
        var differences = await Differences(await compiler.Program, ["packages", list, system], folders.Count, (index, line) =>
        {
            object expected;
            try
            {
                var package = Packages.Load(folders[index], system: system);
                expected = new
                {
                    name = package.Name, directory = package.Directory, manifest = package.ManifestPath,
                    modules = package.Modules.Select(module => $"{module.Key} {module.Name} {module.Source.Path} {(module.EntryPackage ? "true" : "false")} {module.Tests.Count} " +
                        $"[{string.Join(", ", module.Imports.Select(import => $"\"{import.ResolvedModule ?? import.Module}\""))}]"),
                    native = new
                    {
                        libraries = package.Native.Libraries, libraryPaths = package.Native.LibraryPaths, frameworks = package.Native.Frameworks,
                        subsystem = package.Native.Subsystem, hasDynamicRuntime = package.Native.DynamicCRuntime
                    },
                    error = (string?)null
                };
            }
            // Where TOML itself is wrong, only that is said the same way.
            catch (Exception error) when (error is ArgumentException or IOException)
            {
                expected = new { name = "", directory = "", manifest = (string?)null, modules = Array.Empty<string>(), native = new { libraries = Array.Empty<string>(), libraryPaths = Array.Empty<string>(),
                    frameworks = Array.Empty<string>(), subsystem = "console", hasDynamicRuntime = false }, error = error.Message.Split('\n')[0] };
            }
            using var actual = JsonDocument.Parse(line);
            var shown = JsonSerializer.Deserialize<Dictionary<string, object?>>(line)!;
            if (actual.RootElement.GetProperty("error").GetString() is { } message) { shown["error"] = message.Split('\n')[0]; }
            var (mine, theirs) = (JsonSerializer.Serialize(shown), JsonSerializer.Serialize(expected));
            return mine == theirs ? null : $"{Path.GetRelativePath(temporary.Path, folders[index])}\n   {mine}\n   {theirs}";
        });
        Assert.True(differences.IsEmpty, $"{differences.Count} of {folders.Count} differ:\n{string.Join("\n", differences.Order(StringComparer.Ordinal).Take(8))}");
    }

    // Runs the program, which writes a line for each of `count` inputs, too much to hold together, and
    // returns what `compare` says of the lines that are wrong.
    private static async Task<ConcurrentBag<string>> Differences(string program, string[] arguments, int count, Func<int, string, string?> compare)
    {
        var start = new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var differences = new ConcurrentBag<string>();
        var read = 0;
        await Parallel.ForEachAsync(Lines(process.StandardOutput), (line, _) =>
        {
            Interlocked.Increment(ref read);
            if (compare(line.Index, line.Text) is { } difference) { differences.Add(difference); }
            return ValueTask.CompletedTask;
        });
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"the program stopped after {read} of {count}: {await errors}");
        Assert.Equal(count, read);
        return differences;
    }

    private static async IAsyncEnumerable<(int Index, string Text)> Lines(StreamReader reader)
    {
        for (var index = 0; await reader.ReadLineAsync() is { } line; index++) { yield return (index, line); }
    }

    private static readonly string[] Junk =
    [
        "\"", "'", "\"\"\"", "{", "}", "(", ")", "[", "]", "/*", "*/", "//", "\\", "\n", "\t", ";", ",", ".", "..", "..=", "=>", ":=", ":", "?", "?.", "??=", ">>", ">>=", "<", "&*",
        "0x", "0b12", "1_", "1e", "9.5e+", "99999999999999999999999", "0xFFFF_FFFF_FFFF_FFFF", "'ab'", "'\\u{1F600}'", "\"\\u{110000}\"", "\"\\q\"", "\"a{b}c\"", "\"{\"", "é", "😀", "#", "`",
        "let", "const x = 1", "fn", "new", "throws", "try", "function", "var", "mut", "struct", "class", "enum", "if", "else", "switch", "when", "or", "is", "as", "throw", "return", "export", "import",
        "@", "@extern(\"C\")", "private", "static", "test \"x\"", "*", "&", "-", "!", "null", "true", "with", "spawn", "await", "lock", "unsafe", "defer", "for", "while", "do", "break", "x: y"
    ];

    // `text` with one to three changes: a piece left out, repeated or moved, or something inserted.
    private static string Damage(string text, Random random)
    {
        var result = new StringBuilder(text);
        for (var change = random.Next(1, 4); change > 0 && result.Length > 2; change--)
        {
            int Boundary()
            {
                var at = random.Next(result.Length + 1);
                return at > 0 && at < result.Length && char.IsLowSurrogate(result[at]) ? at - 1 : at;
            }
            var (first, second) = (Boundary(), Boundary());
            var start = Math.Min(first, second);
            var end = random.Next(3) == 0 ? Math.Max(first, second) : Math.Min(result.Length, start + random.Next(1, 12));
            if (end < result.Length && char.IsLowSurrogate(result[end])) { end++; }
            var piece = result.ToString(start, Math.Min(end - start, 400) is var length && start + length < result.Length && char.IsLowSurrogate(result[start + length]) ? length + 1 : length);
            switch (random.Next(5))
            {
                case 0: result.Remove(start, end - start); break;
                case 1: result.Insert(start, piece); break;
                case 2: result.Insert(Boundary(), piece); break;
                default: result.Insert(start, Junk[random.Next(Junk.Length)]); break;
            }
        }
        return result.ToString();
    }

    private static readonly string[] Binary =
    [
        "??", "||", "&&", "==", "!=", "===", "!==", "<", ">", "<=", ">=", "..<", "..=", "|", "^", "&", "<<", ">>", "+", "-", "&+", "&-", "*", "/", "%", "&*"
    ];
    private static readonly string[] Unary = ["-", "!", "~", "+", "await ", "spawn ", "&", "*"];
    private static readonly string[] Types = ["int", "string?", "u8[]", "u8[16]", "Map<string, int[]>", "(int, string) => bool", "(low: int, high: int)", "Set<Set<int>>", "u8*?*", "std.List<T>?"];
    private static readonly string[] Patterns = [".Some(x)", ".None", "Color.Red", "1", "-1..<5", "'a'..='z'", "\"text\"", "null", "other", "(a, .B(c: 2, ..))"];

    // A program of statements with random expressions, broken over lines at random.
    private static string Generate(Random random, bool onlyValid = false)
    {
        string Pick(string[] items) => items[random.Next(items.Length)];
        string Break() => random.Next(60) == 0 ? "\n        " : " ";
        string Lambda(int depth) => random.Next(3) switch
        {
            0 => $"(a, mut b: int) => {Expression(depth + 1)}",
            1 => $"(a): {Pick(Types)} => ({{ left: {Expression(depth + 1)}, right }})",
            _ => $"n => {{ return {Expression(depth + 1)} }}"
        };
        // A lambda or an object literal needs parentheses, except as a whole value.
        string Expression(int depth) => random.Next(12) == 0 && depth < 3 ? Lambda(depth) : Mixed(depth);
        string Mixed(int depth)
        {
            var text = new StringBuilder(Operand(depth));
            // Comparisons and ranges can't be chained, so mostly one at a time.
            var compared = false;
            for (var count = random.Next(depth > 1 ? 2 : 4); count > 0; count--)
            {
                text.Append(Break());
                if (random.Next(10) == 0) { text.Append(random.Next(2) == 0 ? $"as {Pick(Types)}" : $"is {Pick(Patterns)}"); }
                else
                {
                    var op = Pick(Binary);
                    while (compared && op.TrimEnd('<', '=', '>') is "" or "!" or ".." && op is not ("<<" or ">>") && random.Next(40) != 0) { op = Pick(Binary); }
                    compared |= op.TrimEnd('<', '=', '>') is "" or "!" or ".." && op is not ("<<" or ">>");
                    text.Append(op).Append(Break()).Append(Operand(depth));
                }
            }
            return random.Next(12) == 0 && depth < 2 ? $"{text}{Break()}? {Expression(depth + 1)} : {Expression(depth + 1)}" : text.ToString();
        }
        string List(int depth, Func<string> item)
        {
            var items = string.Join("," + Break(), Enumerable.Range(0, random.Next(4)).Select(_ => item()));
            return items.Length > 0 && random.Next(8) == 0 ? items + "," : items;
        }
        string Operand(int depth)
        {
            if (depth > 2) { return random.Next(3) switch { 0 => "x", 1 => "1_000", _ => "2.5e-3" }; }
            var text = random.Next(18) switch
            {
                0 => $"({Expression(depth + 1)})",
                1 => $"[{List(depth, () => Expression(depth + 1))}]",
                2 => $"[{Expression(depth + 1)}: {Expression(depth + 1)}, \"k\": 1]",
                3 => $"(a: {Expression(depth + 1)}, {Expression(depth + 1)})",
                4 => $"\"text {{{Expression(depth + 1)}}} more\"",
                5 => $"({Lambda(depth)})",
                6 => "(a as int)",
                7 => $"({{ left: {Expression(depth + 1)}, right }})",
                8 => $"(throw {Expression(depth + 1)})",
                9 => $"switch ({Expression(depth + 1)})\n    {{\n        {Pick(Patterns)} or {Pick(Patterns)} when {Mixed(depth + 1)} => {Expression(depth + 1)}\n        _ => .Zero\n    }}",
                10 => Pick(Unary) + Operand(depth + 1),
                11 => "'\\u{1F600}'",
                12 => ".Case",
                13 => "0xFF_FF",
                _ => "name"
            };
            for (var count = random.Next(3); count > 0; count--)
            {
                text += random.Next(8) switch
                {
                    0 => $"({List(depth, () => (random.Next(4) == 0 ? "mut " : "") + (random.Next(4) == 0 ? "label: " : "") + Expression(depth + 1))})",
                    1 => $"[{Expression(depth + 1)}]",
                    2 when text.EndsWith("name", StringComparison.Ordinal) => $"<{Pick(["int", "string?", "u8[]", "List<int[]>", "u8*?"])}, a.B>(1)",
                    3 => $" with {{ field: {Expression(depth + 1)} }}",
                    4 => "?.field",
                    5 => $"\n            .method({Expression(depth + 1)})",
                    _ => ".field"
                };
            }
            return text;
        }
        var program = new StringBuilder("function main()\n{\n");
        for (var count = 0; count < 25; count++)
        {
            var statement = random.Next(9) switch
            {
                0 => $"mut var x: {Pick(Types)} = {Expression(0)}",
                1 => $"if ({Expression(0)}) {{ y = {Expression(1)} }}\n    else {{ return }}",
                2 => $"for ((a, b), i in {Expression(0)}) {{ continue outer }}",
                3 => $"x[{Expression(1)}] {Pick(["=", "+=", "??=", ">>=", "&="])} {Expression(0)}",
                4 => $"unsafe\n    {{\n        x = {Expression(1)}\n        *p = {Expression(1)}\n    }}",
                5 => $"function local<T impl A & B>(a: {Pick(Types)}, b: {Pick(Types)} = {Expression(1)}): {Pick(Types)} or E => {Expression(1)}",
                6 => $"call({Expression(0)})",
                _ => $"var x := {Expression(0)}"
            };
            if (onlyValid && new Parser(new SourceText("main.chi", $"function main()\n{{\n    {statement}\n}}\n")).ParseModule("main").Errors.Count > 0) { continue; }
            program.Append("    ").Append(statement).Append('\n');
        }
        return program.Append("}\n").ToString();
    }

    // `text` with other spaces, line breaks and semicolons where they don't matter.
    private static string Messy(string text, Random random)
    {
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lexer = new Lexer(new SourceText("main.chi", text));
        var tokens = lexer.Lex(recover: true);
        if (lexer.Errors.Count > 0) { return text; }
        var result = new StringBuilder();
        var brackets = new Stack<string>();
        var end = 0;
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            var gap = text[end..token.Span.Start];
            end = token.Span.Start + token.Span.Length;
            // A comment stays as it is, and so does the line break that ends one.
            if (gap.Contains('/')) { result.Append(gap).Append(token.Text); continue; }
            var next = index + 1 < tokens.Count ? tokens[index + 1] : token;
            var inList = brackets.TryPeek(out var open) && open != "{";
            if (token.Kind == TokenKind.Newline)
            {
                var joins = inList && next.Text != "\n" && random.Next(3) == 0 || next.Text is "{" or "else" or "catch" && random.Next(2) == 0;
                // A line that goes on after this break, such as a block's `{`, can't be cut off.
                result.Append(joins ? " " : next.Text is "{" or "else" or "catch" or "finally" or "while" or "=>" or "." || inList ? "\n" : random.Next(14) switch { 0 => ";\n", 1 => "\n\n\n", 2 => "  \n", 3 => "\n   ", _ => "\n" });
                continue;
            }
            var previous = result.Length > 0 ? result[^1] : ' ';
            var apart = (char.IsLetterOrDigit(previous) || previous == '_') && (char.IsLetterOrDigit(token.Text.FirstOrDefault()) || token.Text.FirstOrDefault() is '_' or '"' or '\'');
            result.Append(random.Next(9) switch
            {
                0 when gap.Length > 0 => gap + "   ",
                1 when !apart && token.Text.FirstOrDefault() is ',' or ')' or '(' or '{' or '+' or '=' => "",
                2 when token.Text is "," or ")" or ":" or "+" or "=" => " ",
                _ => gap
            });
            result.Append(token.Text);
            if (token.Text is "(" or "[" or "{") { brackets.Push(token.Text); }
            else if (token.Text is ")" or "]" or "}") { brackets.TryPop(out _); }
            // After a comma of a list; not all brackets can start with a line break.
            if (token.Text == "," && brackets.TryPeek(out open) && open == "(" && random.Next(12) == 0) { result.Append('\n'); }
        }
        return result.ToString();
    }

    // `text` with one to three of its names, operators and literals replaced by others, or a `mut` left out.
    private static string Disturb(string text, Random random)
    {
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[][] operators = [["+", "-", "*", "/", "%", "&", "|", "^", "&+", "&-", "&*", "<<", ">>", "??", "..<", "..="], ["==", "!=", "<", ">", "<=", ">=", "===", "!==", "&&", "||"], ["=", "+=", "-=", "??=", ":="], [".", "?."], ["!", "-", "~"]];
        string[] literals = ["0", "1", "-1", "300", "2.5", "1e40", "\"text\"", "'c'", "true", "null", "[]", "[1, 2]", "(1, 2)", "18446744073709551615"];
        string[] others = ["int", "u8", "f32", "string", "Map", "this", "_", "missing", "length", "first", "map", "print", "main", "value", "it"];
        for (var change = random.Next(1, 4); change > 0; change--)
        {
            var tokens = new Lexer(new SourceText("main.chi", text)).Lex(recover: true).Where(token => token.Kind != TokenKind.End && token.Text.Length > 0 && token.Span.Length > 0).ToArray();
            var names = tokens.Where(token => token.Kind == TokenKind.Identifier).ToArray();
            if (names.Length == 0) { return text; }
            Token token;
            string replacement;
            var kind = random.Next(10);
            var choices = kind < 5 ? names : kind < 7 ? tokens.Where(item => operators.Any(group => group.Contains(item.Text))).ToArray() :
                kind < 9 ? tokens.Where(item => item.Kind is TokenKind.Integer or TokenKind.Float or TokenKind.String or TokenKind.Character || item.Text is "true" or "false" or "null").ToArray() : tokens.Where(item => item.Text == "mut").ToArray();
            if (choices.Length == 0) { continue; }
            token = choices[random.Next(choices.Length)];
            if (kind < 5) { replacement = random.Next(6) == 0 ? others[random.Next(others.Length)] : names[random.Next(names.Length)].Text; }
            else if (kind < 7)
            {
                var group = operators.First(group => group.Contains(token.Text));
                replacement = group[random.Next(group.Length)];
            }
            else { replacement = kind == 9 ? "" : literals[random.Next(literals.Length)]; }
            text = text[..token.Span.Start] + replacement + text[(token.Span.Start + token.Span.Length)..];
        }
        return text;
    }

    // `text` with one to three names replaced by others, or a declaration's word by another.
    private static string Rename(string text, Random random)
    {
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] others = ["int", "string", "u8", "f32", "bool", "void", "never", "Error", "Map", "Set", "Task", "Comparable", "Hashable", "Equatable", "T", "missing", "main", "x", "this", "print"];
        string[] words = ["struct", "class", "enum", "interface", "mut", "static", "private", "export", "function"];
        for (var change = random.Next(1, 4); change > 0; change--)
        {
            var lexer = new Lexer(new SourceText("main.chi", text));
            var tokens = lexer.Lex(recover: true).Where(token => token.Kind == TokenKind.Identifier).ToArray();
            if (tokens.Length == 0) { return text; }
            // Mostly near the start of a line, where declarations are.
            var token = tokens[random.Next(tokens.Length)];
            for (var attempt = 0; attempt < 6 && !NearDeclaration(text, token.Span.Start); attempt++) { token = tokens[random.Next(tokens.Length)]; }
            var name = words.Contains(token.Text) ? words[random.Next(words.Length)] : random.Next(3) == 0 ? others[random.Next(others.Length)] : tokens[random.Next(tokens.Length)].Text;
            text = text[..token.Span.Start] + name + text[(token.Span.Start + token.Span.Length)..];
        }
        return text;
    }

    private static bool NearDeclaration(string text, int position)
    {
        var line = text[(position == 0 ? 0 : text.LastIndexOf('\n', position - 1) + 1)..position];
        return line.TrimStart().Split(' ')[0] is "" or "export" or "function" or "struct" or "class" or "enum" or "interface" or "extension" or "import" or "mut" || line.StartsWith("    ", StringComparison.Ordinal) && !line.StartsWith("     ", StringComparison.Ordinal);
    }

    // A property's type before `=> 1`, where a type such as `(int, int)` would be read as a lambda's parameters.
    private static string Closed(string type) => type.StartsWith('(') && type.EndsWith(')') ? $"{type}[]" : type;

    // A program whose declarations fit together, but for one or two small things: interfaces and what
    // implements them, raw enums, constraints and the types that meet them, and structs in structs.
    private static (string Key, string Text)[] Relations(Random random)
    {
        string Pick(params string[] items) => items[random.Next(items.Length)];
        bool Rarely() => random.Next(9) == 0;
        string Type() => Pick("int", "string", "u8", "bool", "f64", "int[]", "string?", "Point", "Map<string, int>", "(int, string)", "main.Point", "Holder<int>", "(int) => bool", Around(Thrower()), Around(Thrower()));
        // Functions that throw, which are the same type whatever the order of the errors, and types made of them.
        string Thrower() => $"(int) => {Pick("int", "int", "string")} or {Pick("Fault or Broken", "Fault or Broken", "Fault")}";
        string Around(string type) => Pick(type, $"({type})?", $"({type})[]", $"({type})[2]", $"Map<int, {type}>", $"(int, {type})", $"Holder<{type}>", $"({type}) => int");
        string Reworded(string type) => random.Next(6) switch
        {
            0 => type.Replace("Fault or Broken", "Fault", StringComparison.Ordinal), 1 => type.Replace("or Fault", "or Fault or Broken", StringComparison.Ordinal).Replace("Broken or Broken", "Broken", StringComparison.Ordinal),
            2 => type.Replace("=> int", "=> string", StringComparison.Ordinal), _ => type.Replace("Fault or Broken", "Broken or Fault", StringComparison.Ordinal)
        };
        var program = new StringBuilder(Rarely() ? "import std.time as Point\n" : Pick("", "import std.time\n", "import { Duration } from std.time\n", "import main\n", "import std.time as Map\n"));
        program.Append(Pick("", "", "import std.extra\n", "import { native0, Missing } from std.extra\n"));
        program.Append("\nstruct Point\n{\n    x: int\n    y: int\n}\n\nenum Fault impl Error\n{\n    First\n}\n\nenum Broken impl Error\n{\n    First\n}\n");

        // An interface, and types that have its members as they are written there, or almost.
        var members = Enumerable.Range(0, random.Next(1, 5)).Select(index => (Name: $"member{index}", Property: random.Next(3) == 0, Mutable: random.Next(3) == 0,
            Parameters: Enumerable.Range(0, random.Next(3)).Select(number => $"p{number}: {Type()}").ToArray(), Result: Type(), Default: random.Next(5) == 0)).ToArray();
        var parameter = random.Next(4) == 0 ? "<T>" : "";
        string Written(string? body, (string Name, bool Property, bool Mutable, string[] Parameters, string Result, bool Default) member) =>
            member.Property ? $"\n    {member.Name}: {Closed(member.Result)}{(body is null ? "" : " => 1")}\n" :
                $"\n    {(member.Mutable ? "mut " : "")}{member.Name}({string.Join(", ", member.Parameters)}): {member.Result}{(body is null ? "" : " " + body)}\n";
        program.Append($"\ninterface Shape{parameter}\n{{{string.Concat(members.Select(member => Written(member.Default ? "{ }" : null, member)))}}}\n");
        var implemented = "Shape" + (parameter.Length > 0 ? "<int>" : "");
        // Another interface with some of the same members, most of them with defaults.
        program.Append($"\ninterface Other\n{{{string.Concat(members.Where(_ => random.Next(2) == 0).Select(member => Written(random.Next(3) == 0 ? null : "{ }", member)))}}}\n");
        foreach (var name in new[] { "Circle", "Square", "Line" })
        {
            var kind = Pick("struct", "struct", "class", "enum", "extension");
            var body = new StringBuilder(kind == "enum" ? "\n    One\n    Two\n" : kind == "struct" ? "\n    size: int\n" : "");
            foreach (var member in members)
            {
                if (member.Default && random.Next(2) == 0) { continue; }
                var changed = member;
                switch (random.Next(26))
                {
                    case 0: continue;
                    case 1: changed.Mutable = !member.Mutable; break;
                    case 2: changed.Result = Type(); break;
                    case 3: changed.Parameters = [.. member.Parameters, "more: int"]; break;
                    case 4: changed.Property = !member.Property; break;
                    case 5: changed.Name = "other"; break;
                    case 6 when member.Parameters.Length > 0: changed.Parameters = [$"p0: {Type()}", .. member.Parameters[1..]]; break;
                    case 7 when kind is "struct" or "class": body.Insert(0, $"\n    {member.Name}: {(random.Next(3) == 0 ? Type() : member.Result)}\n"); continue;
                    case 8 when !member.Property: body.Append(Written("{ }", member).Replace("\n    ", "\n    static ")); continue;
                    case 9 when !member.Property: changed.Name += "<V>"; break;
                    case 10 or 11: changed.Result = Reworded(member.Result); changed.Parameters = member.Parameters.Select(Reworded).ToArray(); break;
                }
                // Class methods are never `mut`.
                if (kind == "class" && !Rarely()) { changed.Mutable = false; }
                body.Append(Written("{ }", changed));
            }
            var target = kind == "extension" ? Pick("int", "string", "Point", "int[]", "Holder", "(int, int)", "(int) => int or Fault or Broken", "(int) => int or Broken or Fault", "void") : name;
            if (kind == "extension" && Rarely()) { body.Append($"\n    static var {members[0].Name}: int = 1\n"); }
            var others = random.Next(5) == 0 ? "Other, " : "";
            program.Append($"\n{kind} {target} impl {others}{implemented}{(others == "" && Rarely() ? ", Other" : "")}{(Rarely() ? Pick(", Error<int>", ", Error") : "")}{(Rarely() ? ", " + implemented : "")}{(Rarely() ? ", Comparable<" + name + ">" : "")}\n{{{body}}}\n");
        }

        var raw = Pick("u8", "i8", "int", "u64", "i16");
        var value = random.Next(4) switch { 0 => raw switch { "u8" => 254, "i8" => 126, _ => 1000 }, 1 => raw[0] == 'u' ? 0 : -3, _ => random.Next(-1, 60) };
        program.Append($"\nenum Level: {raw}\n{{{string.Concat(Enumerable.Range(0, random.Next(2, 6)).Select(index => $"\n    Case{index}{(index == 1 || Rarely() ? $" = {(index == 1 ? value : random.Next(-2, 60))}" : "")}"))}\n}}\n");

        var constraint = Pick("Hashable", "Equatable", "Comparable<T>", "Comparable<int>", implemented, implemented, "Hashable & " + implemented);
        var own = random.Next(4) == 0 ? $"\n    turn{Pick("<T>", "<V>")}(other: T): T {{ }}\n" : "";
        program.Append($"\nstruct Holder<T>{Pick("", "", " impl Comparable<Holder<T>>", " impl Comparable<T>")}\n{{\n    value: T\n\n    compareTo(other: Holder<T>): int => 1\n{own}}}\n\nclass Link\n{{\n    weak mut next: {Pick("Link?", "Link?", "Link?", "Link", "Point?", "int?")}\n}}\n\nstruct Index<T impl {constraint}>\n{{\n    places: {Pick("Map<T, int>", "Set<T>", "Set<T[]>", "Map<int, T>", "Map<Holder<T>, int>", "Holder<T>")}\n}}\n");
        program.Append($"\nfunction find<T impl {Pick("Hashable", "Comparable<T>", "Equatable")}>(index: Index<{Pick("T", "int", "string", "f64", "Point", "Circle", "Level", "int[]", "f32[]", "(int, f64)", "Holder<int>", "Holder<f64>", "char", "bool", Thrower(), Reworded("(int) => int or Fault or Broken"))}>, key: Set<T>, job: Task<{Pick("void", "void", "int", "never")}>): T? {{ }}\n");

        // Structs that hold each other, some of them endlessly.
        string Inside(string name) => Pick(name, name + "?", name + "[2]", name + "[2][3]", $"({name}, int)", name + "[]", name + "*", $"Map<int, {name}>", $"Holder<{name}>", $"{name}[2]?");
        program.Append($"\nstruct Outer\n{{\n    inner: {Inside("Middle")}\n}}\n\nstruct Middle\n{{\n    inner: {Inside("Inner")}\n}}\n\nstruct Inner\n{{\n    inner: {Inside(Pick("Point", "Point", "Outer", "Middle", "Inner"))}\n}}\n");

        program.Append($"\n@layout(\"C\")\nstruct Native\n{{\n    a: {Pick("i32", "u8*", "f32", "bool", "u8[4]", "Color", "string", "u8*?", "int[]", "string[2]", "u8[2][2]", "u8[0]")}\n}}\n\n{Pick("@packed", "@layout(\"C\")", "@align(16)", "@align(99999999999999999999999)")}\nstruct Color\n{{{Pick("\n    r: u8", "\n    r: u8", "")}\n}}\n");
        program.Append($"\n@{Pick("extern(\"C\")", "extern(\"C\", \"native\")", "export(\"native\")")}\nfunction call(a: {Pick("Native", "Color", "Native*", "u8*?", "(i32, u8*) => void", "(string) => void", "(i32) => string", "(i32) => i32 or Fault", "Native?")}): {Pick("Native", "Color", "i32", "void", "u8*?", "string")}{Pick("", "", "", " or Fault")}{Pick("", "", " { }")}\n");
        if (random.Next(4) == 0) { program.Append($"\n{Pick("var main: int = 1", "struct main\n{\n}", "function main() { }")}\n\n{Pick("var main: int = 1", "function main() { }")}\n"); }

        // A module that counts as the standard library's, which can use the attributes meant for it.
        var extra = new StringBuilder("import std.time\n\nexport enum Missing impl Error\n{\n    First\n}\n");
        for (var count = random.Next(4); count > 0; count--)
        {
            extra.Append($"\n@{Pick("intrinsic(\"chi_name\")", "intrinsic", "intrinsic(\"\")", "intrinsic(1)", "extern(\"C\")", "property", "export(\"\")", "extern(\"C\")\n@blocking", "extern(\"C\")\n@intrinsic")}\n");
            extra.Append($"{Pick("export ", "export ", "")}function native{count - 1}(a: i32): {Pick("i32", "u8*")}{Pick("", "", " or Missing")}{Pick("", "", " { }")}\n");
        }
        if (random.Next(3) == 0) { extra.Append($"\n{Pick("export ", "")}extension {Pick("Point", "int", "string")}\n{{\n    static made(): int => 1\n}}\n"); }
        // A module of the standard library brings the others it needs itself.
        return [("main", program.ToString()), ("std.extra", extra.ToString()), .. StandardLibrary.With(new Parser(new SourceText("main.chi", "import std.time\n")).ParseModule("main") is var module ? [module] : [])
            .Where(item => item.Standard).Select(item => (item.Key, item.Source.Text))];
    }

    // A program of random declarations that refer to each other, right and wrong.
    private static string Declarations(Random random)
    {
        string Pick(params string[] items) => items[random.Next(items.Length)];
        string[] names = ["Alpha", "Beta", "Gamma", "Delta", "Box", "Pair", "Shape", "Walk", "Fault"];
        string Type(int depth, string? parameter = null)
        {
            if (depth > 2) { return Pick("int", "string", "u8", "bool", "f32", parameter ?? "int"); }
            return random.Next(20) switch
            {
                0 => Type(depth + 1, parameter) + "[]", 1 => Type(depth + 1, parameter) is var inner && inner.EndsWith('?') ? inner : inner + "?", 2 => $"{Type(depth + 1, parameter)}[{random.Next(4)}]", 3 => Type(depth + 1, parameter) + "*",
                4 => $"Map<{Type(depth + 1, parameter)}, {Type(depth + 1, parameter)}>", 5 => $"Set<{Type(depth + 1, parameter)}>", 6 => $"Box<{Type(depth + 1, parameter)}>", 7 => $"Pair<{Type(depth + 1, parameter)}, {Type(depth + 1, parameter)}>",
                8 => $"({Type(depth + 1, parameter)}, {(random.Next(2) == 0 ? "b: " : "")}{Type(depth + 1, parameter)})", 9 => $"({Type(depth + 1, parameter)}) => {Type(depth + 1, parameter)}{(random.Next(3) == 0 ? " or Fault" : "")}",
                10 or 11 or 12 or 13 => Pick(names), 14 => parameter ?? "float", 15 => $"Task<{Pick("void", "int")}>", 16 => Pick("void", "Error", "Outcome<int, Fault>", "never", "Missing", "Iterator<int>"), _ => Pick("int", "string", "u8", "bool", "f64")
            };
        }
        string Generics() => random.Next(4) == 0 ? $"<T{(random.Next(3) == 0 ? " impl " + Pick("Comparable<T>", "Hashable", "Shape", "Walk", "int") : "")}{(random.Next(4) == 0 ? ", U" : "")}>" : "";
        string Members(bool isInterface, string? parameter)
        {
            var text = new StringBuilder();
            foreach (var member in new[] { "area", "name", "next", "compareTo", "make" }.Where(_ => random.Next(4) == 0))
            {
                var modifier = random.Next(6) switch { 0 => "mut ", 1 => "static ", 2 => "private ", _ => "" };
                var body = isInterface && random.Next(4) != 0 ? "" : " { }";
                text.Append(random.Next(3) == 0 ? $"\n    {member}: {Closed(Type(1, parameter))}{(body == "" ? "" : " => 1")}\n" :
                    $"\n    {modifier}{member}{(random.Next(8) == 0 ? "<V>" : "")}({(random.Next(2) == 0 ? $"{(random.Next(5) == 0 ? "mut " : "")}other: {Type(1, parameter)}" : "")}): {Type(1, parameter)}{(random.Next(6) == 0 ? " or " + Pick("Fault", "Alpha", "Error") : "")}{body}\n");
            }
            if (random.Next(12) == 0) { text.Append("\n    constructor(x: int) { }\n"); }
            if (random.Next(16) == 0) { text.Append("\n    destructor() { }\n"); }
            if (!isInterface && random.Next(10) == 0) { text.Append($"\n    static var shared: int = 1\n"); }
            return text.ToString();
        }
        string Implements() => random.Next(3) == 0 ? " impl " + string.Join(", ", Enumerable.Range(0, random.Next(1, 3)).Select(_ => Pick("Shape", "Walk", "Error", "Comparable<int>", "Comparable<Alpha>", "Hashable", "Iterator<string>", "Beta"))) : "";
        var program = new StringBuilder();
        if (random.Next(3) == 0) { program.Append(Pick("import std.time\n", "import std.json as time\n", "import { read, Missing } from std.fs\n", "import nowhere\n")); }
        foreach (var name in names.Where(_ => random.Next(5) != 0).OrderBy(_ => random.Next()))
        {
            var generics = name == "Box" ? "<T>" : name == "Pair" ? "<T, U>" : name is "Shape" or "Walk" or "Fault" ? "" : Generics();
            var parameter = generics.Length > 0 ? "T" : null;
            if (random.Next(12) == 0) { program.Append(Pick("@packed\n", "@layout(\"C\")\n", "@align(8)\n", "@align(3)\n", "@inline\n")); }
            var kind = name is "Shape" or "Walk" ? "interface" : name == "Fault" ? "enum" : Pick("struct", "struct", "class", "shared class", "enum");
            var fields = string.Concat(Enumerable.Range(0, random.Next(4)).Select(index => kind switch
            {
                "enum" => $"\n    {Pick("First", "Second", "Third")}{(random.Next(2) == 0 ? $"({Pick("a", "b")}: {Type(0, parameter)})" : "")}{(random.Next(12) == 0 ? $" = {random.Next(-2, 300)}" : "")}",
                "interface" => "",
                _ => $"\n    {(kind.EndsWith("class", StringComparison.Ordinal) ? Pick("mut ", "weak mut ", "") : "")}{Pick("a", "b", "area", "name")}: {Type(0, parameter)}"
            }));
            var raw = kind == "enum" && random.Next(6) == 0 ? Pick(": u8", ": int", ": string") : "";
            program.Append($"\n{Pick("export ", "")}{kind} {name}{generics}{raw}{(kind == "interface" ? "" : name == "Fault" ? " impl Error" : Implements())}\n{{{fields}\n{Members(kind == "interface", parameter)}}}\n");
        }
        for (var count = random.Next(5); count > 0; count--)
        {
            program.Append(random.Next(6) switch
            {
                0 => $"\nextension {Pick("int", "string", "Alpha", "Box", "int[]", "Shape", "Box<int>", "Missing")}{Implements()}\n{{{Members(false, null)}}}\n",
                1 => $"\n@extern(\"C\"{Pick("", ", \"name\"", ", \"bad name\"", ", 1")})\nfunction {Pick("puts", "gets")}(a: {Type(1)}{Pick("", ", b: (int) => int")}): {Type(1)}\n",
                2 => $"\n@{Pick("export(\"c_name\")", "export", "inline", "noinline(1)", "blocking", "intrinsic(\"x\")", "packed")}\nfunction {Pick("run", "stop")}(a: {Type(1)}) {{ }}\n",
                3 => $"\n{Pick("", "@export(\"limit\")\n", "@export(\"1\")\n", "@packed\n")}{Pick("", "export ", "mut ")}var {Pick("limit", "count", "Alpha")}: {Type(1)} = 1\n",
                _ => $"\nfunction {Pick("run", "stop", "main", "go", "int")}{Generics()}(a: {Type(0, "T")}, {Pick("a", "b", "_")}: {Type(1)}{Pick("", " = 1")}): {Type(0)}{(random.Next(4) == 0 ? " or Fault" : "")}{Pick(" { }", " { }", " { }", "")}\n"
            });
        }
        return program.ToString();
    }

    private sealed class DifferenceException(string message) : Exception(message);

    // Compares this compiler's values with the JSON of the other's. Its places are in bytes of
    // UTF-8, and it names a few things differently, since Chimera reserves the word.
    private sealed class Comparison(string text)
    {
        private static readonly Dictionary<string, string> Renamed = new()
        {
            ["Private"] = "isPrivate", ["Static"] = "isStatic", ["Weak"] = "isWeak", ["Else"] = "otherwise", ["Finally"] = "cleanup"
        };
        private readonly int[] bytes = Offsets(text);

        private static int[] Offsets(string text)
        {
            var result = new int[text.Length + 1];
            for (var index = 0; index < text.Length; index++)
            {
                var size = text[index] switch { < '\u0080' => 1, < '\u0800' => 2, _ when char.IsSurrogate(text[index]) => 2, _ => 3 };
                result[index + 1] = result[index] + size;
            }
            return result;
        }

        public void Fields(IReadOnlyDictionary<string, (object? Value, Type Declared)> expected, JsonElement actual, string path, string? ignored = null)
        {
            if (actual.ValueKind != JsonValueKind.Object) { throw new DifferenceException($"{path} is {Short(actual)}, not an object"); }
            var names = actual.EnumerateObject().Select(property => property.Name).Where(name => name != ignored).ToArray();
            if (!names.Order(StringComparer.Ordinal).SequenceEqual(expected.Keys.Order(StringComparer.Ordinal)))
            { throw new DifferenceException($"{path} has {string.Join(", ", names)} instead of {string.Join(", ", expected.Keys)}"); }
            foreach (var (name, (value, declared)) in expected) { Value(value, declared, actual.GetProperty(name), $"{path}.{name}"); }
        }

        private void Value(object? expected, Type declared, JsonElement actual, string path)
        {
            switch (expected)
            {
                case null: Same("null", actual.ValueKind == JsonValueKind.Null ? "null" : Short(actual), path); return;
                case string value: Same(value, actual.ValueKind == JsonValueKind.String ? actual.GetString()! : Short(actual), path); return;
                case bool value: Same(value ? "true" : "false", Short(actual), path); return;
                case int value: Same(value.ToString(), Short(actual), path); return;
                case double value: Same(BitConverter.DoubleToInt64Bits(value), BitConverter.DoubleToInt64Bits(actual.GetDouble()), path); return;
                case Enum value: Same(value.ToString(), actual.ToString(), path); return;
                case SourceSpan span:
                    var end = Math.Min(text.Length, span.Start + span.Length);
                    Same($"{bytes[span.Start]}+{bytes[end] - bytes[span.Start]}", $"{actual.GetProperty("start")}+{actual.GetProperty("length")}", path);
                    return;
                case BigInteger number:
                    // The first 64 bits of a number that's longer, the last one set if any after them is.
                    var size = BigInteger.Abs(number);
                    var dropped = (int)Math.Max(size.GetBitLength() - 64, 0);
                    var first = size >> dropped;
                    if (first << dropped != size) { first |= 1; }
                    Same($"{first} and {dropped} bits", $"{actual.GetProperty("magnitude")} and {actual.GetProperty("dropped")} bits", path);
                    Same(number.Sign < 0, actual.GetProperty("negative").GetBoolean(), path + ".negative");
                    return;
                case ITuple tuple:
                    var members = actual.EnumerateObject().ToArray();
                    Same(tuple.Length, members.Length, path + " length");
                    for (var index = 0; index < members.Length; index++) { Value(tuple[index], declared.GetGenericArguments()[index], members[index].Value, $"{path}.{members[index].Name}"); }
                    return;
                case IEnumerable list:
                    if (actual.ValueKind != JsonValueKind.Array) { throw new DifferenceException($"{path} is {Short(actual)}, not a list"); }
                    var element = declared.IsArray ? declared.GetElementType()! : declared.GetGenericArguments()[0];
                    var values = list.Cast<object?>().ToArray();
                    // Indexing the JSON itself would look for each item from the start.
                    var items = actual.EnumerateArray().ToArray();
                    for (var index = 0; index < Math.Min(values.Length, items.Length); index++) { Value(values[index], element, items[index], $"{path}[{index}]"); }
                    Same(values.Length, items.Length, path + " length");
                    return;
                default: Node(expected, declared, actual, path); return;
            }
        }

        private void Node(object expected, Type declared, JsonElement actual, string path)
        {
            var type = expected.GetType();
            var fields = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .ToDictionary(property => Renamed.GetValueOrDefault(property.Name) ?? char.ToLowerInvariant(property.Name[0]) + property.Name[1..], property => (property.GetValue(expected), property.PropertyType));
            // An extension is named after its place.
            if (expected is ExtensionDeclaration extension) { fields["name"] = ($"extension@{bytes[extension.Span.Start]}", typeof(string)); }
            if (!declared.IsAbstract) { Fields(fields, actual, path); return; }
            // One of several kinds of node, which is a case of an enum there.
            var name = type.Name;
            foreach (var suffix in new[] { "Literal", "Expression", "Statement", "TypeSyntax", "Pattern", "Declaration" })
            {
                if (name.EndsWith(suffix, StringComparison.Ordinal)) { name = name[..^suffix.Length]; break; }
            }
            var form = declared == typeof(Literal) || declared == typeof(Declaration) ? actual : actual.GetProperty("form");
            Same(name, form.GetProperty("case").GetString()!, path + " case");
            if (declared == typeof(Declaration)) { Fields(fields, form.GetProperty("declaration"), $"{path}:{name}"); return; }
            if (form.ValueKind == actual.ValueKind && declared != typeof(Literal))
            {
                Value(fields["span"].Item1, typeof(SourceSpan), actual.GetProperty("span"), $"{path}:{name}.span");
                fields.Remove("span");
            }
            // A case with parts that can be missing holds them in a struct.
            if (form.TryGetProperty("node", out var node)) { Fields(fields, node, $"{path}:{name}"); return; }
            Fields(fields, form, $"{path}:{name}", "case");
        }

        private static string Short(JsonElement value) => value.GetRawText() is { Length: > 80 } text ? text[..80] + "..." : value.GetRawText();
        private static void Same<T>(T expected, T actual, string path)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) { throw new DifferenceException($"{path} is {actual} instead of {expected}"); }
        }
    }

    // What this compiler's binder found, written as the other's outline.chi writes it.
    private sealed class Outline
    {
        private readonly Binder binder;
        private readonly CompilationException? stopped;
        private readonly Dictionary<ModuleSymbol, int[]> offsets = [];
        public int Problems => binder.Problems.Count + (stopped is null ? 0 : 1);
        public string First => binder.Problems.Concat(stopped?.Errors ?? []).First().Diagnostic.Message;

        private readonly string command;

        public Outline(Binder binder, string command)
        {
            this.binder = binder;
            this.command = command;
            try
            {
                binder.BindSignatures();
                if (command != "signatures") { binder.BindFunctions(true); }
                // A program whose first module is `main` has to have a `main` function.
                if (command is "checks" or "copies") { binder.CheckProgram(binder.Modules[0].Syntax.Key == "main"); }
                if (command == "copies") { typeof(Binder).GetMethod("Monomorphize", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(binder, BindingFlags.DoNotWrapExceptions, null, null, null); }
            }
            catch (CompilationException error) { stopped = error; }
        }

        private static string Flags(params (string Name, bool Set)[] parts) => string.Join(" ", parts.Where(part => part.Set).Select(part => part.Name));
        private static string Lower(bool value) => value ? "true" : "false";
        private IReadOnlyList<TypeSymbol> Instances => ((IDictionary<string, TypeSymbol>)typeof(Binder).GetField("instances", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(binder)!).Values.ToArray();

        private IEnumerable<VTable> Tables => ((IReadOnlyDictionary<string, VTable>)typeof(Binder).GetProperty("VTables", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(binder)!).Values;

        public string? Difference(JsonElement actual)
        {
            var expected = JsonSerializer.SerializeToElement(new
            {
                modules = binder.Modules.Select(module => new
                { key = module.Syntax.Key, members = Symbols(module.Members), imports = Symbols(module.Imports), usedImports = module.UsedImports.ToArray() }),
                types = binder.DeclaredTypes.Concat(Instances).Select(type => new
                {
                    type = Describe(type), kind = type.Kind.ToString(),
                    flags = Flags(("error", type.IsError), ("shared", type.IsShared), ("packed", type.Packed), ("layout", type.CLayout), ("poisoned", type.Poisoned)),
                    typeParameters = Parameters(type.TypeParameters), fields = type.Fields.Select(Field),
                    cases = type.Cases.Select(item => $"{item.Name}({string.Join(", ", item.Fields.Select(Field))}) = {item.RawValue}"),
                    rawType = Optional(type.RawType), interfaces = type.Interfaces.Select(Describe), methods = Methods(type.Methods), statics = Symbols(type.Statics),
                    ownConstructor = type.Constructor?.LinkName, ownDestructor = type.Destructor?.LinkName
                }),
                functions = binder.Functions.Select(function => new
                {
                    link = function.LinkName, owner = Optional(function.OwnerType), kind = function.Kind.ToString(),
                    flags = Flags(("static", function.Static), ("mutating", function.Mutating), ("abstract", function.Abstract), ("property", function.ModuleProperty), ("poisoned", function.Poisoned)),
                    typeParameters = Parameters(function.TypeParameters),
                    parameters = function.Parameters.Select(parameter => $"{(parameter.Mutable ? "mut " : "")}{parameter.Name}: {Describe(parameter.Type)}"),
                    result = Describe(function.ReturnType), contract = function.Contract?.Select(Describe), thrown = function.Errors.Select(Describe).Concat(function.ErrorParameters.Select(TreeWriter.Name)),
                    names = $"{function.ExternName ?? "-"} {function.ExportName ?? "-"} {function.Intrinsic ?? "-"}",
                    origin = $"{function.Definition?.LinkName ?? "-"}<{string.Join(", ", function.TypeArguments.Select(Describe))}> in {function.Parent?.LinkName ?? "-"}, this {OptionalVariable(function.This)}, as {OptionalVariable(function.LocalVariable)}"
                }),
                variables = binder.Globals.Select(variable => $"{variable.Module!.Syntax.Key} {variable.Name} {variable.LinkName ?? "-"} {variable.ExportName ?? "-"} {Lower(variable.Exported)} {Lower(variable.Mutable)}"),
                extensions = binder.Modules.SelectMany(module => module.Extensions).Select(extension => new
                {
                    module = extension.Module.Syntax.Key, target = Optional(extension.Target), typeParameters = Parameters(extension.TypeParameters),
                    methods = Methods(extension.Methods), statics = Symbols(extension.Statics), interfaces = extension.Interfaces.Select(Describe)
                }),
                problems = binder.Problems.Select(Problem),
                aborted = stopped is null ? null : Problem(stopped.Errors[0]),
                bodies = command is "bodies" or "copies" ? new TreeWriter(Describe).Bodies(binder) : [],
                tables = Tables.Select(table => $"{Describe(table.Type)} as {Describe(table.Interface)}: {string.Join(", ", table.Entries.Select(entry => $"{entry.Method?.LinkName ?? "-"} {entry.Field?.Name ?? "-"}"))}"),
                warnings = binder.Diagnostics.Select(Problem)
            });
            return Find(expected, actual, "");
        }

        private object Problem(DiagnosticWithSource problem)
        {
            var module = binder.Modules.First(item => ReferenceEquals(item.Syntax.Source, problem.Source));
            var bytes = Encoding.UTF8.GetByteCount(problem.Source.Text.AsSpan(0, problem.Diagnostic.Span.Start));
            return new
            {
                message = problem.Diagnostic.Message, module = module.Syntax.Key, code = problem.Diagnostic.Code, start = bytes,
                length = Encoding.UTF8.GetByteCount(problem.Source.Text.AsSpan(problem.Diagnostic.Span.Start, problem.Diagnostic.Span.Length)), help = problem.Diagnostic.Help
            };
        }

        private string OptionalVariable(VariableSymbol? variable) => variable is null ? "-" : new TreeWriter(Describe).Declared(variable);
        private string Field(FieldSymbol field) => $"{field.Name}: {Describe(field.Type)}";
        private string? Optional(TypeSymbol? type) => type is null ? null : Describe(type);
        private string[] Parameters(IEnumerable<TypeSymbol> parameters) => parameters.Select(parameter => $"{parameter.Name}: {string.Join(" & ", parameter.Constraints.Select(Describe))}").ToArray();
        private static string[] Methods(Dictionary<string, FunctionSymbol> methods) => methods.Select(pair => $"{pair.Key}: {pair.Value.LinkName}").ToArray();
        private string[] Symbols(Dictionary<string, Symbol> symbols) => symbols.Select(pair => pair.Key + ": " + pair.Value switch
        {
            TypeNameSymbol type => Describe(type.Type), FunctionSymbol function => function.LinkName, VariableSymbol variable => "variable " + variable.Name,
            ModuleAliasSymbol alias => "module " + alias.Module.Syntax.Key, BuiltinSymbol builtin => "builtin " + builtin.Name, _ => "poison"
        }).ToArray();

        private string Describe(TypeSymbol type)
        {
            var inner = type.Element is null ? "" : Describe(type.Element);
            switch (type.Kind)
            {
                case TypeKind.Optional: return inner + "?";
                case TypeKind.List: return inner + "[]";
                case TypeKind.Array: return $"{inner}[{type.Length}]";
                case TypeKind.Pointer: return inner + "*";
                case TypeKind.Set: return $"Set<{inner}>";
                case TypeKind.Task: return $"Task<{inner}>";
                case TypeKind.Map: return $"Map<{string.Join(", ", type.Elements.Select(Describe))}>";
                case TypeKind.Tuple: return $"({string.Join(", ", type.Elements.Select((item, index) => $"{type.Labels[index] ?? "_"}: {Describe(item)}"))})";
                case TypeKind.Function:
                    return $"({string.Join(", ", type.Elements.Select((item, index) => (type.MutableParameters[index] ? "mut " : "") + Describe(item)))}) => {Describe(type.Result!)}{string.Concat(type.Errors.Select(error => " or " + Describe(error)))}";
            }
            var root = type.Definition ?? type;
            var name = root.Module is null || root.Declaration is null ? root.Name : $"{root.Module.Syntax.Key}.{root.Declaration.Name}";
            return type.Definition is null ? name : $"{name}<{string.Join(", ", type.Arguments.Select(Describe))}>";
        }

        // The first place where two pieces of JSON differ.
        private static string? Find(JsonElement expected, JsonElement actual, string path)
        {
            if (expected.ValueKind != actual.ValueKind) { return $"{path} is {Short(actual)} instead of {Short(expected)}"; }
            switch (expected.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in expected.EnumerateObject())
                    {
                        if (!actual.TryGetProperty(property.Name, out var value)) { return $"{path} has no {property.Name}"; }
                        if (Find(property.Value, value, $"{path}.{property.Name}") is { } found) { return found; }
                    }
                    return null;
                case JsonValueKind.Array:
                    var (left, right) = (expected.EnumerateArray().ToArray(), actual.EnumerateArray().ToArray());
                    for (var index = 0; index < Math.Min(left.Length, right.Length); index++)
                    {
                        if (Find(left[index], right[index], $"{path}[{index}]") is { } found) { return found; }
                    }
                    return left.Length == right.Length ? null : $"{path} has {right.Length} items instead of {left.Length}: {Short(left.Length > right.Length ? left[right.Length] : right[left.Length])}";
                case JsonValueKind.String when expected.GetString()!.Length > 200:
                {
                    var (wanted, given) = (expected.GetString()!, actual.GetString()!);
                    if (wanted == given) { return null; }
                    var at = Enumerable.Range(0, Math.Min(wanted.Length, given.Length)).FirstOrDefault(index => wanted[index] != given[index], Math.Min(wanted.Length, given.Length));
                    string Around(string text) => text[Math.Max(0, at - 90)..Math.Min(text.Length, at + 110)].Replace('\n', ' ');
                    return $"{path}, {wanted[..Math.Min(60, wanted.Length)]}, is\n      ...{Around(given)}\n   instead of\n      ...{Around(wanted)}";
                }
                default: return expected.GetRawText() == actual.GetRawText() || expected.ToString() == actual.ToString() ? null : $"{path} is {Short(actual)} instead of {Short(expected)}";
            }
        }
        private static string Short(JsonElement value) => value.GetRawText() is { Length: > 220 } text ? text[..220] + "..." : value.GetRawText();
    }

    // Typed trees as the other compiler's tree.chi writes them.
    private sealed class TreeWriter(Func<TypeSymbol, string> describe)
    {
        private static readonly MethodInfo FloatText = typeof(Binder).Assembly.GetType("Chimera.Compiler.ConstantEvaluator")!.GetMethod("FloatText", BindingFlags.Public | BindingFlags.Static)!;
        public string[] Bodies(Binder binder) => binder.Functions.Select(Function).Concat(binder.Globals.Select(variable =>
            $"{variable.Module!.Syntax.Key} {Declared(variable)} = {Optional(variable.Initializer)} is {(variable.Constant is null ? "unknown" : Constant(variable.Constant))}")).ToArray();
        private static string At(SourceSpan span) => $"@{span.Start}+{span.Length}";
        private static string Join<T>(IEnumerable<T> items, Func<T, string> write) => "[" + string.Join(" ", items.Select(write)) + "]";
        private static string Order(IReadOnlyList<int>? order) => "[" + string.Join(", ", order ?? []) + "]";
        private string Types(IEnumerable<TypeSymbol> types) => "<" + string.Join(", ", types.Select(describe)) + ">";
        private string Function(FunctionSymbol function) =>
            $"{function.LinkName}{(function.Spawns ? " spawns" : "")} {Join(function.Parameters, Declared)} {Join(function.Defaults, Optional)} {Join(function.Captures, capture => Name(capture.Original) + "=" + Declared(capture.Copy))} {describe(function.ReturnType)} {(function.Body is null ? "none" : Block(function.Body))}";
        public static string Name(VariableSymbol variable) => $"{variable.Name}{(variable.Captured ? "^" : "")}{(variable.Global ? "*" : "")}@{variable.Span.Start}";
        public string Declared(VariableSymbol variable) => $"{Name(variable)}:{describe(variable.Type)}{(variable.Mutable ? " mut" : "")}{(variable.Used ? " used" : "")}{(variable.Poisoned ? " poisoned" : "")}";
        private string Optional(BoundExpression? value) => value is null ? "-" : Write(value);
        private string All(IEnumerable<BoundExpression> values) => Join(values, Write);
        private string Write(BoundExpression node) => $"({Form(node)} :{describe(node.Type)} {At(node.Span)})";
        private string Form(BoundExpression node) => node switch
        {
            BoundConstant constant => $"constant {Constant(constant.Constant)}",
            BoundVariable variable => $"variable {Name(variable.Variable)}",
            BoundFunction function => $"function {function.Function.LinkName} {Types(function.TypeArguments)}",
            BoundConversion conversion => $"convert{(conversion.Checked ? "!" : "")} {Write(conversion.Value)}",
            BoundUnary unary => $"unary {unary.Operator} {Write(unary.Operand)}",
            BoundBinary binary => $"binary {binary.Operator} {Write(binary.Left)} {Write(binary.Right)}",
            BoundConditional conditional => $"if {Write(conditional.Condition)} {Write(conditional.Then)} {Write(conditional.Else)}",
            BoundField field => $"field {field.Field.Name}#{field.Field.Index} {Write(field.Receiver)}",
            BoundIndex index => $"index {Write(index.Receiver)} {Write(index.Index)}",
            BoundMapEntry entry => $"entry {Write(entry.Receiver)} {Write(entry.Key)}",
            BoundUnwrap unwrap => $"unwrap {Write(unwrap.Value)}",
            BoundOptionalAccess access => $"access {Write(access.Receiver)} {Write(access.Access)}",
            BoundCall call => $"call{(call.Dispatch ? " dispatch" : "")} {call.Direct?.LinkName ?? "-"} {Types(call.TypeArguments)} {Write(call.Callee)} {Join(call.Arguments, Optional)} {Order(call.EvaluationOrder)}",
            BoundBuiltin builtin => $"builtin {builtin.Name} {Optional(builtin.Receiver)} {All(builtin.Arguments)} {Order(builtin.EvaluationOrder)} <{(builtin.TypeArgument is null ? "-" : describe(builtin.TypeArgument))}>",
            BoundInterpolation interpolation => $"text {All(interpolation.Parts)}",
            BoundAggregate aggregate => $"aggregate {All(aggregate.Values)} {Order(aggregate.EvaluationOrder)}",
            BoundEnum enumeration => $"case {enumeration.Case.Name} {All(enumeration.Values)} {Order(enumeration.EvaluationOrder)}",
            BoundThrow thrown => $"throw {Write(thrown.Value)}",
            BoundSwitch switched => $"switch {Write(switched.Subject)} {Join(switched.Arms, Arm)}",
            BoundDefault => "default",
            BoundNew created => $"new {All(created.Values)} {Order(created.EvaluationOrder)}",
            BoundIs test => $"is {Write(test.Value)} {Pattern(test.Pattern)}",
            BoundWith with => $"with {Write(with.Value)} {Join(with.Changes, change => $"{change.Field.Name}={Write(change.Value)}")}",
            BoundSpawn spawned => $"spawn {Write(spawned.Call)}",
            BoundAwait awaited => $"await {Write(awaited.Task)}",
            _ => throw new InvalidOperationException(node.GetType().Name)
        };
        private string Arm(BoundArm arm) => $"({Join(arm.Patterns, Pattern)} {Optional(arm.Guard)} {Optional(arm.Value)} {(arm.Body is null ? "-" : Write(arm.Body))} {Join(arm.Variables, Declared)} {At(arm.Span)})";
        private string Pattern(BoundPattern pattern) => $"({pattern switch
        {
            BoundBindingPattern { Variable: null } => "any",
            BoundBindingPattern { Variable: { } variable } => $"bind {Name(variable)}",
            BoundLiteralPattern literal => $"literal {Constant(literal.Value)}",
            BoundRangePattern range => $"range {Constant(range.Start)} {Constant(range.End)} {(range.Inclusive ? "true" : "false")}",
            BoundCasePattern item => $"case {item.Case.Name} {Join(item.Fields, Pattern)}",
            BoundTuplePattern tuple => $"tuple {Join(tuple.Elements, Pattern)}",
            _ => throw new InvalidOperationException(pattern.GetType().Name)
        }} :{describe(pattern.Type)} {At(pattern.Span)})";
        private string Constant(ConstantValue constant) => "{" + constant.Value switch
        {
            null => "null",
            string text => $"{Encoding.UTF8.GetByteCount(text)}:{text}",
            bool truth => truth ? "true" : "false",
            BigInteger number => number.ToString(),
            double number => FloatText.Invoke(null, [number, 64]),
            ConstantValue inner => "some " + Constant(inner),
            ConstantValue[] values => Join(values, Constant),
            EnumConstant item => $"{item.Case.Name}#{item.Case.Tag} {Join(item.Fields, Constant)}",
            _ => throw new InvalidOperationException(constant.Value.GetType().Name)
        } + ":" + describe(constant.Type) + "}";
        private string Block(BoundBlock block) => $"(block {Join(block.Locals, Declared)} {string.Join(" ", block.Statements.Select(Write))} {At(block.Span)})";
        private string Write(BoundStatement statement) => $"({Step(statement)} {At(statement.Span)})";
        private static string Parts(IEnumerable<VariableSymbol?> parts) => Join(parts, part => part is null ? "_" : Name(part));
        private string Step(BoundStatement statement) => statement switch
        {
            BoundBlock block => Block(block),
            BoundVariableStatement variable => $"var {Name(variable.Variable)} {Write(variable.Initializer)}",
            BoundDestructure destructure => $"destructure {Parts(destructure.Variables)} {Write(destructure.Initializer)}",
            BoundFunctionStatement local => $"local {Name(local.Variable)} {local.Function.LinkName}",
            BoundExpressionStatement expression => $"do {Write(expression.Expression)}",
            BoundAssignment assignment => $"assign {assignment.Operator} {Write(assignment.Place)} {Write(assignment.Value)}",
            BoundReturn returned => $"return {Optional(returned.Value)}",
            BoundIf branch => $"if {Write(branch.Condition)} {Block(branch.Then)} {(branch.Else is null ? "-" : Write(branch.Else))}",
            BoundWhile loop => $"while {(loop.IsDoWhile ? "true" : "false")} {loop.Label ?? "-"} {Write(loop.Condition)} {Block(loop.Body)}",
            BoundFor loop => $"for {Name(loop.Variable)} {(loop.Index is null ? "-" : Name(loop.Index))} {(loop.Destructure is null ? "-" : Parts(loop.Destructure))} {loop.Label ?? "-"} {Write(loop.Collection)} {Block(loop.Body)}",
            BoundLock locked => $"lock {Block(locked.Body)}",
            BoundJump jump => $"{(jump.IsBreak ? "break" : "continue")} {jump.Label ?? "-"}",
            BoundTry guarded => $"try {Block(guarded.Body)} {Join(guarded.Catches, handler => $"({(handler.Variable is null ? "_" : Name(handler.Variable))} {describe(handler.Type)} {Block(handler.Body)} {At(handler.Span)})")} {(guarded.Finally is null ? "-" : Block(guarded.Finally))}",
            BoundSwitchStatement switched => $"switch {Write(switched.Subject)} {Join(switched.Arms, Arm)}",
            _ => throw new InvalidOperationException(statement.GetType().Name)
        };
    }
}
