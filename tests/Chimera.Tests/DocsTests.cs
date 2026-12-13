using System.Text.RegularExpressions;
using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

// The guide in docs/ is tested like code. Every ```chimera block must compile on its own and be
// formatted as `chi fmt` writes it; when an ```output block follows it (past any ```powershell
// or ```sh commands), running it must print exactly that. ```chimera fails blocks must not
// compile, and ```chimera skip blocks, parts of multi-file examples, are left alone.
public sealed class DocsTests
{
    private static string Root => Path.Combine(AppContext.BaseDirectory, "docs");

    private sealed record Block(string Language, string Flags, string Code, int Line);

    private static List<Block> Blocks(string file)
    {
        var lines = File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var blocks = new List<Block>();
        for (var index = 0; index < lines.Length; index++)
        {
            var fence = Regex.Match(lines[index], @"^```(\S+)\s*(.*)$");
            if (!fence.Success) { continue; }
            var start = index;
            var body = new List<string>();
            for (index++; index < lines.Length && !lines[index].StartsWith("```", StringComparison.Ordinal); index++) { body.Add(lines[index]); }
            blocks.Add(new(fence.Groups[1].Value, fence.Groups[2].Value.Trim(), string.Join('\n', body) + "\n", start + 1));
        }
        return blocks;
    }

    private static IEnumerable<string> Pages() => Directory.EnumerateFiles(Root, "*.md", SearchOption.AllDirectories).Order(StringComparer.Ordinal);

    // The API reference's module pages come from std's `///` comments, whose examples are
    // fragments; StandardLibraryReferenceIsCurrent checks those pages instead.
    private static bool Generated(string file) =>
        Path.GetFileName(Path.GetDirectoryName(file)) == "api" && Path.GetFileName(file) != "builtins.md";

    public static IEnumerable<object[]> Examples =>
        Pages().Where(file => !Generated(file)).SelectMany(file => Blocks(file).Where(block => block.Language == "chimera" && block.Flags != "skip")
            .Select(block => new object[] { Path.GetRelativePath(Root, file).Replace('\\', '/'), block.Line }));

    [Theory]
    [MemberData(nameof(Examples))]
    public async Task ExamplesBehaveAsShown(string page, int line)
    {
        var blocks = Blocks(Path.Combine(Root, page));
        var position = blocks.FindIndex(block => block.Line == line);
        var example = blocks[position];
        var following = position + 1;
        while (following < blocks.Count && blocks[following].Language is "powershell" or "sh") { following++; }
        var expected = following < blocks.Count && blocks[following].Language == "output" ? blocks[following].Code : null;
        using var temporary = new TemporaryDirectory();
        await File.WriteAllTextAsync(Path.Combine(temporary.Path, "main.chi"), example.Code);
        if (example.Flags == "fails")
        {
            var failed = await TestSupport.Cli(["check", "main.chi"], temporary.Path);
            Assert.True(failed.ExitCode != 0, $"{page}:{line} should fail to compile, but it compiled");
            return;
        }
        var formatted = await TestSupport.Cli(["fmt", "main.chi", "--check"], temporary.Path);
        Assert.True(formatted.ExitCode == 0, $"{page}:{line} isn't formatted as chi fmt writes it");
        if (expected is null)
        {
            var checkedResult = await TestSupport.Cli(["check", "main.chi"], temporary.Path);
            Assert.True(checkedResult.ExitCode == 0, $"{page}:{line} doesn't compile:\n{checkedResult.Error}");
            return;
        }
        var output = Path.Combine(temporary.Path, OperatingSystem.IsWindows() ? "program.exe" : "program");
        var run = await TestSupport.Cli(["run", "main.chi", "-o", output, .. TestSupport.BuildOptions], temporary.Path);
        Assert.True(run.ExitCode == 0, $"{page}:{line} failed with exit code {run.ExitCode}:\n{run.Error}");
        Assert.Equal(expected, run.Output);
    }

    [Fact]
    public void StandardLibraryReferenceIsCurrent()
    {
        // `chi doc --std -o docs/api` regenerates it; builtins.md is written by hand.
        var api = Path.Combine(Root, "api");
        var generated = Documentation.GenerateStandardLibrary().ToArray();
        foreach (var (name, text) in generated)
        {
            var file = Path.Combine(api, name);
            Assert.True(File.Exists(file), $"docs/api/{name} is missing; run chi doc --std -o docs/api");
            Assert.True(text == File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal), $"docs/api/{name} is out of date; run chi doc --std -o docs/api");
        }
        var expected = generated.Select(page => page.Name).Append("builtins.md").ToHashSet(StringComparer.Ordinal);
        var stale = Directory.EnumerateFiles(api, "*.md").Select(Path.GetFileName).Where(name => !expected.Contains(name!)).ToArray();
        Assert.True(stale.Length == 0, "docs/api has pages for modules that no longer exist: " + string.Join(", ", stale));
    }

    [Fact]
    public void LinksPointAtFilesThatExist()
    {
        var broken = new List<string>();
        foreach (var page in Pages())
        {
            var text = File.ReadAllText(page);
            foreach (Match link in Regex.Matches(text, @"\]\(([^)\s]+)\)"))
            {
                var target = link.Groups[1].Value;
                if (target.StartsWith("http", StringComparison.Ordinal) || target.StartsWith('#')) { continue; }
                var path = target.Split('#')[0];
                var resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(page)!, path));
                if (!File.Exists(resolved) && !Directory.Exists(resolved)) { broken.Add($"{Path.GetRelativePath(Root, page)}: {target}"); }
            }
        }
        Assert.True(broken.Count == 0, "broken links:\n" + string.Join('\n', broken));
    }
}
