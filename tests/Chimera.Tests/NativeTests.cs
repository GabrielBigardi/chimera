using System.Diagnostics;
using System.Buffers.Binary;
using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

public sealed class NativeTests
{
    public static IEnumerable<object[]> Targets => TargetPlatform.Supported.Select(target => new object[] { target.RuntimeIdentifier });
    public static IEnumerable<object[]> RunCases => Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "run"), "*.chi")
        .Order(StringComparer.Ordinal).Select(file => new object[] { file });
    public static IEnumerable<object[]> CompileFailCases => Directory.GetDirectories(Path.Combine(AppContext.BaseDirectory, "compile-fail"))
        .Order(StringComparer.Ordinal).Select(directory => new object[] { directory });

    [Fact]
    public void UsesTheExpectedNativeRunnerArchitecture()
    {
        var expected = Environment.GetEnvironmentVariable("CHIMERA_EXPECTED_RID");
        Assert.Contains(TargetPlatform.Host, TargetPlatform.Supported);
        if (!string.IsNullOrEmpty(expected)) { Assert.Equal(expected, TargetPlatform.Host.RuntimeIdentifier); }
        Assert.StartsWith("20.", LlvmBackend.Version);
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void EmitsTheCorrectObjectFormatAndArchitecture(string runtimeIdentifier)
    {
        using var temporary = new TemporaryDirectory();
        var target = TargetPlatform.Get(runtimeIdentifier);
        var path = Path.Combine(temporary.Path, "output.o");
        var unit = new Parser(new SourceText("main.chi", "function main()\n{\nprint(\"native\")\n}")).Parse();
        var ir = LlvmBackend.EmitObject(unit, target, path, TestSupport.Release);
        Assert.Contains($"target triple = \"{target.Triple}\"", ir);
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 64);
        switch (target.ObjectFormat)
        {
            case "ELF":
                Assert.Equal(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1 }, bytes[..6]);
                Assert.Equal(target.Machine, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(18)));
                break;
            case "COFF":
                Assert.Equal(target.Machine, BinaryPrimitives.ReadUInt16LittleEndian(bytes));
                break;
            case "Mach-O":
                Assert.Equal(0xFEEDFACFU, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
                Assert.Equal(target.Machine, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
                break;
            case "Wasm":
                Assert.Equal("\0asm\u0001\0\0\0"u8.ToArray(), bytes[..8]);
                break;
            default:
                Assert.Fail($"no check for {target.ObjectFormat} objects");
                break;
        }
    }

    [Theory]
    [MemberData(nameof(RunCases))]
    public async Task GoldenProgramsCompileAndRun(string sourcePath)
    {
        using var temporary = new TemporaryDirectory();
        var executable = Path.Combine(temporary.Path, OperatingSystem.IsWindows() ? "program.exe" : "program");
        var build = await TestSupport.Cli(["build", sourcePath, "-o", executable, .. TestSupport.BuildOptions]);
        Assert.True(build.ExitCode == 0, build.Error);
        Assert.Equal("", build.Output);
        // Programs may create files (the tour writes JSON), so they run in their own directory.
        var result = await TestSupport.Run(executable, [], temporary.Path);
        var prefix = Path.ChangeExtension(sourcePath, null);
        var exitCodeText = TestSupport.ReadOptional(prefix + ".exitcode");
        var expectedExitCode = exitCodeText.Length == 0 ? 0 : int.Parse(exitCodeText, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expectedExitCode, result.ExitCode);
        Assert.Equal(TestSupport.ReadOptional(prefix + ".stdout"), result.Output);
        Assert.Equal(TestSupport.ReadOptional(prefix + ".stderr"), result.Error);
    }

    // Debug builds split programs into a module for each Chimera module (IrPartitioner), which LLVM
    // verifies and compiles on its own; a second build reuses every object.
    [Theory]
    [MemberData(nameof(Targets))]
    public void ProgramsSplitIntoModulesOnEveryTarget(string runtimeIdentifier)
    {
        using var temporary = new TemporaryDirectory();
        var target = TargetPlatform.Get(runtimeIdentifier);
        foreach (var name in new[] { "tour", "standard_library", "c_interop", "concurrency" })
        {
            var unit = new Parser(Packages.ReadSource(Path.Combine(AppContext.BaseDirectory, "run", name + ".chi"))).Parse();
            var cache = Path.Combine(temporary.Path, name);
            var objects = LlvmBackend.EmitObjects(unit, target, cache);
            Assert.True(objects.Count > 1, $"{name} has {objects.Count} objects");
            Assert.All(objects, path => Assert.True(new FileInfo(path).Length > 0, path));
            var written = objects.ToDictionary(path => path, File.GetLastWriteTimeUtc);
            var again = LlvmBackend.EmitObjects(new Parser(Packages.ReadSource(Path.Combine(AppContext.BaseDirectory, "run", name + ".chi"))).Parse(), target, cache);
            Assert.Equal(objects, again);
            Assert.All(again, path => Assert.Equal(written[path], File.GetLastWriteTimeUtc(path)));
        }
    }

    // Release builds split large programs into units (IrUnits), here small ones for small programs. Units share
    // functions, copy each other's small ones to inline them, and leave out what nothing uses.
    [Theory]
    [MemberData(nameof(Targets))]
    public void ReleaseProgramsSplitIntoUnitsOnEveryTarget(string runtimeIdentifier)
    {
        using var temporary = new TemporaryDirectory();
        var target = TargetPlatform.Get(runtimeIdentifier);
        foreach (var name in new[] { "tour", "standard_library", "c_interop", "concurrency" })
        {
            IReadOnlyList<string> Emit(int? unitSize) => LlvmBackend.EmitObjects(new Parser(Packages.ReadSource(Path.Combine(AppContext.BaseDirectory, "run", name + ".chi"))).Parse(),
                target, Path.Combine(temporary.Path, name + unitSize), release: true, unitSize: unitSize);
            Assert.Single(Emit(null));
            var objects = Emit(2_000);
            Assert.True(objects.Count > 1, $"{name} has {objects.Count} objects");
            var written = objects.ToDictionary(path => path, File.GetLastWriteTimeUtc);
            Assert.Equal(objects, Emit(2_000));
            Assert.All(objects, path => Assert.Equal(written[path], File.GetLastWriteTimeUtc(path)));
        }
    }

    // A change to a function compiles its unit again and those with a copy of it to inline, and nothing else.
    [Fact]
    public void ReleaseRebuildsCompileOnlyTheUnitsThatChanged()
    {
        using var temporary = new TemporaryDirectory();
        // With units this small each function has its own: the entry, `main`, and what the others say.
        HashSet<string> Emit(string first, string second)
        {
            var modules = new[]
            {
                ("main", "import first\nimport second\nfunction main()\n{\n    print(first.describe(3))\n    print(second.describe(4))\n    second.repeat(3)\n}\n"),
                ("first", first), ("second", second),
            }.Select(module => new Parser(new SourceText(module.Item1 + ".chi", module.Item2)).ParseModule(module.Item1)).ToArray();
            return [.. LlvmBackend.EmitObjects(new CompilationUnit(StandardLibrary.With(modules), true, false, TargetPlatform.Host), TargetPlatform.Host,
                Path.Combine(temporary.Path, "cache"), release: true, unitSize: 1)];
        }
        string Describe(string text) => $"export function describe(value: int): string => \"{text}\"\n";
        // Too large to copy.
        string Repeat(string text) => "export function repeat(times: int)\n{\n" + string.Concat(Enumerable.Repeat($"    if (times > 2) {{ print(\"{text}\" + \"{{times}}\") }}\n", 60)) + "}\n";
        var before = Emit(Describe("one"), Describe("two") + Repeat("again"));
        Assert.Equal(5, before.Count);
        // Only the function itself is compiled again when nothing has a copy of it.
        var large = Emit(Describe("one"), Describe("two") + Repeat("and again"));
        Assert.Single(large.Except(before));
        Assert.Equal(5, large.Count);
        // `main` has a copy of a small one, and the entry has one of `main` with it.
        var small = Emit(Describe("one"), Describe("three") + Repeat("and again"));
        Assert.Equal(3, small.Except(large).Count());
        Assert.Equal(5, small.Count);
        // What nothing uses is in no unit.
        Assert.Equal(small, Emit(Describe("one") + "export function unused(): int => 1\n", Describe("three") + Repeat("and again")));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void ComplexNativeProgramsVerifyOnEveryTarget(string runtimeIdentifier)
    {
        using var temporary = new TemporaryDirectory();
        foreach (var name in new[] { "functions_values", "value_collections", "function_errors", "language_features", "classes", "concurrency", "standard_library", "json_round_trip", "c_interop", "tour" })
        {
            var source = Packages.ReadSource(Path.Combine(AppContext.BaseDirectory, "run", name + ".chi"));
            var unit = new Parser(source).Parse();
            var ir = LlvmBackend.EmitObject(unit, TargetPlatform.Get(runtimeIdentifier), Path.Combine(temporary.Path, name + ".o"), TestSupport.Release);
            Assert.Contains("chi.main.main", ir);
            if (!TestSupport.Release)
            {
                // Debug builds describe variables, so debuggers can show them; LLVM verifies the metadata.
                Assert.Contains("!DILocation(line:", ir);
                Assert.Contains("!DILocalVariable(name: \"", ir);
                Assert.Contains("llvm.dbg.declare", ir);
            }
        }
    }

    [Theory]
    [MemberData(nameof(CompileFailCases))]
    public async Task CompileFailuresMatchExactDiagnostics(string directory)
    {
        var result = await TestSupport.Cli(["check", "main.chi"], directory);
        var exitCode = TestSupport.ReadOptional(Path.Combine(directory, "exitcode")).Trim();
        Assert.Equal(exitCode.Length == 0 ? 1 : int.Parse(exitCode, System.Globalization.CultureInfo.InvariantCulture), result.ExitCode);
        Assert.Equal("", result.Output);
        Assert.Equal(TestSupport.ReadOptional(Path.Combine(directory, "diagnostics.txt")), result.Error);
    }

    [Fact]
    public async Task PrintedLinesReachAPipeWhileTheProgramRuns()
    {
        // The program keeps running without ever waiting, so only flushing each line gets it out (21.1).
        using var temporary = new TemporaryDirectory();
        var source = Path.Combine(temporary.Path, "main.chi");
        await File.WriteAllTextAsync(source, "import std.time\n\nfunction main()\n{\n    print(\"ready\")\n    var start := time.now()\n" +
            "    while (time.now().since(start).milliseconds < 30_000)\n    { }\n}\n");
        var executable = Path.Combine(temporary.Path, OperatingSystem.IsWindows() ? "program.exe" : "program");
        var build = await TestSupport.Cli(["build", source, "-o", executable, .. TestSupport.BuildOptions]);
        Assert.True(build.ExitCode == 0, build.Error);
        using var process = Process.Start(new ProcessStartInfo(executable) { RedirectStandardOutput = true, UseShellExecute = false })!;
        try
        {
            var line = process.StandardOutput.ReadLineAsync();
            Assert.Same(line, await Task.WhenAny(line, Task.Delay(TimeSpan.FromSeconds(15))));
            Assert.Equal("ready", await line);
        }
        finally
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
    }

    [Fact]
    public async Task DebugBuildsReportTheCyclesThatLeak()
    {
        // A parent and child that hold each other, an object that holds itself, and a label that
        // only the cycle keeps alive (18.5). Destructors print, to show the report runs none.
        const string Leaking = "class Label\n{\n    text: string\n\n    destructor()\n    {\n        print(\"label freed\")\n    }\n}\n\n" +
            "class Node\n{\n    mut children: Node[] = []\n    mut parent: Node? = null\n    mut label: Label? = null\n\n" +
            "    destructor()\n    {\n        print(\"node freed\")\n    }\n}\n\nclass Loop\n{\n    mut me: Loop? = null\n}\n\n" +
            "function main()\n{\n    var parent := Node()\n    var child := Node()\n    child.parent = parent\n    parent.children.push(child)\n" +
            "    parent.label = Label(text: \"kept\")\n    var loop := Loop()\n    loop.me = loop\n    print(\"done\")\n}\n";
        using var temporary = new TemporaryDirectory();
        await File.WriteAllTextAsync(Path.Combine(temporary.Path, "main.chi"), Leaking);
        var output = Path.Combine(temporary.Path, OperatingSystem.IsWindows() ? "program.exe" : "program");
        var leaking = await TestSupport.Cli(["run", "main.chi", "-o", output], temporary.Path);
        Assert.Equal("done\n", leaking.Output);
        Assert.Matches(@"^leak report: \d+ objects were never freed, because of reference cycles:\n", leaking.Error);
        Assert.Contains("  Node created at main.chi:30:19 in main\n    .children holds Node created at main.chi:31:18 in main\n    .parent holds the first Node\n", leaking.Error);
        Assert.Contains("  Loop created at main.chi:35:17 in main\n    .me holds itself\n", leaking.Error);
        Assert.Contains("  kept alive by them: Label created at main.chi:34:20 in main\n", leaking.Error);
        Assert.Contains("help: objects that hold each other are never freed; make one reference in each cycle `weak`", leaking.Error);

        // With weak references back, everything is freed and there's nothing to report; release
        // builds never report.
        await File.WriteAllTextAsync(Path.Combine(temporary.Path, "main.chi"),
            Leaking.Replace("    mut parent:", "    weak mut parent:", StringComparison.Ordinal).Replace("    mut me:", "    weak mut me:", StringComparison.Ordinal));
        var fixedRun = await TestSupport.Cli(["run", "main.chi", "-o", output], temporary.Path);
        Assert.Equal(0, fixedRun.ExitCode);
        Assert.Equal("", fixedRun.Error);
        Assert.Equal(["done", "label freed", "node freed", "node freed"], fixedRun.Output.TrimEnd('\n').Split('\n').Order().ToArray());
        await File.WriteAllTextAsync(Path.Combine(temporary.Path, "main.chi"), Leaking);
        var release = await TestSupport.Cli(["run", "main.chi", "--release", "-o", output], temporary.Path);
        Assert.DoesNotContain("leak report", release.Error, StringComparison.Ordinal);
    }

    // A float converts to an integer type only when its whole part, toward zero, fits (6.5).
    // tests/run/float_to_integer.chi converts the values just inside each limit; these are the
    // first ones outside, which trap.
    [Theory]
    [InlineData("f64", "2147483648.0", "i32")]
    [InlineData("f64", "-2147483649.0", "i32")]
    [InlineData("f32", "2147483648.0", "i32")]
    [InlineData("f32", "-2147483904.0", "i32")]
    [InlineData("f64", "9223372036854775808.0", "i64")]
    [InlineData("f64", "-9223372036854777856.0", "i64")]
    [InlineData("f32", "-9223373136366403584.0", "i64")]
    [InlineData("f64", "18446744073709551616.0", "u64")]
    [InlineData("f64", "256.0", "u8")]
    [InlineData("f64", "-1.0", "u8")]
    [InlineData("f64", "0.0 / 0.0", "int")]
    [InlineData("f32", "-1.0 / 0.0", "i32")]
    [InlineData("f32", "0.0 / 0.0", "i64")]
    [InlineData("f64", "-1.0 / 0.0", "i64")]
    [InlineData("f64", "4294967296.0", "u32")]
    [InlineData("f32", "-129.0", "i8")]
    // Integers convert to an integer type only when it has them. tests/run/integer_narrowing.chi
    // converts the ones at each limit.
    [InlineData("i64", "2147483648", "i32")]
    [InlineData("i64", "-2147483649", "i32")]
    [InlineData("i16", "-129", "i8")]
    [InlineData("i32", "256", "u8")]
    [InlineData("i32", "-1", "u8")]
    [InlineData("i32", "-1", "u64")]
    [InlineData("u64", "9223372036854775808", "i64")]
    [InlineData("u32", "65536", "u16")]
    [InlineData("u8", "128", "i8")]
    public async Task NumbersOutsideAnIntegerTypeTrap(string from, string value, string to)
    {
        using var temporary = new TemporaryDirectory();
        var sourcePath = Path.Combine(temporary.Path, "main.chi");
        await File.WriteAllTextAsync(sourcePath, $"function convert(value: {from}): {to} => value as {to}\n\n" +
            $"function main()\n{{\n    var value: {from} = {value}\n    print(convert(value))\n}}\n");
        var result = await TestSupport.Cli(["run", sourcePath, "-o", Path.Combine(temporary.Path, "program.exe"), .. TestSupport.BuildOptions]);
        Assert.Equal(70, result.ExitCode);
        Assert.Equal("", result.Output);
        Assert.Equal("trap: numeric conversion out of range\n", result.Error);
    }

    // Release builds check a grid loop's indexes, and the sums that work them out, once before it
    // runs, so the loop runs without checks and LLVM vectorizes it as it does the same loop in C
    // (NativeEmitter.Loops.cs).
    [Fact]
    public void GridLoopsVectorizeOnceTheirIndexesAreCheckedBeforehand()
    {
        using var temporary = new TemporaryDirectory();
        const string blur = "function blur(source: f32[], mut target: f32[], width: int, height: int)\n{\n" +
            "    for (row in 1..<height - 1)\n    {\n        var above := (row - 1) * width\n        var here := row * width\n        var below := (row + 1) * width\n" +
            "        for (column in 1..<width - 1)\n        {\n" +
            "            target[here + column] = (source[above + column] + source[below + column] + source[here + column - 1] + source[here + column + 1]) * 0.25\n" +
            "        }\n    }\n}\n\nfunction main()\n{\n    mut var grid: f32[] = [0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0]\n" +
            "    blur([1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0], mut grid, 3, 3)\n    print(grid)\n}\n";
        var unit = new Parser(new SourceText("main.chi", blur)).Parse();
        var ir = LlvmBackend.EmitObject(unit, TargetPlatform.Host, Path.Combine(temporary.Path, "main.o"), release: true);
        var start = ir.IndexOf("@chi.main.blur(", StringComparison.Ordinal);
        Assert.True(start >= 0, "no blur function in the IR");
        Assert.Contains("fadd <4 x float>", ir[start..ir.IndexOf("\n}\n", start, StringComparison.Ordinal)]);
    }

    // A call of a function that can't throw is just the call: no check for an error after it, and no
    // reference to count for the function, which is a constant (NativeEmitter.Errors.cs). A switch
    // over integers is one LLVM switch, whichever way its arms list them.
    [Fact]
    public void CallsAndIntegerSwitchesCompileToWhatTheyNeed()
    {
        using var temporary = new TemporaryDirectory();
        // Functions that call themselves twice aren't inlined, so their calls stay in the IR.
        const string source = """
            enum Broken impl Error
            {
                Because

                message: string => "broken"
            }

            function safe(n: int): int => n < 2 ? n : safe(n - 1) &+ safe(n - 2)
            function risky(n: int): int
            {
                if (n == 1000) { throw Broken.Because }
                return n < 2 ? n : risky(n - 1) &+ risky(n - 2)
            }
            function pick(n: int): int
            {
                switch (n)
                {
                    1 => print("one")
                    2 or 3 or 9 => return pick(n - 1) &+ pick(n - 2)
                    4 => print("four")
                    5 or 6 => print("five")
                    7 => print("seven")
                    _ => print("other")
                }
                return n
            }

            mut var slots: int[] = [0, 0]
            function store(n: int): int
            {
                slots[n & 1] = n < 2 ? n : store(n - 1) &+ store(n - 2)
                return n
            }

            function main()
            {
                print(safe(5) + risky(6) + pick(3) + store(4))
            }
            """;
        var unit = new Parser(new SourceText("main.chi", source.ReplaceLineEndings("\n"))).Parse();
        var ir = LlvmBackend.EmitObject(unit, TargetPlatform.Host, Path.Combine(temporary.Path, "main.o"), release: true);
        string Body(string name)
        {
            var start = ir.IndexOf($"@chi.main.{name}(", StringComparison.Ordinal);
            while (start >= 0 && !ir[(ir.LastIndexOf('\n', start) + 1)..start].StartsWith("define ", StringComparison.Ordinal))
            { start = ir.IndexOf($"@chi.main.{name}(", start + 1, StringComparison.Ordinal); }
            Assert.True(start >= 0, $"no {name} function in the IR");
            return ir[start..ir.IndexOf("\n}\n", start, StringComparison.Ordinal)];
        }
        Assert.Contains("call", Body("safe"));
        Assert.DoesNotContain("load ptr, ptr %error", Body("safe"));
        Assert.DoesNotContain("chi_release", Body("safe"));
        Assert.Contains("load ptr, ptr %error", Body("risky"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Body("pick"), "switch i64 %"));
        // Nothing runs between finding an element and storing into it, so its list isn't held.
        Assert.DoesNotContain("chi_release", Body("store"));
    }

    // A square root of an f32, worked out as a float and converted back, fits an f32 without a
    // check, so LLVM computes it as an f32 (NativeEmitter.Expressions.cs). A root of a float that
    // may be out of an f32's range keeps its check.
    [Fact]
    public void SquareRootsOfSinglesAreComputedAsSingles()
    {
        using var temporary = new TemporaryDirectory();
        const string source = "import std.math\n\nfunction length(x: f32, y: f32): f32 => math.sqrt((x * x + y * y) as float) as f32\n\n" +
            "function root(x: float): f32 => math.sqrt(x) as f32\n\nfunction main()\n{\n    print(\"{length(3.0, 4.0)} {root(16.0)}\")\n}\n";
        var unit = new Parser(new SourceText("main.chi", source)).Parse();
        var ir = LlvmBackend.EmitObject(unit, TargetPlatform.Host, Path.Combine(temporary.Path, "main.o"), release: true);
        string Body(string name)
        {
            var start = ir.IndexOf($"@chi.main.{name}(", StringComparison.Ordinal);
            Assert.True(start >= 0, $"no {name} function in the IR");
            return ir[start..ir.IndexOf("\n}\n", start, StringComparison.Ordinal)];
        }
        Assert.Contains("@llvm.sqrt.f32(", Body("length"));
        Assert.DoesNotContain("double", Body("length"));
        Assert.DoesNotContain("chi_trap", Body("length"));
        Assert.Contains("@llvm.sqrt.f64(", Body("root"));
        Assert.Contains("chi_trap", Body("root"));
    }

    // On x86-64, LLVM packs the x and y here into one vector, then takes their comparisons with 0.0
    // out of it a bit at a time and branches on them. chi undoes that packing (LlvmBackend.cs), but
    // not the packing of floats two at a time in `scale`, which fills whole registers.
    [Fact]
    public void PairsOfSinglesArentPackedOnlyToBePickedApart()
    {
        using var temporary = new TemporaryDirectory();
        const string source = """
            function move(mut x: f32[], mut y: f32[], mut vx: f32[], mut vy: f32[], cell: i32[], push: f32[], dt: f32)
            {
                for (i in 0..<cell.length)
                {
                    var force := push[cell[i] as int]
                    var speedX := ((vx[i] + force * dt) * 0.5).max(-60.0).min(60.0)
                    var speedY := ((vy[i] + force * dt) * 0.5).max(-60.0).min(60.0)
                    mut var newX := x[i] + speedX * dt
                    mut var newY := y[i] + speedY * dt
                    mut var keptX := speedX
                    mut var keptY := speedY
                    if (newX < 0.0)
                    {
                        newX = 0.0
                        keptX = 0.0
                    }
                    if (newY < 0.0)
                    {
                        newY = 0.0
                        keptY = 0.0
                    }
                    x[i] = newX
                    y[i] = newY
                    vx[i] = keptX
                    vy[i] = keptY
                }
            }

            function scale(mut values: float[], by: float)
            {
                for (i in 0..<values.length) { values[i] = values[i] * by }
            }

            function main()
            {
                mut var x: f32[] = [1.0, 2.0]
                mut var y: f32[] = [3.0, 4.0]
                mut var vx: f32[] = [-8.0, 1.0]
                mut var vy: f32[] = [2.0, -20.0]
                move(mut x, mut y, mut vx, mut vy, [1, 0], [0.0, 2.0], 1.0)
                mut var values := [1.0, 2.0, 3.0]
                scale(mut values, 2.0)
                print("{x} {y} {vx} {vy} {values}")
            }
            """;
        var unit = new Parser(new SourceText("main.chi", source.ReplaceLineEndings("\n"))).Parse();
        var ir = LlvmBackend.EmitObject(unit, TargetPlatform.Get("linux-x64"), Path.Combine(temporary.Path, "main.o"), release: true);
        Assert.Contains("@chi.main.move(", ir);
        Assert.DoesNotContain("<2 x i1>", ir);
        Assert.Contains("fmul <2 x double>", ir);
    }

    // x86-64's own conversion says when a float doesn't fit an integer type, which takes one
    // comparison to check. Other processors' don't, so there the float is checked first.
    [Theory]
    [InlineData("linux-x64", "@llvm.x86.sse.cvttss2si64(", "fcmp")]
    [InlineData("linux-arm64", "fcmp", "@llvm.x86.")]
    [InlineData("wasi-wasm", "fcmp", "@llvm.x86.")]
    public void FloatToIntegerChecksUseWhatTheProcessorOffers(string runtimeIdentifier, string expected, string unexpected)
    {
        using var temporary = new TemporaryDirectory();
        const string source = "function whole(value: f32): i32 => value as i32\n\nfunction main()\n{\n    print(whole(2.5))\n}\n";
        var unit = new Parser(new SourceText("main.chi", source)).Parse();
        string ir;
        try { ir = LlvmBackend.EmitObject(unit, TargetPlatform.Get(runtimeIdentifier), Path.Combine(temporary.Path, "main.o"), release: true); }
        catch (InvalidOperationException error) when (error.Message.Contains("built without that target", StringComparison.Ordinal)) { return; }
        var start = ir.IndexOf("@chi.main.whole(", StringComparison.Ordinal);
        Assert.True(start >= 0, "no whole function in the IR");
        var body = ir[start..ir.IndexOf("\n}\n", start, StringComparison.Ordinal)];
        Assert.Contains(expected, body);
        Assert.DoesNotContain(unexpected, body);
    }

    // `as` on a list checks every element, as it checks one number.
    [Fact]
    public async Task ListConversionsTrapOnAnElementThatDoesntFit()
    {
        using var temporary = new TemporaryDirectory();
        var sourcePath = Path.Combine(temporary.Path, "main.chi");
        await File.WriteAllTextAsync(sourcePath, "function main()\n{\n    var values := [1, 200, 300]\n    print(values as u8[])\n}\n");
        var result = await TestSupport.Cli(["run", sourcePath, "-o", Path.Combine(temporary.Path, "program.exe"), .. TestSupport.BuildOptions]);
        Assert.Equal(70, result.ExitCode);
        Assert.Equal("", result.Output);
        Assert.Equal("trap: numeric conversion out of range\n", result.Error);
    }

    [Fact]
    public async Task EmbeddedNulSurvivesNativeCodeGeneration()
    {
        using var temporary = new TemporaryDirectory();
        var sourcePath = Path.Combine(temporary.Path, "main.chi");
        await File.WriteAllTextAsync(sourcePath, "function main()\n{\nprint(\"a\\0b\")\n}");
        var result = await TestSupport.Cli(["run", sourcePath, "-o", Path.Combine(temporary.Path, "program.exe"), .. TestSupport.BuildOptions]);
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal("a\0b\n", result.Output);
    }

    [Fact]
    public async Task RejectsUtf8Bom()
    {
        using var temporary = new TemporaryDirectory();
        var sourcePath = Path.Combine(temporary.Path, "main.chi");
        await File.WriteAllBytesAsync(sourcePath, [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes("function main()\n{}")]);
        var result = await TestSupport.Cli(["check", sourcePath]);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("byte-order mark", result.Error);
    }

    [Fact]
    public async Task RefusesToOverwriteTheSourceFile()
    {
        using var temporary = new TemporaryDirectory();
        var sourcePath = Path.Combine(temporary.Path, "main.chi");
        const string source = "function main()\n{}";
        await File.WriteAllTextAsync(sourcePath, source);
        var result = await TestSupport.Cli(["build", sourcePath, "--emit-object", "-o", sourcePath]);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(source, await File.ReadAllTextAsync(sourcePath));
    }
}
