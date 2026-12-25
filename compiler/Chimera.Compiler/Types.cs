using System.Numerics;

namespace Chimera.Compiler;

public enum TypeKind
{
    Void, Never, Null, Boolean, Integer, Float, Character, String, Optional, List, Tuple, Function, Struct, Enum, Range, Error,
    Interface, TypeParameter, Map, Set, Class, Pointer, Array, Task
}

public sealed class TypeSymbol(string name, TypeKind kind)
{
    public string Name { get; } = name;
    public TypeKind Kind { get; } = kind;
    public int Bits { get; init; }
    public bool Unsigned { get; init; }
    public TypeSymbol? Element { get; init; }
    public IReadOnlyList<TypeSymbol> Elements { get; init; } = [];
    public IReadOnlyList<string?> Labels { get; init; } = [];
    public IReadOnlyList<bool> MutableParameters { get; init; } = [];
    public TypeSymbol? Result { get; init; }
    public IReadOnlyList<TypeSymbol> Errors { get; init; } = [];
    public List<FieldSymbol> Fields { get; } = [];
    public List<EnumCaseSymbol> Cases { get; } = [];
    public bool IsError { get; set; }
    public ModuleSymbol? Module { get; init; }
    public Declaration? Declaration { get; init; }
    public int Id { get; internal set; }
    public int Length { get; init; }
    // Members declared in the type, its interface defaults and its extensions.
    public Dictionary<string, FunctionSymbol> Methods { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Symbol> Statics { get; } = new(StringComparer.Ordinal);
    public FunctionSymbol? Constructor { get; set; }
    public FunctionSymbol? Destructor { get; set; }
    public List<TypeSymbol> Interfaces { get; } = [];
    public TypeSymbol? RawType { get; set; }
    public bool IsShared { get; init; }
    public bool Packed { get; set; }
    public bool CLayout { get; set; }
    // Set when the type's declaration failed to bind (23.5).
    public bool Poisoned { get; set; }
    public bool MembersBound { get; set; }
    // Generics: a definition lists its parameters; an instance points at its definition.
    public List<TypeSymbol> TypeParameters { get; } = [];
    public TypeSymbol? Definition { get; init; }
    public IReadOnlyList<TypeSymbol> Arguments { get; init; } = [];
    public List<TypeSymbol> Constraints { get; } = [];
    public FunctionSymbol? Owner { get; init; }
    public bool Numeric => Kind is TypeKind.Integer or TypeKind.Float;
    public bool Heap => Kind is TypeKind.String or TypeKind.List or TypeKind.Error or TypeKind.Map or TypeKind.Set or TypeKind.Class or TypeKind.Task;
    public bool Nominal => Kind is TypeKind.Struct or TypeKind.Enum or TypeKind.Class or TypeKind.Interface;
    public bool Generic => TypeParameters.Count > 0;
    public TypeSymbol Root => Definition ?? this;
    public override string ToString() => Name;
}

public sealed record FieldSymbol(string Name, TypeSymbol Type, FieldSyntax? Syntax, int Index)
{
    public BoundExpression? Default { get; set; }
    public bool Private => Syntax?.Private ?? false;
    public bool Mutable => Syntax?.Mutable ?? false;
    public bool Weak => Syntax?.Weak ?? false;
}
public sealed record EnumCaseSymbol(string Name, TypeSymbol Type, IReadOnlyList<FieldSymbol> Fields, int Tag)
{
    public BigInteger RawValue { get; set; }
}
public abstract class Symbol(string name) { public string Name { get; } = name; }
// A type's name; `name` differs from the type's own for std.c's C types, such as `long` for i64.
public sealed class TypeNameSymbol(TypeSymbol type, string? name = null) : Symbol(name ?? type.Name) { public TypeSymbol Type { get; } = type; }
public sealed class ModuleSymbol(ModuleSyntax syntax) : Symbol(syntax.Name)
{
    public ModuleSyntax Syntax { get; } = syntax;
    public Dictionary<string, Symbol> Members { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Symbol> Imports { get; } = new(StringComparer.Ordinal);
    public HashSet<string> UsedImports { get; } = new(StringComparer.Ordinal);
    public List<ExtensionSymbol> Extensions { get; } = [];
    // Numbers the module's lambdas and local functions in their link names. Counting per module
    // keeps a module's generated code the same when other modules change, so its object is reused.
    public int LocalFunctions { get; set; }
}
public sealed class ModuleAliasSymbol(string name, ModuleSymbol module) : Symbol(name) { public ModuleSymbol Module { get; } = module; }
public sealed class BuiltinSymbol(string name, string key) : Symbol(name) { public string Key { get; } = key; }
public sealed class ExtensionSymbol(ExtensionDeclaration declaration, ModuleSymbol module) : Symbol(declaration.Name)
{
    public ExtensionDeclaration Declaration { get; } = declaration;
    public ModuleSymbol Module { get; } = module;
    public TypeSymbol? Target { get; set; }
    public Dictionary<string, FunctionSymbol> Methods { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Symbol> Statics { get; } = new(StringComparer.Ordinal);
    public List<TypeSymbol> Interfaces { get; } = [];
    public List<TypeSymbol> TypeParameters { get; } = [];
}

public sealed class VariableSymbol(string name, TypeSymbol type, bool mutable, SourceSpan span) : Symbol(name)
{
    public TypeSymbol Type { get; set; } = type;
    public bool Mutable { get; } = mutable;
    public SourceSpan Span { get; } = span;
    public bool Global { get; init; }
    public bool Parameter { get; init; }
    public bool Captured { get; init; }
    public bool Exported { get; init; }
    public bool IsThis { get; init; }
    public bool Private { get; init; }
    public TypeSymbol? OwnerType { get; init; }
    public string? LinkName { get; init; }
    /// The C symbol `@export("name")` gives a top-level variable.
    public string? ExportName { get; init; }
    public ModuleSymbol? Module { get; init; }
    public FunctionSymbol? Owner { get; init; }
    public VariableDeclaration? Declaration { get; init; }
    public BoundExpression? Initializer { get; set; }
    public ConstantValue? Constant { get; set; }
    public bool Used { get; set; }
    public bool Poisoned { get; set; }
}
public sealed class FunctionSymbol(string name, ModuleSymbol module) : Symbol(name)
{
    public ModuleSymbol Module { get; } = module;
    public FunctionSymbol? Parent { get; init; }
    public FunctionDeclaration? Declaration { get; init; }
    public TestDeclaration? Test { get; init; }
    public LambdaExpression? Lambda { get; init; }
    public List<VariableSymbol> Parameters { get; } = [];
    public List<BoundExpression?> Defaults { get; } = [];
    public List<(VariableSymbol Original, VariableSymbol Copy)> Captures { get; } = [];
    public TypeSymbol ReturnType { get; set; } = Types.Void;
    public HashSet<TypeSymbol> Errors { get; } = [];
    public HashSet<VariableSymbol> ErrorParameters { get; } = [];
    public IReadOnlyList<TypeSymbol>? Contract { get; set; }
    public BoundBlock? Body { get; set; }
    public VariableSymbol? LocalVariable { get; set; }
    public TypeSymbol? OwnerType { get; set; }
    public ExtensionSymbol? Extension { get; init; }
    public FunctionKind Kind { get; init; }
    public bool Static { get; init; }
    public bool Mutating { get; init; }
    public bool Private { get; init; }
    public bool Abstract { get; init; }
    public bool HasThis => Kind is FunctionKind.Method or FunctionKind.Property or FunctionKind.Destructor && !Static;
    public VariableSymbol? This { get; set; }
    public List<TypeSymbol> TypeParameters { get; } = [];
    public FunctionSymbol? Definition { get; init; }
    public IReadOnlyList<TypeSymbol> TypeArguments { get; init; } = [];
    public string? ExternName { get; set; }
    public string? ExportName { get; set; }
    public string? Intrinsic { get; set; }
    public bool Spawns { get; set; }
    public bool ModuleProperty { get; set; }
    public bool Poisoned { get; set; }
    public bool Exported => Declaration?.Exported ?? false;
    public bool Generic => TypeParameters.Count > 0 || OwnerType?.Generic == true || Parent?.Generic == true;
    public SourceSpan Span => Declaration?.Span ?? Test?.Span ?? Lambda?.Span ?? default;
    public TypeSymbol Type => Types.Function(Parameters.Select(parameter => parameter.Type).ToArray(), ReturnType,
        Parameters.Select(parameter => parameter.Mutable).ToArray(), Contract ?? Errors.OrderBy(type => type.Id).ToArray());
    public string LinkName { get; internal set; } = "";
    public string DisplayName => OwnerType is null ? Declaration?.Name ?? Test?.Name ?? "lambda" : $"{Types.Display(OwnerType)}.{Declaration?.Name ?? Name}";
}

public static class Types
{
    public static readonly TypeSymbol Void = new("void", TypeKind.Void);
    public static readonly TypeSymbol Never = new("<never>", TypeKind.Never);
    /// `never`, written for a function that doesn't return, such as `process.exit`. Like the
    /// internal `Never` of `panic` and `throw`, it converts to every type; `Never` alone also
    /// marks a result type still to be inferred.
    public static readonly TypeSymbol NoReturn = new("never", TypeKind.Never);
    public static readonly TypeSymbol Null = new("null", TypeKind.Null);
    public static readonly TypeSymbol Bool = new("bool", TypeKind.Boolean);
    public static readonly TypeSymbol Char = new("char", TypeKind.Character) { Bits = 32, Unsigned = true };
    public static readonly TypeSymbol String = new("string", TypeKind.String);
    public static readonly TypeSymbol Error = new("Error", TypeKind.Error) { IsError = true };
    public static readonly TypeSymbol Range = new("range", TypeKind.Range);
    private static readonly Dictionary<string, TypeSymbol> Builtins = CreateBuiltins();
    public static TypeSymbol Int => Builtins["int"];
    public static TypeSymbol Float => Builtins["float"];
    public static TypeSymbol U8 => Builtins["u8"];
    public static IReadOnlyDictionary<string, TypeSymbol> Names => Builtins;
    private static Dictionary<string, TypeSymbol> CreateBuiltins()
    {
        var result = new Dictionary<string, TypeSymbol>(StringComparer.Ordinal)
        { ["void"] = Void, ["never"] = NoReturn, ["bool"] = Bool, ["char"] = Char, ["string"] = String, ["Error"] = Error };
        foreach (var bits in new[] { 8, 16, 32, 64 })
        {
            result[$"i{bits}"] = new($"i{bits}", TypeKind.Integer) { Bits = bits };
            result[$"u{bits}"] = new($"u{bits}", TypeKind.Integer) { Bits = bits, Unsigned = true };
        }
        result["int"] = result["i64"];
        result["isize"] = new("isize", TypeKind.Integer) { Bits = 64 };
        result["usize"] = new("usize", TypeKind.Integer) { Bits = 64, Unsigned = true };
        result["f32"] = new("f32", TypeKind.Float) { Bits = 32 };
        result["f64"] = new("f64", TypeKind.Float) { Bits = 64 };
        result["float"] = result["f64"];
        return result;
    }
    public static TypeSymbol Optional(TypeSymbol element) => new($"{element.Name}?", TypeKind.Optional) { Element = element };
    public static TypeSymbol List(TypeSymbol element) => new($"{element.Name}[]", TypeKind.List) { Element = element };
    public static TypeSymbol Set(TypeSymbol element) => new($"Set<{element.Name}>", TypeKind.Set) { Element = element };
    public static TypeSymbol Map(TypeSymbol key, TypeSymbol value) => new($"Map<{key.Name}, {value.Name}>", TypeKind.Map) { Elements = [key, value] };
    public static TypeSymbol Task(TypeSymbol result) => new($"Task<{result.Name}>", TypeKind.Task) { Element = result };
    public static TypeSymbol Pointer(TypeSymbol element) => new($"{element.Name}*", TypeKind.Pointer) { Element = element };
    public static TypeSymbol Array(TypeSymbol element, int length) => new($"{element.Name}[{length}]", TypeKind.Array) { Element = element, Length = length };
    public static TypeSymbol Tuple(IReadOnlyList<TypeSymbol> elements, IReadOnlyList<string?>? labels = null) =>
        new("(" + string.Join(", ", elements.Select((type, index) => labels?[index] is { } label ? $"{label}: {type}" : type.Name)) + ")", TypeKind.Tuple)
        { Elements = elements, Labels = labels ?? elements.Select(_ => (string?)null).ToArray() };
    public static TypeSymbol Function(IReadOnlyList<TypeSymbol> parameters, TypeSymbol result, IReadOnlyList<bool>? mutable = null, IReadOnlyList<TypeSymbol>? errors = null) =>
        new("(" + string.Join(", ", parameters.Select(type => type.Name)) + ") => " + result.Name, TypeKind.Function)
        { Elements = parameters, MutableParameters = mutable ?? parameters.Select(_ => false).ToArray(), Result = result, Errors = errors ?? [] };
    public static bool Same(TypeSymbol left, TypeSymbol right)
    {
        if (ReferenceEquals(left, right)) { return true; }
        if (left.Kind != right.Kind) { return false; }
        return left.Kind switch
        {
            TypeKind.Optional or TypeKind.List or TypeKind.Set or TypeKind.Task or TypeKind.Pointer => Same(left.Element!, right.Element!),
            TypeKind.Array => left.Length == right.Length && Same(left.Element!, right.Element!),
            TypeKind.Map => Same(left.Elements[0], right.Elements[0]) && Same(left.Elements[1], right.Elements[1]),
            TypeKind.Tuple => left.Elements.Count == right.Elements.Count && left.Elements.Zip(right.Elements).All(pair => Same(pair.First, pair.Second)) && left.Labels.SequenceEqual(right.Labels),
            TypeKind.Function => left.Elements.Count == right.Elements.Count && left.Elements.Zip(right.Elements).All(pair => Same(pair.First, pair.Second)) &&
                Same(left.Result!, right.Result!) && left.MutableParameters.SequenceEqual(right.MutableParameters) && left.Errors.ToHashSet().SetEquals(right.Errors),
            TypeKind.Struct or TypeKind.Enum or TypeKind.Class or TypeKind.Interface => left.Definition is not null && ReferenceEquals(left.Definition, right.Definition) &&
                left.Arguments.Count == right.Arguments.Count && left.Arguments.Zip(right.Arguments).All(pair => Same(pair.First, pair.Second)),
            _ => false
        };
    }
    public static bool Lossless(TypeSymbol from, TypeSymbol to)
    {
        if (Same(from, to) || from.Kind == TypeKind.Never) { return true; }
        if (to.Kind == TypeKind.Optional) { return from == Null || Lossless(from.Kind == TypeKind.Optional ? from.Element! : from, to.Element!); }
        if (to.Kind == TypeKind.Pointer && from == Null) { return false; }
        if (to.Kind == TypeKind.Interface) { return Implements(from, to); }
        if (to == Error && from.IsError) { return true; }
        if (!from.Numeric || !to.Numeric) { return false; }
        if (from.Kind == TypeKind.Float) { return to.Kind == TypeKind.Float && to.Bits > from.Bits; }
        if (to.Kind == TypeKind.Float) { return to.Bits == 32 ? from.Bits <= 16 : from.Bits <= 32; }
        if (from.Unsigned == to.Unsigned) { return to.Bits >= from.Bits && !(from.Name is "isize" or "usize" && to.Bits == 64 && to.Name is not ("isize" or "usize") && false); }
        return from.Unsigned && !to.Unsigned && to.Bits > from.Bits;
    }
    public static bool Implements(TypeSymbol type, TypeSymbol contract)
    {
        if (type.Kind == TypeKind.TypeParameter) { return type.Constraints.Any(constraint => Same(constraint, contract) || Implements(constraint, contract)); }
        return type.Interfaces.Any(item => Same(item, contract)) || type.Kind == TypeKind.Interface && Same(type, contract);
    }
    // A type as it's written in front of `?`, `[]` or `*`.
    private static string Before(TypeSymbol type) => type.Kind == TypeKind.Function ? $"({Display(type)})" : Display(type);
    public static string Display(TypeSymbol type) => type.Kind switch
    {
        _ when type == Int => "int",
        _ when type == Float => "float",
        TypeKind.Optional => Before(type.Element!) + "?",
        TypeKind.List => Before(type.Element!) + "[]",
        TypeKind.Array => Before(type.Element!) + "[" + type.Length + "]",
        TypeKind.Pointer => Before(type.Element!) + "*",
        TypeKind.Set => "Set<" + Display(type.Element!) + ">",
        TypeKind.Task => "Task<" + Display(type.Element!) + ">",
        TypeKind.Map => "Map<" + Display(type.Elements[0]) + ", " + Display(type.Elements[1]) + ">",
        TypeKind.Tuple => "(" + string.Join(", ", type.Elements.Select((item, index) => type.Labels[index] is { } label ? label + ": " + Display(item) : Display(item))) + ")",
        TypeKind.Function => "(" + string.Join(", ", type.Elements.Select(Display)) + ") => " + Display(type.Result!) + string.Concat(type.Errors.Select(error => " or " + Display(error))),
        _ when type.Definition is not null => (type.Definition.Declaration?.Name ?? type.Definition.Name) + "<" + string.Join(", ", type.Arguments.Select(Display)) + ">",
        _ => type.Declaration?.Name ?? type.Name
    };
}
