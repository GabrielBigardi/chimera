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
    [InlineData("**B.9.5 Code outside `main`**", "compile-fail/top_level/main.chi", "compile-fail/top_level/diagnostics.txt")]
    public void LandedGoldenFixturesMatchTheSpecification(string heading, string sourcePath, string expectedPath)
    {
        var start = Specification.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var match = Regex.Match(Specification[start..], "```chimera\n(?<source>[\\s\\S]*?)```\\s+```text\n(?<expected>[\\s\\S]*?)```");
        Assert.True(match.Success);
        Assert.Equal(match.Groups["source"].Value, TestSupport.ReadOptional(Path.Combine(AppContext.BaseDirectory, sourcePath)));
        Assert.Equal(match.Groups["expected"].Value, TestSupport.ReadOptional(Path.Combine(AppContext.BaseDirectory, expectedPath)));
    }
}
