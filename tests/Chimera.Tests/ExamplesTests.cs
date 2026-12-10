using Xunit;

namespace Chimera.Tests;

// Every example package must build, print exactly its expected output without leaking, pass its
// own `test` blocks and stay in the canonical style, so the examples never fall out of date.
public sealed class ExamplesTests
{
    private static string Root => Path.Combine(AppContext.BaseDirectory, "examples");

    public static IEnumerable<object[]> Programs => Directory.GetFiles(Root, "main.chi", SearchOption.AllDirectories)
        .Select(path => Path.GetDirectoryName(Path.GetDirectoryName(path))!)
        .Select(directory => Path.GetRelativePath(Root, directory).Replace('\\', '/'))
        .Order(StringComparer.Ordinal).Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(Programs))]
    public async Task ExamplesPrintTheirExpectedOutput(string name)
    {
        using var temporary = new TemporaryDirectory();
        var executable = Path.Combine(temporary.Path, OperatingSystem.IsWindows() ? "example.exe" : "example");
        var build = await TestSupport.Cli(["build", Path.Combine(Root, name), "-o", executable, .. TestSupport.BuildOptions]);
        Assert.True(build.ExitCode == 0, build.Error);
        var result = await TestSupport.Run(executable, [], temporary.Path);
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal("", result.Error);
        var expected = Path.Combine(AppContext.BaseDirectory, "expected-examples", Path.GetFileName(name) + ".stdout");
        Assert.Equal(TestSupport.ReadOptional(expected), result.Output);
        // Examples clean up any files they create.
        Assert.DoesNotContain(Directory.GetFiles(temporary.Path), file => !Path.GetFileName(file).StartsWith("example", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public async Task ExampleTestsPass(string name)
    {
        var result = await TestSupport.Cli(["test", Path.Combine(Root, name), .. TestSupport.BuildOptions]);
        Assert.True(result.ExitCode == 0, result.Output + result.Error);
        Assert.EndsWith(" passed, 0 failed\n", result.Output);
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public async Task ExamplesUseTheCanonicalStyle(string name)
    {
        var result = await TestSupport.Cli(["fmt", Path.Combine(Root, name), "--check"]);
        Assert.True(result.ExitCode == 0, result.Output + result.Error);
    }
}
