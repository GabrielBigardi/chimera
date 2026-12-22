using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using LLVMSharp.Interop;

namespace Chimera.Compiler;

public static unsafe class LlvmBackend
{
    public const uint RequiredMajorVersion = 20;
    private static readonly Lazy<string> Initialization = new(Initialize);
    public static string Version => Initialization.Value;
    private static string Initialize()
    {
        LLVM.ResolveLibrary += ResolveLibrary;
        uint major, minor, patch;
        LLVM.GetVersion(&major, &minor, &patch);
        if (major != RequiredMajorVersion)
        { throw new InvalidOperationException($"LLVM {RequiredMajorVersion} is required; loaded {major}.{minor}.{patch}"); }
        LLVM.InitializeX86TargetInfo(); LLVM.InitializeX86Target(); LLVM.InitializeX86TargetMC(); LLVM.InitializeX86AsmPrinter();
        LLVM.InitializeAArch64TargetInfo(); LLVM.InitializeAArch64Target(); LLVM.InitializeAArch64TargetMC(); LLVM.InitializeAArch64AsmPrinter();
        // WebAssembly (wasi-wasm), when this LLVM library was built with it. The libLLVM package chi is
        // published with is, and so are LLVM's releases, except the one for Windows on ARM64.
        try
        {
            LLVM.InitializeWebAssemblyTargetInfo(); LLVM.InitializeWebAssemblyTarget(); LLVM.InitializeWebAssemblyTargetMC(); LLVM.InitializeWebAssemblyAsmPrinter();
        }
        catch (EntryPointNotFoundException) { }
        return $"{major}.{minor}.{patch}";
    }
    // The library that was loaded, for `chi doctor`.
    public static string? LoadedFrom { get; private set; }
    private static IntPtr ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != "libLLVM") { return IntPtr.Zero; }
        if (Environment.GetEnvironmentVariable("CHIMERA_LLVM_LIBRARY") is { Length: > 0 } explicitPath) { return NativeLibrary.Load(Path.GetFullPath(explicitPath)); }
        foreach (var (path, _) in Toolchain.LlvmLibraries())
        {
            if (File.Exists(path) && NativeLibrary.TryLoad(path, out var handle)) { LoadedFrom = path; return handle; }
        }
        foreach (var name in Toolchain.LlvmLibraryNames)
        {
            if (NativeLibrary.TryLoad(name, assembly, searchPath, out var handle)) { LoadedFrom = name; return handle; }
        }
        throw new DllNotFoundException("the LLVM 20 shared library wasn't found; install chi with scripts/install.ps1, or set CHIMERA_LLVM_LIBRARY to its full path");
    }
    // One object for the whole program, for --emit-object; returns the LLVM IR it compiled.
    public static string EmitObject(CompilationUnit unit, TargetPlatform target, string outputPath, bool release = false)
    {
        _ = Version;
        var text = new NativeEmitter(unit, target, release).Generate();
        // CHIMERA_DUMP_IR writes the generated LLVM IR beside the output, for debugging the compiler.
        if (Environment.GetEnvironmentVariable("CHIMERA_DUMP_IR") == "1") { File.WriteAllText(Path.ChangeExtension(outputPath, ".ll"), text); }
        return Compile(text, target, outputPath, release, print: true)!;
    }

    // The program's objects, for linking: in debug builds, one for each module, compiled in
    // parallel; in release builds, one for the whole program, so LLVM optimizes across modules.
    // Each is kept in `cache` under a hash of its IR, and a build compiles only what isn't there
    // yet, so a rebuild compiles just the modules whose code changed. Objects this build doesn't
    // use are removed from `cache`. `tests` makes a `chi test` program.
    public static IReadOnlyList<string> EmitObjects(CompilationUnit unit, TargetPlatform target, string cache, bool release = false,
        IReadOnlyList<FunctionSymbol>? tests = null)
    {
        _ = Version;
        var emitter = new NativeEmitter(unit, target, release, tests);
        IReadOnlyList<IrPartitioner.Partition> modules = release ? [new("program", emitter.Generate())] : IrPartitioner.Split(emitter.GenerateProgram());
        Directory.CreateDirectory(cache);
        if (Environment.GetEnvironmentVariable("CHIMERA_DUMP_IR") == "1")
        {
            foreach (var module in modules) { File.WriteAllText(Path.Combine(cache, module.Name + ".ll"), module.Text); }
        }
        var extension = target.ObjectFormat == "COFF" ? ".obj" : ".o";
        var objects = new string[modules.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount };
        try
        {
            Parallel.For(0, modules.Count, options, index =>
            {
                var text = modules[index].Text;
                var key = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                    Encoding.UTF8.GetBytes($"chi {Toolchain.Version}\nLLVM {Version}\n{(release ? "release" : "debug")}\n{text}")))[..32];
                var path = Path.Combine(cache, key + extension);
                if (!File.Exists(path))
                {
                    var temporary = Path.Combine(cache, $"{key}.{Guid.NewGuid():N}.tmp");
                    try
                    {
                        Compile(text, target, temporary, release, print: false);
                        File.Move(temporary, path, overwrite: true);
                    }
                    finally { if (File.Exists(temporary)) { File.Delete(temporary); } }
                }
                objects[index] = path;
            });
        }
        catch (AggregateException error) when (error.InnerExceptions.Count > 0)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerExceptions[0]).Throw();
        }
        var used = new HashSet<string>(objects, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(cache))
        {
            // Only objects go; another chi may be writing a .tmp file right now.
            var stale = file.EndsWith(extension, StringComparison.Ordinal) || file.EndsWith(".tmp", StringComparison.Ordinal) && File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-1);
            if (used.Contains(file) || !stale) { continue; }
            try { File.Delete(file); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return objects;
    }

    // Compiles LLVM IR text to an object file; returns the module's IR when `print` is set.
    private static string? Compile(string text, TargetPlatform target, string outputPath, bool release, bool print)
    {
        using var context = LLVMContextRef.Create();
        // LLVMParseIRInContext takes ownership of the buffer, including on failure.
        var bytes = Encoding.UTF8.GetBytes(text);
        var bufferName = Encoding.UTF8.GetBytes("chimera\0");
        LLVMMemoryBufferRef buffer;
        fixed (byte* data = bytes, name = bufferName)
        { buffer = LLVM.CreateMemoryBufferWithMemoryRangeCopy((sbyte*)data, (nuint)bytes.Length, (sbyte*)name); }
        if (!context.TryParseIR(buffer, out var parsed, out var parseError))
        { throw new InvalidOperationException($"invalid generated LLVM IR: {parseError}"); }
        using var module = parsed;
        if (!LLVMTargetRef.TryGetTargetFromTriple(target.Triple, out var llvmTarget, out _))
        {
            throw new InvalidOperationException($"this LLVM library can't generate code for {target.RuntimeIdentifier}, since it was built without that target" +
                (LoadedFrom is { } loaded ? $": {loaded}" : "") + "; set CHIMERA_LLVM_LIBRARY to one that has it");
        }
        var triple = Encoding.UTF8.GetBytes(target.Triple + '\0');
        var cpu = Encoding.UTF8.GetBytes("generic\0");
        var features = new byte[] { 0 };
        LLVMTargetMachineRef machine;
        fixed (byte* pTriple = triple, pCpu = cpu, pFeatures = features)
        {
            machine = LLVM.CreateTargetMachine(llvmTarget, (sbyte*)pTriple, (sbyte*)pCpu, (sbyte*)pFeatures,
                release ? LLVMCodeGenOptLevel.LLVMCodeGenLevelAggressive : LLVMCodeGenOptLevel.LLVMCodeGenLevelNone,
                LLVMRelocMode.LLVMRelocPIC, LLVMCodeModel.LLVMCodeModelDefault);
        }
        if (machine.Handle == IntPtr.Zero) { throw new InvalidOperationException($"LLVM could not create a target machine for {target.Triple}"); }
        var layout = machine.CreateTargetDataLayout();
        try
        {
            LLVM.SetModuleDataLayout(module, layout);
            if (!module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out var error))
            { throw new InvalidOperationException($"invalid LLVM IR: {error}"); }
            if (release)
            {
                using var options = LLVMPassBuilderOptionsRef.Create();
                var pipeline = Encoding.UTF8.GetBytes("default<O2>\0");
                fixed (byte* passes = pipeline)
                {
                    var failure = LLVM.RunPasses(module, (sbyte*)passes, machine, options);
                    if (failure != null)
                    {
                        var message = LLVM.GetErrorMessage(failure);
                        var details = Marshal.PtrToStringUTF8((IntPtr)message);
                        LLVM.DisposeErrorMessage(message);
                        throw new InvalidOperationException($"LLVM optimization failed: {details}");
                    }
                }
            }
            var fullPath = Path.GetFullPath(outputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            machine.EmitToFile(module, fullPath, LLVMCodeGenFileType.LLVMObjectFile);
            return print ? module.PrintToString() : null;
        }
        finally { LLVM.DisposeTargetData(layout); LLVM.DisposeTargetMachine(machine); }
    }
}
