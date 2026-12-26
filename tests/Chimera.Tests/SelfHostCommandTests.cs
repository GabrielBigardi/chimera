using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

// The `chi` command written in Chimera (selfhost/chi) must do what the C# one does: say the same, make the same files and
// give the same exit code. Each command runs with both, in two folders that start out the same.
[Collection(Tests)]
public sealed class SelfHostCommandTests(SelfHostCommandTests.Command chi)
{
    internal const string Tests = "chi written in Chimera";
    [CollectionDefinition(Tests)]
    public sealed class Shared : ICollectionFixture<Command>;

    // Built once for all of these tests and the language server's, with LLVM's C library linked in.
    public sealed class Command : IDisposable
    {
        private readonly TemporaryDirectory folder = new();
        private readonly Lazy<Task<string>> program;
        public Command() => program = new(Build);
        public Task<string> Program => program.Value;

        public Dictionary<string, string> Environment
        {
            get
            {
                var library = Path.GetDirectoryName(Path.GetFullPath(LlvmLibrary))!;
                var search = OperatingSystem.IsWindows() ? "PATH" : OperatingSystem.IsMacOS() ? "DYLD_LIBRARY_PATH" : "LD_LIBRARY_PATH";
                return new()
                {
                    [search] = library + Path.PathSeparator + System.Environment.GetEnvironmentVariable(search),
                    ["CHIMERA_STD"] = Path.Combine(AppContext.BaseDirectory, "std"),
                    ["CHIMERA_CLANG"] = Toolchain.Clang,
                    ["CHIMERA_RUNTIME_LIBRARY"] = Toolchain.FindRuntimeLibrary().Path,
                };
            }
        }

        private static string LlvmLibrary
        {
            get
            {
                _ = LlvmBackend.Version;
                return LlvmBackend.LoadedFrom ?? System.Environment.GetEnvironmentVariable("CHIMERA_LLVM_LIBRARY") ??
                    Process.GetCurrentProcess().Modules.Cast<ProcessModule>().First(module => module.ModuleName.Contains("LLVM", StringComparison.OrdinalIgnoreCase)).FileName;
            }
        }

        private async Task<string> Build()
        {
            var package = Path.Combine(folder.Path, "selfhost");
            TestSupport.CopyDirectory(Path.Combine(AppContext.BaseDirectory, "selfhost"), package);
            // What link-llvm.ps1 and link-llvm.sh do.
            var link = Directory.CreateDirectory(Path.Combine(package, "chi", "llvm")).FullName;
            if (OperatingSystem.IsWindows())
            {
                var functions = Regex.Matches(File.ReadAllText(Path.Combine(package, "chi", "src", "backend.chi")), "@extern\\(\"C\", \"(\\w+)\"\\)").Select(match => match.Groups[1].Value);
                var definition = Path.Combine(link, "LLVM-C.def");
                File.WriteAllLines(definition, ["LIBRARY " + Path.GetFileNameWithoutExtension(LlvmLibrary), "EXPORTS", .. functions]);
                var (lld, arguments, _) = Toolchain.FindLld("link");
                var made = await TestSupport.Run(lld, [.. arguments, "/lib", "/def:" + definition, "/machine:" + (TargetPlatform.Host.IsX64 ? "x64" : "arm64"), "/out:" + Path.Combine(link, "LLVM-C.lib")]);
                Assert.True(made.ExitCode == 0, made.Output + made.Error);
            }
            else { File.CreateSymbolicLink(Path.Combine(link, OperatingSystem.IsMacOS() ? "libLLVM-C.dylib" : "libLLVM-C.so"), Path.GetFullPath(LlvmLibrary)); }
            var path = Path.Combine(folder.Path, "chi" + (OperatingSystem.IsWindows() ? ".exe" : ""));
            var build = await TestSupport.Cli(["build", Path.Combine(package, "chi"), "-o", path, .. TestSupport.BuildOptions], seconds: 300);
            Assert.True(build.ExitCode == 0, build.Output + build.Error);
            return path;
        }

        public void Dispose() => folder.Dispose();
    }

    private sealed class Twins : IDisposable
    {
        private readonly TemporaryDirectory folder = new();
        private readonly Command chi;
        private readonly string work;
        public string Expected { get; }
        public string Actual { get; }
        public Twins(Command chi)
        {
            this.chi = chi;
            // Each takes its turn under this name, which debug information holds.
            work = Path.Combine(folder.Path, "work");
            Expected = Directory.CreateDirectory(Path.Combine(folder.Path, "one")).FullName;
            Actual = Directory.CreateDirectory(Path.Combine(folder.Path, "two")).FullName;
        }

        public void Write(string path, string text)
        {
            foreach (var root in new[] { Expected, Actual })
            {
                var file = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, text, new UTF8Encoding(false));
            }
        }

        public void Copy(string from, string to)
        {
            foreach (var root in new[] { Expected, Actual }) { TestSupport.CopyDirectory(from, Path.Combine(root, to)); }
        }

        // Runs a command with both compilers, in the folder `inside` each root, and returns what they said.
        public async Task<(int ExitCode, string Output, string Error)> Run(string inside, params string[] arguments)
        {
            var environment = chi.Environment;
            environment["CHIMERA_PACKAGES"] = Path.Combine(work, ".packages");
            var program = await chi.Program;
            var expected = await In(Expected, directory => TestSupport.Cli(arguments, directory, environment, input: "typed é\n"));
            var actual = await In(Actual, directory => TestSupport.Run(program, arguments, directory, environment, input: "typed é\n"));
            async Task<(int ExitCode, string Output, string Error)> In(string root, Func<string, Task<(int, string, string)>> run)
            {
                Directory.Move(root, work);
                try { return await run(Path.Combine(work, inside)); }
                finally { Directory.Move(work, root); }
            }
            static string Same(string text) => Regex.Replace(text.Replace("\r\n", "\n", StringComparison.Ordinal), "\n+$", "\n");
            var (theirs, mine) = ((expected.ExitCode, Same(expected.Output), Same(expected.Error)), (actual.ExitCode, Same(actual.Output), Same(actual.Error)));
            Assert.True(theirs == mine, $"chi {string.Join(' ', arguments)}\n--- C#: exit code {theirs.ExitCode}\n{theirs.Item2}{theirs.Item3}\n--- in Chimera: exit code {mine.ExitCode}\n{mine.Item2}{mine.Item3}");
            return mine;
        }

        public void SameFile(string path) => Assert.Equal(File.ReadAllBytes(Path.Combine(Expected, path)), File.ReadAllBytes(Path.Combine(Actual, path)));

        // The objects of a build have names made from their code, and must hold the same machine code.
        public void SameObjects(string cache)
        {
            string[] Objects(string root) => Directory.EnumerateFiles(Path.Combine(root, cache)).Where(file => Path.GetExtension(file) is ".obj" or ".o").Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal).ToArray();
            Assert.NotEmpty(Objects(Expected));
            Assert.Equal(Objects(Expected), Objects(Actual));
            foreach (var name in Objects(Expected)) { SameFile(Path.Combine(cache, name)); }
        }

        public void Dispose() => folder.Dispose();
    }

    private static string Built(string name) => name + (OperatingSystem.IsWindows() ? ".exe" : "");

    [Fact]
    public async Task ReportsTheSameErrors()
    {
        using var twins = new Twins(chi);
        twins.Copy(Path.Combine(AppContext.BaseDirectory, "compile-fail"), "wrong");
        twins.Write("syntax.chi", "function main()\n{\n    var café := \"😀\" + )\n    var x = 1\n}\nfunction (\n");
        twins.Write("types.chi", "function main()\n{\n    var é2 := \"é😀\"  var y: int = \"é😀é\"\n    unknown()\n    var unused := 1\n}\n");
        twins.Write("warned.chi", "import std.fs\nfunction main()\n{\n    var unused := 1\n    print(\"é\")\n}\n");
        twins.Write("bom.chi", "\uFEFFfunction main() { }\n");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(twins.Expected, "wrong"), "*.chi", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        { await twins.Run("", "check", Path.GetRelativePath(twins.Expected, file)); }
        // This one shows only in the copies of the function for the types it's used with.
        twins.Write("copies.chi", "function grow<T>(value: T, depth: int): int => depth == 0 ? 0 : grow([value], depth - 1)\n\nfunction main()\n{\n    print(grow(1, 3))\n}\n");
        foreach (var file in new[] { "syntax.chi", "types.chi", "bom.chi", "copies.chi" }) { Assert.Equal(1, (await twins.Run("", "check", file)).ExitCode); }
        Assert.Equal(0, (await twins.Run("", "check", "warned.chi")).ExitCode);
        Assert.Equal(0, (await twins.Run("", "run", "warned.chi")).ExitCode);
    }

    [Fact]
    public async Task RefusesTheSameCommands()
    {
        using var twins = new Twins(chi);
        twins.Write("app/chimera.toml", "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n");
        twins.Write("app/src/main.chi", "function main() { }\n");
        foreach (var command in new[]
        {
            "bogus", "build --what", "build src/main.chi src/main.chi", "build -o", "build --target", "build --target beos", "check -o x", "check --release --emit-object", "run --target linux-x64",
            "test --timeout x", "test --timeout 0", "test --timeout", "test -o x", "build --filter x", "new", "new a b", "new 1bad", "new src", "fmt a b", "fmt --what", "add", "add x", "add x --path",
            "add std --path .", "add 1x --path .", "add x --path nowhere", "add x --path .", "add x --git", "add x --git u --depth 1", "update now", "build nowhere", "doc a b", "doc -o", "doc --std app", "lsp now", "build -o src/main.chi src/main.chi", "build -o chimera.toml", "check --offline"
        })
        { Assert.True((await twins.Run("app", command.Split(' '))).ExitCode == 1, command); }
        twins.Write("app/src/main.chi", "function helper() { }\n");
        Assert.Equal(1, (await twins.Run("app", "run")).ExitCode);
    }

    [Fact]
    public async Task MakesTestsAndFormatsTheSame()
    {
        using var twins = new Twins(chi);
        string[] mode = TestSupport.BuildOptions;
        await twins.Run("", "new", "app");
        twins.SameFile("app/chimera.toml");
        twins.SameFile("app/src/main.chi");
        await twins.Run("app", ["test", .. mode]);
        twins.SameObjects(Path.Combine("app", "build", ".chi-cache", TestSupport.Release ? "tests.release" : "tests.debug"));
        twins.Write("app/src/more.chi", "import std.env\nimport std.process\nimport std.time\n\ntest \"fails\"\n{\n    assertEqual([1], [2])\n}\n\ntest \"traps\"\n{\n    print(\"before\")\n    panic(\"stop\")\n}\n\n" +
            "test \"sleeps é\"\n{\n    time.sleep(60_000)\n}\n\ntest \"passes\"\n{\n    print(\"quiet\")\n}\n\n" +
            // What a test starts ends with it, or `chi test` would wait for that too.
            "test \"starts another\"\n{\n    var other := process.start(env.programPath(), [\"3\"])\n    print(other.running())\n    time.sleep(200_000)\n}\n");
        Assert.Equal(1, (await twins.Run("app", ["test", "--timeout", "3", .. mode])).ExitCode);
        Assert.Equal(0, (await twins.Run("app", ["test", "--filter", "asses", .. mode])).ExitCode);
        Assert.Equal(0, (await twins.Run("app", ["test", "--filter", "no such test", .. mode])).ExitCode);
        Assert.Equal(0, (await twins.Run("app", "fmt", "--check")).ExitCode);
        twins.Write("app/src/untidy.chi", "function  untidy( ){\n\tprint( 1 )\n}\n");
        twins.Write("app/src/deep/also.chi", "function also()=>1\n");
        Assert.Equal(1, (await twins.Run("app", "fmt", "--check")).ExitCode);
        await twins.Run("app", "fmt", "src/deep/also.chi");
        await twins.Run("", "fmt", "app");
        twins.SameFile("app/src/untidy.chi");
        twins.SameFile("app/src/deep/also.chi");
        twins.Write("app/src/untidy.chi", "function (\n");
        Assert.Equal(1, (await twins.Run("app", "fmt")).ExitCode);
    }

    [Fact]
    public async Task BuildsTheSamePackages()
    {
        using var twins = new Twins(chi);
        string[] mode = TestSupport.BuildOptions;
        var cache = TestSupport.Release ? ".release" : ".debug";
        twins.Copy(Path.Combine(AppContext.BaseDirectory, "examples"), "examples");
        foreach (var name in new[] { "calculator", "quill", "word_count" })
        {
            await twins.Run("examples/" + name, ["build", .. mode]);
            twins.SameObjects(Path.Combine("examples", name, "build", ".chi-cache", Built(name) + cache));
        }
        twins.Write("library/chimera.toml", "[package]\nname = \"library\"\nversion = \"0.1.0\"\nedition = \"2026\"\n");
        twins.Write("library/src/main.chi", "export function shout(text: string): string => [text].map(one => one.toUpper() + \"!\")[0]\n");
        twins.Write("app/chimera.toml", "# Kept as it is\n[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n\n[dependencies]\n\n[native.windows]\nlibraries = [\"user32\"]\n");
        twins.Write("app/src/main.chi", "import std.io\nimport loud\nfunction main(args: string[]): int\n{\n    print(loud.shout(io.readLine() ?? \"nothing\"))\n    print(args)\n    printError(\"done\")\n    return args.length\n}\n");
        await twins.Run("app", "add", "loud", "--path", "../library");
        Assert.Contains("# Kept as it is", File.ReadAllText(Path.Combine(twins.Actual, "app", "chimera.toml")), StringComparison.Ordinal);
        Assert.Equal(1, (await twins.Run("app", "add", "loud", "--path", "../library")).ExitCode);
        var run = await twins.Run("app", ["run", .. mode, "--", "with spaces", "--release", "\"é😀\"", ""]);
        Assert.Equal(4, run.ExitCode);
        Assert.StartsWith("TYPED É!\n[\"with spaces\", \"--release\"", run.Output, StringComparison.Ordinal);
        twins.SameObjects(Path.Combine("app", "build", ".chi-cache", Built("app") + cache));
        await twins.Run("library", ["build", .. mode]);
        twins.SameObjects(Path.Combine("library", "build", ".chi-cache", (OperatingSystem.IsWindows() ? "library.lib" : "liblibrary.a") + cache));
        await twins.Run("library", ["build", "--emit-object", "-o", "out/one.o", .. mode]);
        twins.SameFile("library/out/one.o");
    }

    [Fact]
    public async Task DocumentsTheSame()
    {
        using var twins = new Twins(chi);
        twins.Copy(Path.Combine(AppContext.BaseDirectory, "examples", "quill"), "quill");
        twins.Write("app/chimera.toml", "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n");
        twins.Write("app/src/main.chi", "/// Shapes. They have areas,\n/// é too.\n\nexport enum Shape: int impl Hashable\n{\n    /// Round.\n    Circle = 1\n    Square\n    private hidden(): int => 1\n    static var count: int = 2\n}\n\n" +
            "/// Joined\n/// lines.\n@intrinsic(\"none\")\nexport function long(\n    first: (int) => int = value => value,\n    second: string = \"a) => { b\",\n): string => second\n\nexport var limits := [1, 2]\nfunction unseen() { }\n");
        twins.Write("app/src/empty.chi", "function unseen() { }\n");
        twins.Write("app/src/deep/more.chi", "export interface Named<T>\n{\n    name: string\n    /// Says `it`.\n    say(value: T): T\n}\n\nexport extension string { loud(): string => toUpper() }\n\nexport class Box<T> { mut value: T\n    private inside: int = 0 }\n");
        foreach (var (inside, arguments, folder) in new[] { ("quill", new[] { "doc" }, "quill/build/doc"), ("", ["doc", "app", "-o", "pages"], "pages"), ("", ["doc", "--std"], "build/std-doc") })
        {
            Assert.Equal(0, (await twins.Run(inside, arguments)).ExitCode);
            var pages = Directory.EnumerateFiles(Path.Combine(twins.Expected, folder)).Select(file => Path.GetFileName(file)).ToArray();
            Assert.Equal(pages.Length, Directory.EnumerateFiles(Path.Combine(twins.Actual, folder)).Count());
            foreach (var page in pages) { twins.SameFile(Path.Combine(folder, page)); }
        }
    }

    // A build with nothing new neither compiles nor links, and one with a change does.
    [Fact]
    public async Task RebuildsOnlyWhatChanged()
    {
        using var twins = new Twins(chi);
        twins.Write("app/chimera.toml", "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n");
        twins.Write("app/src/main.chi", "import other\nfunction main()\n{\n    var forgotten := 1\n    print(other.value())\n}\n");
        twins.Write("app/src/other.chi", "export function value(): int => 1\n");
        Assert.Contains("`forgotten` isn't used", (await twins.Run("app", "build")).Error, StringComparison.Ordinal);
        var program = Path.Combine(twins.Actual, "app", "build", Built("app"));
        var cache = Path.Combine(twins.Actual, "app", "build", ".chi-cache", Built("app") + ".debug");
        Dictionary<string, DateTime> Objects() => Directory.EnumerateFiles(cache).Where(file => Path.GetExtension(file) is ".obj" or ".o").ToDictionary(file => file, File.GetLastWriteTimeUtc);
        var (built, objects) = (File.GetLastWriteTimeUtc(program), Objects());
        // Nothing is even checked again, but the warnings are still there.
        Assert.Contains("`forgotten` isn't used", (await twins.Run("app", "build")).Error, StringComparison.Ordinal);
        Assert.Equal(built, File.GetLastWriteTimeUtc(program));
        Assert.Equal(objects, Objects());
        var kept = await twins.Run("app", "run");
        Assert.Equal(("1\n", built), (kept.Output, File.GetLastWriteTimeUtc(program)));
        // A mistake isn't kept, and once it's undone the program from before is.
        twins.Write("app/src/other.chi", "export function value(): int => true\n");
        Assert.Equal(1, (await twins.Run("app", "build")).ExitCode);
        twins.Write("app/src/other.chi", "export function value(): int => 1\n");
        Assert.Equal("1\n", (await twins.Run("app", "run")).Output);
        Assert.Equal(built, File.GetLastWriteTimeUtc(program));
        twins.Write("app/src/other.chi", "export function value(): int => 2\n");
        var run = await twins.Run("app", "run");
        Assert.Equal("2\n", run.Output);
        Assert.Equal(objects.Count - 1, Objects().Count(pair => objects.TryGetValue(pair.Key, out var time) && time == pair.Value));
        twins.SameObjects(Path.Combine("app", "build", ".chi-cache", Built("app") + ".debug"));
        // A program that's gone or isn't the one that was built is made again.
        File.Delete(program);
        await twins.Run("app", "build");
        Assert.True(File.Exists(program));
        foreach (var root in new[] { twins.Expected, twins.Actual }) { File.WriteAllText(Path.Combine(root, "app", "build", Built("app")), "not a program"); }
        Assert.Equal("2\n", (await twins.Run("app", "run")).Output);
        // Another entry in the manifest can change how it's linked, and another place what its messages show.
        twins.Write("app/chimera.toml", "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native.windows]\nlibraries = [\"user32\"]\n");
        Assert.Equal("2\n", (await twins.Run("app", "run")).Output);
    }

    // A C library from chimera.toml is linked, and linked again when it changes, even to one of the same size.
    [Fact]
    public async Task LinksTheSameNativeLibraries()
    {
        using var twins = new Twins(chi);
        twins.Write("app/chimera.toml", "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n\n[native]\nlibraries = [\"answer\"]\nlibrary-paths = [\"c\"]\n");
        twins.Write("app/src/main.chi", "@extern(\"C\", \"answer\")\nfunction answer(): i32\n\nfunction main()\n{\n    unsafe\n    {\n        print(answer())\n    }\n}\n");
        foreach (var number in new[] { "1", "2" })
        {
            twins.Write("app/c/answer.c", $"int answer(void) {{ return {number}; }}\n");
            foreach (var root in new[] { twins.Expected, twins.Actual }) { await TestSupport.BuildCLibrary(Path.Combine(root, "app", "c"), "answer", "answer.c"); }
            Assert.Equal(number + "\n", (await twins.Run("app", ["run", .. TestSupport.BuildOptions])).Output);
        }
        var program = Path.Combine(twins.Actual, "app", "build", Built("app"));
        var built = File.GetLastWriteTimeUtc(program);
        await twins.Run("app", ["build", .. TestSupport.BuildOptions]);
        Assert.Equal(built, File.GetLastWriteTimeUtc(program));
        twins.Write("app/chimera.toml", "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n\n[native]\nlibraries = [\"answer\"]\nlibrary-paths = [\"gone\"]\n");
        Assert.Equal(1, (await twins.Run("app", "build")).ExitCode);
    }

    [Theory]
    [InlineData("linux-x64", "app")]
    [InlineData("linux-arm64", "app")]
    [InlineData("wasi-wasm", "app.wasm")]
    [InlineData("win-x64", "app.exe")]
    [InlineData("osx-arm64", "app")]
    public async Task BuildsTheSameForOtherTargets(string target, string file)
    {
        if (!File.Exists(Path.Combine(Toolchain.FindTargetKit(TargetPlatform.Get(target)).Path, "kit.txt")) && target != "osx-arm64") { return; }
        using var twins = new Twins(chi);
        twins.Write("app/chimera.toml", "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n");
        twins.Write("app/src/main.chi", "import std.c\nfunction main()\n{\n    print(\"{sizeOf(c.long)} {[3, 1, 2].sorted()}\")\n}\n");
        var build = await twins.Run("app", ["build", "--target", target, .. TestSupport.BuildOptions]);
        await twins.Run("app", ["build", "--emit-object", "--target", target, "-o", "object.o", .. TestSupport.BuildOptions]);
        twins.SameFile("app/object.o");
        // chi can't link for macOS from elsewhere, or for anything without lld, which macOS doesn't come with.
        var flavor = TargetPlatform.Get(target).ObjectFormat switch { "ELF" => "gnu", "Wasm" => "wasm", _ => "link" };
        var links = target != "osx-arm64" && Toolchain.FindLld(flavor).Source != "not found";
        Assert.Equal(links ? 0 : 1, build.ExitCode);
        // A Windows program holds the time it was linked.
        if (!links || target == "win-x64") { return; }
        twins.SameFile(Path.Combine("app", "build", target, file));
    }

    [Fact]
    public async Task FetchesTheSameGitDependencies()
    {
        using var twins = new Twins(chi);
        using var folder = new TemporaryDirectory();
        // A short name, since the copies' folders are named after it and Windows limits how long a path is.
        var remote = Directory.CreateDirectory(Path.Combine(folder.Path, "far")).FullName;
        async Task<string> Git(params string[] arguments)
        {
            var result = await TestSupport.Run("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "init.defaultBranch=main", .. arguments], remote);
            Assert.True(result.ExitCode == 0, result.Error);
            return result.Output.Trim();
        }
        void Remote(string path, string text)
        {
            var file = Path.Combine(remote, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }
        Remote("chimera.toml", "[package]\nname = \"far\"\nversion = \"0.1.0\"\nedition = \"2026\"\n");
        Remote("src/main.chi", "export function value(): int => 1\n");
        await Git("init", "--quiet");
        await Git("add", ".");
        await Git("commit", "--quiet", "-m", "one");
        await Git("tag", "v1");
        twins.Write("app/chimera.toml", "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n");
        twins.Write("app/src/main.chi", "import far\nimport near\nfunction main() { print(\"{far.value()} {near.value()}\") }\n");
        await twins.Run("app", "add", "far", "--git", remote);
        await twins.Run("app", "add", "near", "--git", remote, "--tag", "v1");
        Assert.Equal("1 1\n", (await twins.Run("app", "run")).Output);
        Remote("src/main.chi", "export function value(): int => 2\n");
        await Git("commit", "--quiet", "-am", "two");
        Assert.Equal("1 1\n", (await twins.Run("app", "run")).Output);
        await twins.Run("app", "update");
        Assert.Equal("2 1\n", (await twins.Run("app", "run")).Output);
        Assert.Equal(1, (await twins.Run("app", "add", "gone", "--git", remote, "--branch", "nowhere")).ExitCode);
        Assert.DoesNotContain("gone", File.ReadAllText(Path.Combine(twins.Actual, "app", "chimera.toml")), StringComparison.Ordinal);
        // Each compiler reads the lock file that the other wrote.
        var (theirs, mine) = (Path.Combine(twins.Expected, "app", "chimera.lock"), Path.Combine(twins.Actual, "app", "chimera.lock"));
        var written = File.ReadAllText(mine);
        File.Copy(theirs, mine, overwrite: true);
        File.WriteAllText(theirs, written);
        Assert.Equal("2 1\n", (await twins.Run("app", "run")).Output);
        Assert.Equal(written, File.ReadAllText(theirs));
    }

    [Fact]
    public async Task ShowsTheSameHelp()
    {
        // The last line names the variables each one reads: only the C# one loads LLVM and has the standard library inside.
        static string Commands(string help) => help.Replace("\r\n", "\n", StringComparison.Ordinal).Split("Set CHIMERA_")[0];
        var expected = await TestSupport.Cli(["--help"]);
        var actual = await TestSupport.Run(await chi.Program, ["--help"], environment: chi.Environment);
        Assert.Equal(Commands(expected.Output), Commands(actual.Output));
    }

    // The version and the hash of the runtime's interface are written down in the Chimera sources.
    [Fact]
    public void KnowsTheSameVersions()
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "selfhost", "chi", "src", "toolchain.chi"));
        Assert.Contains($"version := \"{Toolchain.Version}\"", text, StringComparison.Ordinal);
        Assert.Contains($"runtimeFingerprint := \"{Toolchain.RuntimeFingerprint}\"", text, StringComparison.Ordinal);
        Assert.Contains($"version = \"{Toolchain.Version}\"", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "selfhost", "chi", "chimera.toml")), StringComparison.Ordinal);
    }
}
