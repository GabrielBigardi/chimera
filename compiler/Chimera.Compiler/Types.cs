namespace Chimera.Compiler;

public enum TypeKind { Void, Never, Null, Boolean, Integer, Float, Character, String, Optional, List, Tuple, Function, Struct, Enum, Range, Error }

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
    public bool IsError { get; init; }
    public ModuleSymbol? Module { get; init; }
    public Declaration? Declaration { get; init; }
    public int Id { get; internal set; }
    public bool Numeric => Kind is TypeKind.Integer or TypeKind.Float;
    public bool Heap => Kind is TypeKind.String or TypeKind.List or TypeKind.Error;
    public override string ToString() => Name;
}

public sealed record FieldSymbol(string Name, TypeSymbol Type, FieldSyntax? Syntax, int Index)
{
    public BoundExpression? Default { get; set; }
}
public sealed record EnumCaseSymbol(string Name, TypeSymbol Type, IReadOnlyList<FieldSymbol> Fields, int Tag);
public abstract class Symbol(string name) { public string Name { get; } = name; }
public sealed class TypeNameSymbol(TypeSymbol type) : Symbol(type.Name) { public TypeSymbol Type { get; } = type; }
public sealed class ModuleSymbol(ModuleSyntax syntax) : Symbol(syntax.Name)
{
    public ModuleSyntax Syntax { get; } = syntax;
    public Dictionary<string, Symbol> Members { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Symbol> Imports { get; } = new(StringComparer.Ordinal);
    public HashSet<string> UsedImports { get; } = new(StringComparer.Ordinal);
}
public sealed class ModuleAliasSymbol(string name, ModuleSymbol module) : Symbol(name) { public ModuleSymbol Module { get; } = module; }
public sealed class BuiltinSymbol(string name, string key) : Symbol(name) { public string Key { get; } = key; }

public sealed class VariableSymbol(string name, TypeSymbol type, bool mutable, SourceSpan span) : Symbol(name)
{
    public TypeSymbol Type { get; set; } = type;
    public bool Mutable { get; } = mutable;
    public SourceSpan Span { get; } = span;
    public bool Global { get; init; }
    public bool Parameter { get; init; }
    public bool Captured { get; init; }
    public bool Exported { get; init; }
    public ModuleSymbol? Module { get; init; }
    public FunctionSymbol? Owner { get; init; }
    public VariableDeclaration? Declaration { get; init; }
    public BoundExpression? Initializer { get; set; }
    public ConstantValue? Constant { get; set; }
    public bool Used { get; set; }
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
    public bool Exported => Declaration?.Exported ?? false;
    public SourceSpan Span => Declaration?.Span ?? Test?.Span ?? Lambda!.Span;
    public TypeSymbol Type => Types.Function(Parameters.Select(parameter => parameter.Type).ToArray(), ReturnType,
        Parameters.Select(parameter => parameter.Mutable).ToArray(), Contract ?? Errors.OrderBy(type => type.Id).ToArray());
    public string LinkName { get; internal set; } = "";
}

public static class Types
{
    public static readonly TypeSymbol Void = new("void", TypeKind.Void);
    public static readonly TypeSymbol Never = new("<never>", TypeKind.Never);
    public static readonly TypeSymbol Null = new("null", TypeKind.Null);
    public static readonly TypeSymbol Bool = new("bool", TypeKind.Boolean);
    public static readonly TypeSymbol Char = new("char", TypeKind.Character) { Bits = 32, Unsigned = true };
    public static readonly TypeSymbol String = new("string", TypeKind.String);
    public static readonly TypeSymbol Error = new("Error", TypeKind.Error) { IsError = true };
    public static readonly TypeSymbol Range = new("range", TypeKind.Range);
    private static readonly Dictionary<string, TypeSymbol> Builtins = CreateBuiltins();
    public static TypeSymbol Int => Builtins["int"];
    public static TypeSymbol Float => Builtins["float"];
    public static IReadOnlyDictionary<string, TypeSymbol> Names => Builtins;
    private static Dictionary<string, TypeSymbol> CreateBuiltins()
    {
        var result = new Dictionary<string, TypeSymbol>(StringComparer.Ordinal)
        { ["void"] = Void, ["bool"] = Bool, ["char"] = Char, ["string"] = String, ["Error"] = Error };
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
            TypeKind.Optional or TypeKind.List => Same(left.Element!, right.Element!),
            TypeKind.Tuple => left.Elements.Count == right.Elements.Count && left.Elements.Zip(right.Elements).All(pair => Same(pair.First, pair.Second)) && left.Labels.SequenceEqual(right.Labels),
            TypeKind.Function => left.Elements.Count == right.Elements.Count && left.Elements.Zip(right.Elements).All(pair => Same(pair.First, pair.Second)) &&
                Same(left.Result!, right.Result!) && left.MutableParameters.SequenceEqual(right.MutableParameters) && left.Errors.ToHashSet().SetEquals(right.Errors),
            _ => false
        };
    }
    public static bool Lossless(TypeSymbol from, TypeSymbol to)
    {
        if (Same(from, to) || from == Never) { return true; }
        if (to.Kind == TypeKind.Optional) { return from == Null || Lossless(from.Kind == TypeKind.Optional ? from.Element! : from, to.Element!); }
        if (!from.Numeric || !to.Numeric) { return false; }
        if (from.Kind == TypeKind.Float) { return to.Kind == TypeKind.Float && to.Bits > from.Bits; }
        if (to.Kind == TypeKind.Float) { return to.Bits == 32 ? from.Bits <= 16 : from.Bits <= 32; }
        if (from.Unsigned == to.Unsigned) { return to.Bits >= from.Bits; }
        return from.Unsigned && !to.Unsigned && to.Bits > from.Bits;
    }
}
