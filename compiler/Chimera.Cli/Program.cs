using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Chimera.Compiler;

namespace Chimera.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        SourceText? source = null;
        try
        {
            if (args.Length == 0 || args[0] is "--help" or "-h")
            {
                Console.WriteLine("Chimera M0\nusage: chi <check|build|run> <file.chi> [-o path] [--release]\n" +
                    "       chi build <file.chi> --emit-object [--target RID]\n" +
                    "       chi --version\n" +
                    "Set CHIMERA_LLVM_LIBRARY, CHIMERA_CLANG and CHIMERA_RUNTIME_LIBRARY for your toolchain.");
                return 0;
            }
            if (args[0] == "--version")
            {
                Console.WriteLine($"chi 0.1.0 (M0, {TargetPlatform.Host.RuntimeIdentifier}, LLVM {LlvmBackend.Version})");
                return 0;
            }
            if (args[0] is not ("check" or "build" or "run") || args.Length < 2)
            {
                throw new ArgumentException("use `chi check`, `chi build` or `chi run` followed by a .chi file");
            }
            var sourcePath = args[1];
            if (!string.Equals(Path.GetExtension(sourcePath), ".chi", StringComparison.Ordinal))
            {
                throw new ArgumentException("Chimera source files must use the .chi extension");
            }
            var outputPath = "";
            var target = TargetPlatform.Host;
            var release = false;
            var emitObject = false;
            for (var i = 2; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--release": release = true; break;
                    case "--emit-object": emitObject = true; break;
                    case "-o" when i + 1 < args.Length: outputPath = args[++i]; break;
                    case "--target" when i + 1 < args.Length: target = TargetPlatform.Get(args[++i]); break;
                    default: throw new ArgumentException($"unknown or incomplete option `{args[i]}`");
                }
            }
            if (args[0] != "build" && (emitObject || target != TargetPlatform.Host))
            {
                throw new ArgumentException("--emit-object and --target are build options");
            }
            if (target != TargetPlatform.Host && !emitObject)
            {
                throw new ArgumentException("cross-target builds currently require --emit-object; link and run on the target's native runner");
            }
            var bytes = await File.ReadAllBytesAsync(sourcePath);
            if (bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            {
                throw new ArgumentException("Chimera source files must be UTF-8 without a byte-order mark");
            }
            source = new(sourcePath, new UTF8Encoding(false, true).GetString(bytes));
            var unit = new Parser(source).Parse();
            if (args[0] == "check")
            {
                return 0;
            }
            if (outputPath.Length == 0)
            {
                outputPath = Path.Combine("build", Path.GetFileNameWithoutExtension(sourcePath) +
                    (emitObject ? (OperatingSystem.IsWindows() ? ".obj" : ".o") : OperatingSystem.IsWindows() ? ".exe" : ""));
            }
            outputPath = Path.GetFullPath(outputPath);
            if (string.Equals(outputPath, Path.GetFullPath(sourcePath), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                throw new ArgumentException("the output path must differ from the source file");
            }
            if (emitObject)
            {
                LlvmBackend.EmitObject(unit, target, outputPath, release);
                return 0;
            }
            var clang = Environment.GetEnvironmentVariable("CHIMERA_CLANG") ?? "clang";
            var libraryName = OperatingSystem.IsWindows() ? "chimera_runtime.lib" : "libchimera_runtime.a";
            var runtime = Environment.GetEnvironmentVariable("CHIMERA_RUNTIME_LIBRARY") ?? Path.Combine(AppContext.BaseDirectory, libraryName);
            if (!File.Exists(runtime))
            {
                throw new FileNotFoundException("the C runtime library was not found; build it with CMake and set CHIMERA_RUNTIME_LIBRARY", runtime);
            }
            var objectPath = Path.Combine(Path.GetDirectoryName(outputPath)!, $".chi-{Guid.NewGuid():N}" +
                (OperatingSystem.IsWindows() ? ".obj" : ".o"));
            try
            {
                LlvmBackend.EmitObject(unit, target, objectPath, release);
                string[] platformOptions = OperatingSystem.IsWindows() ?
                    ["-fuse-ld=lld", "-Xlinker", "/subsystem:console"] : [];
                var linkResult = await RunProcess(clang,
                    [$"--target={target.Triple}", .. platformOptions, objectPath, Path.GetFullPath(runtime), "-o", outputPath], capture: true);
                if (linkResult.ExitCode != 0)
                {
                    throw new InvalidOperationException($"clang failed to link the program:\n{linkResult.Error}{linkResult.Output}");
                }
            }
            finally
            {
                if (File.Exists(objectPath)) { File.Delete(objectPath); }
            }
            return args[0] == "run" ? (await RunProcess(outputPath, [], capture: false)).ExitCode : 0;
        }
        catch (CompilationException error)
        {
            Console.Error.Write(error.Diagnostic.Format(source!));
            return 1;
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or Win32Exception or DecoderFallbackException)
        {
            Console.Error.WriteLine($"chi: {error.Message}");
            return 1;
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunProcess(string command, string[] arguments, bool capture)
    {
        var start = new ProcessStartInfo(command)
        {
            UseShellExecute = false,
            RedirectStandardOutput = capture,
            RedirectStandardError = capture
        };
        foreach (var argument in arguments) { start.ArgumentList.Add(argument); }
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"could not start {command}");
        var output = capture ? process.StandardOutput.ReadToEndAsync() : Task.FromResult("");
        var error = capture ? process.StandardError.ReadToEndAsync() : Task.FromResult("");
        await process.WaitForExitAsync();
        return (process.ExitCode, await output, await error);
    }
}
