using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Chimera.Compiler;

namespace Chimera.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.Out.NewLine = "\n";
        Console.Error.NewLine = "\n";
        try
        {
            if (args.Length == 0 || args[0] is "--help" or "-h")
            {
                Console.WriteLine("usage: chi <check|build|run|test> [file.chi|package] [--release]\n" +
                    "       chi build [source] [-o path] [--target RID] [--emit-object]\n" +
                    "         (--target linux-x64|linux-arm64|win-x64|win-arm64 builds for another system,\n" +
                    "          wasi-wasm for WebAssembly; osx-x64|osx-arm64 with --emit-object only)\n" +
                    "       chi run [source] [-o path] [-- arguments...]\n" +
                    "       chi test [source] [--filter text] [--timeout seconds]\n" +
                    "       chi fmt [file.chi|package] [--check]\n" +
                    "       chi doc [package] [-o directory]\n" +
                    "       chi doc --std [-o directory]   (the standard library's reference)\n" +
                    "       chi lsp   (a language server on standard input and output)\n" +
                    "       chi doctor   (shows where chi finds clang, LLVM and the runtime)\n" +
                    "       chi new <name>\n" +
                    "       chi add <alias> --path <local-package>\n" +
                    "       chi add <alias> --git <url> [--tag|--branch|--rev <name>]\n" +
                    "       chi update   (moves git dependencies to their newest commits in chimera.lock)\n" +
                    "       chi --version\n" +
                    "With no source argument, commands use the nearest chimera.toml.\n" +
                    "Set CHIMERA_LLVM_LIBRARY, CHIMERA_CLANG and CHIMERA_RUNTIME_LIBRARY for your toolchain.");
                return 0;
            }
            if (args[0] == "doctor") { return Doctor(); }
            if (args[0] == "--version")
            {
                Console.WriteLine($"chi {Toolchain.Version} ({TargetPlatform.Host.RuntimeIdentifier}, LLVM {LlvmBackend.Version})");
                return 0;
            }
            if (args[0] == "new")
            {
                if (args.Length != 2) { throw new ArgumentException("usage: chi new <name>"); }
                Console.WriteLine($"Created {Packages.Create(args[1])}");
                return 0;
            }
            if (args[0] == "fmt") { return FormatSources(args[1..]); }
            if (args[0] == "lsp")
            {
                if (args.Length != 1) { throw new ArgumentException("usage: chi lsp"); }
                return await LanguageServer.Run(Console.OpenStandardInput(), Console.OpenStandardOutput());
            }
            if (args[0] == "doc") { return Document(args[1..]); }
            if (args[0] == "add")
            {
                const string usage = "usage: chi add <alias> --path <local-package>, or chi add <alias> --git <url> [--tag|--branch|--rev <name>]";
                if (args.Length == 4 && args[2] == "--path") { Packages.Add(args[1], args[3]); }
                else if (args.Length is 4 or 6 && args[2] == "--git")
                {
                    if (args.Length == 6 && args[4] is not ("--tag" or "--branch" or "--rev")) { throw new ArgumentException(usage); }
                    Packages.AddGit(args[1], args[3], args.Length == 6 ? args[4][2..] : null, args.Length == 6 ? args[5] : null);
                }
                else { throw new ArgumentException(usage); }
                Console.WriteLine($"Added {args[1]}");
                return 0;
            }
            if (args[0] == "update")
            {
                if (args.Length != 1) { throw new ArgumentException("usage: chi update"); }
                Packages.Update();
                Console.WriteLine("Updated chimera.lock");
                return 0;
            }
            var command = args[0];
            if (command is not ("check" or "build" or "run" or "test")) { throw new ArgumentException($"unknown command {command}; use chi --help"); }
            string? sourcePath = null;
            var outputPath = "";
            TargetPlatform? target = null;
            var release = false;
            var emitObject = false;
            var filter = "";
            var timeout = 60.0;
            string[] arguments = [];
            for (var index = 1; index < args.Length; index++)
            {
                string Next()
                {
                    if (index + 1 == args.Length) { throw new ArgumentException($"incomplete option {args[index]}"); }
                    return args[++index];
                }
                switch (args[index])
                {
                    case "--release": release = true; break;
                    case "--emit-object": emitObject = true; break;
                    case "-o": outputPath = Next(); break;
                    case "--target": target = TargetPlatform.Get(Next()); break;
                    case "--filter" when command == "test": filter = Next(); break;
                    case "--timeout" when command == "test":
                        if (!double.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out timeout) || !double.IsFinite(timeout) || timeout <= 0 || timeout > 86400)
                        { throw new ArgumentException("--timeout must be a number of seconds between 0 and 86400"); }
                        break;
                    case "--" when command == "run": arguments = args[(index + 1)..]; index = args.Length; break;
                    default:
                        if (args[index].StartsWith('-') || sourcePath is not null) { throw new ArgumentException($"unknown option or extra source {args[index]}"); }
                        sourcePath = args[index];
                        break;
                }
            }
            if (command != "build" && (emitObject || target is not null))
            { throw new ArgumentException("--emit-object and --target are build options"); }
            if (command is "check" or "test" && outputPath.Length != 0) { throw new ArgumentException("-o is a build or run option"); }
            var input = Packages.Load(sourcePath, system: target?.System);
            var platform = target ?? TargetPlatform.Host;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string OutputPath(bool library)
            {
                if (outputPath.Length > 0) { return Path.GetFullPath(outputPath); }
                var windows = platform.ObjectFormat == "COFF";
                var program = windows ? ".exe" : platform.ObjectFormat == "Wasm" ? ".wasm" : "";
                var extension = emitObject ? windows ? ".obj" : ".o" : library ? windows ? ".lib" : ".a" : program;
                // Builds for a target go in a folder of their own, so they don't replace the native build.
                var folder = target is null || emitObject ? "build" : Path.Combine("build", target.RuntimeIdentifier);
                return Path.GetFullPath(Path.Combine(folder, (library && !emitObject && !windows ? "lib" : "") + input.Name + extension));
            }
            // A build with nothing new since the last one ends here.
            var key = command is "build" or "run" && !emitObject && Environment.GetEnvironmentVariable("CHIMERA_DUMP_IR") != "1" ? BuildRecord.KeyOf(input, platform, release, target is not null) : null;
            foreach (var library in key is null ? [] : command == "run" ? new[] { false } : [false, true])
            {
                if (BuildRecord.Last(OutputPath(library), release, key!) is not { } last) { continue; }
                foreach (var warning in last.Warnings) { Console.Error.Write(warning); }
                return command == "run" ? (await RunProcess(OutputPath(false), arguments, capture: false)).ExitCode : 0;
            }
            // `check` checks the tests too, as `test` and the editor do; only building leaves them out.
            var unit = input.Bind(requireMain: command == "run", includeTests: command is "test" or "check", target: target);
            foreach (var diagnostic in unit.Diagnostics) { Console.Error.Write(diagnostic.Diagnostic.Format(diagnostic.Source)); }
            if (command == "check") { return 0; }
            if (command == "test") { return await RunTests(input, unit, filter, release, TimeSpan.FromSeconds(timeout)); }
            outputPath = OutputPath(unit.Main is null);
            if (input.Modules.Any(module => string.Equals(outputPath, Path.GetFullPath(module.Source.Path), comparison)) ||
                input.ManifestPath is not null && string.Equals(outputPath, input.ManifestPath, comparison))
            { throw new ArgumentException("the output path must differ from source files and the manifest"); }
            if (emitObject) { LlvmBackend.EmitObject(unit, platform, outputPath, release); return 0; }
            var link = await BuildNative(unit, input.Native, outputPath, release, unit.Main is null, kit: target);
            if (key is not null) { BuildRecord.Save(outputPath, release, new(key, unit.Diagnostics.Select(found => found.Diagnostic.Format(found.Source)).ToArray(), link.Command, link.Arguments)); }
            return command == "run" ? (await RunProcess(outputPath, arguments, capture: false)).ExitCode : 0;
        }
        catch (CompilationException error)
        {
            if (error.Errors.Count == 0) { Console.Error.Write(error.Diagnostic.Format(new SourceText("<source>", ""))); }
            foreach (var found in error.Errors) { Console.Error.Write(found.Diagnostic.Format(found.Source)); }
            return 1;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or Win32Exception or DecoderFallbackException)
        {
            Console.Error.WriteLine($"chi: {error.Message}");
            return 1;
        }
    }

    // `chi doctor` shows where each part of the toolchain comes from, and whether it works.
    private static int Doctor()
    {
        var healthy = true;
        void Line(string part, string path, string source, bool found, string note = "")
        {
            healthy &= found;
            Console.WriteLine($"{(found ? "ok     " : "missing")} {part,-8} {path} ({source}){note}");
        }
        Console.WriteLine($"chi {Toolchain.Version} for {TargetPlatform.Host.RuntimeIdentifier}, in {AppContext.BaseDirectory}");
        var (clang, clangSource) = Toolchain.FindClang();
        Line("clang", clang, clangSource, clangSource != "not found");
        if (OperatingSystem.IsWindows() && clangSource != "not found")
        {
            // Linking needs MSVC's C runtime and the Windows SDK's import libraries, which clang finds in Visual Studio.
            var directories = LinkerDirectories(clang);
            var crt = directories.FirstOrDefault(directory => File.Exists(Path.Combine(directory, "libcmt.lib")));
            var sdk = directories.Any(directory => File.Exists(Path.Combine(directory, "kernel32.lib")));
            Line("msvc", crt ?? "Microsoft's C runtime and the Windows SDK", crt is not null && sdk ? "found by clang" : "not found by clang", crt is not null && sdk,
                crt is not null && sdk ? "" : "\n        install Visual Studio Build Tools with the C++ workload:\n" +
                "        winget install Microsoft.VisualStudio.2022.BuildTools --override \"--quiet --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended\"");
        }
        var (archiver, archiverSource) = Toolchain.FindArchiver();
        Line("llvm-ar", archiver, archiverSource, archiverSource != "not found");
        try
        {
            var version = LlvmBackend.Version;
            Line("LLVM", LlvmBackend.LoadedFrom ?? "", "loaded", true, $", version {version}");
        }
        catch (Exception error) when (error is DllNotFoundException or InvalidOperationException or BadImageFormatException)
        { Line("LLVM", "", error.Message, false); }
        var (runtime, runtimeSource) = Toolchain.FindRuntimeLibrary();
        Line("runtime", runtime, runtimeSource, File.Exists(runtime));
        // Building for other targets (`--target`) needs lld and the target's kit; neither is a problem when missing.
        var (lld, _, lldSource) = Toolchain.FindLld("link");
        Console.WriteLine(lldSource == "not found" ? "-       lld      not found, so chi build --target can't link" : $"ok      lld      {lld} ({lldSource})");
        var kits = TargetPlatform.Supported.Where(target => File.Exists(Path.Combine(Toolchain.FindTargetKit(target).Path, "kit.txt")))
            .Select(target => target.RuntimeIdentifier).ToArray();
        var kitFolder = Path.GetDirectoryName(Toolchain.FindTargetKit(TargetPlatform.Host).Path)!;
        Console.WriteLine(kits.Length == 0 ? $"-       targets  no kits in {kitFolder}, so chi build --target can't link" : $"ok      targets  {string.Join(", ", kits)} (kits in {kitFolder})");
        return healthy ? 0 : 1;
    }

    // `chi fmt` rewrites files in the canonical style; `--check` only reports files that would change.
    private static int FormatSources(string[] args)
    {
        var check = args.Contains("--check");
        var targets = args.Where(argument => argument != "--check").ToArray();
        if (targets.Length > 1 || targets.Any(argument => argument.StartsWith('-'))) { throw new ArgumentException("usage: chi fmt [file.chi|package] [--check]"); }
        IEnumerable<string> files;
        if (targets.Length == 1 && File.Exists(targets[0])) { files = [Path.GetFullPath(targets[0])]; }
        else
        {
            var manifest = Packages.FindManifest(Path.GetFullPath(targets.Length == 1 ? targets[0] : Environment.CurrentDirectory)) ??
                throw new FileNotFoundException("no chimera.toml was found; pass a .chi file or a package directory");
            files = Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(manifest)!, "src"), "*.chi", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        }
        var changed = 0;
        foreach (var file in files)
        {
            var original = Packages.ReadSource(file).Text;
            var formatted = Formatter.Format(file, original);
            if (formatted == File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal)) { continue; }
            changed++;
            if (check) { Console.WriteLine($"would reformat {Path.GetRelativePath(Environment.CurrentDirectory, file)}"); }
            else
            {
                File.WriteAllText(file, formatted, new UTF8Encoding(false));
                Console.WriteLine($"formatted {Path.GetRelativePath(Environment.CurrentDirectory, file)}");
            }
        }
        return check && changed > 0 ? 1 : 0;
    }

    // `chi doc` writes Markdown documentation for the package's exported declarations.
    private static int Document(string[] args)
    {
        string? output = null;
        string? source = null;
        var standard = false;
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == "-o" && index + 1 < args.Length) { output = args[++index]; }
            else if (args[index] == "--std") { standard = true; }
            else if (!args[index].StartsWith('-') && source is null) { source = args[index]; }
            else { throw new ArgumentException("usage: chi doc [package] [-o directory], or chi doc --std [-o directory]"); }
        }
        if (standard && source is not null) { throw new ArgumentException("chi doc --std documents the standard library, not a package"); }
        var input = standard ? null : Packages.Load(source);
        var directory = Path.GetFullPath(output ?? (input is null ? Path.Combine("build", "std-doc") : Path.Combine(input.Directory, "build", "doc")));
        foreach (var (name, text) in input is null ? Documentation.GenerateStandardLibrary() : Documentation.Generate(input))
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, name);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            Console.WriteLine($"wrote {Path.GetRelativePath(Environment.CurrentDirectory, path)}");
        }
        return 0;
    }

    // Builds an executable or a static library, with the native toolchain or, for `--target`, with
    // the target's kit (`kit`). The objects it links are kept in `cache` (by default .chi-cache
    // beside the output), so the next build compiles only the modules that changed.
    private static async Task<LinkStamp> BuildNative(CompilationUnit unit, NativeOptions native, string outputPath, bool release, bool library = false,
        IReadOnlyList<FunctionSymbol>? tests = null, TargetPlatform? kit = null, string? cache = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var platform = kit ?? TargetPlatform.Host;
        cache ??= BuildRecord.Cache(outputPath, release);
        var objects = LlvmBackend.EmitObjects(unit, platform, cache, release, tests);
        var stamp = Path.Combine(cache, "link.txt");
        var clang = Toolchain.Clang;
        if (library)
        {
            var ar = Toolchain.Archiver;
            var archiving = new LinkStamp(stamp, outputPath, ar, objects);
            if (archiving.Current) { return archiving; }
            // A new archive avoids retaining members from a previous build.
            var archive = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var result = await RunProcess(ar, ["rcs", archive, .. objects], capture: true);
                if (result.ExitCode != 0) { throw new InvalidOperationException($"llvm-ar failed:\n{result.Error}{result.Output}"); }
                File.Move(archive, outputPath, overwrite: true);
            }
            finally { if (File.Exists(archive)) { File.Delete(archive); } }
            archiving.Save();
            return archiving;
        }
        if (kit is not null) { return await LinkWithKit(kit, objects, outputPath, native, release, stamp); }
        var runtime = Toolchain.FindRuntimeLibrary().Path;
        if (!File.Exists(runtime)) { throw new FileNotFoundException("the C runtime library was not found; install chi with scripts/install.ps1, or build the runtime with CMake and set CHIMERA_RUNTIME_LIBRARY", runtime); }
        // A Windows program with no console still starts at `main`.
        string[] subsystem = native.Subsystem == "windows" ? ["-Xlinker", "/subsystem:windows", "-Xlinker", "/entry:mainCRTStartup"] : ["-Xlinker", "/subsystem:console"];
        // The runtime uses the static C runtime; with the DLL one, its default library is replaced.
        string[] cRuntime = native.DynamicCRuntime ? ["-fms-runtime-lib=dll", "-Xlinker", "/nodefaultlib:libcmt"] : [];
        // std.http loads libcurl with dlopen on Linux and macOS.
        string[] platformOptions = OperatingSystem.IsWindows() ? ["-fuse-ld=lld", .. subsystem, .. cRuntime, "-Xlinker", "shell32.lib"] :
            OperatingSystem.IsLinux() ? ["-lm", "-pthread", "-ldl"] : ["-lm", "-pthread"];
        if (!release && OperatingSystem.IsWindows()) { platformOptions = [.. platformOptions, "-Xlinker", "/debug"]; }
        // As on Windows, a program finds the shared libraries that it brings next to itself.
        if (!OperatingSystem.IsWindows() && native.LibraryPaths.Count > 0) { platformOptions = [.. platformOptions, "-Wl,-rpath," + (OperatingSystem.IsLinux() ? "$ORIGIN" : "@executable_path")]; }
        var nativeOptions = new List<string>();
        foreach (var directory in native.LibraryPaths)
        {
            if (!Directory.Exists(directory)) { throw new DirectoryNotFoundException($"the library path {directory} from chimera.toml doesn't exist"); }
            nativeOptions.Add("-L" + directory);
        }
        nativeOptions.AddRange(native.Libraries.Select(name => "-l" + name));
        foreach (var framework in native.Frameworks) { nativeOptions.AddRange(["-framework", framework]); }
        string[] command = [$"--target={TargetPlatform.Host.Triple}", .. objects, Path.GetFullPath(runtime), .. nativeOptions, .. platformOptions, "-o", outputPath];
        var linking = new LinkStamp(stamp, outputPath, clang, command);
        if (linking.Current) { return linking; }
        var link = await RunProcess(clang, command, capture: true);
        linking.Save(link.ExitCode == 0);
        if (link.ExitCode != 0)
        {
            var hint = OperatingSystem.IsWindows() && !native.DynamicCRuntime && link.Error.Contains("__declspec(dllimport)", StringComparison.Ordinal)
                ? "\nhelp: a library was built for the DLL C runtime (MSVC's /MD); add c-runtime = \"dynamic\" under [native.windows] in chimera.toml" :
                OperatingSystem.IsWindows() && MissingWindowsLibraries(link.Error)
                ? "\nhelp: linking needs Microsoft's C runtime and the Windows SDK, from Visual Studio or its Build Tools with the C++ workload:\n" +
                  "  winget install Microsoft.VisualStudio.2022.BuildTools --override \"--quiet --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended\"" : "";
            throw new InvalidOperationException($"clang failed to link the program:\n{link.Error}{link.Output}{hint}");
        }
        return linking;
    }

    // Links a program for `--target` with LLVM's linker and the target's kit: the Chimera runtime
    // built for the target, its entry point, and stand-ins for the system libraries programs call
    // (scripts/build-target-kit.*). Nothing of the target's own C library or SDK is needed, so it
    // works the same on every machine.
    private static async Task<LinkStamp> LinkWithKit(TargetPlatform target, IReadOnlyList<string> objects, string outputPath, NativeOptions native, bool release, string stamp)
    {
        var rid = target.RuntimeIdentifier;
        if (target.ObjectFormat == "Mach-O")
        { throw new InvalidOperationException($"chi can't link for {rid} yet; build an object with --emit-object and link it on a Mac"); }
        var (kit, source) = Toolchain.FindTargetKit(target);
        var description = Path.Combine(kit, "kit.txt");
        if (!File.Exists(description))
        {
            throw new FileNotFoundException($"chi has no kit for {rid}: {kit} (from {source}) doesn't hold one. Kits come with chi's release packages; " +
                "from source, scripts/build-target-kit.sh builds Linux kits on Linux and scripts/build-target-kit.ps1 builds Windows kits on Windows, " +
                "for targets/ next to chi or a folder named in CHIMERA_TARGETS", description);
        }
        // A kit's runtime must be the one this chi generates code for.
        var lines = File.ReadAllLines(description);
        if (!lines.Contains("runtime " + Toolchain.RuntimeFingerprint))
        {
            var built = lines.FirstOrDefault(line => line.StartsWith("chi ", StringComparison.Ordinal)) ?? "another chi";
            throw new InvalidOperationException(built == "chi " + Toolchain.Version
                ? $"the {rid} kit in {kit} holds an older or newer runtime than this chi's; rebuild the kit from the same sources as chi"
                : $"the {rid} kit in {kit} is for {built}, and this is chi {Toolchain.Version}; use the kit that came with this chi, or rebuild it");
        }
        if (native.Frameworks.Count > 0) { throw new InvalidOperationException("frameworks from chimera.toml are only for macOS"); }
        string Kit(string name) => Path.Combine(kit, name);
        // LLVM's helpers for operations the processor lacks, when the kit has them.
        string[] Builtins(string name) => File.Exists(Kit(name)) ? [Kit(name)] : [];
        string flavor;
        var arguments = new List<string>();
        if (target.ObjectFormat == "Wasm")
        {
            flavor = "wasm";
            // A WASI command: its _start (crt1-command.o) runs main and exits. Tasks run on one
            // stack, so it's as large as a native thread's.
            // The runtime's main is `__main_argc_argv` in WebAssembly, which _start refers to only
            // weakly, so it's named to bring it in from the runtime's archive.
            arguments.AddRange(["-o", outputPath, "-z", "stack-size=8388608", "-u", "__main_argc_argv", Kit("crt1-command.o"), .. objects, Kit("libchimera_runtime.a")]);
            arguments.AddRange(native.LibraryPaths.Select(directory => "-L" + directory));
            arguments.AddRange(native.Libraries.Select(name => "-l" + name));
            arguments.AddRange([Kit("libc.a"), .. Builtins("libclang_rt.builtins.a")]);
            if (release) { arguments.Add("--strip-debug"); }
        }
        else if (target.ObjectFormat == "ELF")
        {
            flavor = "gnu";
            var arm = target.Machine == 183;
            var loader = arm ? "ld-linux-aarch64.so.1" : "ld-linux-x86-64.so.2";
            arguments.AddRange(["--hash-style=gnu", "--build-id", "--eh-frame-hdr", "-z", "relro", "-z", "now", "-pie",
                "-dynamic-linker", arm ? "/lib/" + loader : "/lib64/" + loader, "-o", outputPath, Kit("start.o"), .. objects, Kit("libchimera_runtime.a")]);
            arguments.AddRange(native.LibraryPaths.Select(directory => "-L" + directory));
            arguments.AddRange(native.Libraries.Select(name => "-l" + name));
            if (native.LibraryPaths.Count > 0) { arguments.AddRange(["-rpath", "$ORIGIN"]); }
            arguments.AddRange([.. Builtins("libclang_rt.builtins.a"), "--as-needed", Kit("libm.so.6"), Kit("libc.so.6"), Kit(loader)]);
        }
        else
        {
            flavor = "link";
            // The entry point (start.obj) calls the runtime's main; ucrtbase.dll, which comes with
            // Windows 10 and later, is the C library, and the kit's import libraries name its
            // functions and those of the system DLLs.
            string[] subsystem = native.Subsystem == "windows" ? ["/subsystem:windows"] : ["/subsystem:console"];
            arguments.AddRange(["/nologo", "/out:" + outputPath, "/machine:" + (target.Machine == 0xAA64 ? "arm64" : "x64"), .. subsystem,
                "/entry:mainCRTStartup", "/nodefaultlib", "/libpath:" + Kit("lib"), Kit("start.obj"), .. objects, Kit("chimera_runtime.lib")]);
            arguments.AddRange(native.LibraryPaths.Select(directory => "/libpath:" + directory));
            arguments.AddRange(native.Libraries.Select(name => name.EndsWith(".lib", StringComparison.OrdinalIgnoreCase) ? name : name + ".lib"));
            arguments.AddRange([.. Builtins("clang_rt.builtins.lib"), "ucrtbase.lib", "kernel32.lib", "shell32.lib", "advapi32.lib", "ws2_32.lib", "secur32.lib", "winhttp.lib", "bcrypt.lib",
                "crypt32.lib", "ncrypt.lib"]);
            if (!release) { arguments.Add("/debug"); }
        }
        foreach (var directory in native.LibraryPaths.Where(directory => !Directory.Exists(directory)))
        { throw new DirectoryNotFoundException($"the library path {directory} from chimera.toml doesn't exist"); }
        var (path, flavorArguments, found) = Toolchain.FindLld(flavor);
        if (found == "not found")
        {
            throw new FileNotFoundException($"lld, LLVM's linker, wasn't found next to clang or on PATH; it comes with chi on Windows, " +
                $"and in the lld-{LlvmBackend.RequiredMajorVersion} package on Linux (sudo apt install lld-{LlvmBackend.RequiredMajorVersion}) or the lld formula on macOS");
        }
        string[] command = [.. flavorArguments, .. arguments];
        var linking = new LinkStamp(stamp, outputPath, path, command);
        if (linking.Current) { return linking; }
        var link = await RunProcess(path, command, capture: true);
        linking.Save(link.ExitCode == 0);
        if (link.ExitCode != 0) { throw new InvalidOperationException($"lld failed to link the program for {rid}:\n{link.Error}{link.Output}"); }
        return linking;
    }

    // What a build was made from and how it was linked. When a later one has the same key and the files
    // are still as this build left them, checking and compiling everything again would only make the same
    // program. It shows the same warnings.
    private sealed record BuildRecord(string Key, string[] Warnings, string Command, IReadOnlyList<string> Arguments)
    {
        public static string Cache(string output, bool release) => Path.Combine(Path.GetDirectoryName(output)!, ".chi-cache", Path.GetFileName(output) + (release ? ".release" : ".debug"));

        // Everything that decides what a build makes, besides the files it links: this compiler, LLVM, the
        // modules with their places, which messages show, and the options and tools.
        public static string KeyOf(PackageInput input, TargetPlatform platform, bool release, bool kit)
        {
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            // Each part comes after its length, so that no two lists are written the same way.
            void Add(string part)
            {
                var bytes = Encoding.UTF8.GetBytes(part);
                hash.AppendData(BitConverter.GetBytes(bytes.Length));
                hash.AppendData(bytes);
            }
            foreach (var assembly in new[] { typeof(Program).Assembly, typeof(Packages).Assembly })
            {
                Add(assembly.ManifestModule.ModuleVersionId.ToString());
                if (assembly.Location.Length > 0) { Add($"{new FileInfo(assembly.Location).Length} {File.GetLastWriteTimeUtc(assembly.Location).Ticks}"); }
            }
            foreach (var part in new[] { LlvmBackend.Version, LlvmBackend.LoadedFrom ?? "", platform.RuntimeIdentifier, $"{release} {kit}", Toolchain.Clang, Toolchain.Archiver,
                Toolchain.FindRuntimeLibrary().Path, kit ? Toolchain.FindTargetKit(platform).Path : "" }) { Add(part); }
            var native = input.Native;
            Add($"{native.Subsystem} {native.DynamicCRuntime} {native.Libraries.Count} {native.LibraryPaths.Count} {native.Frameworks.Count}");
            foreach (var part in native.Libraries.Concat(native.LibraryPaths).Concat(native.Frameworks)) { Add(part); }
            foreach (var module in input.Modules)
            {
                foreach (var part in new[] { module.Key, module.Name, $"{module.EntryPackage}", module.Source.Path, module.Source.Text }) { Add(part); }
                foreach (var import in module.Imports) { Add(import.ResolvedModule ?? import.Module); }
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }

        // The last build of `output`, if it's still what one with this key would make.
        public static BuildRecord? Last(string output, bool release, string key)
        {
            var cache = Cache(output, release);
            try
            {
                var file = Path.Combine(cache, "build.json");
                if (!File.Exists(file) || JsonSerializer.Deserialize<BuildRecord>(File.ReadAllText(file)) is not { } record || record.Key != key) { return null; }
                return new LinkStamp(Path.Combine(cache, "link.txt"), output, record.Command, record.Arguments).Current ? record : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
        }

        public static void Save(string output, bool release, BuildRecord record) => File.WriteAllText(Path.Combine(Cache(output, release), "build.json"), JsonSerializer.Serialize(record));
    }

    // What a link read and wrote: its command, the size and time of each file it names, and of each
    // file in the library folders it names (-L, /libpath:), and those of its output. A link with
    // the same description as the last one would make the same file, so it's skipped, and a
    // rebuild with no changes doesn't link. `stamp` keeps the last link's description.
    private sealed class LinkStamp(string stamp, string output, string command, IReadOnlyList<string> arguments)
    {
        public string Command { get; } = command;
        public IReadOnlyList<string> Arguments { get; } = arguments;
        private readonly string inputs = Describe(command, arguments, output);
        public bool Current => File.Exists(stamp) && File.Exists(output) && File.ReadAllText(stamp) == inputs + FileState(output);
        public void Save(bool linked = true)
        {
            if (linked) { File.WriteAllText(stamp, inputs + FileState(output)); }
            else if (File.Exists(stamp)) { File.Delete(stamp); }
        }
        private static string FileState(string path)
        {
            var info = new FileInfo(path);
            return info.Exists ? $"{info.FullName} {info.Length} {info.LastWriteTimeUtc.Ticks}\n" : "";
        }
        private static string Describe(string command, IReadOnlyList<string> arguments, string output)
        {
            var text = new StringBuilder(FileState(command).Length == 0 ? command + "\n" : FileState(command));
            foreach (var argument in arguments)
            {
                text.Append(argument).Append('\n');
                if (argument != output) { text.Append(FileState(argument)); }
                var folder = argument.StartsWith("-L", StringComparison.Ordinal) ? argument[2..] :
                    argument.StartsWith("/libpath:", StringComparison.OrdinalIgnoreCase) ? argument["/libpath:".Length..] : null;
                if (folder is not null && Directory.Exists(folder))
                {
                    foreach (var file in Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal)) { text.Append(FileState(file)); }
                }
            }
            return text.ToString();
        }
    }

    // The library directories clang would give the linker, from a dry run (`-###`) of a link.
    private static string[] LinkerDirectories(string clang)
    {
        var probe = Path.Combine(Path.GetTempPath(), $"chi-probe-{Guid.NewGuid():N}.obj");
        try
        {
            File.WriteAllBytes(probe, []);
            var start = new ProcessStartInfo(clang) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { $"--target={TargetPlatform.Host.Triple}", "-fuse-ld=lld", "-###", probe, "-o", probe + ".exe" }) { start.ArgumentList.Add(argument); }
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            _ = output.Result;
            return Regex.Matches(error, "\"-libpath:([^\"]*)\"").Select(match => match.Groups[1].Value.Replace("\\\\", "\\", StringComparison.Ordinal)).ToArray();
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException) { return []; }
        finally { File.Delete(probe); }
    }

    // lld-link's message when MSVC's C runtime or the Windows SDK's import libraries aren't installed.
    private static bool MissingWindowsLibraries(string error) =>
        new[] { "libcmt.lib", "msvcrt.lib", "kernel32.lib", "oldnames.lib", "libucrt.lib", "ucrt.lib" }
            .Any(name => error.Contains("could not open '" + name, StringComparison.OrdinalIgnoreCase));

    private static async Task<int> RunTests(PackageInput input, CompilationUnit unit, string filter, bool release, TimeSpan timeout)
    {
        var passed = 0; var failed = 0; var count = 0;
        var directory = Path.Combine(input.Directory, "build", ".chi-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            // One program holds every test and runs the one its argument numbers, each in a process of its own.
            var tests = unit.Tests.Where(test => test.Test!.Name.Contains(filter, StringComparison.Ordinal)).ToArray();
            var executable = Path.Combine(directory, "tests" + (OperatingSystem.IsWindows() ? ".exe" : ""));
            if (tests.Length > 0)
            {
                await BuildNative(unit, input.Native, executable, release, tests: tests,
                    cache: Path.Combine(input.Directory, "build", ".chi-cache", release ? "tests.release" : "tests.debug"));
            }
            foreach (var test in tests)
            {
                var result = await RunProcess(executable, [(count++).ToString(CultureInfo.InvariantCulture)], capture: true, timeout);
                var success = result.ExitCode == 0;
                if (success) { passed++; } else { failed++; }
                Console.WriteLine($"{(success ? "PASS" : "FAIL")}  {test.Test!.Name}");
                if (!success)
                {
                    var message = (result.Error + result.Output).TrimEnd('\r', '\n');
                    if (message.Length == 0) { message = $"test process exited with code {result.ExitCode}"; }
                    foreach (var line in message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
                    { Console.WriteLine("      " + line); }
                }
            }
            Console.WriteLine($"\n{passed} passed, {failed} failed");
            return failed == 0 ? 0 : 1;
        }
        finally
        {
            var root = Path.GetFullPath(Path.Combine(input.Directory, "build")) + Path.DirectorySeparatorChar;
            if (!Path.GetFullPath(directory).StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            { throw new InvalidOperationException("test directory escaped the package build directory"); }
            await DeleteTestDirectory(directory);
        }
    }

    // A test program that just exited can stay locked for a moment on Windows (an antivirus scan,
    // for example), so removing the directory is retried; failing to remove it doesn't change the
    // test results, so it's reported as a warning.
    private static async Task DeleteTestDirectory(string directory)
    {
        for (var attempt = 1; Directory.Exists(directory); attempt++)
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt == 20)
                {
                    Console.Error.WriteLine($"chi: warning: couldn't remove {directory}: {error.Message}");
                    return;
                }
                await Task.Delay(100 * Math.Min(attempt, 5));
            }
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunProcess(string command, string[] arguments, bool capture, TimeSpan? timeout = null)
    {
        var start = new ProcessStartInfo(command)
        {
            UseShellExecute = false, RedirectStandardOutput = capture, RedirectStandardError = capture,
            StandardOutputEncoding = capture ? Encoding.UTF8 : null, StandardErrorEncoding = capture ? Encoding.UTF8 : null
        };
        foreach (var argument in arguments) { start.ArgumentList.Add(argument); }
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"could not start {command}");
        var output = capture ? process.StandardOutput.ReadToEndAsync() : Task.FromResult("");
        var error = capture ? process.StandardError.ReadToEndAsync() : Task.FromResult("");
        using var cancellation = new CancellationTokenSource();
        if (timeout is not null) { cancellation.CancelAfter(timeout.Value); }
        try { await process.WaitForExitAsync(cancellation.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            return (1, await output, $"test timed out after {timeout!.Value.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds\n" + await error);
        }
        return (process.ExitCode, await output, await error);
    }
}
