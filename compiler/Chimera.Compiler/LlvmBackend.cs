using System.Collections.Concurrent;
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
        // On x86-64, converting an integer to a float writes only part of a register, so it waits for
        // whatever wrote the register last. LLVM clears the register first when that was up to 64
        // instructions back, but in a loop longer than that, each iteration then waits for the one
        // before. Clearing it costs nothing, so look much further back.
        fixed (byte* name = "chi\0"u8, clearance = "-partial-reg-update-clearance=512\0"u8)
        {
            var arguments = stackalloc sbyte*[] { (sbyte*)name, (sbyte*)clearance };
            LLVM.ParseCommandLineOptions(2, arguments, null);
        }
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

    // The program's objects, for linking, compiled in parallel: in debug builds, one for each module;
    // in release builds, one for each unit, which is a module, part of a large one, or all of a small
    // program. Each is kept in `cache` under a hash of its IR, and a build compiles only what isn't there
    // yet, so a rebuild compiles just the modules whose code changed. Objects this build doesn't use are
    // removed from `cache`. `tests` makes a `chi test` program, and `unitSize` is for testing small units.
    public static IReadOnlyList<string> EmitObjects(CompilationUnit unit, TargetPlatform target, string cache, bool release = false,
        IReadOnlyList<FunctionSymbol>? tests = null, int? unitSize = null)
    {
        _ = Version;
        var program = new NativeEmitter(unit, target, release, tests).GenerateProgram();
        var modules = unitSize is { } size ? IrPartitioner.Split(program, size) : IrPartitioner.Split(program);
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
            // The largest first, one at a time to whichever thread is free, so that none is left with a large one at the end.
            var order = Enumerable.Range(0, modules.Count).OrderByDescending(index => modules[index].Text.Length).ToArray();
            Parallel.ForEach(Partitioner.Create(order, EnumerablePartitionerOptions.NoBuffering), options, index =>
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
                fixed (byte* passes = "default<O2>\0"u8) { CheckPasses(LLVM.RunPasses(module, (sbyte*)passes, machine, options)); }
                if (target.IsX64)
                {
                    fixed (byte* passes = "scalarizer<load-store>,instcombine<no-verify-fixpoint>,early-cse\0"u8)
                    {
                        for (var function = module.FirstFunction; function.Handle != IntPtr.Zero; function = function.NextFunction)
                        {
                            if (PicksPackedPairsApart(function)) { CheckPasses(LLVM.RunPassesOnFunction(function, (sbyte*)passes, machine, options)); }
                        }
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
    private static void CheckPasses(LLVMOpaqueError* failure)
    {
        if (failure == null) { return; }
        var message = LLVM.GetErrorMessage(failure);
        var details = Marshal.PtrToStringUTF8((IntPtr)message);
        LLVM.DisposeErrorMessage(message);
        throw new InvalidOperationException($"LLVM optimization failed: {details}");
    }
    // Whether LLVM packed pairs of f32s, such as an x and a y, only to pick comparisons of them apart
    // again, as in `if (x < 0.0) { x = 0.0  speed = 0.0 }` for each. x86-64 has no instruction that
    // chooses a float by one bit of a packed comparison, so it moves the bits out and branches on
    // them, where comparing one number at a time needs no branch. A pair fills only half a register,
    // so undoing the packing loses little; a function that also fills whole registers is left alone.
    private static bool PicksPackedPairsApart(LLVMValueRef function)
    {
        var apart = false;
        for (var block = function.FirstBasicBlock; block.Handle != IntPtr.Zero; block = block.Next)
        {
            for (var instruction = block.FirstInstruction; instruction.Handle != IntPtr.Zero; instruction = instruction.NextInstruction)
            {
                if (VectorBits(instruction.TypeOf) >= 128) { return false; }
                if (instruction.InstructionOpcode != LLVMOpcode.LLVMExtractElement) { continue; }
                var packed = instruction.GetOperand(0);
                apart |= packed.IsAFCmpInst.Handle != IntPtr.Zero && VectorBits(packed.GetOperand(0).TypeOf) == 64;
            }
        }
        return apart;
    }
    private static uint VectorBits(LLVMTypeRef type) => type.Kind != LLVMTypeKind.LLVMVectorTypeKind ? 0 : type.VectorSize * type.ElementType.Kind switch
    {
        LLVMTypeKind.LLVMIntegerTypeKind => type.ElementType.IntWidth,
        LLVMTypeKind.LLVMFloatTypeKind => 32u,
        _ => 64u,
    };
}
