using System.Runtime.InteropServices;

namespace Chimera.Compiler;

public sealed record TargetPlatform(string RuntimeIdentifier, string Triple, string ObjectFormat, uint Machine)
{
    // The name chimera.toml uses for the target's operating system, as in [native.linux].
    public string System => ObjectFormat switch { "COFF" => "windows", "Mach-O" => "macos", "Wasm" => "wasi", _ => "linux" };

    // How many bytes a pointer takes: 4 in 32-bit WebAssembly, 8 everywhere else.
    public int PointerBytes => ObjectFormat == "Wasm" ? 4 : 8;

    public bool IsX64 => Triple.StartsWith("x86_64-", StringComparison.Ordinal);

    public static IReadOnlyList<TargetPlatform> Supported { get; } =
    [
        new("win-x64", "x86_64-pc-windows-msvc", "COFF", 0x8664),
        new("win-arm64", "aarch64-pc-windows-msvc", "COFF", 0xAA64),
        new("linux-x64", "x86_64-unknown-linux-gnu", "ELF", 62),
        new("linux-arm64", "aarch64-unknown-linux-gnu", "ELF", 183),
        new("osx-x64", "x86_64-apple-darwin", "Mach-O", 0x01000007),
        new("osx-arm64", "arm64-apple-darwin", "Mach-O", 0x0100000C),
        // WebAssembly for WASI 0.1 (wasip1): runs in wasmtime, Node or a browser with a WASI shim.
        new("wasi-wasm", "wasm32-unknown-wasi", "Wasm", 0)
    ];

    public static TargetPlatform Get(string runtimeIdentifier) =>
        Supported.SingleOrDefault(target => target.RuntimeIdentifier == runtimeIdentifier) ??
        throw new ArgumentException($"unsupported target `{runtimeIdentifier}`; use " +
            string.Join(", ", Supported.Select(target => target.RuntimeIdentifier)));

    public static TargetPlatform Host
    {
        get
        {
            var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsLinux() ? "linux" :
                OperatingSystem.IsMacOS() ? "osx" : throw new PlatformNotSupportedException("unsupported operating system");
            var arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                _ => throw new PlatformNotSupportedException("Chimera requires an x64 or ARM64 process")
            };
            return Get($"{os}-{arch}");
        }
    }
}
