using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

public sealed class SemanticTests
{
    [Theory]
    [InlineData("function main()\n{\nvar x := 1\nx = 2\n}", "CHI0002")]
    [InlineData("function main()\n{\nvar xs := [1]\nxs.push(2)\n}", "CHI0003")]
    [InlineData("function f(x: int)\n{\nx = 2\n}\nfunction main()\n{}", "CHI0002")]
    [InlineData("function main()\n{\nmut var x := 1\nvar f := () => { x = 2 }\n}", "CHI0002")]
    [InlineData("function main()\n{\nvar x := 1\nif (true)\n{\nvar x := 2\n}\n}", "CHI0030")]
    [InlineData("function f(mut x: int)\n{}\nfunction main()\n{\nmut var x := 1\nf(x)\n}", "CHI0022")]
    [InlineData("function f(mut x: int, mut y: int)\n{}\nfunction main()\n{\nmut var x := 1\nf(mut x, mut x)\n}", "CHI0022")]
    [InlineData("var first := second\nvar second := first\nfunction main()\n{}", "CHI0007")]
    [InlineData("mut var source: int = 1\nvar copy := source\nfunction main()\n{}", "CHI0007")]
    [InlineData("function answer(): int => 42\nvar value := answer()\nfunction main()\n{}", "CHI0007")]
    [InlineData("function main()\n{\nvar x := 1\nvar y: float = x\n}", "CHI0021")]
    [InlineData("function main()\n{\nmut var x := 1\nif (x = 2)\n{}\n}", "CHI0029")]
    [InlineData("function f(): int\n{\nif (true)\n{\nreturn 1\n}\n}\nfunction main()\n{}", "CHI0023")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction main()\n{\nvar f := fail\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction main()\n{\nvar callbacks := [fail]\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction main()\n{\ntry\n{\nprint(1)\n}\ncatch (error: Failure)\n{}\n}", "CHI0011")]
    [InlineData("function clear(mut value: string?): bool\n{\nvalue = null\nreturn true\n}\nfunction main()\n{\nmut var value: string? = \"text\"\nif (value != null && clear(mut value))\n{\nprint(value.length)\n}\n}", "CHI0014")]
    public void RejectsProgramsThatBreakValueAndFunctionRules(string text, string code)
    {
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", text)).Parse());
        Assert.Equal(code, exception.Diagnostic.Code);
        Assert.Equal("main.chi", exception.Document!.Path);
    }

    [Fact]
    public void NamingAndUnusedValuesAreWarnings()
    {
        var unit = new Parser(new SourceText("main.chi", "function main()\n{\nvar Unused := 1\n}")).Parse();
        Assert.Contains(unit.Diagnostics, diagnostic => diagnostic.Diagnostic.Code == "CHI0300");
        Assert.Contains(unit.Diagnostics, diagnostic => diagnostic.Diagnostic.Code == "CHI0302");
        Assert.All(unit.Diagnostics, diagnostic => Assert.Equal("warning", DiagnosticCatalog.Get(diagnostic.Diagnostic.Code).Severity));
    }

    [Fact]
    public void DeeplyNestedInputProducesADiagnostic()
    {
        var expression = string.Join(" + ", Enumerable.Repeat("1", 1500));
        Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", "function main()\n{\nprint(" + expression + ")\n}")).Parse());
        var type = new string('(', 1000) + "int" + new string(')', 1000);
        Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", "function main()\n{\nvar x: " + type + " = 1\n}")).Parse());
    }
}
