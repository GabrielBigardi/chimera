namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    private readonly List<string> metadata = [];
    private readonly Dictionary<string, int> debugFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Scope, int Line, int Column), int> debugLocations = [];
    private int compileUnit;
    private int subroutineType;
    private readonly List<int> debugFlags = [];
    private readonly Dictionary<string, int> debugTypes = new(StringComparer.Ordinal);
    private int? stringObject;

    private int Metadata(string definition)
    {
        var id = metadata.Count;
        metadata.Add($"!{id} = {definition}");
        return id;
    }
    private int DebugFile(SourceText source)
    {
        var path = Path.GetFullPath(source.Path);
        if (debugFiles.TryGetValue(path, out var id)) { return id; }
        id = Metadata($"!DIFile(filename: \"{Escape(Path.GetFileName(path))}\", directory: \"{Escape(Path.GetDirectoryName(path)!)}\")");
        debugFiles.Add(path, id);
        return id;
    }
    private void InitializeDebug()
    {
        if (release) { return; }
        var file = DebugFile(unit.Modules[0].Syntax.Source);
        compileUnit = Metadata($"distinct !DICompileUnit(language: DW_LANG_C, file: !{file}, producer: \"Chimera 0.2.0\", isOptimized: false, runtimeVersion: 0, emissionKind: FullDebug)");
        subroutineType = Metadata("!DISubroutineType(types: !{})");
        debugFlags.Add(Metadata("!{i32 2, !\"Debug Info Version\", i32 3}"));
        debugFlags.Add(Metadata(target.ObjectFormat == "COFF" ? "!{i32 2, !\"CodeView\", i32 1}" : "!{i32 2, !\"Dwarf Version\", i32 4}"));
    }
    private void BeginDebug(FunctionSymbol symbol)
    {
        if (release) { return; }
        var file = DebugFile(symbol.Module.Syntax.Source);
        var line = symbol.Module.Syntax.Source.GetLine(symbol.Span).Line;
        // Debuggers show this name in the call stack: a function's own, or `Type.method`.
        var shown = symbol.Test?.Name ?? (symbol.OwnerType is { } owner ? $"{Types.Display(owner)}.{symbol.Name}" : symbol.Name);
        F.Subprogram = Metadata($"distinct !DISubprogram(name: \"{Escape(shown)}\", scope: !{file}, file: !{file}, line: {line}, type: !{subroutineType}, scopeLine: {line}, spFlags: DISPFlagDefinition, unit: !{compileUnit})");
        SetDebugLocation(symbol.Span);
    }
    private void SetDebugLocation(SourceSpan span)
    {
        if (F.Subprogram is not { } scope || current.Symbol is null) { return; }
        var (line, column, _) = current.Symbol.Module.Syntax.Source.GetLine(span);
        var key = (scope, line, column);
        if (!debugLocations.TryGetValue(key, out var location))
        {
            location = Metadata($"!DILocation(line: {line}, column: {column}, scope: !{scope})");
            debugLocations.Add(key, location);
        }
        F.Location = location;
    }
    // Debug builds describe each local variable and parameter, so a debugger can show them.
    private void DeclareVariable(VariableSymbol variable, string address, bool entry)
    {
        if (release || F.Subprogram is not { } scope || current.Symbol is not { } symbol || variable.Name.Length == 0 ||
            variable.Name.StartsWith('$') || variable.Name.StartsWith('(') || variable.Type.Kind is TypeKind.Void or TypeKind.Never)
        { return; }
        var source = symbol.Module.Syntax.Source;
        var file = DebugFile(source);
        var line = source.GetLine(variable.Span).Line;
        var argument = variable.Parameter ? symbol.Parameters.IndexOf(variable) : -1;
        var description = Metadata($"!DILocalVariable(name: \"{Escape(variable.Name)}\"{(argument >= 0 ? $", arg: {argument + 1}" : "")}, scope: !{scope}, file: !{file}, line: {line}, type: !{DebugType(variable.Type)})");
        var location = Metadata($"!DILocation(line: {line}, column: 1, scope: !{scope})");
        declarations.TryAdd("llvm.dbg.declare", "declare void @llvm.dbg.declare(metadata, metadata, metadata)");
        F.Declare($"call void @llvm.dbg.declare(metadata ptr {address}, metadata !{description}, metadata !DIExpression()), !dbg !{location}", entry);
    }

    private int ReserveMetadata()
    {
        metadata.Add("");
        return metadata.Count - 1;
    }

    // LLVM's layout of a value of `type`, as T(type) lays it out.
    private (long Size, long Align) ValueLayout(TypeSymbol type) => type.Kind switch
    {
        TypeKind.Boolean => (1, 1),
        TypeKind.Integer or TypeKind.Character or TypeKind.Float => (type.Bits / 8, type.Bits / 8),
        TypeKind.Interface or TypeKind.Function or TypeKind.Enum => (16, 8),
        TypeKind.Range => (24, 8),
        TypeKind.Array => (ValueLayout(type.Element!).Size * type.Length, ValueLayout(type.Element!).Align),
        TypeKind.Optional when Nullable(type) => (8, 8),
        TypeKind.Optional => Aggregate([Types.Bool, type.Element!], false) is var optional ? (optional.Size, optional.Align) : default,
        TypeKind.Tuple => Aggregate(type.Elements, false) is var tuple ? (tuple.Size, tuple.Align) : default,
        TypeKind.Struct => Aggregate(type.Fields.Select(field => field.Type), (type.Definition ?? type).Packed) is var structure ? (structure.Size, structure.Align) : default,
        _ => (8, 8)
    };

    private (long Size, long Align, long[] Offsets) Aggregate(IEnumerable<TypeSymbol> members, bool packed)
    {
        long offset = 0, align = 1;
        var offsets = new List<long>();
        foreach (var member in members)
        {
            var (size, alignment) = ValueLayout(member);
            if (!packed) { offset = (offset + alignment - 1) / alignment * alignment; align = Math.Max(align, alignment); }
            offsets.Add(offset);
            offset += size;
        }
        return (packed ? offset : (offset + align - 1) / align * align, packed ? 1 : align, offsets.ToArray());
    }

    private string Member(int scope, string name, TypeSymbol type, long offset) =>
        $"!DIDerivedType(tag: DW_TAG_member, name: \"{Escape(name)}\", scope: !{scope}, baseType: !{DebugType(type)}, size: {ValueLayout(type).Size * 8}, offset: {offset * 8})";

    private int Structure(int id, string name, long size, IEnumerable<string> members)
    {
        var elements = members.Select(Metadata).Select(member => "!" + member).ToArray();
        metadata[id] = $"!{id} = distinct !DICompositeType(tag: DW_TAG_structure_type, name: \"{Escape(name)}\", size: {size * 8}, elements: !{{{string.Join(", ", elements)}}})";
        return id;
    }

    private int Pointer(int target, string? name = null)
    {
        var pointer = Metadata($"!DIDerivedType(tag: DW_TAG_pointer_type, baseType: {(target < 0 ? "null" : "!" + target)}, size: 64)");
        return name is null ? pointer : Metadata($"!DIDerivedType(tag: DW_TAG_typedef, name: \"{Escape(name)}\", baseType: !{pointer})");
    }

    // A string is a pointer to a header, its length in bytes and characters, and its UTF-8 bytes,
    // which end in a NUL, so debuggers can show them as text (editors/vscode has formatters).
    private int StringObject()
    {
        if (stringObject is { } known) { return known; }
        var id = ReserveMetadata();
        stringObject = id;
        var text = Metadata($"!DICompositeType(tag: DW_TAG_array_type, baseType: !{DebugType(Types.Names["u8"])}, size: 0, elements: !{{!DISubrange(count: 0)}})");
        Structure(id, "chimera::string", 32, [
            Member(id, "byteLength", Types.Int, 16),
            Member(id, "length", Types.Int, 24),
            $"!DIDerivedType(tag: DW_TAG_member, name: \"text\", scope: !{id}, baseType: !{text}, size: 0, offset: 256)",
        ]);
        return id;
    }

    private int DebugType(TypeSymbol type)
    {
        var key = TypeKey(type);
        if (debugTypes.TryGetValue(key, out var known)) { return known; }
        var name = Types.Display(type);
        var id = ReserveMetadata();
        debugTypes[key] = id;
        switch (type.Kind)
        {
            case TypeKind.Boolean: metadata[id] = $"!{id} = !DIBasicType(name: \"bool\", size: 8, encoding: DW_ATE_boolean)"; break;
            case TypeKind.Character: metadata[id] = $"!{id} = !DIBasicType(name: \"char\", size: 32, encoding: DW_ATE_UTF)"; break;
            case TypeKind.Integer:
                metadata[id] = $"!{id} = !DIBasicType(name: \"{Escape(name)}\", size: {type.Bits}, encoding: {(type.Unsigned ? "DW_ATE_unsigned" : "DW_ATE_signed")})";
                break;
            case TypeKind.Float: metadata[id] = $"!{id} = !DIBasicType(name: \"{Escape(name)}\", size: {type.Bits}, encoding: DW_ATE_float)"; break;
            case TypeKind.String: Alias(id, name, Pointer(StringObject())); break;
            case TypeKind.List:
            {
                // length and capacity follow the header; the elements' address is at byte 56.
                var list = ReserveMetadata();
                Structure(list, $"chimera::list<{name[..^2]}>", 64, [
                    Member(list, "length", Types.Int, 16),
                    Member(list, "capacity", Types.Int, 24),
                    $"!DIDerivedType(tag: DW_TAG_member, name: \"elements\", scope: !{list}, baseType: !{Pointer(DebugType(type.Element!))}, size: 64, offset: 448)",
                ]);
                Alias(id, name, Pointer(list));
                break;
            }
            case TypeKind.Map or TypeKind.Set:
            {
                var map = ReserveMetadata();
                Structure(map, $"chimera::{(type.Kind == TypeKind.Map ? "map" : "set")}<{name[(name.IndexOf('<') + 1)..^1]}>", 24, [Member(map, "length", Types.Int, 16)]);
                Alias(id, name, Pointer(map));
                break;
            }
            // An optional reference is the reference's pointer, null for none.
            case TypeKind.Optional when Nullable(type): Alias(id, name, DebugType(type.Element!)); break;
            case TypeKind.Optional:
            {
                var (size, _, offsets) = Aggregate([Types.Bool, type.Element!], false);
                Structure(id, name, size, [Member(id, "present", Types.Bool, offsets[0]), Member(id, "value", type.Element!, offsets[1])]);
                break;
            }
            case TypeKind.Tuple:
            {
                var (size, _, offsets) = Aggregate(type.Elements, false);
                Structure(id, name, size, type.Elements.Select((element, index) => Member(id, $"item{index}", element, offsets[index])));
                break;
            }
            case TypeKind.Struct:
            {
                var (size, _, offsets) = Aggregate(type.Fields.Select(field => field.Type), (type.Definition ?? type).Packed);
                Structure(id, name, size, type.Fields.Select((field, index) => Member(id, field.Name, field.Type, offsets[index])));
                break;
            }
            case TypeKind.Class:
            {
                // The object, in a debug build: a header, then two hidden words (ClassType) and the fields.
                var (_, _, offsets) = Aggregate(new[] { Types.Int, Types.Int }.Concat(type.Fields.Select(field => field.Type)), false);
                var size = 16 + Aggregate(new[] { Types.Int, Types.Int }.Concat(type.Fields.Select(field => field.Type)), false).Size;
                var instance = ReserveMetadata();
                Structure(instance, name, size, type.Fields.Select((field, index) => Member(instance, field.Name, field.Type, 16 + offsets[index + 2])));
                Alias(id, name, Pointer(instance));
                break;
            }
            case TypeKind.Enum:
            {
                var cases = type.Cases.Select((item, index) => $"!DIEnumerator(name: \"{Escape(item.Name)}\", value: {index})");
                var tag = Metadata($"!DICompositeType(tag: DW_TAG_enumeration_type, name: \"{Escape(name)}.Case\", baseType: !{DebugType(Types.Names["i32"])}, size: 32, elements: !{{{string.Join(", ", cases)}}})");
                Structure(id, name, 16, [
                    $"!DIDerivedType(tag: DW_TAG_member, name: \"case\", scope: !{id}, baseType: !{tag}, size: 32, offset: 0)",
                    $"!DIDerivedType(tag: DW_TAG_member, name: \"payload\", scope: !{id}, baseType: !{Pointer(-1)}, size: 64, offset: 64)",
                ]);
                break;
            }
            case TypeKind.Range:
                Structure(id, "range", 24, [Member(id, "start", Types.Int, 0), Member(id, "end", Types.Int, 8), Member(id, "inclusive", Types.Bool, 16)]);
                break;
            case TypeKind.Array:
                metadata[id] = $"!{id} = !DICompositeType(tag: DW_TAG_array_type, baseType: !{DebugType(type.Element!)}, size: {ValueLayout(type).Size * 8}, elements: !{{!DISubrange(count: {type.Length})}})";
                break;
            case TypeKind.Function or TypeKind.Interface:
                Structure(id, name, 16, [
                    $"!DIDerivedType(tag: DW_TAG_member, name: \"code\", scope: !{id}, baseType: !{Pointer(-1)}, size: 64, offset: 0)",
                    $"!DIDerivedType(tag: DW_TAG_member, name: \"data\", scope: !{id}, baseType: !{Pointer(-1)}, size: 64, offset: 64)",
                ]);
                break;
            case TypeKind.Pointer: Alias(id, name, Pointer(type.Element is { Kind: not (TypeKind.Void or TypeKind.Never) } element ? DebugType(element) : -1)); break;
            default: Alias(id, name, Pointer(-1)); break;
        }
        return id;
    }

    // A named type for `id` that stands for `target`, so debuggers show Chimera's type names.
    private void Alias(int id, string name, int target) =>
        metadata[id] = $"!{id} = !DIDerivedType(tag: DW_TAG_typedef, name: \"{Escape(name)}\", baseType: !{target})";

}
