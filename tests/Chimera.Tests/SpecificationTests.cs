using System.Text.RegularExpressions;
using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

public sealed class SpecificationTests
{
    private static string Specification => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "chimera-spec.md"))
        .Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void EveryRequiredDiagnosticHasAMessageAndFix()
    {
        var codes = Regex.Matches(Specification, @"\|\s*(CHI\d{4})\s*\|")
            .Select(match => match.Groups[1].Value).Distinct().ToArray();
        Assert.NotEmpty(codes);
        foreach (var code in codes)
        {
            var descriptor = DiagnosticCatalog.Get(code);
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Message));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Help));
        }
    }

    [Theory]
    [InlineData("### B.1 Hello, world", "run/hello.chi", "run/hello.stdout")]
    [InlineData("### B.4 Enums, patterns and `switch`", "run/enums_patterns.chi", "run/enums_patterns.stdout")]
    [InlineData("### B.6 Concurrency", "run/concurrency.chi", "run/concurrency.stdout")]
    [InlineData("### B.7 Classes", "run/classes.chi", "run/classes.stdout")]
    [InlineData("### B.8 Low-level code and C interop", "run/c_interop.chi", "run/c_interop.stdout")]
    [InlineData("**B.9.5 Code outside `main`**", "compile-fail/top_level/main.chi", "compile-fail/top_level/diagnostics.txt")]
    [InlineData("**B.9.6 A `switch` that misses a case**", "compile-fail/switch_missing_case/main.chi", "compile-fail/switch_missing_case/diagnostics.txt")]
    [InlineData("**B.9.7 Using an optional without checking it**", "compile-fail/unchecked_optional/main.chi", "compile-fail/unchecked_optional/diagnostics.txt")]
    [InlineData("**B.9.8 Catching an error that can't happen**", "compile-fail/impossible_catch/main.chi", "compile-fail/impossible_catch/diagnostics.txt")]
    [InlineData("**B.9.9 An update split across statements**", "compile-fail/split_update/main.chi", "compile-fail/split_update/diagnostics.txt")]
    public void LandedGoldenFixturesMatchTheSpecification(string heading, string sourcePath, string expectedPath)
    {
        var start = Specification.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var match = Regex.Match(Specification[start..], "```chimera\n(?<source>[\\s\\S]*?)```\\s+```text\n(?<expected>[\\s\\S]*?)```");
        Assert.True(match.Success);
        Assert.Equal(match.Groups["source"].Value, TestSupport.ReadOptional(Path.Combine(AppContext.BaseDirectory, sourcePath)));
        Assert.Equal(match.Groups["expected"].Value, TestSupport.ReadOptional(Path.Combine(AppContext.BaseDirectory, expectedPath)));
    }

    // The tour (section 2) prints its output, writes two JSON files and passes its own tests.
    [Fact]
    public async Task TheTourMatchesTheSpecification()
    {
        var start = Specification.IndexOf("## 2. A Tour of Chimera", StringComparison.Ordinal);
        var source = Regex.Match(Specification[start..], "```chimera\n(?<source>[\\s\\S]*?)```").Groups["source"].Value;
        var texts = Regex.Matches(Specification[start..(start + 20000)], "```text\n(?<text>[\\s\\S]*?)```").Select(match => match.Groups["text"].Value).ToArray();
        Assert.Equal(source, TestSupport.ReadOptional(Path.Combine(AppContext.BaseDirectory, "run", "tour.chi")));
        Assert.Equal(texts[0], TestSupport.ReadOptional(Path.Combine(AppContext.BaseDirectory, "run", "tour.stdout")));
        using var temporary = new TemporaryDirectory();
        var sourcePath = Path.Combine(temporary.Path, "tour.chi");
        await File.WriteAllTextAsync(sourcePath, source);
        var executable = Path.Combine(temporary.Path, OperatingSystem.IsWindows() ? "tour.exe" : "tour");
        var run = await TestSupport.Cli(["build", sourcePath, "-o", executable, .. TestSupport.BuildOptions]);
        Assert.True(run.ExitCode == 0, run.Error);
        var result = await TestSupport.Run(executable, [], temporary.Path);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(texts[0], result.Output);
        Assert.Equal(texts[1].TrimEnd('\n'), await File.ReadAllTextAsync(Path.Combine(temporary.Path, "todos.json")));
        Assert.Equal(texts[1].TrimEnd('\n'), await File.ReadAllTextAsync(Path.Combine(temporary.Path, "todos.backup.json")));
        var tests = await TestSupport.Cli(["test", sourcePath, .. TestSupport.BuildOptions], temporary.Path);
        Assert.Equal(0, tests.ExitCode);
        Assert.Equal(texts[2], tests.Output);
    }
}
