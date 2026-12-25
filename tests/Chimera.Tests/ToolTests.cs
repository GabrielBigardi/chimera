using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

public sealed class ToolTests
{
    [Fact]
    public async Task DoctorFindsTheWholeToolchain()
    {
        var result = await TestSupport.Cli(["doctor"]);
        Assert.True(result.ExitCode == 0, result.Output + result.Error);
        foreach (var part in new[] { "clang", "llvm-ar", "LLVM", "runtime" }) { Assert.Matches($"(?m)^ok +{part} ", result.Output); }
        Assert.Contains("version 20.", result.Output);
    }

    public static IEnumerable<object[]> CanonicalPrograms => Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "run"), "*.chi")
        .Where(file => Path.GetFileName(file) != "tuples_optionals.chi").Order(StringComparer.Ordinal).Select(file => new object[] { file });

    // Programs already in the canonical style (22.4) must come out of the formatter unchanged.
    [Theory]
    [MemberData(nameof(CanonicalPrograms))]
    public void FormattingCanonicalProgramsChangesNothing(string path)
    {
        var text = TestSupport.ReadOptional(path);
        Assert.Equal(text, Formatter.Format(path, text));
    }

    [Fact]
    public void FormattingIsCanonicalAndIdempotent()
    {
        const string messy = "import std.time\nimport std.fs\nstruct Point { x: int; y: int\n  scaled(by: int): Point => Point(x: x*by, y: y*by) }\n" +
            "enum Color { Red\n  Green,\n Blue, }\nfunction main() {\n  var p:=Point(x:1,y:2)   ;\n  if (p.x>0) { print(\"positive\") } else { print(\"not\") }\n" +
            "  var label := switch(p.x) {\n    0 => \"zero\",\n    _ => \"other\",\n  }\n  var items:int[]=[1,2,3]\n  for (item,i in items) {\n" +
            "      print(\"{i}: {item}\")   // keep this comment\n  }\n  var c: Color = .Red\n  print(c == .Green ? label : \"no\")\n" +
            "  time.sleep(milliseconds: 1)\n  print(fs.exists(\"nothing\"))\n}\n";
        const string expected = "import std.fs\nimport std.time\n\nstruct Point\n{\n    x: int\n    y: int\n    scaled(by: int): Point => Point(x: x * by, y: y * by)\n}\n\n" +
            "enum Color\n{\n    Red\n    Green\n    Blue\n}\n\nfunction main()\n{\n    var p := Point(x: 1, y: 2)\n    if (p.x > 0)\n    {\n        print(\"positive\")\n    }\n" +
            "    else\n    {\n        print(\"not\")\n    }\n    var label := switch (p.x)\n    {\n        0 => \"zero\"\n        _ => \"other\"\n    }\n" +
            "    var items: int[] = [1, 2, 3]\n    for (item, i in items)\n    {\n        print(\"{i}: {item}\") // keep this comment\n    }\n" +
            "    var c: Color = .Red\n    print(c == .Green ? label : \"no\")\n    time.sleep(milliseconds: 1)\n    print(fs.exists(\"nothing\"))\n}\n";
        var formatted = Formatter.Format("main.chi", messy);
        Assert.Equal(expected, formatted);
        Assert.Equal(formatted, Formatter.Format("main.chi", formatted));
    }

    [Fact]
    public void WordsBeforeAnOperatorOrBracketKeepTheirSpace()
    {
        const string source = "function check(on: bool): bool\n{\n    switch (1)\n    {\n        x when !on => throw !on\n        x when [1].contains(x) => return ~x == -1\n        _ => return !on && !!on\n    }\n}\n";
        Assert.Equal(source, Formatter.Format("main.chi", source));
    }

    // Each of these came out as something that doesn't compile.
    [Theory]
    [InlineData("function same(p: u8*): u8* => p\n")]
    [InlineData("function same(p: u8*?): u8*?\n{\n    return p\n}\n")]
    [InlineData("function read(p: u8*): u8* or IoError => p\n")]
    [InlineData("function main()\n{\n    var n := switch (1)\n    {\n        1 => 5\n        _ => 6\n    } + 1\n}\n")]
    [InlineData("function main()\n{\n    var p := switch (1)\n    {\n        _ => origin\n    } with { y: 5 }\n}\n")]
    [InlineData("function main()\n{\n    print((a as Set<int>) == b, a as Map<string, int> ?? c, p as u8* == q)\n}\n")]
    public void FormattingKeepsPointersAndWhatFollowsABlock(string source)
    {
        Assert.Equal(source, Formatter.Format("main.chi", source));
        // The same on one line, where a brace's line ends before `else` but not before `+`.
        const string joined = "function main() { if (a) { b() } else { c() }; var n := switch (1) { _ => 6 } + 1 }";
        Assert.Equal("function main()\n{\n    if (a)\n    {\n        b()\n    }\n    else\n    {\n        c()\n    }\n    var n := switch (1)\n    {\n        _ => 6\n    } + 1\n}\n",
            Formatter.Format("main.chi", joined));
    }

    [Fact]
    public void LongLinesBreakTheirOutermostListIntoOneItemPerLine()
    {
        var source = "function combine(first: string, second: string, third: string, fourth: string, extra: Map<string, int>): string => first\n\n" +
            "function main()\n{\n    var values := [combine(\"one, two\", \"three\", \"four\", \"five\", [:]), combine(\"six\", \"seven\", \"eight\", \"nine\", [:])]\n" +
            "    print(\"a single long string with commas, that has no list around it, stays on one line however long it gets\")\n" +
            "    print(values) // a comment, (with, commas), that makes this line longer than one hundred characters\n}\n";
        var formatted = Formatter.Format("main.chi", source);
        Assert.Equal("function combine(\n    first: string,\n    second: string,\n    third: string,\n    fourth: string,\n    extra: Map<string, int>,\n): string => first\n\n" +
            "function main()\n{\n    var values := [\n        combine(\"one, two\", \"three\", \"four\", \"five\", [:]),\n        combine(\"six\", \"seven\", \"eight\", \"nine\", [:]),\n    ]\n" +
            "    print(\"a single long string with commas, that has no list around it, stays on one line however long it gets\")\n" +
            "    print(values) // a comment, (with, commas), that makes this line longer than one hundred characters\n}\n", formatted);
        Assert.Equal(formatted, Formatter.Format("main.chi", formatted));

        // A block after a split signature lines up with the declaration.
        var block = "function request(\n    method: string,\n    url: string,\n): int\n{\n    return 1\n}\n";
        Assert.Equal(block, Formatter.Format("main.chi", block));
        // A list split by hand, not one item per line, keeps its commas and line breaks.
        var split = "function make(value: int): Point\n{\n    return Point(x: value, y: value,\n        z: value)\n}\n";
        Assert.Equal(split, Formatter.Format("main.chi", split));

        // A long expression breaks after the `=>` of its declaration, after `&&`, `||` and `??` in
        // a chain or condition, and before each call of a method chain.
        var expressions = "function check(hour: int, minute: int, second: int, millisecond: int): bool => hour >= 0 && hour < 24 && minute < 60\n\n" +
            "function main()\n{\n    if (alpha == 1 && beta == 2 && gamma == 3 && delta == 4 && epsilon == 5 && zeta == 6 && eta == 7)\n    {\n    }\n" +
            "    var total := [first, second, third].map(value => value * 1000).filter(value => value > 0 && value < 10_000).length\n}\n";
        var wrapped = Formatter.Format("main.chi", expressions);
        Assert.Equal("function check(hour: int, minute: int, second: int, millisecond: int): bool =>\n    hour >= 0 && hour < 24 && minute < 60\n\n" +
            "function main()\n{\n    if (alpha == 1 && beta == 2 && gamma == 3 && delta == 4 && epsilon == 5 && zeta == 6 &&\n        eta == 7)\n    { }\n" +
            "    var total := [first, second, third]\n        .map(value => value * 1000)\n        .filter(value => value > 0 && value < 10_000)\n        .length\n}\n", wrapped);
        Assert.Equal(wrapped, Formatter.Format("main.chi", wrapped));
    }

    [Fact]
    public async Task FormatCheckReportsFilesThatWouldChange()
    {
        using var temporary = new TemporaryDirectory();
        var path = Path.Combine(temporary.Path, "main.chi");
        await File.WriteAllTextAsync(path, "function main() {\nprint(1)\n}\n");
        var check = await TestSupport.Cli(["fmt", path, "--check"]);
        Assert.Equal(1, check.ExitCode);
        var format = await TestSupport.Cli(["fmt", path]);
        Assert.Equal(0, format.ExitCode);
        Assert.Equal("function main()\n{\n    print(1)\n}\n", await File.ReadAllTextAsync(path));
        Assert.Equal(0, (await TestSupport.Cli(["fmt", path, "--check"])).ExitCode);
    }

    [Fact]
    public async Task DocumentationListsExportedDeclarationsWithTheirComments()
    {
        using var temporary = new TemporaryDirectory();
        var package = Path.Combine(temporary.Path, "shapes");
        Directory.CreateDirectory(Path.Combine(package, "src"));
        await File.WriteAllTextAsync(Path.Combine(package, "chimera.toml"), "[package]\nname = \"shapes\"\nversion = \"0.1.0\"\nedition = \"2026\"\n");
        await File.WriteAllTextAsync(Path.Combine(package, "src", "geometry.chi"),
            "/// Shapes and their areas.\n\n/// A rectangle.\nexport struct Rectangle\n{\n    /// The width.\n    width: float\n    height: float\n    private secret: int = 0\n\n" +
            "    /// Width times height.\n    area: float => width * height\n}\n\nfunction hidden(): int => 1\n\n/// Builds a square.\nexport function square(side: float): Rectangle => Rectangle(width: side, height: side)\n");
        var result = await TestSupport.Cli(["doc", package, "-o", Path.Combine(temporary.Path, "doc")]);
        Assert.True(result.ExitCode == 0, result.Error);
        var page = await File.ReadAllTextAsync(Path.Combine(temporary.Path, "doc", "geometry.md"));
        Assert.Contains("# Module `geometry`\n\nShapes and their areas.", page);
        Assert.Contains("## `export struct Rectangle`\n\nA rectangle.", page);
        Assert.Contains("- `width: float`: The width.", page);
        Assert.Contains("- `area: float`: Width times height.", page);
        Assert.Contains("## `export function square(side: float): Rectangle`\n\nBuilds a square.", page);
        Assert.DoesNotContain("secret", page);
        Assert.DoesNotContain("hidden", page);
        Assert.Contains("[`geometry`](geometry.md) — Shapes and their areas.", await File.ReadAllTextAsync(Path.Combine(temporary.Path, "doc", "index.md")));
    }
}
