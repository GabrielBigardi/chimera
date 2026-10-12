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
        Directory.Delete(resolved, recursive: true);
    }
}

internal static class TestSupport
{
    public static bool Release => Environment.GetEnvironmentVariable("CHIMERA_TEST_CONFIGURATION") == "Release";
    public static string[] BuildOptions => Release ? ["--release"] : [];

    public static async Task<(int ExitCode, string Output, string Error)> Run(string command, string[] args, string? workingDirectory = null)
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
        foreach (var arg in args) { start.ArgumentList.Add(arg); }
        start.Environment["CHIMERA_TEST_CHECK_LEAKS"] = "1";
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"failed to start {command}");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw new TimeoutException($"{command} did not finish within 60 seconds");
        }
        return (process.ExitCode, await output, await error);
    }

    public static Task<(int ExitCode, string Output, string Error)> Cli(string[] args, string? workingDirectory = null) =>
        Run(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            [typeof(Chimera.Cli.Program).Assembly.Location, .. args], workingDirectory);

    public static string ReadOptional(string path) => File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal) : "";
}
