using System.Buffers.Binary;
using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

// `chi build --target` links with a target kit (scripts/build-target-kit.*). scripts/build.ps1
// builds this machine's kit into build/targets and points CHIMERA_TARGETS at it; kits built on
// other machines may be there too, and are linked but not run.
public sealed class TargetKitTests
{
    private static string Kits => Environment.GetEnvironmentVariable("CHIMERA_TARGETS") is { Length: > 0 } kits ? kits :
        throw new InvalidOperationException("CHIMERA_TARGETS isn't set; scripts/build.ps1 builds this machine's target kit and sets it");
    private static bool HostHasKits => TargetPlatform.Host.ObjectFormat != "Mach-O";
    private static string Executable(TargetPlatform target, string directory, string name) =>
        Path.Combine(directory, name + target.ObjectFormat switch { "COFF" => ".exe", "Wasm" => ".wasm", _ => "" });

    // Programs that touch threads, processes, sockets, TLS, number formatting and the C library,
    // each run and compared with its golden output.
    [Theory]
    [InlineData("hello")]
    [InlineData("tour")]
    [InlineData("concurrency")]
    [InlineData("child_processes")]
    [InlineData("sockets")]
    [InlineData("value_collections")]
    [InlineData("index_trap")]
    [InlineData("c_library")]
    [InlineData("https_server")]
    [InlineData("sqlite_database")]
    public async Task ProgramsLinkedWithThisMachinesKitRun(string name)
    {
        if (!HostHasKits) { return; }
        using var temporary = new TemporaryDirectory();
        var executable = Executable(TargetPlatform.Host, temporary.Path, name);
        var source = Path.Combine(AppContext.BaseDirectory, "run", name + ".chi");
        var build = await TestSupport.Cli(["build", source, "--target", TargetPlatform.Host.RuntimeIdentifier, "-o", executable, .. TestSupport.BuildOptions],
            environment: new Dictionary<string, string> { ["CHIMERA_TARGETS"] = Kits });
        Assert.True(build.ExitCode == 0, build.Error);
        var result = await TestSupport.Run(executable, [], temporary.Path);
        var prefix = Path.ChangeExtension(source, null);
        var exitCodeText = TestSupport.ReadOptional(prefix + ".exitcode");
        Assert.Equal(exitCodeText.Length == 0 ? 0 : int.Parse(exitCodeText, System.Globalization.CultureInfo.InvariantCulture), result.ExitCode);
        Assert.Equal(TestSupport.ReadOptional(prefix + ".stdout"), result.Output);
        Assert.Equal(TestSupport.ReadOptional(prefix + ".stderr"), result.Error);
    }

    // Every kit present links an executable of its target's format and processor.
    [Fact]
    public async Task EveryKitLinksAnExecutableForItsTarget()
    {
        if (!HostHasKits) { return; }
        var kits = TargetPlatform.Supported.Where(target => File.Exists(Path.Combine(Kits, target.RuntimeIdentifier, "kit.txt"))).ToArray();
        Assert.Contains(TargetPlatform.Host, kits);
        using var temporary = new TemporaryDirectory();
        foreach (var target in kits)
        {
            var executable = Executable(target, temporary.Path, "hello-" + target.RuntimeIdentifier);
            var build = await TestSupport.Cli(["build", Path.Combine(AppContext.BaseDirectory, "run", "hello.chi"), "--target", target.RuntimeIdentifier, "-o", executable],
                environment: new Dictionary<string, string> { ["CHIMERA_TARGETS"] = Kits });
            Assert.True(build.ExitCode == 0, $"{target.RuntimeIdentifier}: {build.Error}");
            var bytes = File.ReadAllBytes(executable);
            if (target.ObjectFormat == "Wasm")
            {
                Assert.Equal("\0asm\u0001\0\0\0"u8.ToArray(), bytes[..8]);
            }
            else if (target.ObjectFormat == "ELF")
            {
                Assert.Equal(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1 }, bytes[..6]);
                Assert.Equal(3, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(16))); // a position-independent executable
                Assert.Equal(target.Machine, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(18)));
            }
            else
            {
                Assert.Equal((byte)'M', bytes[0]);
                Assert.Equal((byte)'Z', bytes[1]);
                var header = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0x3C));
                Assert.Equal("PE\0\0"u8.ToArray(), bytes[header..(header + 4)]);
                Assert.Equal(target.Machine, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(header + 4)));
            }
        }
    }

    // WebAssembly programs, run with Node's WASI where Node and the wasi-wasm kit are present: files,
    // JSON and SQLite work, tasks take turns on one thread, and traps end the program as elsewhere.
    [Theory]
    [InlineData("hello")]
    [InlineData("tour")]
    [InlineData("concurrency")]
    [InlineData("standard_library")]
    [InlineData("value_collections")]
    [InlineData("index_trap")]
    [InlineData("json_round_trip")]
    [InlineData("sqlite_database")]
    // WebAssembly checks that every indirect call has its function's exact signature, which other
    // processors don't, so these cover calls through interfaces, closures and stored functions.
    [InlineData("language_features")]
    [InlineData("functions_values")]
    [InlineData("function_value_errors")]
    [InlineData("errors_through_calls")]
    [InlineData("changing_places")]
    [InlineData("held_places")]
    [InlineData("held_place_trap")]
    // Its pointers are 32 bits.
    [InlineData("nullable_pointers")]
    public async Task WebAssemblyProgramsRunWithNode(string name)
    {
        var node = TestSupport.FindOnPath("node");
        var hasKit = File.Exists(Path.Combine(Kits, "wasi-wasm", "kit.txt"));
        if (!HostHasKits || node == null || !hasKit)
        {
            // CI sets this, so that programs it didn't run can't pass for programs that work.
            Assert.False(Environment.GetEnvironmentVariable("CHIMERA_REQUIRE_WASI") == "1",
                $"WebAssembly programs can't run here: {(!HostHasKits ? "this system has no kits" : node == null ? "node isn't on PATH" : $"{Kits} has no wasi-wasm kit")}");
            return;
        }
        using var temporary = new TemporaryDirectory();
        var module = Path.Combine(temporary.Path, name + ".wasm");
        var source = Path.Combine(AppContext.BaseDirectory, "run", name + ".chi");
        var build = await TestSupport.Cli(["build", source, "--target", "wasi-wasm", "-o", module, .. TestSupport.BuildOptions],
            environment: new Dictionary<string, string> { ["CHIMERA_TARGETS"] = Kits });
        Assert.True(build.ExitCode == 0, build.Error);
        var runner = Path.Combine(temporary.Path, "run-wasi.mjs");
        File.WriteAllText(runner, """
            import { readFile } from 'node:fs/promises';
            import { WASI } from 'node:wasi';
            const [file, ...args] = process.argv.slice(2);
            const wasi = new WASI({ version: 'preview1', args: [file, ...args], env: process.env, preopens: { '.': process.cwd() }, returnOnExit: true });
            const instance = await WebAssembly.instantiate(await WebAssembly.compile(await readFile(file)), wasi.getImportObject());
            process.exitCode = wasi.start(instance);
            """);
        var result = await TestSupport.Run(node, ["--no-warnings", runner, module], temporary.Path);
        var prefix = Path.ChangeExtension(source, null);
        var exitCodeText = TestSupport.ReadOptional(prefix + ".exitcode");
        Assert.Equal(exitCodeText.Length == 0 ? 0 : int.Parse(exitCodeText, System.Globalization.CultureInfo.InvariantCulture), result.ExitCode);
        Assert.Equal(TestSupport.ReadOptional(prefix + ".stdout"), result.Output);
        Assert.Equal(TestSupport.ReadOptional(prefix + ".stderr"), result.Error);
    }

    [Fact]
    public async Task AMissingKitIsExplained()
    {
        using var temporary = new TemporaryDirectory();
        var result = await TestSupport.Cli(["build", Path.Combine(AppContext.BaseDirectory, "run", "hello.chi"), "--target", "linux-arm64", "-o", Path.Combine(temporary.Path, "hello")],
            environment: new Dictionary<string, string> { ["CHIMERA_TARGETS"] = temporary.Path });
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("chi has no kit for linux-arm64", result.Error);
        Assert.Contains("scripts/build-target-kit.sh", result.Error);
    }

    // A kit holds the runtime the compiler generates code for; one from other sources is refused.
    [Fact]
    public async Task AKitWithAnotherRuntimeIsRefused()
    {
        if (!HostHasKits) { return; }
        using var temporary = new TemporaryDirectory();
        var rid = TargetPlatform.Host.RuntimeIdentifier;
        var kit = Directory.CreateDirectory(Path.Combine(temporary.Path, "kits", rid)).FullName;
        foreach (var file in Directory.GetFiles(Path.Combine(Kits, rid))) { File.Copy(file, Path.Combine(kit, Path.GetFileName(file))); }
        var description = File.ReadAllLines(Path.Combine(kit, "kit.txt")).Select(line => line.StartsWith("runtime ", StringComparison.Ordinal) ? "runtime 0123456789abcdef" : line);
        File.WriteAllLines(Path.Combine(kit, "kit.txt"), description);
        var result = await TestSupport.Cli(["build", Path.Combine(AppContext.BaseDirectory, "run", "hello.chi"), "--target", rid, "-o", Executable(TargetPlatform.Host, temporary.Path, "hello")],
            environment: new Dictionary<string, string> { ["CHIMERA_TARGETS"] = Path.Combine(temporary.Path, "kits") });
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("holds an older or newer runtime than this chi's", result.Error);
    }

    [Fact]
    public async Task MacTargetsBuildObjectsOnly()
    {
        using var temporary = new TemporaryDirectory();
        var source = Path.Combine(AppContext.BaseDirectory, "run", "hello.chi");
        var link = await TestSupport.Cli(["build", source, "--target", "osx-arm64", "-o", Path.Combine(temporary.Path, "hello")]);
        Assert.Equal(1, link.ExitCode);
        Assert.Contains("chi can't link for osx-arm64 yet; build an object with --emit-object", link.Error);
        var emit = await TestSupport.Cli(["build", source, "--target", "osx-arm64", "--emit-object", "-o", Path.Combine(temporary.Path, "hello.o")]);
        Assert.True(emit.ExitCode == 0, emit.Error);
    }

    [Fact]
    public async Task OnlyBuildTakesATarget()
    {
        var result = await TestSupport.Cli(["run", Path.Combine(AppContext.BaseDirectory, "run", "hello.chi"), "--target", "linux-x64"]);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--emit-object and --target are build options", result.Error);
    }
}
