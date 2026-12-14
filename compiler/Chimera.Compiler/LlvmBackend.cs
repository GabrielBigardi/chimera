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
        // WebAssembly (wasi-wasm), when this LLVM library was built with it, as LLVM's releases are.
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
    public static string EmitObject(CompilationUnit unit, TargetPlatform target, string outputPath,
        bool release = false, FunctionSymbol? testEntry = null)
    {
        _ = Version;
        using var context = LLVMContextRef.Create();
        var text = new NativeEmitter(unit, target, release, testEntry).Generate();
        // CHIMERA_DUMP_IR writes the generated LLVM IR beside the output, for debugging the compiler.
        if (Environment.GetEnvironmentVariable("CHIMERA_DUMP_IR") == "1") { File.WriteAllText(Path.ChangeExtension(outputPath, ".ll"), text); }
        // LLVMParseIRInContext takes ownership of the buffer, including on failure.
        var bytes = Encoding.UTF8.GetBytes(text);
        var bufferName = Encoding.UTF8.GetBytes("chimera\0");
        LLVMMemoryBufferRef buffer;
        fixed (byte* data = bytes, name = bufferName)
        { buffer = LLVM.CreateMemoryBufferWithMemoryRangeCopy((sbyte*)data, (nuint)bytes.Length, (sbyte*)name); }
        if (!context.TryParseIR(buffer, out var parsed, out var parseError))
        { throw new InvalidOperationException($"invalid generated LLVM IR: {parseError}"); }
        using var module = parsed;
        var llvmTarget = LLVMTargetRef.GetTargetFromTriple(target.Triple);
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
            return module.PrintToString();
        }
        finally { LLVM.DisposeTargetData(layout); LLVM.DisposeTargetMachine(machine); }
    }
}
