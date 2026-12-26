using System.Text;
using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

public sealed class PackageAndTestTests
{
    private static void Package(string root, string name, string dependencies = "")
    {
        Directory.CreateDirectory(Path.Combine(root, "src"));
        File.WriteAllText(Path.Combine(root, "chimera.toml"), $"[package]\nname = \"{name}\"\nversion = \"0.1.0\"\nedition = \"2026\"\n\n[dependencies]\n{dependencies}", new UTF8Encoding(false));
    }
    private static void Source(string root, string module, string text)
    {
        var path = Path.Combine(root, "src", module.Replace('.', Path.DirectorySeparatorChar) + ".chi");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    [Fact]
    public async Task LocalDependenciesModuleCyclesAndDistinctNominalTypesCompile()
    {
        using var temp = new TemporaryDirectory();
        var app = Path.Combine(temp.Path, "app");
        var first = Path.Combine(temp.Path, "first");
        var second = Path.Combine(temp.Path, "second");
        Package(app, "app", "one = { path = \"../first\" }\ntwo = { path = \"../second\" }\n");
        Package(first, "first"); Package(second, "second");
        Source(first, "models", "export struct Thing\n{\nname: string\n}\nexport function make(): Thing => Thing(\"first\")\n");
        Source(second, "models", "export struct Thing\n{\nnumber: int\nnames: string[]\n}\nexport function make(): Thing => Thing(2, [\"second\", \"value\"])\n");
        Source(app, "cycle.a", "import cycle.b\nexport function answer(): int => b.value()\nexport function seed(): int => 40\n");
        Source(app, "cycle.b", "import cycle.a\nexport function value(): int => a.seed() + 2\n");
        Source(app, "main", "import one.models as first\nimport two.models as second\nimport { answer } from cycle.a\nfunction main(args: string[])\n{\nprint(first.make())\nprint(second.make())\nprint(answer())\nprint(args)\n}\n");
        var run = await TestSupport.Cli(["run", "--", "with spaces", "😀"], app);
        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("Thing(name: \"first\")\nThing(number: 2, names: [\"second\", \"value\"])\n42\n[\"with spaces\", \"😀\"]\n", run.Output);
    }

    // Modules with the same name in two packages have lambdas and local functions of their own.
    [Fact]
    public async Task ModulesWithTheSameNameInTwoPackagesDontClash()
    {
        using var temp = new TemporaryDirectory();
        var app = Path.Combine(temp.Path, "app");
        var library = Path.Combine(temp.Path, "library");
        Package(app, "app", "library = { path = \"../library\" }\n");
        Package(library, "library");
        const string body = "var added := [1, 2].map(n => n + OWN)\nfunction first(): int => added[0]\nreturn first()\n";
        Source(library, "main", "export function run(): int\n{\n" + body.Replace("OWN", "10", StringComparison.Ordinal) + "}\n");
        Source(app, "main", "import library\nfunction run(): int\n{\n" + body.Replace("OWN", "20", StringComparison.Ordinal) + "}\nfunction main()\n{\nprint(\"{run()} {library.run()}\")\n}\n");
        var result = await TestSupport.Cli(["run", .. TestSupport.BuildOptions], app);
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal("21 11\n", result.Output);
    }

    [Fact]
    public async Task ImportsEnforceVisibilityAndIdentifyTheFailingModule()
    {
        using var temp = new TemporaryDirectory();
        Package(temp.Path, "app");
        Source(temp.Path, "private", "function hidden(): int => 1\n");
        Source(temp.Path, "main", "import private as secret\nfunction main()\n{\nprint(secret.hidden())\n}\n");
        var result = await TestSupport.Cli(["check"], temp.Path);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("main.chi:4:", result.Error);
        Assert.Contains("private to module", result.Error);
    }

    [Fact]
    public async Task TestBlocksHavePrivateAccessFreshGlobalsAndSurviveTraps()
    {
        using var temp = new TemporaryDirectory();
        Package(temp.Path, "tests");
        Source(temp.Path, "main", "mut var count: int = 0\nfunction answer(): int => 42\n" +
            "test \"first\"\n{\ncount = 9\nassertEqual(answer(), 42)\n}\n" +
            "test \"trap\"\n{\npanic(\"deliberate\")\n}\n" +
            "test \"fresh\"\n{\nassertEqual(count, 0)\n}\n");
        var result = await TestSupport.Cli(["test", .. TestSupport.BuildOptions], temp.Path);
        Assert.True(result.ExitCode == 1, $"exit code {result.ExitCode}\n{result.Output}{result.Error}");
        Assert.Equal("", result.Error);
        Assert.Contains("PASS  first\nFAIL  trap\n", result.Output);
        Assert.Contains("deliberate", result.Output);
        Assert.EndsWith("PASS  fresh\n\n2 passed, 1 failed\n", result.Output);
        var filtered = await TestSupport.Cli(["test", "--filter", "fresh", .. TestSupport.BuildOptions], temp.Path);
        Assert.True(filtered.ExitCode == 0, $"exit code {filtered.ExitCode}\n{filtered.Output}{filtered.Error}");
        Assert.Equal("", filtered.Error);
        Assert.Equal("PASS  fresh\n\n1 passed, 0 failed\n", filtered.Output);
        Assert.Empty(Directory.GetDirectories(Path.Combine(temp.Path, "build"), ".chi-tests-*"));
    }

    // Debug builds compile each module to an object of its own, kept in .chi-cache beside the
    // program: a rebuild compiles only the modules whose code changed, even when the change adds
    // strings and lambdas, and links only when an object did. Release builds optimize a program
    // this small as one object.
    [Fact]
    public async Task RebuildsCompileOnlyTheModulesThatChanged()
    {
        using var temp = new TemporaryDirectory();
        Package(temp.Path, "app");
        Source(temp.Path, "shapes", "export function describe(): string => \"a circle\"\n" +
            "export function sizes(): int[] => [1, 2, 3].map(value => value * 2)\n");
        Source(temp.Path, "main", "import shapes\nfunction main()\n{\nprint(shapes.describe())\n" +
            "print(shapes.sizes().map(value => value + 1))\nprint(\"main\")\n}\n");
        var program = Path.Combine(temp.Path, "build", "app" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        var cache = Path.Combine(temp.Path, "build", ".chi-cache", Path.GetFileName(program) + (TestSupport.Release ? ".release" : ".debug"));
        string[] Objects() => Directory.GetFiles(cache).Where(file => file.EndsWith(".o", StringComparison.Ordinal) || file.EndsWith(".obj", StringComparison.Ordinal)).Order().ToArray();

        var first = await TestSupport.Cli(["run", .. TestSupport.BuildOptions], temp.Path);
        Assert.True(first.ExitCode == 0, first.Error);
        Assert.Equal("a circle\n[3, 5, 7]\nmain\n", first.Output);
        var before = Objects();
        Assert.True(TestSupport.Release ? before.Length == 1 : before.Length > 2, string.Join(", ", before));
        var linked = File.GetLastWriteTimeUtc(program);

        var unchanged = await TestSupport.Cli(["build", .. TestSupport.BuildOptions], temp.Path);
        Assert.True(unchanged.ExitCode == 0, unchanged.Error);
        Assert.Equal(before, Objects());
        Assert.Equal(linked, File.GetLastWriteTimeUtc(program));

        Source(temp.Path, "shapes", "export function describe(): string => [\"a\", \"square\"].map(word => word + \"!\").join(\" \")\n" +
            "export function sizes(): int[] => [1, 2, 3].map(value => value * 2)\n");
        var edited = await TestSupport.Cli(["run", .. TestSupport.BuildOptions], temp.Path);
        Assert.True(edited.ExitCode == 0, edited.Error);
        Assert.Equal("a! square!\n[3, 5, 7]\nmain\n", edited.Output);
        var after = Objects();
        Assert.Equal(before.Length, after.Length);
        Assert.Single(before.Except(after));
    }

    // Building leaves test blocks out; `check` and `test` check them, as the editor does.
    [Fact]
    public async Task OrdinaryBuildDoesNotTypeCheckOrLinkTestBodies()
    {
        using var temp = new TemporaryDirectory();
        var source = Path.Combine(temp.Path, "main.chi");
        await File.WriteAllTextAsync(source, "function main()\n{\nprint(\"program\")\n}\ntest \"unfinished\"\n{\nunknownFunction()\n}\n");
        var result = await TestSupport.Cli(["run", source, .. TestSupport.BuildOptions], temp.Path);
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal("program\n", result.Output);
        var test = await TestSupport.Cli(["test", source], temp.Path);
        Assert.Equal(1, test.ExitCode);
        Assert.Contains("unknownFunction", test.Error);
        var check = await TestSupport.Cli(["check", source], temp.Path);
        Assert.Equal(1, check.ExitCode);
        Assert.Contains("unknownFunction", check.Error);
    }

    [Fact]
    public async Task CheckReportsErrorsThatCanEscapeMainWithTestsPresent()
    {
        using var temp = new TemporaryDirectory();
        var source = Path.Combine(temp.Path, "main.chi");
        await File.WriteAllTextAsync(source, "enum Problem impl Error\n{\n    Bad\n}\n\nfunction main()\n{\n    throw Problem.Bad\n}\n\n" +
            "test \"arithmetic\"\n{\n    assertEqual(1 + 1, 2)\n}\n");
        var check = await TestSupport.Cli(["check", source], temp.Path);
        Assert.Equal(0, check.ExitCode);
        Assert.Contains("note CHI0400: these error types can escape main: Problem", check.Error);
    }

    [Fact]
    public async Task NewAddAndLibraryBuildWorkWithSpacesAndTomlComments()
    {
        using var temp = new TemporaryDirectory();
        var created = await TestSupport.Cli(["new", "app"], temp.Path);
        Assert.Equal(0, created.ExitCode);
        var app = Path.Combine(temp.Path, "app");
        var lib = Path.Combine(temp.Path, "local library");
        Package(lib, "local_library");
        Source(lib, "math", "export function twice(value: int): int => value * 2\n");
        await File.AppendAllTextAsync(Path.Combine(app, "chimera.toml"), "# keep this comment\n");
        var added = await TestSupport.Cli(["add", "util", "--path", "../local library"], app);
        Assert.Equal(0, added.ExitCode);
        Assert.Contains("# keep this comment", await File.ReadAllTextAsync(Path.Combine(app, "chimera.toml")));
        Source(app, "main", "import util.math\nfunction main()\n{\nprint(math.twice(21))\n}\n");
        var run = await TestSupport.Cli(["run", .. TestSupport.BuildOptions], app);
        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("42\n", run.Output);
        var archive = Path.Combine(temp.Path, "library output.lib");
        var build = await TestSupport.Cli(["build", "-o", archive, .. TestSupport.BuildOptions], lib);
        Assert.True(build.ExitCode == 0, build.Error);
        Assert.Equal("!<arch>\n", Encoding.ASCII.GetString((await File.ReadAllBytesAsync(archive))[..8]));
    }

    [Fact]
    public async Task GitDependenciesAreLockedUntilUpdated()
    {
        using var temp = new TemporaryDirectory();
        var library = Path.Combine(temp.Path, "greetings");
        var app = Path.Combine(temp.Path, "app");
        var environment = new Dictionary<string, string> { ["CHIMERA_PACKAGES"] = Path.Combine(temp.Path, "cache") };
        async Task Git(params string[] arguments)
        {
            var result = await TestSupport.Run("git", ["-c", "user.name=Chimera", "-c", "user.email=tests@example.com", "-c", "core.autocrlf=false", .. arguments], library);
            Assert.True(result.ExitCode == 0, result.Error);
        }
        async Task Release(string version)
        {
            Source(library, "main", $"export function hello(name: string): string => \"Hello, {{name}}! ({version})\"\n");
            await Git("add", "-A");
            await Git("commit", "-q", "-m", version);
        }
        Package(library, "greetings");
        await Git("init", "-q", "-b", "main");
        await Release("v1");
        await Git("tag", "v1.0.0");
        await Release("v2");
        var url = library.Replace('\\', '/');
        Package(app, "app", $"tagged = {{ git = \"{url}\", tag = \"v1.0.0\" }}\nlatest = {{ git = \"{url}\" }}\n");
        Source(app, "main", "import tagged\nimport latest\n\nfunction main()\n{\n    print(tagged.hello(\"a\"))\n    print(latest.hello(\"b\"))\n}\n");

        var first = await TestSupport.Cli(["run"], app, environment);
        Assert.True(first.ExitCode == 0, first.Error);
        Assert.Equal("Hello, a! (v1)\nHello, b! (v2)\n", first.Output);
        var lockText = await File.ReadAllTextAsync(Path.Combine(app, "chimera.lock"));
        Assert.Equal(2, lockText.Split("[[git]]").Length - 1);
        Assert.Contains("reference = \"tag:v1.0.0\"", lockText);

        // A new commit doesn't change the build until `chi update`.
        await Release("v3");
        var locked = await TestSupport.Cli(["run"], app, environment);
        Assert.Equal("Hello, a! (v1)\nHello, b! (v2)\n", locked.Output);
        Assert.Equal(lockText, await File.ReadAllTextAsync(Path.Combine(app, "chimera.lock")));
        var update = await TestSupport.Cli(["update"], app, environment);
        Assert.True(update.ExitCode == 0, update.Error);
        var updated = await TestSupport.Cli(["run"], app, environment);
        Assert.Equal("Hello, a! (v1)\nHello, b! (v3)\n", updated.Output);

        // A reference that doesn't exist isn't added.
        var manifest = await File.ReadAllTextAsync(Path.Combine(app, "chimera.toml"));
        var missing = await TestSupport.Cli(["add", "other", "--git", url, "--tag", "v9"], app, environment);
        Assert.Equal(1, missing.ExitCode);
        Assert.Contains("no such tag", missing.Error);
        Assert.Equal(manifest, await File.ReadAllTextAsync(Path.Combine(app, "chimera.toml")));
    }

    [Fact]
    public async Task PrivateMembersAreVisibleOnlyInTheirTypesModule()
    {
        using var temp = new TemporaryDirectory();
        Package(temp.Path, "app");
        Source(temp.Path, "vault", "export struct Box\n{\n    private secret: int\n}\n\nexport function make(): Box => Box(secret: 7)\n\n" +
            "export function peek(box: Box): int => box.secret\n");
        Source(temp.Path, "main", "import vault\n\nfunction main()\n{\n    print(vault.peek(vault.make()))\n}\n");
        var run = await TestSupport.Cli(["run"], temp.Path);
        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("7\n", run.Output);
        Source(temp.Path, "main", "import vault\n\nfunction main()\n{\n    print(vault.make().secret)\n}\n");
        var check = await TestSupport.Cli(["check"], temp.Path);
        Assert.Equal(1, check.ExitCode);
        Assert.Contains("`secret` is private to `Box`", check.Error);
    }

    [Fact]
    public void RejectsMalformedManifestsAndUnsupportedDependencySources()
    {
        using var temp = new TemporaryDirectory();
        Package(temp.Path, "app", "bad = { url = \"https://example.com/repo\" }\n");
        Source(temp.Path, "main", "function main()\n{}\n");
        Assert.Contains("{ git = \"url\"", Assert.Throws<ArgumentException>(() => Packages.Load(temp.Path)).Message);
        Package(temp.Path, "app", "bad = { git = \"https://example.com/repo\", tag = \"v1\", branch = \"main\" }\n");
        Assert.Contains("only one of tag, branch and rev", Assert.Throws<ArgumentException>(() => Packages.Load(temp.Path)).Message);
        File.WriteAllText(Path.Combine(temp.Path, "chimera.toml"), "[package\n");
        Assert.Contains("invalid package manifest", Assert.Throws<ArgumentException>(() => Packages.Load(temp.Path)).Message);
    }

    [Fact]
    public async Task TimedOutTestDoesNotStopLaterTests()
    {
        using var temp = new TemporaryDirectory();
        Package(temp.Path, "timeouts");
        Source(temp.Path, "main", "test \"loop\"\n{\nwhile (true)\n{}\n}\ntest \"after\"\n{\nassert(true)\n}\n");
        var result = await TestSupport.Cli(["test", "--timeout", "3", .. TestSupport.BuildOptions], temp.Path);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("FAIL  loop\n      test timed out", result.Output);
        Assert.EndsWith("PASS  after\n\n1 passed, 1 failed\n", result.Output);
    }
}
