namespace Chimera.Compiler;

internal enum CPassing { Direct, Coerced, Indirect }

// How one value crosses a C call. Coerced values are reloaded from memory as `Parts`, one LLVM
// value per part; indirect values travel through a pointer to a copy (`byval` on System V), and an
// indirect result is written through a hidden `sret` pointer.
internal sealed record CValue(CPassing Kind, IReadOnlyList<string> Parts, bool ByValue)
{
    public static CValue Direct { get; } = new(CPassing.Direct, [], false);
    public static CValue Indirect(bool byValue) => new(CPassing.Indirect, [], byValue);
    public static CValue Coerced(params string[] parts) => new(CPassing.Coerced, parts, false);
}

// LLVM passes an aggregate as separate values, which isn't what C compilers do, so structs that
// cross a C call (19.3, 19.6) are lowered here the way Clang lowers them for each target: the
// Windows x64 convention, the System V x86-64 convention (Linux and macOS), AAPCS64 (Linux,
// macOS and Windows on ARM64, which agree for functions that aren't variadic), and WebAssembly's
// C convention, where pointers are 4 bytes.
internal sealed class CAbi(string triple)
{
    private enum Convention { Windows64, SystemV, Arm64, Wasm }

    private readonly Convention convention = triple.StartsWith("wasm32", StringComparison.Ordinal) ? Convention.Wasm :
        !triple.StartsWith("x86_64", StringComparison.Ordinal) ? Convention.Arm64 :
        triple.Contains("windows", StringComparison.Ordinal) ? Convention.Windows64 : Convention.SystemV;
    private long PointerBytes => convention == Convention.Wasm ? 4 : 8;

    public (long Size, long Alignment) LayoutOf(TypeSymbol type) => Layout(type, PointerBytes);
    public long CoercedBytesOf(TypeSymbol type, IReadOnlyList<string> parts) => CoercedBytes(type, parts, PointerBytes);

    // WebAssembly passes and returns a struct of one scalar as that scalar, and any other struct
    // through a pointer: to a copy for an argument, to the caller's memory for a result.
    private CValue? WasmScalar(TypeSymbol type)
    {
        var leaves = Leaves(type, PointerBytes);
        if (leaves.Count != 1 || Layout(type, PointerBytes).Size != Layout(leaves[0].Type, PointerBytes).Size) { return null; }
        var leaf = leaves[0].Type;
        return CValue.Coerced(leaf.Kind switch
        {
            TypeKind.Pointer => "ptr",
            TypeKind.Float => leaf.Bits == 32 ? "float" : "double",
            TypeKind.Boolean => "i8",
            _ => $"i{leaf.Bits}"
        });
    }

    public (CValue Result, CValue[] Parameters) Classify(TypeSymbol result, IReadOnlyList<TypeSymbol> parameters)
    {
        // System V passes a struct in registers only if all of it fits in the ones still free.
        var freeIntegers = 6;
        var freeVectors = 8;
        var lowered = result.Kind == TypeKind.Struct ? ClassifyResult(result) : CValue.Direct;
        if (lowered.Kind == CPassing.Indirect) { freeIntegers--; }
        var arguments = new CValue[parameters.Count];
        for (var index = 0; index < parameters.Count; index++)
        {
            var type = parameters[index];
            if (type.Kind != TypeKind.Struct)
            {
                if (type.Kind == TypeKind.Float) { freeVectors--; } else { freeIntegers--; }
                arguments[index] = CValue.Direct;
                continue;
            }
            arguments[index] = ClassifyParameter(type, ref freeIntegers, ref freeVectors);
        }
        return (lowered, arguments);
    }

    private CValue ClassifyParameter(TypeSymbol type, ref int freeIntegers, ref int freeVectors)
    {
        var size = Layout(type).Size;
        switch (convention)
        {
            case Convention.Wasm:
                return WasmScalar(type) ?? CValue.Indirect(byValue: true);
            case Convention.Windows64:
                return size is 1 or 2 or 4 or 8 ? CValue.Coerced($"i{size * 8}") : CValue.Indirect(byValue: false);
            case Convention.Arm64:
                if (Homogeneous(type) is var (count, element)) { return CValue.Coerced($"[{count} x {element}]"); }
                if (size <= 16) { return CValue.Coerced(size <= 8 ? "i64" : "[2 x i64]"); }
                return CValue.Indirect(byValue: false);
            default:
                var parts = SystemVParts(type);
                if (parts is null) { return CValue.Indirect(byValue: true); }
                var integers = parts.Count(part => part[0] == 'i');
                var vectors = parts.Length - integers;
                if (integers > freeIntegers || vectors > freeVectors) { return CValue.Indirect(byValue: true); }
                freeIntegers -= integers;
                freeVectors -= vectors;
                return CValue.Coerced(parts);
        }
    }

    private CValue ClassifyResult(TypeSymbol type)
    {
        var size = Layout(type).Size;
        switch (convention)
        {
            case Convention.Wasm:
                return WasmScalar(type) ?? CValue.Indirect(byValue: false);
            case Convention.Windows64:
                return size is 1 or 2 or 4 or 8 ? CValue.Coerced($"i{size * 8}") : CValue.Indirect(byValue: false);
            case Convention.Arm64:
                if (Homogeneous(type) is var (count, element)) { return CValue.Coerced($"[{count} x {element}]"); }
                if (size <= 8) { return CValue.Coerced($"i{size * 8}"); }
                return size <= 16 ? CValue.Coerced("[2 x i64]") : CValue.Indirect(byValue: false);
            default:
                return SystemVParts(type) is { } parts ? CValue.Coerced(parts) : CValue.Indirect(byValue: false);
        }
    }

    // System V classifies each eightbyte as INTEGER or SSE; anything over 16 bytes, or with a
    // misaligned field, is passed in memory.
    private static string[]? SystemVParts(TypeSymbol type)
    {
        var size = Layout(type).Size;
        if (size > 16) { return null; }
        var leaves = Leaves(type);
        if (leaves.Any(leaf => leaf.Offset % Layout(leaf.Type).Alignment != 0)) { return null; }
        var count = (int)((size + 7) / 8);
        var integer = new bool[count];
        var doubles = new bool[count];
        var floats = new int[count];
        foreach (var (offset, leaf) in leaves)
        {
            var index = (int)(offset / 8);
            if (leaf.Kind != TypeKind.Float) { integer[index] = true; }
            else if (leaf.Bits == 64) { doubles[index] = true; }
            else { floats[index]++; }
        }
        var parts = new string[count];
        for (var index = 0; index < count; index++)
        {
            var bytes = Math.Min(8, size - 8 * index);
            parts[index] = integer[index] || !doubles[index] && floats[index] == 0 ? (bytes == 8 ? "i64" : $"i{bytes * 8}") :
                doubles[index] ? "double" : floats[index] == 1 ? "float" : "<2 x float>";
        }
        // The second eightbyte must start at offset 8, so a lone float in the first one widens.
        if (count == 2 && parts[0] == "float") { parts[0] = "double"; }
        return parts;
    }

    // A homogeneous floating-point aggregate: one to four fields, all `f32` or all `f64`.
    private static (int Count, string Element)? Homogeneous(TypeSymbol type)
    {
        var leaves = Leaves(type);
        if (leaves.Count is < 1 or > 4 || leaves.Any(leaf => leaf.Type.Kind != TypeKind.Float || leaf.Type.Bits != leaves[0].Type.Bits)) { return null; }
        var bits = leaves[0].Type.Bits;
        if (Layout(type).Size != leaves.Count * (bits / 8)) { return null; }
        return (leaves.Count, bits == 32 ? "float" : "double");
    }

    public static (long Size, long Alignment) Layout(TypeSymbol type, long pointer = 8)
    {
        switch (type.Kind)
        {
            case TypeKind.Boolean: return (1, 1);
            case TypeKind.Integer or TypeKind.Float or TypeKind.Character: return (type.Bits / 8, type.Bits / 8);
            case TypeKind.Pointer: return (pointer, pointer);
            case TypeKind.Array:
                var (elementSize, elementAlignment) = Layout(type.Element!, pointer);
                return (elementSize * type.Length, elementAlignment);
            case TypeKind.Struct:
                var packed = type.Root.Packed;
                long offset = 0, alignment = 1;
                foreach (var field in type.Fields)
                {
                    var (fieldSize, fieldAlignment) = Layout(field.Type, pointer);
                    if (!packed) { offset = AlignUp(offset, fieldAlignment); alignment = Math.Max(alignment, fieldAlignment); }
                    offset += fieldSize;
                }
                return (AlignUp(offset, alignment), alignment);
            default: throw new InvalidOperationException($"{type.Name} isn't a C type");
        }
    }

    private static List<(long Offset, TypeSymbol Type)> Leaves(TypeSymbol type, long pointer = 8)
    {
        var leaves = new List<(long, TypeSymbol)>();
        void Visit(TypeSymbol current, long offset)
        {
            switch (current.Kind)
            {
                case TypeKind.Struct:
                    long position = 0;
                    foreach (var field in current.Fields)
                    {
                        var (size, alignment) = Layout(field.Type, pointer);
                        if (!current.Root.Packed) { position = AlignUp(position, alignment); }
                        Visit(field.Type, offset + position);
                        position += size;
                    }
                    break;
                case TypeKind.Array:
                    var elementSize = Layout(current.Element!, pointer).Size;
                    for (var index = 0; index < current.Length; index++) { Visit(current.Element!, offset + index * elementSize); }
                    break;
                default: leaves.Add((offset, current)); break;
            }
        }
        Visit(type, 0);
        return leaves;
    }

    private static long AlignUp(long value, long alignment) => (value + alignment - 1) / alignment * alignment;

    // The LLVM type a coerced value is returned as: its only part, or a literal struct of two.
    public static string Joined(IReadOnlyList<string> parts) => parts.Count == 1 ? parts[0] : "{ " + string.Join(", ", parts) + " }";

    // Bytes of memory that hold both the struct and its coerced parts.
    public static long CoercedBytes(TypeSymbol type, IReadOnlyList<string> parts, long pointer = 8)
    {
        long PartBytes(string part) => part switch
        {
            "ptr" => pointer, "float" => 4, "double" or "<2 x float>" or "i64" => 8, "[2 x i64]" => 16,
            _ when part.StartsWith('[') => long.Parse(part[1..part.IndexOf(' ')], System.Globalization.CultureInfo.InvariantCulture) * (part.EndsWith("double]", StringComparison.Ordinal) ? 8 : 4),
            _ => (long.Parse(part[1..], System.Globalization.CultureInfo.InvariantCulture) + 7) / 8
        };
        var coerced = parts.Count == 1 ? PartBytes(parts[0]) : 8 + PartBytes(parts[1]);
        return Math.Max(Layout(type, pointer).Size, coerced);
    }
}
