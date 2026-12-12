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
