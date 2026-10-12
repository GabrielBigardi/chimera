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
        {
            throw new InvalidOperationException($"LLVM {RequiredMajorVersion} is required; loaded {major}.{minor}.{patch}");
        }
        LLVM.InitializeX86TargetInfo();
        LLVM.InitializeX86Target();
        LLVM.InitializeX86TargetMC();
        LLVM.InitializeX86AsmPrinter();
        LLVM.InitializeAArch64TargetInfo();
        LLVM.InitializeAArch64Target();
        LLVM.InitializeAArch64TargetMC();
        LLVM.InitializeAArch64AsmPrinter();
        return $"{major}.{minor}.{patch}";
    }

    private static IntPtr ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != "libLLVM")
        {
            return IntPtr.Zero;
        }
        var explicitPath = Environment.GetEnvironmentVariable("CHIMERA_LLVM_LIBRARY");
        if (!string.IsNullOrEmpty(explicitPath))
        {
            return NativeLibrary.Load(Path.GetFullPath(explicitPath));
        }
        string[] names = OperatingSystem.IsWindows() ? ["LLVM-C.dll"] :
            OperatingSystem.IsMacOS() ? ["libLLVM.dylib"] : ["libLLVM.so.20.1", "libLLVM.so.20", "libLLVM-20.so"];
        foreach (var name in names)
        {
            if (NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, name), out var handle) ||
                NativeLibrary.TryLoad(name, assembly, searchPath, out handle))
            {
                return handle;
            }
        }
        throw new DllNotFoundException("LLVM 20 shared library was not found; set CHIMERA_LLVM_LIBRARY to its full path");
    }

    public static string EmitObject(CompilationUnit unit, TargetPlatform target, string outputPath, bool release = false)
    {
        _ = Version;
        using var context = LLVMContextRef.Create();
        using var module = context.CreateModuleWithName("chi.main");
        using var builder = context.CreateBuilder();
        module.Target = target.Triple;

        var llvmTarget = LLVMTargetRef.GetTargetFromTriple(target.Triple);
        var tripleBytes = Encoding.UTF8.GetBytes(target.Triple + '\0');
        var genericBytes = Encoding.UTF8.GetBytes("generic\0");
        var emptyBytes = new byte[] { 0 };
        LLVMTargetMachineRef machine;
        fixed (byte* triple = tripleBytes, cpu = genericBytes, features = emptyBytes)
        {
            machine = LLVM.CreateTargetMachine(llvmTarget, (sbyte*)triple, (sbyte*)cpu, (sbyte*)features,
                release ? LLVMCodeGenOptLevel.LLVMCodeGenLevelAggressive : LLVMCodeGenOptLevel.LLVMCodeGenLevelNone,
                LLVMRelocMode.LLVMRelocPIC, LLVMCodeModel.LLVMCodeModelDefault);
        }
        if (machine.Handle == IntPtr.Zero)
        {
            throw new InvalidOperationException($"LLVM could not create a target machine for {target.Triple}");
        }
        var layout = machine.CreateTargetDataLayout();
        try
        {
            LLVM.SetModuleDataLayout(module, layout);
            LLVMTypeRef pointerType = LLVM.PointerTypeInContext(context, 0);
            var textType = LLVMTypeRef.CreateFunction(context.VoidType, [pointerType, context.Int64Type, context.Int32Type]);
            var intType = LLVMTypeRef.CreateFunction(context.VoidType, [context.Int64Type, context.Int32Type]);
            var boolType = LLVMTypeRef.CreateFunction(context.VoidType, [context.Int32Type, context.Int32Type]);
            var trapType = LLVMTypeRef.CreateFunction(context.VoidType, [pointerType, context.Int64Type]);
            var printText = module.AddFunction("chi_print_text", textType);
            var printInt = module.AddFunction("chi_print_int", intType);
            var printBool = module.AddFunction("chi_print_bool", boolType);
            var trap = module.AddFunction("chi_trap", trapType);
            var mainType = LLVMTypeRef.CreateFunction(context.Int64Type, []);
            var main = module.AddFunction("chi.main.main", mainType);
            builder.PositionAtEnd(context.AppendBasicBlock(main, "entry"));
            var stringIndex = 0;
            var trapped = false;
            foreach (var statement in unit.Statements)
            {
                if (statement is PanicStatement panic)
                {
                    var text = AddString(panic.Message);
                    builder.BuildCall2(trapType, trap, [text, Int64(Encoding.UTF8.GetByteCount(panic.Message))]);
                    builder.BuildUnreachable();
                    trapped = true;
                    break;
                }
                if (statement is not PrintStatement print)
                {
                    throw new InvalidOperationException("unsupported statement reached the LLVM backend");
                }
                var toStderr = LLVMValueRef.CreateConstInt(context.Int32Type, print.ToStandardError ? 1UL : 0UL);
                switch (print.Value)
                {
                    case TextLiteral text:
                        builder.BuildCall2(textType, printText,
                            [AddString(text.Value), Int64(Encoding.UTF8.GetByteCount(text.Value)), toStderr]);
                        break;
                    case IntegerLiteral integer:
                        builder.BuildCall2(intType, printInt, [Int64(integer.Value), toStderr]);
                        break;
                    case BooleanLiteral boolean:
                        builder.BuildCall2(boolType, printBool,
                            [LLVMValueRef.CreateConstInt(context.Int32Type, boolean.Value ? 1UL : 0UL), toStderr]);
                        break;
                    default:
                        throw new InvalidOperationException("unsupported literal reached the LLVM backend");
                }
            }
            if (!trapped)
            {
                builder.BuildRet(Int64(unit.ExitCode));
            }

            // C startup calls the ABI bridge; Chimera symbols keep the spec's naming.
            var bridge = module.AddFunction("chi_main", mainType);
            builder.PositionAtEnd(context.AppendBasicBlock(bridge, "entry"));
            var result = builder.BuildCall2(mainType, main, Array.Empty<LLVMValueRef>(), "exit_code");
            builder.BuildRet(result);
            if (!module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out var error))
            {
                throw new InvalidOperationException($"invalid LLVM IR: {error}");
            }
            var fullPath = Path.GetFullPath(outputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            machine.EmitToFile(module, fullPath, LLVMCodeGenFileType.LLVMObjectFile);
            return module.PrintToString();

            LLVMValueRef Int64(long value) => LLVMValueRef.CreateConstInt(context.Int64Type, unchecked((ulong)value), true);

            LLVMValueRef AddString(string value)
            {
                // Length-aware constants preserve embedded NULs and multibyte UTF-8.
                var constant = context.GetConstString(value, false);
                var global = module.AddGlobal(LLVM.TypeOf(constant), $"chi.literal.{stringIndex++}");
                LLVM.SetInitializer(global, constant);
                LLVM.SetGlobalConstant(global, 1);
                LLVM.SetLinkage(global, LLVMLinkage.LLVMPrivateLinkage);
                return global;
            }
        }
        finally
        {
            LLVM.DisposeTargetData(layout);
            LLVM.DisposeTargetMachine(machine);
        }
    }
}
