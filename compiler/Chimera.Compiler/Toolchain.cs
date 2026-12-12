using System.Text.Json;

namespace Chimera.Compiler;

// Where `chi` finds clang (to link programs), LLVM's C library (to generate code), llvm-ar and the
// Chimera runtime. Each is looked for in order: its CHIMERA_* environment variable, the
// `toolchain.json` that scripts/install.ps1 writes next to chi, files next to chi, and the usual
// LLVM 20 install locations and PATH. LLVM's C library also comes with chi itself, from the
// libLLVM package, as a last resort; linking only needs clang as a driver, so any clang will do on
// Linux and macOS.
public static class Toolchain
{
    public const string Version = "0.4.0";

    private sealed record Installed(string? Clang, string? Llvm);
    private static readonly Lazy<Installed> Recorded = new(() =>
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "toolchain.json");
            if (!File.Exists(path)) { return new(null, null); }
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            string? Read(string name) => document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            return new(Read("clang"), Read("llvm"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(null, null); }
    });

    private static string Executable(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;
    private static string? Variable(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
    private static string? Existing(string? path) => path is not null && File.Exists(path) ? Path.GetFullPath(path) : null;

    public static string RuntimeLibraryName => OperatingSystem.IsWindows() ? "chimera_runtime.lib" : "libchimera_runtime.a";

    // Clang's usual homes, newest LLVM 20 first.
    private static IEnumerable<string> KnownClangs()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramW6432") }.OfType<string>().Distinct())
            { yield return Path.Combine(root, "LLVM", "bin", "clang.exe"); }
            yield break;
        }
        if (OperatingSystem.IsMacOS())
        {
            foreach (var prefix in new[] { "/opt/homebrew/opt/llvm@20", "/usr/local/opt/llvm@20", "/opt/homebrew/opt/llvm", "/usr/local/opt/llvm" })
            { yield return Path.Combine(prefix, "bin", "clang"); }
            yield break;
        }
        yield return "/usr/lib/llvm-20/bin/clang";
        yield return "/usr/bin/clang-20";
    }

    private static string? OnPath(params string[] names)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(directory.Trim('"'), Executable(name));
                if (File.Exists(candidate)) { return candidate; }
            }
        }
        return null;
    }

    public static (string Path, string Source) FindClang() =>
        Variable("CHIMERA_CLANG") is { } configured ? (configured, "CHIMERA_CLANG") :
        Existing(Recorded.Value.Clang) is { } recorded ? (recorded, "toolchain.json") :
        Existing(Path.Combine(AppContext.BaseDirectory, Executable("clang"))) is { } beside ? (beside, "next to chi") :
        KnownClangs().Select(Existing).FirstOrDefault(found => found is not null) is { } known ? (known, "a standard LLVM location") :
        OnPath("clang-20", "clang") is { } path ? (path, "PATH") : ("clang", "not found");

    public static string Clang => FindClang().Path;

    // llvm-ar next to clang, with clang's version suffix when it has one.
    public static (string Path, string Source) FindArchiver()
    {
        if (Variable("CHIMERA_AR") is { } configured) { return (configured, "CHIMERA_AR"); }
        var clang = Clang;
        var directory = Path.GetDirectoryName(clang) ?? "";
        var name = Path.GetFileNameWithoutExtension(clang);
        if (name.StartsWith("clang-", StringComparison.Ordinal) && Existing(Path.Combine(directory, Executable("llvm-ar-" + name[6..]))) is { } versioned) { return (versioned, "next to clang"); }
        if (Existing(Path.Combine(directory, Executable("llvm-ar"))) is { } sibling) { return (sibling, "next to clang"); }
        if (OnPath("llvm-ar-20", "llvm-ar") is { } path) { return (path, "PATH"); }
        // The system's ar writes the same archives on Linux and macOS.
        return !OperatingSystem.IsWindows() && OnPath("ar") is { } system ? (system, "PATH") : ("llvm-ar", "not found");
    }
    public static string Archiver => FindArchiver().Path;

    // Full paths to try for LLVM's shared C library, in order; system search by name comes after.
    public static IEnumerable<(string Path, string Source)> LlvmLibraries()
    {
        if (Variable("CHIMERA_LLVM_LIBRARY") is { } configured) { yield return (Path.GetFullPath(configured), "CHIMERA_LLVM_LIBRARY"); }
        if (Recorded.Value.Llvm is { } recorded) { yield return (recorded, "toolchain.json"); }
        foreach (var name in LlvmLibraryNames) { yield return (Path.Combine(AppContext.BaseDirectory, name), "next to chi"); }
        var clang = Clang;
        if (Path.IsPathRooted(clang))
        {
            var bin = Path.GetDirectoryName(clang)!;
            var directory = OperatingSystem.IsWindows() ? bin : Path.Combine(bin, "..", "lib");
            foreach (var name in LlvmLibraryNames) { yield return (Path.GetFullPath(Path.Combine(directory, name)), "next to clang"); }
        }
    }

    // An LLVM install's name first, then the name of the copy published with chi.
    public static string[] LlvmLibraryNames => OperatingSystem.IsWindows() ? ["LLVM-C.dll", "libLLVM.dll"] :
        OperatingSystem.IsMacOS() ? ["libLLVM.dylib"] : ["libLLVM.so.20.1", "libLLVM.so.20", "libLLVM-20.so", "libLLVM.so"];

    public static (string Path, string Source) FindRuntimeLibrary() =>
        Variable("CHIMERA_RUNTIME_LIBRARY") is { } configured ? (Path.GetFullPath(configured), "CHIMERA_RUNTIME_LIBRARY") :
        (Path.Combine(AppContext.BaseDirectory, RuntimeLibraryName), "next to chi");
}
