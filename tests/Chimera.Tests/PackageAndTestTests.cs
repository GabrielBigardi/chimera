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
    public void RejectsMalformedManifestsAndUnsupportedDependencySources()
    {
        using var temp = new TemporaryDirectory();
        Package(temp.Path, "app", "bad = { git = \"https://example.com/repo\" }\n");
        Source(temp.Path, "main", "function main()\n{}\n");
        Assert.Contains("local path", Assert.Throws<ArgumentException>(() => Packages.Load(temp.Path)).Message);
        File.WriteAllText(Path.Combine(temp.Path, "chimera.toml"), "[package\n");
        Assert.Contains("invalid package manifest", Assert.Throws<ArgumentException>(() => Packages.Load(temp.Path)).Message);
    }

    [Fact]
    public async Task TimedOutTestDoesNotStopLaterTests()
    {
        using var temp = new TemporaryDirectory();
        Package(temp.Path, "timeouts");
        Source(temp.Path, "main", "test \"loop\"\n{\nwhile (true)\n{}\n}\ntest \"after\"\n{\nassert(true)\n}\n");
        var result = await TestSupport.Cli(["test", "--timeout", "0.5", .. TestSupport.BuildOptions], temp.Path);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("FAIL  loop\n      test timed out", result.Output);
        Assert.EndsWith("PASS  after\n\n1 passed, 1 failed\n", result.Output);
    }
}
