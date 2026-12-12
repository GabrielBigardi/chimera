using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Tomlyn;
using Tomlyn.Model;

namespace Chimera.Compiler;

// Git dependencies (22.3): `name = { git = "url", tag = "v1.0.0" }`, or `branch` or `rev`, or
// none for the repository's default branch. The application's chimera.lock records the commit
// each one resolved to, so later builds use the same code until `chi update`. Checkouts are
// kept by commit in ~/.chimera/packages (or $CHIMERA_PACKAGES) and fetched with the git program.
public static partial class Packages
{
    private sealed record GitSource(string Url, string Kind, string? Name)
    {
        // How chimera.lock names the requested version: "tag:v1.0.0", "branch:main", "rev:abc", "default".
        public string Reference => Name is null ? Kind : $"{Kind}:{Name}";
        public string Describe => Name is null ? $"{Url} (default branch)" : $"{Url} ({Kind} {Name})";
    }

    private sealed class LockFile(string path, Dictionary<(string Url, string Reference), string> commits)
    {
        public string Path { get; } = path;
        public Dictionary<(string Url, string Reference), string> Commits { get; } = commits;
        public Dictionary<(string Url, string Reference), string> Used { get; } = [];
    }

    private const string LockHeader =
        "# chimera.lock: the commit each git dependency resolved to. chi writes this file; commit it so\n" +
        "# every build uses the same code, and run `chi update` to move to newer commits.\n\n";

    private static GitSource ParseGitSource(string alias, TomlTable dependency, string manifest)
    {
        if (dependency["git"] is not string url || url.Length == 0 || url.StartsWith('-'))
        { throw new ArgumentException($"{manifest}: dependency {alias} needs a git URL"); }
        var references = new[] { "tag", "branch", "rev" }.Where(dependency.ContainsKey).ToArray();
        if (references.Length > 1) { throw new ArgumentException($"{manifest}: dependency {alias} can name only one of tag, branch and rev"); }
        if (dependency.Keys.Any(key => key is not ("git" or "tag" or "branch" or "rev")))
        { throw new ArgumentException($"{manifest}: dependency {alias} has an unknown key; use git with tag, branch or rev"); }
        if (references.Length == 0) { return new(url, "default", null); }
        if (dependency[references[0]] is not string name || name.Length == 0 || name.StartsWith('-') || name.Any(char.IsWhiteSpace))
        { throw new ArgumentException($"{manifest}: dependency {alias} needs a {references[0]} name"); }
        return new(url, references[0], name);
    }

    private static LockFile ReadLock(string directory)
    {
        var path = System.IO.Path.Combine(directory, "chimera.lock");
        var commits = new Dictionary<(string, string), string>();
        if (!File.Exists(path)) { return new(path, commits); }
        var syntax = Toml.Parse(File.ReadAllText(path, Utf8), path);
        if (syntax.HasErrors) { throw new ArgumentException($"{path}: invalid lock file; delete it and build again to recreate it"); }
        if (syntax.ToModel().TryGetValue("git", out var value) && value is TomlTableArray entries)
        {
            foreach (var entry in entries)
            {
                if (entry.TryGetValue("url", out var url) && url is string link && entry.TryGetValue("reference", out var reference) && reference is string name &&
                    entry.TryGetValue("commit", out var commit) && commit is string hash && IsCommit(hash))
                { commits[(link, name)] = hash; }
            }
        }
        return new(path, commits);
    }

    // Writes the commits this build used, when they differ from the file's.
    private static void WriteLock(LockFile lockFile)
    {
        var same = lockFile.Used.Count == lockFile.Commits.Count &&
            lockFile.Used.All(pair => lockFile.Commits.TryGetValue(pair.Key, out var commit) && commit == pair.Value);
        if (same && (lockFile.Used.Count == 0 || File.Exists(lockFile.Path))) { return; }
        if (lockFile.Used.Count == 0 && !File.Exists(lockFile.Path)) { return; }
        var entries = new TomlTableArray();
        foreach (var ((url, reference), commit) in lockFile.Used.OrderBy(pair => pair.Key.Url, StringComparer.Ordinal).ThenBy(pair => pair.Key.Reference, StringComparer.Ordinal))
        {
            entries.Add(new TomlTable { ["url"] = url, ["reference"] = reference, ["commit"] = commit });
        }
        var model = new TomlTable();
        if (entries.Count > 0) { model["git"] = entries; }
        File.WriteAllText(lockFile.Path, LockHeader + Toml.FromModel(model), Utf8);
    }

    private static bool IsCommit(string text) => text.Length is 40 or 64 && text.All(char.IsAsciiHexDigitLower);

    private static string PackageCache() =>
        Environment.GetEnvironmentVariable("CHIMERA_PACKAGES") is { Length: > 0 } configured ? configured :
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".chimera", "packages");

    // A readable folder name for a repository, made unique by a hash of its full URL.
    private static string RepositoryFolder(string url)
    {
        var trimmed = url.TrimEnd('/');
        if (trimmed.EndsWith(".git", StringComparison.Ordinal)) { trimmed = trimmed[..^4]; }
        var name = new string(trimmed.Split('/', '\\', ':').LastOrDefault(part => part.Length > 0)?.Select(character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' ? character : '_').ToArray() ?? []);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..12];
        return (name.Length == 0 ? "repository" : name) + "-" + hash;
    }

    // The directory holding a git dependency's files at the commit the lock file names, or for a
    // new or updated dependency, at the commit its reference names now.
    private static string ResolveGit(string alias, GitSource source, LockFile lockFile, bool fetch, bool update)
    {
        var folder = System.IO.Path.Combine(PackageCache(), RepositoryFolder(source.Url));
        var key = (source.Url, source.Reference);
        string? commit = null;
        if (lockFile.Used.TryGetValue(key, out var used)) { commit = used; }
        else if (!update && lockFile.Commits.TryGetValue(key, out var locked)) { commit = locked; }
        if (commit is not null && System.IO.Directory.Exists(System.IO.Path.Combine(folder, commit)))
        {
            lockFile.Used[key] = commit;
            return System.IO.Path.Combine(folder, commit);
        }
        if (!fetch)
        {
            throw new ArgumentException($"dependency {alias} from {source.Describe} hasn't been fetched yet; run `chi build` to fetch it");
        }
        var directory = Fetch(source, commit, folder);
        lockFile.Used[key] = System.IO.Path.GetFileName(directory);
        return directory;
    }

    private static string Fetch(GitSource source, string? commit, string folder)
    {
        System.IO.Directory.CreateDirectory(folder);
        var temporary = System.IO.Path.Combine(folder, "fetching-" + Guid.NewGuid().ToString("N"));
        try
        {
            Git(null, "clone", "--quiet", "--no-checkout", "--", source.Url, temporary);
            var target = commit ?? source.Kind switch
            {
                "tag" => "refs/tags/" + source.Name,
                "branch" => "refs/remotes/origin/" + source.Name,
                "rev" => source.Name!,
                _ => "HEAD"
            };
            string resolved;
            try { resolved = Git(temporary, "rev-parse", "--verify", "--quiet", target + "^{commit}"); }
            catch (ArgumentException)
            {
                throw new ArgumentException(commit is null ? $"{source.Describe}: no such {source.Kind}" :
                    $"{source.Describe}: the locked commit {commit} is gone; run `chi update`");
            }
            Git(temporary, "-c", "advice.detachedHead=false", "checkout", "--quiet", "--detach", resolved);
            DeleteDirectory(System.IO.Path.Combine(temporary, ".git"));
            var final = System.IO.Path.Combine(folder, resolved);
            if (System.IO.Directory.Exists(final)) { DeleteDirectory(temporary); }
            else { System.IO.Directory.Move(temporary, final); }
            if (!File.Exists(System.IO.Path.Combine(final, "chimera.toml")))
            { throw new ArgumentException($"{source.Describe} has no chimera.toml at its root, so it isn't a Chimera package"); }
            return final;
        }
        finally
        {
            if (System.IO.Directory.Exists(temporary)) { DeleteDirectory(temporary); }
        }
    }

    private static string Git(string? directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (directory is not null) { start.WorkingDirectory = directory; }
        // Files arrive exactly as committed, whatever the user's line ending settings.
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("core.autocrlf=false");
        foreach (var argument in arguments) { start.ArgumentList.Add(argument); }
        // A missing credential fails instead of waiting for someone to type it.
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        Process process;
        try { process = Process.Start(start) ?? throw new IOException("git didn't start"); }
        catch (Win32Exception) { throw new ArgumentException("git dependencies need the git program; install git and put it on PATH"); }
        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                var message = error.Result.Trim();
                throw new ArgumentException($"git {arguments[0]} failed" + (message.Length == 0 ? "" : ": " + message));
            }
            return output.Result.Trim();
        }
    }

    // Git marks its object files read-only, which Windows won't delete.
    private static void DeleteDirectory(string directory)
    {
        if (!System.IO.Directory.Exists(directory)) { return; }
        foreach (var file in System.IO.Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        { File.SetAttributes(file, FileAttributes.Normal); }
        System.IO.Directory.Delete(directory, recursive: true);
    }
}
