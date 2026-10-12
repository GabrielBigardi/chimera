using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

public sealed class LanguageTests
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void ParsesBothLineEndings(string newline)
    {
        var source = new SourceText("main.chi", string.Join(newline, "function main()", "{", "    print(\"hello\")", "}"));
        var unit = new Parser(source).Parse();
        Assert.Equal("hello", PrintConstant(unit).Value);
    }

    [Fact]
    public void HandlesNestedCommentsAndMultilineCalls()
    {
        var unit = Parse("/* a /* nested */ comment */\nfunction main()\n{\nprint(\n\"ok\"\n)\n}");
        Assert.Single(unit.Main!.Body!.Statements);
    }

    [Theory]
    [InlineData("9223372036854775807", long.MaxValue)]
    [InlineData("-9223372036854775808", long.MinValue)]
    [InlineData("0xFFFF", 65535L)]
    [InlineData("0b1000_0000", 128L)]
    [InlineData("0o755", 493L)]
    public void ParsesIntegerValuesWithoutPlatformSizedLong(string literal, long expected)
    {
        var unit = Parse($"function main()\n{{\nprint({literal})\n}}");
        Assert.Equal(new System.Numerics.BigInteger(expected), PrintConstant(unit).Value);
    }

    [Theory]
    [InlineData("9223372036854775808")]
    [InlineData("-9223372036854775809")]
    [InlineData("0b2")]
    [InlineData("0x_FF")]
    [InlineData("12__34")]
    [InlineData("42_")]
    public void RejectsInvalidIntegers(string literal) =>
        Assert.Equal("CHI0099", Assert.Throws<CompilationException>(() => Parse($"function main()\n{{\nprint({literal})\n}}")).Diagnostic.Code);

    [Theory]
    [InlineData("", "CHI0008")]
    [InlineData("function main()\n{}\nfunction main()\n{}", "CHI0008")]
    [InlineData("function main(): int\n{}", "CHI0023")]
    [InlineData("fn main()\n{}", "CHI0005")]
    [InlineData("let x = 1", "CHI0004")]
    [InlineData("function main()\n{\nprint(\"{x}\")\n}", "CHI0099")]
    public void ReportsErrorsInsteadOfInventingUnsupportedBehavior(string source, string code) =>
        Assert.Equal(code, Assert.Throws<CompilationException>(() => Parse(source)).Diagnostic.Code);

    [Fact]
    public void DecodesUnicodeAndNulEscapes()
    {
        var unit = Parse("function main()\n{\nprint(\"a\\0\\u{1F600}\\{b\\}\")\n}");
        Assert.Equal("a\0😀{b}", PrintConstant(unit).Value);
    }

    [Theory]
    [InlineData("\\u{D800}")]
    [InlineData("\\u{110000}")]
    [InlineData("\\u{}")]
    [InlineData("\\q")]
    public void RejectsInvalidEscapes(string escape) =>
        Assert.Throws<CompilationException>(() => Parse($"function main()\n{{\nprint(\"{escape}\")\n}}"));

    [Fact]
    public void ParserDoesNotCrashOnMalformedInput()
    {
        var random = new Random(2026);
        const string alphabet = "function mainprint(){}:\"\\/*_0123456789\n\r\t😀";
        for (var sample = 0; sample < 1000; sample++)
        {
            var text = new string(Enumerable.Range(0, random.Next(160)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
            try { Parse(text); }
            catch (CompilationException) { }
        }
    }

    private static CompilationUnit Parse(string source) => new Parser(new SourceText("main.chi", source)).Parse();
    private static ConstantValue PrintConstant(CompilationUnit unit) =>
        Assert.IsType<BoundConstant>(Assert.Single(Assert.IsType<BoundBuiltin>(
            Assert.IsType<BoundExpressionStatement>(Assert.Single(unit.Main!.Body!.Statements)).Expression).Arguments)).Constant;
}
