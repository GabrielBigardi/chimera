using System.Diagnostics;
using System.Text;

namespace Chimera.Tests;

internal sealed class TemporaryDirectory : IDisposable
{
    private readonly string root = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "chimera-tests"));
    public string Path { get; }

    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(root, Guid.NewGuid().ToString("N") + " with spaces");
        Directory.CreateDirectory(Path);
    }

    public void Dispose()
    {
        var resolved = System.IO.Path.GetFullPath(Path);
        if (!resolved.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("test directory escaped its temporary root");
        }
        // Git marks its object files read-only, which Windows won't delete.
        foreach (var file in Directory.EnumerateFiles(resolved, "*", SearchOption.AllDirectories)) { File.SetAttributes(file, FileAttributes.Normal); }
        // Windows also refuses while something has a file open, such as a virus scanner looking at a
        // program that was just built. That passes, so try for five seconds before failing.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(resolved, recursive: true);
                return;
            }
            catch (Exception error) when (attempt < 50 && OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }
}

internal static class TestSupport
{
    public static bool Release => Environment.GetEnvironmentVariable("CHIMERA_TEST_CONFIGURATION") == "Release";
    public static string[] BuildOptions => Release ? ["--release"] : [];

    // `input` is what the program reads; without it, the program has this process's input.
    public static async Task<(int ExitCode, string Output, string Error)> Run(string command, string[] args, string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null, int seconds = 60, string? input = null)
    {
        var start = new ProcessStartInfo(command)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory
        };
        if (input is not null)
        {
            start.RedirectStandardInput = true;
            start.StandardInputEncoding = new UTF8Encoding(false);
        }
        foreach (var arg in args) { start.ArgumentList.Add(arg); }
        start.Environment["CHIMERA_TEST_CHECK_LEAKS"] = "1";
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) { start.Environment[name] = value; }
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"failed to start {command}");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (input is not null)
        {
            // A program that ends without reading its input closes the pipe.
            try
            {
                await process.StandardInput.WriteAsync(input);
                process.StandardInput.Close();
            }
            catch (IOException) { }
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw new TimeoutException($"{command} did not finish within {seconds} seconds");
        }
        return (process.ExitCode, await output, await error);
    }

    public static Task<(int ExitCode, string Output, string Error)> Cli(string[] args, string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null, int seconds = 60, string? input = null) =>
        Run(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            [typeof(Chimera.Cli.Program).Assembly.Location, .. args], workingDirectory, environment, seconds, input);

    public static string Clang => Environment.GetEnvironmentVariable("CHIMERA_CLANG") ?? "clang";

    // llvm-ar next to clang, as `chi build` finds it for library packages.
    public static string Archiver
    {
        get
        {
            if (Environment.GetEnvironmentVariable("CHIMERA_AR") is { } configured) { return configured; }
            var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
            var directory = System.IO.Path.GetDirectoryName(Clang) ?? "";
            var name = System.IO.Path.GetFileNameWithoutExtension(Clang);
            var versioned = System.IO.Path.Combine(directory, "llvm-ar-" + (name.StartsWith("clang-", StringComparison.Ordinal) ? name[6..] : "") + suffix);
            if (name.StartsWith("clang-", StringComparison.Ordinal) && File.Exists(versioned)) { return versioned; }
            var sibling = System.IO.Path.Combine(directory, "llvm-ar" + suffix);
            return File.Exists(sibling) ? sibling : "llvm-ar";
        }
    }

    // Compiles C sources into a static library that `-l<name>` finds in `directory`.
    public static async Task BuildCLibrary(string directory, string name, params string[] sources)
    {
        var windows = OperatingSystem.IsWindows();
        var objects = new List<string>();
        foreach (var source in sources)
        {
            var output = System.IO.Path.Combine(directory, System.IO.Path.GetFileNameWithoutExtension(source) + (windows ? ".obj" : ".o"));
            string[] position = windows ? [] : ["-fPIC"];
            var compile = await Run(Clang, ["-c", "-O1", .. position, System.IO.Path.Combine(directory, source), "-o", output]);
            if (compile.ExitCode != 0) { throw new InvalidOperationException($"clang failed:\n{compile.Error}{compile.Output}"); }
            objects.Add(output);
        }
        var library = System.IO.Path.Combine(directory, windows ? name + ".lib" : "lib" + name + ".a");
        var archive = await Run(Archiver, ["rcs", library, .. objects]);
        if (archive.ExitCode != 0) { throw new InvalidOperationException($"llvm-ar failed:\n{archive.Error}{archive.Output}"); }
    }

    public static void CopyDirectory(string source, string destination)
    {
        foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
        { Directory.CreateDirectory(directory.Replace(source, destination, StringComparison.Ordinal)); }
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        { File.Copy(file, file.Replace(source, destination, StringComparison.Ordinal), overwrite: true); }
    }

    /// The full path of a program found on PATH, or null.
    public static string? FindOnPath(string name)
    {
        var file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory.Trim('"'), file)).FirstOrDefault(File.Exists);
    }

    public static string ReadOptional(string path) => File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal) : "";
}
