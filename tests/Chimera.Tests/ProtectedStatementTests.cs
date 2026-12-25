using System.Text.RegularExpressions;
using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

// Every statement that uses a protected variable takes the global lock while it uses the variable,
// and only in programs with tasks (17.6). tests/run/protected_statements.chi shows
// what that changes when tasks run.
public sealed class ProtectedStatementTests
{
    [Theory]
    [InlineData("while (count < 3) { step() }")]
    [InlineData("do { step() } while (count < 3)")]
    [InlineData("for (name in names) { step() }")]
    [InlineData("for (index in 0..<count) { step() }")]
    // Release builds make two copies of this loop, which share one reading of the range (NativeEmitter.Loops.cs).
    [InlineData("var values := numbers()\nmut var sum := 0\nfor (index in 0..<count) { sum = sum &+ values[index] }\nprint(sum)")]
    [InlineData("var (first, second) := (count, names)\nprint(\"{first} {second}\")")]
    [InlineData("switch (true)\n{\n_ when count == 3 => step()\n_ => step()\n}")]
    [InlineData("switch (count)\n{\n3 => step()\n_ => step()\n}")]
    [InlineData("if (count == 3) { step() }")]
    public void StatementsLockOnlyWhileTheyUseTheVariable(string statement)
    {
        foreach (var release in new[] { false, true })
        {
            var body = Body(statement, "await spawn run()", release);
            // LLVM may repeat a loop's condition, each time with its lock.
            var steps = Regex.Matches(body, "@chi_global_lock\\(.*?@chi_global_unlock\\(", RegexOptions.Singleline);
            Assert.NotEmpty(steps);
            Assert.Equal(steps.Count, Regex.Count(body, "@chi_global_lock\\("));
            // What the statement contains, which LLVM may copy into `run`, runs once the lock is given back.
            const string contained = "@chi_print|@chi\\.main\\.step";
            Assert.Matches(contained, body);
            Assert.All(steps, step => Assert.DoesNotMatch(contained, step.Value));
            Assert.DoesNotContain("chi_global", Body(statement, "run()", release));
        }
    }

    // The code of a function that runs `statement`, in a program whose `main` runs `start`.
    private static string Body(string statement, string start, bool release)
    {
        using var temporary = new TemporaryDirectory();
        var source = "mut var count := 0\nmut var names := [\"a\"]\n" +
            "function step() { print(\"step\") }\nfunction numbers(): int[] => [1, 2, 3]\n" +
            $"function run()\n{{\n{statement}\n}}\nfunction main()\n{{\n{start}\n}}\n";
        var unit = new Parser(new SourceText("main.chi", source)).Parse();
        var ir = LlvmBackend.EmitObject(unit, TargetPlatform.Host, Path.Combine(temporary.Path, "main.o"), release);
        var define = Regex.Match(ir, "^define [^\n]*@chi\\.main\\.run\\(", RegexOptions.Multiline);
        Assert.True(define.Success, "no run function in the IR");
        return ir[define.Index..ir.IndexOf("\n}\n", define.Index, StringComparison.Ordinal)];
    }
}
