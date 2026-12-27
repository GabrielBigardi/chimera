using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace Chimera.Compiler;

// The typed bound program lowers to LLVM control flow with explicit ownership
// operations. LLVM verifies and optimizes this IR before emitting machine code.
// `tests`, for `chi test`, makes a program that runs one of them, chosen by its first argument.
internal sealed partial class NativeEmitter(CompilationUnit unit, TargetPlatform target, bool release, IReadOnlyList<FunctionSymbol>? tests = null)
{
    private sealed class IrFunction(string name, string result, string parameters)
    {
        private int counter;
        private readonly List<string> allocations = [];
        private readonly List<string> instructions = [];
        public bool Dead { get; private set; }
        public string Label { get; private set; } = "start";
        public int? Subprogram { get; set; }
        public int? Location { get; set; }
        public string Fresh(string prefix = "v") => prefix + counter++;
        public string Value(string instruction)
        {
            var name = "%" + Fresh();
            Emit(name + " = " + instruction);
            return name;
        }
        public void Emit(string instruction)
        {
            if (Dead) { return; }
            instructions.Add("  " + instruction + (Location is { } location ? $", !dbg !{location}" : ""));
            if (instruction.StartsWith("ret ", StringComparison.Ordinal) || instruction == "unreachable" || instruction.StartsWith("br ", StringComparison.Ordinal)) { Dead = true; }
        }
        public string Slot(string type)
        {
            var slot = "%" + Fresh("slot");
            allocations.Add($"  {slot} = alloca {type}");
            allocations.Add($"  store {type} zeroinitializer, ptr {slot}");
            return slot;
        }
        // A slot for a value that's only needed until the next call returns, shared by every use
        // of that type in the function.
        private readonly Dictionary<string, string> scratch = new(StringComparer.Ordinal);
        public string Scratch(string type)
        {
            if (scratch.TryGetValue(type, out var slot)) { return slot; }
            slot = "%" + Fresh("scratch");
            allocations.Add($"  {slot} = alloca {type}");
            scratch.Add(type, slot);
            return slot;
        }
        public void Mark(string label) { instructions.Add(label + ":"); Label = label; Dead = false; }
        // A debug declaration, at the function's entry or at the current point.
        public void Declare(string instruction, bool entry)
        {
            if (entry) { allocations.Add("  " + instruction); }
            else if (!Dead) { instructions.Add("  " + instruction); }
        }
        public void Branch(string label) => Emit("br label %" + label);
        public void Branch(string condition, string then, string otherwise) => Emit($"br i1 {condition}, label %{then}, label %{otherwise}");
        public override string ToString() => $"define {result} {Global(name)}({parameters})" + (Subprogram is { } subprogram ? $" !dbg !{subprogram}" : "") + " {\nentry:\n" +
            string.Join('\n', allocations) + "\n  br label %start\nstart:\n" + string.Join('\n', instructions) + "\n}\n";
    }
    private sealed record Value(string Ir, TypeSymbol Type, string? Owner = null);
    private sealed record Place(string Ir, TypeSymbol Type);
    private sealed record Local(string Ir, TypeSymbol Type, bool Borrowed = false);
    private sealed class FunctionContext(FunctionSymbol? symbol, IrFunction ir, string error)
    {
        public string? ScopeMarker { get; set; }
        public string? SharedThis { get; set; }
        public FunctionSymbol? Symbol { get; } = symbol;
        public IrFunction Ir { get; } = ir;
        public string Error { get; } = error;
        public Dictionary<VariableSymbol, Place> Variables { get; } = [];
        public List<List<Local>> Scopes { get; } = [[]];
        public List<Place> Temps { get; } = [];
        // Temporaries a pointer points into (`cString`, `pointer`), which stay until the function returns.
        public HashSet<string> Kept { get; } = new(StringComparer.Ordinal);
        // Lists a running loop reads straight from their elements (NativeEmitter.Loops.cs).
        public Dictionary<VariableSymbol, CachedList> CachedLists { get; } = [];
        // While the unchecked copy of a versioned loop is emitted: the element accesses the check
        // before the loop found always inside their lists (NativeEmitter.Loops.cs).
        public HashSet<BoundIndex>? InRange { get; set; }
        // And the sums in those accesses' indexes that the check found can't overflow.
        public HashSet<BoundExpression>? NoOverflow { get; set; }
        public List<Value> Anchors { get; } = [];
        // Set while finding a `mut` argument's place: the lists held to reach it (CheckHeld).
        public List<HeldList>? Held { get; set; }
        public List<LoopContext> Loops { get; } = [];
        public List<ErrorHandler> Handlers { get; } = [];
        public List<FinallyContext> Finalizers { get; } = [];
        public Dictionary<BoundExpression, Value> Overrides { get; } = new(ReferenceEqualityComparer.Instance);
        // Set while GetPlace finds a place again after other code ran, which may have made an optional null.
        public bool PlaceMayBeNull { get; set; }
        public Dictionary<BoundExpression, Func<Place>> PlaceOverrides { get; } = new(ReferenceEqualityComparer.Instance);
    }
    private sealed record LoopContext(string? Name, string Break, string Continue, int ScopeDepth, int TempDepth);
    private sealed record ErrorHandler(string Label, int ScopeDepth, int FinallyDepth, int TempDepth);
    private sealed record FinallyContext(BoundBlock Body, int HandlerDepth, int ScopeDepth);
    private FunctionContext current = null!;
    private IrFunction F => current.Ir;
    private int literalId;
    private readonly PieceList globals = new();
    private readonly PieceList functions = new();
    private readonly Dictionary<string, string> declarations = [];
    // Set while finding a place that an assignment stores into before any other code runs.
    private bool inertAssignment;
    private readonly Dictionary<string, (TypeSymbol Type, int Id)> helperTypes = [];
    private readonly Dictionary<TypeSymbol, string> structTypes = [];
    private readonly Dictionary<TypeSymbol, string> classTypes = [];
    private readonly Dictionary<string, string> literals = new(StringComparer.Ordinal);

    // Function and global definitions, each with the module it belongs to (Owner): a module's key,
    // ProgramOwner for the entry point and exports, or null for what any module may need its own
    // copy of (helpers and private constants).
    private sealed class PieceList : IEnumerable<string>
    {
        private readonly List<IrPiece> items = [];
        public string? Owner { get; set; }
        public int Count => items.Count;
        public void Add(string text) => items.Add(new(text, Owner, null));
        public void Add(string text, string owner, string declaration, bool exported) => items.Add(new(text, owner, declaration, exported));
        public IReadOnlyList<IrPiece> Pieces => items;
        public IEnumerator<string> GetEnumerator() => items.Select(item => item.Text).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
    public const string ProgramOwner = "";

    public string Generate()
    {
        var program = GenerateProgram();
        return $"source_filename = \"{Escape(program.SourcePath)}\"\ntarget triple = \"{program.Triple}\"\n" +
            string.Join('\n', program.TypeDefinitions) + "\n" + string.Join('\n', program.Globals.Select(global => global.Text)) + "\n" +
            string.Join('\n', program.Declarations) + "\n" + string.Join('\n', program.Functions.Select(function => function.Text)) + "\n" +
            (program.NamedMetadata.Length == 0 ? "" : program.NamedMetadata + string.Join('\n', program.Metadata) + "\n");
    }

    public ProgramIr GenerateProgram()
    {
        InitializeDebug();
        foreach (var type in unit.DeclaredTypes.Where(type => type.Kind == TypeKind.Struct && !type.Generic)) { _ = T(type); }
        foreach (var variable in unit.Globals)
        {
            var kind = variable.Mutable ? "global" : "constant";
            var name = Global(GlobalName(variable));
            var value = Constant(variable.Constant!);
            // On Windows an exported variable is also in the executable's table of exports, where
            // graphics drivers look for NvOptimusEnablement and AmdPowerXpressRequestHighPerformance.
            var storage = variable.ExportName is not null && target.ObjectFormat == "COFF" ? "dllexport " : "";
            globals.Add($"{name} = {storage}{kind} {T(variable.Type)} {value}", variable.Module!.Syntax.Key, $"{name} = external {kind} {T(variable.Type)}", variable.ExportName is not null);
        }
        var emitted = 0;
        var entry = false;
        bool progress;
        do
        {
            progress = false;
            for (; emitted < unit.Functions.Count; emitted++)
            {
                var function = unit.Functions[emitted];
                progress = true;
                if (function.Body is null || function.Generic || function.Abstract) { continue; }
                if (tests is null && InTest(function)) { continue; }
                functions.Owner = function.Module.Syntax.Key;
                EmitFunction(function);
                functions.Owner = null;
            }
            if (!entry && (tests is not null || unit.Main is not null))
            {
                functions.Owner = ProgramOwner;
                if (tests is not null) { EmitTestEntry(tests); } else { EmitEntry(unit.Main!, "chi_main"); }
                functions.Owner = null;
                entry = true;
                progress = true;
            }
            progress |= EmitPendingHelpers();
        } while (progress);
        functions.Owner = ProgramOwner;
        foreach (var function in unit.Functions.Where(function => function.ExportName is not null && function.Body is not null)) { EmitExport(function); }
        functions.Owner = null;
        EmitCallbacks();
        FindFieldTypes();
        var definitions = structTypes.Select(pair => pair.Value + " = type " + ((pair.Key.Definition ?? pair.Key).Packed ? "<{ " : "{ ") + string.Join(", ", pair.Key.Fields.Select(field => T(field.Type))) + ((pair.Key.Definition ?? pair.Key).Packed ? " }>" : " }"))
            .Concat(classTypes.Select(pair => pair.Value + " = type { ptr" + (release ? "" : ", i64") + string.Concat(pair.Key.Fields.Select(field => ", " + T(field.Type))) + " }")).ToArray();
        // Some declarations are written in this source over several lines, whose line breaks are those it was checked out with.
        var declared = declarations.Values.Select(text => text.Replace("\r\n", "\n", StringComparison.Ordinal)).ToArray();
        return new(unit.Modules[0].Syntax.Source.Path, target.Triple, release, definitions, globals.Pieces, declared, release ? LimitInlineReferenceCounting() : functions.Pieces,
            release ? [] : metadata.ToArray(), release ? "" : $"!llvm.dbg.cu = !{{!{compileUnit}}}\n!llvm.module.flags = !{{{string.Join(", ", debugFlags.Select(id => "!" + id))}}}\n");
    }

    // A struct's definition names the types of its fields, and those can be structs that nothing else in
    // the program uses, such as `Box<int>` in a struct that's never made. They need definitions too.
    private void FindFieldTypes()
    {
        int known;
        do
        {
            known = structTypes.Count;
            foreach (var field in structTypes.Keys.Concat(classTypes.Keys).SelectMany(type => type.Fields).ToArray()) { _ = T(field.Type); }
        } while (structTypes.Count > known);
    }

    // Release builds count references inline (FastPaths), mostly inside the retain and release
    // helpers of each type (chi.retain.N, chi.release.N), which LLVM inlines into their callers.
    // Every one adds a branch, and in a function with hundreds of them that slows LLVM down far
    // more than it speeds the program up. Such a function calls copies of the helpers that call
    // the runtime instead, as every function did before inline reference counting.
    private const int InlineReferenceCountLimit = 128;
    private static readonly Regex ReferenceCountingCall = new(
        @"@""chi\.fast\.(?<fast>chi_retain|chi_release)""\(|@""chi\.(?<helper>retain|release)\.(?<id>\d+)""\(", RegexOptions.CultureInvariant);
    private static readonly Regex HelperDefinition = new(@"^define void @""chi\.(?:retain|release)\.\d+""\(", RegexOptions.CultureInvariant);
    private static readonly Regex DebugAttachment = new(@",? !dbg !\d+", RegexOptions.CultureInvariant);
    private static string CallingRuntime(string function) => ReferenceCountingCall.Replace(function, match =>
        match.Groups["fast"].Success ? $"@\"{match.Groups["fast"].Value}\"(" : $"@\"chi.{match.Groups["helper"].Value}.runtime.{match.Groups["id"].Value}\"(");
    private List<IrPiece> LimitInlineReferenceCounting()
    {
        var result = functions.Pieces.Select(piece => ReferenceCountingCall.Count(piece.Text) > InlineReferenceCountLimit ? piece with { Text = CallingRuntime(piece.Text) } : piece).ToList();
        // The copies are internal, so LLVM drops those that nothing calls.
        foreach (var helper in functions.Where(function => HelperDefinition.IsMatch(function)))
        {
            result.Add(new(DebugAttachment.Replace(CallingRuntime(helper), "").Replace("define void ", "define internal void ", StringComparison.Ordinal), null, null));
        }
        return result;
    }
    private static bool InTest(FunctionSymbol function) => function.Test is not null || function.Parent is not null && InTest(function.Parent);
    private static string GlobalName(VariableSymbol variable) => variable.LinkName ?? $"chi.{variable.Module!.Syntax.Key}.{variable.Name}";
    private static string Global(string name) => "@\"" + Escape(name) + "\"";
    private static string Escape(string value) => string.Concat(Encoding.UTF8.GetBytes(value).Select(character =>
        character is >= 32 and <= 126 && character is not (34 or 92) ? ((char)character).ToString() : "\\" + character.ToString("X2", CultureInfo.InvariantCulture)));
    private string T(TypeSymbol type) => type.Kind switch
    {
        TypeKind.Void or TypeKind.Never => "void",
        TypeKind.Boolean => "i1",
        TypeKind.Integer or TypeKind.Character => "i" + type.Bits,
        TypeKind.Float => type.Bits == 32 ? "float" : "double",
        TypeKind.String or TypeKind.List or TypeKind.Error or TypeKind.Null or TypeKind.Map or TypeKind.Set or TypeKind.Class or TypeKind.Task or TypeKind.Pointer => "ptr",
        TypeKind.Interface => "{ ptr, ptr }",
        TypeKind.Array => $"[{type.Length} x {T(type.Element!)}]",
        TypeKind.Optional => Nullable(type) ? "ptr" : "{ i1, " + T(type.Element!) + " }",
        TypeKind.Tuple => "{ " + string.Join(", ", type.Elements.Select(T)) + " }",
        TypeKind.Struct => StructType(type),
        TypeKind.Enum => "{ i32, ptr }",
        TypeKind.Function => "{ ptr, ptr }",
        TypeKind.Range => "{ i64, i64, i1 }",
        _ => throw new InvalidOperationException("unsupported LLVM type")
    };
    private string StructType(TypeSymbol type) => LayoutName(type, "chi.type.", structTypes);
    // The LLVM name of a struct's or an object's layout. Generic types whose arguments differ only in a
    // tuple's labels are different types, but they have the same layout and name, defined once.
    private readonly Dictionary<TypeSymbol, string> layoutNames = [];
    private string LayoutName(TypeSymbol type, string prefix, Dictionary<TypeSymbol, string> definitions)
    {
        if (layoutNames.TryGetValue(type, out var existing)) { return existing; }
        var name = "%\"" + prefix + Escape(TypeKey(type)) + "\"";
        layoutNames.Add(type, name);
        if (!definitions.ContainsValue(name)) { definitions.Add(type, name); }
        return name;
    }
    private string Size(TypeSymbol type) => $"ptrtoint (ptr getelementptr ({T(type)}, ptr null, i32 1) to i64)";
    // std.math's exact operations, which give the same results as C's and which LLVM makes an
    // instruction of where the processor has one.
    private static readonly Dictionary<string, string> MathInstructions = new(StringComparer.Ordinal)
    {
        ["chi_math_sqrt"] = "llvm.sqrt.f64", ["chi_math_floor"] = "llvm.floor.f64", ["chi_math_ceil"] = "llvm.ceil.f64",
        ["chi_math_trunc"] = "llvm.trunc.f64", ["chi_math_round"] = "llvm.round.f64",
    };
    private string RawCall(string result, string name, params string[] arguments)
    {
        if (MathInstructions.TryGetValue(name, out var instruction)) { name = instruction; }
        var types = arguments.Select(argument => argument[..argument.IndexOf(' ')]).ToArray();
        // Traps end the program, which lets LLVM treat the code before them as the rare case. The
        // rest of std.math reads and writes no memory the program can see (only C's errno), so
        // values the program keeps in memory stay put across it.
        var attributes = name is "chi_trap" or "chi_trap_string" ? " noreturn cold" :
            name.StartsWith("chi_math_", StringComparison.Ordinal) ? " memory(inaccessiblemem: readwrite) nounwind willreturn" : "";
        declarations.TryAdd(name, $"declare {result} {Global(name)}({string.Join(", ", types)}){attributes}");
        if (release && FastPaths.TryGetValue(name, out var body))
        {
            // The common case runs inline; anything unusual still calls the runtime.
            var fast = "chi.fast." + name;
            declarations.TryAdd(fast, $"define internal {result} {Global(fast)}{FitPointers(body)}");
            name = fast;
        }
        var call = $"call {result} {Global(name)}({string.Join(", ", arguments)})";
        if (result == "void") { F.Emit(call); return "zeroinitializer"; }
        return F.Value(call);
    }
    // chi_list's `elements` follows a chi_header (16 bytes), three int64_t fields and two function
    // pointers (chi_runtime.h).
    private int ListElementsOffset => 40 + 2 * target.PointerBytes;
    private string FitPointers(string body) => body.Replace("$ELEMENTS$", ListElementsOffset.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    // The address of a list element. Release builds check the index inline and use the element
    // size the compiler knows, which lists are created with (NewList), instead of the stored one.
    private string ListElement(string list, string index, TypeSymbol element)
    {
        if (!release) { return RawCall("ptr", "chi_list_at", "ptr " + list, "i64 " + index); }
        declarations.TryAdd("chi_list_at", $"declare ptr {Global("chi_list_at")}(ptr, i64)");
        declarations.TryAdd("chi.fast.list_element", $$"""
            define internal ptr {{Global("chi.fast.list_element")}}(ptr %list, i64 %index, i64 %size) alwaysinline {
              %lengthField = getelementptr inbounds i8, ptr %list, i64 16
              %length = load i64, ptr %lengthField
              %inside = icmp ult i64 %index, %length
              br i1 %inside, label %fast, label %slow
            fast:
              %elementsField = getelementptr inbounds i8, ptr %list, i64 {{ListElementsOffset}}
              %elements = load ptr, ptr %elementsField
              %offset = mul nuw nsw i64 %index, %size
              %address = getelementptr inbounds i8, ptr %elements, i64 %offset
              ret ptr %address
            slow:
              call ptr @"chi_list_at"(ptr %list, i64 %index) noreturn
              unreachable
            }
            """);
        return F.Value($"call ptr {Global("chi.fast.list_element")}(ptr {list}, i64 {index}, i64 {Size(element)})");
    }
    // Inline versions of the runtime calls that hot loops make, used in release builds. Offsets
    // follow chi_header and chi_list in chi_runtime.h. Release builds never trace leaks, so
    // retain and release only need to leave immortal objects (negative counts) to the runtime.
    // An index out of range goes to chi_list_at only to trap, so LLVM knows the access goes on
    // only when the index is in range, and can merge and move the checks.
    private static readonly Dictionary<string, string> FastPaths = new()
    {
        ["chi_data"] = """
            (ptr %object) alwaysinline {
              %data = getelementptr inbounds i8, ptr %object, i64 16
              ret ptr %data
            }
            """,
        ["chi_weak_clear"] = """
            (ptr %object) alwaysinline {
              %extraField = getelementptr inbounds i8, ptr %object, i64 16
              %extra = load ptr, ptr %extraField
              %nothing = icmp eq ptr %extra, null
              br i1 %nothing, label %done, label %slow
            slow:
              call void @"chi_weak_clear"(ptr %object)
              ret void
            done:
              ret void
            }
            """,
        ["chi_list_length"] = """
            (ptr %list) alwaysinline {
              %field = getelementptr inbounds i8, ptr %list, i64 16
              %length = load i64, ptr %field
              ret i64 %length
            }
            """,
        ["chi_list_at"] = """
            (ptr %list, i64 %index) alwaysinline {
              %lengthField = getelementptr inbounds i8, ptr %list, i64 16
              %length = load i64, ptr %lengthField
              %inside = icmp ult i64 %index, %length
              br i1 %inside, label %fast, label %slow
            fast:
              %sizeField = getelementptr inbounds i8, ptr %list, i64 32
              %size = load i64, ptr %sizeField
              %elementsField = getelementptr inbounds i8, ptr %list, i64 $ELEMENTS$
              %elements = load ptr, ptr %elementsField
              %offset = mul i64 %index, %size
              %address = getelementptr inbounds i8, ptr %elements, i64 %offset
              ret ptr %address
            slow:
              call ptr @"chi_list_at"(ptr %list, i64 %index) noreturn
              unreachable
            }
            """,
        ["chi_list_unique"] = """
            (ptr %place) alwaysinline {
              %list = load ptr, ptr %place
              %count = load i64, ptr %list
              %only = icmp eq i64 %count, 1
              br i1 %only, label %done, label %slow
            slow:
              call void @"chi_list_unique"(ptr %place)
              ret void
            done:
              ret void
            }
            """,
        ["chi_retain"] = """
            (ptr %object) alwaysinline {
              %present = icmp ne ptr %object, null
              br i1 %present, label %check, label %done
            check:
              %count = load i64, ptr %object
              %ordinary = icmp ult i64 %count, 9223372036854775807
              br i1 %ordinary, label %fast, label %slow
            fast:
              %more = add nuw nsw i64 %count, 1
              store i64 %more, ptr %object
              ret void
            slow:
              call void @"chi_retain"(ptr %object)
              ret void
            done:
              ret void
            }
            """,
        ["chi_release"] = """
            (ptr %object) alwaysinline {
              %present = icmp ne ptr %object, null
              br i1 %present, label %check, label %done
            check:
              %count = load i64, ptr %object
              %shared = icmp sgt i64 %count, 1
              br i1 %shared, label %fast, label %slow
            fast:
              %less = sub nsw i64 %count, 1
              store i64 %less, ptr %object
              ret void
            slow:
              call void @"chi_release"(ptr %object)
              ret void
            done:
              ret void
            }
            """,
    };
    private string String(string value)
    {
        if (literals.TryGetValue(value, out var existing)) { return existing; }
        var bytes = Encoding.UTF8.GetBytes(value + '\0');
        var name = Global("chi.literal." + literalId++);
        var characters = value.EnumerateRunes().Count();
        globals.Add($"{name} = private constant {{ i64, ptr, i64, i64, [{bytes.Length} x i8] }} " +
            $"{{ i64 -1, ptr null, i64 {bytes.Length - 1}, i64 {characters}, [{bytes.Length} x i8] c\"{string.Concat(bytes.Select(item => "\\" + item.ToString("X2", CultureInfo.InvariantCulture)))}\" }}, align 8");
        literals.Add(value, name);
        return name;
    }
    private string Constant(ConstantValue value)
    {
        if (value.Value is null) { return "zeroinitializer"; }
        if (value.Value is BigInteger integer) { return integer.ToString(CultureInfo.InvariantCulture); }
        if (value.Value is bool boolean) { return boolean ? "true" : "false"; }
        if (value.Value is double floating) { return "0x" + unchecked((ulong)BitConverter.DoubleToInt64Bits(floating)).ToString("X16", CultureInfo.InvariantCulture); }
        if (value.Value is string text) { return String(text); }
        if (value.Value is ConstantValue optional) { return Nullable(Types.Optional(optional.Type)) ? Constant(optional) : "{ i1 true, " + T(optional.Type) + " " + Constant(optional) + " }"; }
        if (value.Value is EnumConstant enumeration)
        {
            var payload = "null";
            if (enumeration.Fields.Count > 0)
            {
                var name = Global("chi.enum.constant." + literalId++);
                var body = "{ " + string.Join(", ", enumeration.Fields.Select(field => T(field.Type))) + " }";
                globals.Add($"{name} = private constant {{ i64, ptr, {body} }} {{ i64 -1, ptr null, {body} {{ " +
                    string.Join(", ", enumeration.Fields.Select(field => T(field.Type) + " " + Constant(field))) + " } }");
                payload = name;
            }
            return $"{{ i32 {enumeration.Case.Tag}, ptr {payload} }}";
        }
        var values = (ConstantValue[])value.Value;
        if (value.Type.Kind is TypeKind.Map or TypeKind.Set) { return MapConstant(value.Type, values); }
        if (value.Type.Kind == TypeKind.List)
        {
            var element = value.Type.Element!;
            var dataName = Global("chi.list.data." + literalId++);
            globals.Add($"{dataName} = private constant [{values.Length} x {T(element)}] [" + string.Join(", ", values.Select(item => T(element) + " " + Constant(item))) + "]");
            var listName = Global("chi.list.constant." + literalId++);
            globals.Add($"{listName} = private constant {{ i64, ptr, i64, i64, i64, ptr, ptr, ptr }} " +
                $"{{ i64 -1, ptr null, i64 {values.Length}, i64 {values.Length}, i64 {Size(element)}, ptr {RetainHelper(element)}, ptr {ReleaseHelper(element)}, ptr {dataName} }}");
            return listName;
        }
        if (value.Type.Kind == TypeKind.Array) { return "[" + string.Join(", ", values.Select(item => T(value.Type.Element!) + " " + Constant(item))) + "]"; }
        return "{ " + string.Join(", ", values.Select(item => T(item.Type) + " " + Constant(item))) + " }";
    }
    // A constant map or set is immortal static data with no hash index; the runtime searches it
    // linearly and makes an indexed copy before any change (see chi_map in chi_runtime.h).
    private string MapConstant(TypeSymbol type, ConstantValue[] values)
    {
        var isMap = type.Kind == TypeKind.Map;
        var keyType = isMap ? type.Elements[0] : type.Element!;
        var valueType = isMap ? type.Elements[1] : null;
        var keys = new List<ConstantValue>();
        var items = new List<ConstantValue>();
        for (var index = 0; index < values.Length; index += isMap ? 2 : 1)
        {
            var key = values[index];
            var existing = keys.FindIndex(item => ConstantEvaluator.Format(item, true) == ConstantEvaluator.Format(key, true));
            if (existing < 0) { keys.Add(key); if (isMap) { items.Add(values[index + 1]); } }
            else if (isMap) { items[existing] = values[index + 1]; }
        }
        string Array(TypeSymbol element, List<ConstantValue> entries)
        {
            if (entries.Count == 0) { return "null"; }
            var name = Global("chi.map.data." + literalId++);
            globals.Add($"{name} = private constant [{entries.Count} x {T(element)}] [" + string.Join(", ", entries.Select(item => T(element) + " " + Constant(item))) + "]");
            return name;
        }
        var keyArray = Array(keyType, keys);
        var valueArray = valueType is null ? "null" : Array(valueType, items);
        var mapName = Global("chi.map.constant." + literalId++);
        globals.Add($"{mapName} = private constant {{ i64, ptr, i64, i64, i64, i64, ptr, ptr, ptr, ptr, ptr, ptr, ptr, ptr, ptr, i64 }} " +
            $"{{ i64 -1, ptr null, i64 {keys.Count}, i64 {keys.Count}, i64 {Size(keyType)}, i64 {(valueType is null ? "0" : Size(valueType))}, " +
            $"ptr {RetainHelper(keyType)}, ptr {ReleaseHelper(keyType)}, ptr {(valueType is null ? "null" : RetainHelper(valueType))}, ptr {(valueType is null ? "null" : ReleaseHelper(valueType))}, " +
            $"ptr {HashFunction(keyType)}, ptr {EqualFunction(keyType)}, ptr {keyArray}, ptr {valueArray}, ptr null, i64 0 }}");
        return mapName;
    }
    private string Signature(FunctionSymbol function) => function.ExternName is not null ? string.Join(", ", function.Parameters.Select((parameter, index) => $"{CType(parameter.Type)} %p{index}")) : "ptr %env, ptr %error" +
        string.Concat(function.Parameters.Select((parameter, index) => $", {(parameter.Mutable ? "ptr" : T(parameter.Type))} %p{index}, i1 %has{index}"));
    private string CallableSignature(TypeSymbol type) => "ptr, ptr" + string.Concat(type.Elements.Select((parameter, index) => $", {(type.MutableParameters[index] ? "ptr" : T(parameter))}, i1"));

    private void EmitFunction(FunctionSymbol symbol)
    {
        current = new(symbol, new(symbol.LinkName, T(symbol.ReturnType), Signature(symbol)), "%error");
        BeginDebug(symbol);
        foreach (var capture in symbol.Captures.Select((capture, index) => (capture, index)))
        {
            var data = RawCall("ptr", "chi_data", "ptr %env");
            var environmentType = "{ " + string.Join(", ", symbol.Captures.Select(item => T(item.Copy.Type))) + " }";
            var address = F.Value($"getelementptr {environmentType}, ptr {data}, i32 0, i32 {capture.index}");
            current.Variables.Add(capture.capture.Copy, new(address, capture.capture.Copy.Type));
            DeclareVariable(capture.capture.Copy, address, false);
        }
        foreach (var (parameter, index) in symbol.Parameters.Select((parameter, index) => (parameter, index)))
        {
            if (parameter.Mutable)
            {
                current.Variables.Add(parameter, new("%p" + index, parameter.Type));
                DeclareVariable(parameter, "%p" + index, true);
            }
            else
            {
                var address = AllocateLocal(parameter);
                RetainRaw("%p" + index, parameter.Type);
                F.Emit($"store {T(parameter.Type)} %p{index}, ptr {address}");
            }
        }
        // Before the defaults, because a task that one of them spawns is the function's own too (17.3).
        if (symbol.Spawns && unit.Concurrent) { current.ScopeMarker = RawCall("i64", "chi_scope_enter"); }
        for (var index = 0; index < symbol.Defaults.Count; index++)
        {
            if (symbol.Defaults[index] is not { } expression) { continue; }
            var compute = F.Fresh("default");
            var ready = F.Fresh("provided");
            F.Branch("%has" + index, ready, compute);
            F.Mark(compute);
            // The caller's statement doesn't show what a default reads, so it takes the lock itself (17.6).
            Protected([expression], () =>
            {
                var value = EmitExpression(expression);
                if (!F.Dead) { Store(current.Variables[symbol.Parameters[index]], value); }
            });
            if (!F.Dead) { F.Branch(ready); }
            F.Mark(ready);
        }
        if (SharedMethod(symbol))
        {
            // The caller keeps the object alive for the whole call, after the locals are released.
            current.SharedThis = F.Value($"load ptr, ptr {current.Variables[symbol.Parameters[0]].Ir}");
            RawCall("void", "chi_object_lock", "ptr " + current.SharedThis);
        }
        EmitBlock(symbol.Body!);
        if (!F.Dead && symbol.ReturnType.Kind == TypeKind.Never) { F.Emit("unreachable"); }
        if (!F.Dead) { CleanupAll(); EmitReturn(NoValue(symbol.ReturnType) ? null : "zeroinitializer"); }
        functions.Add(F.ToString());
    }
    // `void` and `never` calls give no LLVM value.
    private static bool NoValue(TypeSymbol type) => type.Kind is TypeKind.Void or TypeKind.Never;
    private bool SharedMethod(FunctionSymbol symbol) => unit.Concurrent && symbol.HasThis && symbol.OwnerType is { Kind: TypeKind.Class, IsShared: true } && symbol.Kind != FunctionKind.Destructor;
    // Every return leaves the function's task scope and releases a shared object's lock first (17.3, 14.6).
    private void EmitReturn(string? value)
    {
        var symbol = current.Symbol!;
        if (current.ScopeMarker is { } marker)
        {
            LeavesErrorHere();
            var failure = RawCall("ptr", "chi_scope_exit", "i64 " + marker);
            var pending = F.Value($"load ptr, ptr {current.Error}");
            var keep = F.Value($"icmp ne ptr {pending}, null");
            var chosen = F.Value($"select i1 {keep}, ptr {pending}, ptr {failure}");
            F.Emit($"store ptr {chosen}, ptr {current.Error}");
            var drop = F.Value($"select i1 {keep}, ptr {failure}, ptr null");
            RawCall("void", "chi_release", "ptr " + drop);
            if (value is not (null or "zeroinitializer") && NeedsRelease(symbol.ReturnType))
            {
                // A task's error takes the place of the value, which the caller never gets then.
                var failed = F.Fresh("return.failed"); var ready = F.Fresh("return.ready");
                F.Branch(F.Value($"icmp ne ptr {chosen}, null"), failed, ready);
                F.Mark(failed);
                ReleaseRaw(value, symbol.ReturnType);
                Leave("zeroinitializer");
                F.Mark(ready);
            }
        }
        Leave(value);

        void Leave(string? result)
        {
            if (current.SharedThis is { } shared) { RawCall("void", "chi_object_unlock", "ptr " + shared); }
            F.Emit(result is null ? "ret void" : $"ret {T(symbol.ReturnType)} {result}");
        }
    }

    // A test program's entry point runs the test its first argument numbers, each through an entry
    // of its own.
    private void EmitTestEntry(IReadOnlyList<FunctionSymbol> tests)
    {
        for (var index = 0; index < tests.Count; index++) { EmitEntry(tests[index], "chi.test." + index); }
        current = new(null, new IrFunction("chi_main", "i64", ""), "null");
        var selected = RawCall("i64", "chi_test_index");
        var labels = tests.Select(_ => F.Fresh("test")).ToArray();
        var missing = F.Fresh("missing");
        F.Emit($"switch i64 {selected}, label %{missing} [{string.Concat(labels.Select((label, index) => $" i64 {index}, label %{label}"))} ]");
        for (var index = 0; index < tests.Count; index++)
        {
            F.Mark(labels[index]);
            F.Emit("ret i64 " + F.Value($"call i64 {Global("chi.test." + index)}()"));
        }
        F.Mark(missing);
        RawCall("void", "chi_trap_string", "ptr " + String("a test program runs the test whose number is its first argument"));
        F.Emit("unreachable");
        functions.Add(F.ToString());
    }

    private void EmitEntry(FunctionSymbol entry, string name)
    {
        var ir = new IrFunction(name, "i64", "");
        var error = ir.Slot("ptr");
        current = new(entry, ir, error);
        // Debug builds report objects still alive when the program ends (18.5).
        if (!release) { RawCall("void", "chi_leak_start"); }
        var arguments = new List<Value>();
        if (entry.Parameters.Count == 1) { arguments.Add(Own(RawCall("ptr", "chi_args"), entry.Parameters[0].Type)); }
        var callArguments = new List<string> { "ptr null", "ptr " + error };
        for (var index = 0; index < arguments.Count; index++) { callArguments.Add(T(arguments[index].Type) + " " + arguments[index].Ir); callArguments.Add("i1 true"); }
        var call = $"call {T(entry.ReturnType)} {Global(entry.LinkName)}({string.Join(", ", callArguments)})";
        var result = entry.ReturnType == Types.Void ? "0" : F.Value(call);
        if (entry.ReturnType == Types.Void) { F.Emit(call); }
        foreach (var argument in arguments) { Release(argument); }
        var pending = F.Value($"load ptr, ptr {error}");
        var failed = F.Fresh("failed");
        var ready = F.Fresh("finished");
        F.Branch(F.Value($"icmp ne ptr {pending}, null"), failed, ready);
        F.Mark(failed);
        RawCall("void", "chi_error_print", "ptr " + pending, "i32 " + (release ? "0" : "1"));
        RawCall("void", "chi_release", "ptr " + pending);
        CleanupGlobals();
        CleanupAll();
        F.Emit("ret i64 1");
        F.Mark(ready);
        CleanupGlobals();
        CleanupAll();
        F.Emit("ret i64 " + result);
        functions.Add(F.ToString());
    }
    private void CleanupGlobals()
    {
        foreach (var variable in unit.Globals.Where(variable => variable.Mutable && NeedsRelease(variable.Type)))
        {
            var address = Global(GlobalName(variable));
            ReleaseRaw(F.Value($"load {T(variable.Type)}, ptr {address}"), variable.Type);
            F.Emit($"store {T(variable.Type)} zeroinitializer, ptr {address}");
        }
    }
    private bool NeedsRelease(TypeSymbol type) => type.Heap || type.Kind is TypeKind.Enum or TypeKind.Function or TypeKind.Interface ||
        type.Kind == TypeKind.Array && NeedsRelease(type.Element!) ||
        type.Kind == TypeKind.Optional && NeedsRelease(type.Element!) ||
        type.Kind == TypeKind.Struct && type.Fields.Any(field => NeedsRelease(field.Type)) ||
        type.Kind == TypeKind.Tuple && type.Elements.Any(NeedsRelease);
    private Value Own(string value, TypeSymbol type)
    {
        if (!NeedsRelease(type) || F.Dead) { return new(value, type); }
        var slot = F.Slot(T(type));
        F.Emit($"store {T(type)} {value}, ptr {slot}");
        current.Temps.Add(new(slot, type));
        return new(value, type, slot);
    }
    private string Take(Value value)
    {
        if (value.Owner is not null) { F.Emit($"store {T(value.Type)} zeroinitializer, ptr {value.Owner}"); }
        return value.Ir;
    }
    private void Release(Value value)
    {
        if (value.Owner is null || F.Dead) { return; }
        var stored = F.Value($"load {T(value.Type)}, ptr {value.Owner}");
        ReleaseRaw(stored, value.Type);
        F.Emit($"store {T(value.Type)} zeroinitializer, ptr {value.Owner}");
    }
    private string AllocateLocal(VariableSymbol variable)
    {
        var slot = F.Slot(T(variable.Type));
        current.Variables[variable] = new(slot, variable.Type);
        current.Scopes[^1].Add(new(slot, variable.Type));
        DeclareVariable(variable, slot, true);
        return slot;
    }
    private void Store(Place place, Value value)
    {
        if (NeedsRelease(place.Type)) { ReleaseRaw(F.Value($"load {T(place.Type)}, ptr {place.Ir}"), place.Type); }
        F.Emit($"store {T(place.Type)} {Take(value)}, ptr {place.Ir}");
    }
    private Value Read(Place place)
    {
        var value = F.Value($"load {T(place.Type)}, ptr {place.Ir}");
        RetainRaw(value, place.Type);
        return Own(value, place.Type);
    }
    private void CleanupScopes(int depth)
    {
        for (var index = current.Scopes.Count - 1; index >= depth; index--)
        {
            foreach (var local in current.Scopes[index].AsEnumerable().Reverse())
            {
                if (local.Borrowed || !NeedsRelease(local.Type)) { continue; }
                ReleaseRaw(F.Value($"load {T(local.Type)}, ptr {local.Ir}"), local.Type);
                F.Emit($"store {T(local.Type)} zeroinitializer, ptr {local.Ir}");
            }
        }
    }
    private void CleanupAll()
    {
        CleanupScopes(0);
        foreach (var temp in current.Temps)
        {
            ReleaseRaw(F.Value($"load {T(temp.Type)}, ptr {temp.Ir}"), temp.Type);
            F.Emit($"store {T(temp.Type)} zeroinitializer, ptr {temp.Ir}");
        }
    }
    private string Address(Value value)
    {
        if (value.Owner is not null) { return value.Owner; }
        var slot = F.Slot(T(value.Type));
        F.Emit($"store {T(value.Type)} {value.Ir}, ptr {slot}");
        return slot;
    }
    private Value BranchValue(string condition, TypeSymbol type, Func<Value> then, Func<Value> otherwise)
    {
        var yes = F.Fresh("yes");
        var no = F.Fresh("no");
        var end = F.Fresh("merge");
        var slot = type.Kind is TypeKind.Void or TypeKind.Never ? null : F.Slot(T(type));
        if (slot is not null && NeedsRelease(type)) { current.Temps.Add(new(slot, type)); }
        var reachable = false;
        F.Branch(condition, yes, no);
        F.Mark(yes);
        var first = then();
        if (!F.Dead) { if (slot is not null) { F.Emit($"store {T(type)} {Take(first)}, ptr {slot}"); } reachable = true; F.Branch(end); }
        F.Mark(no);
        var second = otherwise();
        if (!F.Dead) { if (slot is not null) { F.Emit($"store {T(type)} {Take(second)}, ptr {slot}"); } reachable = true; F.Branch(end); }
        F.Mark(end);
        if (!reachable) { F.Emit("unreachable"); return new("zeroinitializer", type); }
        return slot is null ? new("zeroinitializer", type) : new(F.Value($"load {T(type)}, ptr {slot}"), type, NeedsRelease(type) ? slot : null);
    }
    private void TrapIf(string bad, string message)
    {
        var trapped = F.Fresh("trap");
        var ready = F.Fresh("checked");
        F.Branch(bad, trapped, ready);
        F.Mark(trapped);
        RawCall("void", "chi_trap_string", "ptr " + String(message));
        F.Emit("unreachable");
        F.Mark(ready);
    }
}
