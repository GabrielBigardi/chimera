using System.Numerics;

namespace Chimera.Compiler;

public sealed partial class Binder
{
    private sealed class Scope(Scope? parent)
    {
        public Scope? Parent { get; } = parent;
        public Dictionary<string, Symbol> Names { get; } = new(StringComparer.Ordinal);
        public List<VariableSymbol> Locals { get; } = [];
        public Symbol? Find(string name) => Names.GetValueOrDefault(name) ?? Parent?.Find(name);
    }
    private Scope? scope;
    private ModuleSymbol module = null!;
    private FunctionSymbol? function;
    private readonly HashSet<VariableSymbol> initializing = [];
    private HashSet<(VariableSymbol Root, string Path)> narrowed = [];
    private readonly List<string?> loops = [];
    public IReadOnlyList<ModuleSymbol> Modules { get; }
    public List<FunctionSymbol> Functions { get; } = [];
    public List<VariableSymbol> Globals { get; } = [];
    public List<TypeSymbol> DeclaredTypes { get; } = [];
    public List<DiagnosticWithSource> Diagnostics { get; } = [];
    public FunctionSymbol? Main { get; private set; }
    public bool Concurrent { get; private set; }
    private readonly HashSet<VariableSymbol> variables = [];
    internal static readonly HashSet<string> CoreBuiltins = ["print", "printError", "panic", "assert", "assertEqual", "assertThrows", "sizeOf", "alignOf", "capture"];
    internal static readonly HashSet<string> Reserved = ("as await break catch class constructor continue defer destructor do else enum export extension false finally for function if impl import in interface is lock mut null or private return shared spawn static struct switch this throw true try unsafe var void weak when while with").Split(' ').ToHashSet();

    public Binder(IReadOnlyList<ModuleSyntax> modules, TargetPlatform? target = null)
    {
        Modules = modules.Select(syntax => new ModuleSymbol(syntax)).ToArray();
        // std.c's types are C's types with the sizes the target gives them, such as `long` (19.6).
        if (Modules.FirstOrDefault(item => item.Syntax.Key == "std.c") is { } c)
        {
            foreach (var (name, type) in CTypes(target ?? TargetPlatform.Host)) { c.Members[name] = new TypeNameSymbol(type, name); }
        }
    }

    // C's types on a target, by the names std.c gives them. `long` and `wchar_t` differ between
    // Windows and the others; `wchar_t` is unsigned on ARM64 Linux; and 32-bit WebAssembly has
    // 32-bit `long`, `size_t` and pointers.
    internal static IReadOnlyList<(string Name, TypeSymbol Type)> CTypes(TargetPlatform target)
    {
        var windows = target.ObjectFormat == "COFF";
        var armLinux = target.ObjectFormat == "ELF" && target.Machine == 183;
        var narrow = target.PointerBytes == 4;
        TypeSymbol Named(string name) => Types.Names[name];
        return
        [
            ("char", Named("u8")), ("schar", Named("i8")), ("uchar", Named("u8")),
            ("short", Named("i16")), ("ushort", Named("u16")), ("int", Named("i32")), ("uint", Named("u32")),
            ("long", Named(windows || narrow ? "i32" : "i64")), ("ulong", Named(windows || narrow ? "u32" : "u64")),
            ("longlong", Named("i64")), ("ulonglong", Named("u64")),
            ("size", Named(narrow ? "u32" : "usize")), ("ssize", Named(narrow ? "i32" : "isize")),
            ("intptr", Named(narrow ? "i32" : "isize")), ("uintptr", Named(narrow ? "u32" : "usize")),
            ("float", Named("f32")), ("double", Named("f64")), ("bool", Named("bool")),
            ("wchar", Named(windows ? "u16" : armLinux ? "u32" : "i32")),
        ];
    }

    public void Bind(bool requireMain, bool includeTests)
    {
        BindSignatures();
        BindBodies(requireMain, includeTests);
    }

    // The errors found so far, in the order they were found.
    public IReadOnlyList<DiagnosticWithSource> Problems => errors;

    // Binds everything but the bodies of functions and the values of variables. The tests compare what
    // this and the compiler written in Chimera (selfhost/) find.
    public void BindSignatures()
    {
        foreach (var item in Modules)
        {
            module = item;
            foreach (var declaration in item.Syntax.Declarations)
            {
                if (declaration is ExtensionDeclaration extension) { item.Extensions.Add(new(extension, item)); continue; }
                Recover(() => Declare(item, declaration), () => item.Members.TryAdd(declaration.Name, new PoisonSymbol(declaration.Name)));
            }
        }
        BindDeclarations();
    }

    private void Declare(ModuleSymbol item, Declaration declaration)
    {
        {
            {
                if (item.Members.ContainsKey(declaration.Name))
                {
                    var isMain = declaration.Name == "main" && declaration is FunctionDeclaration;
                    throw Error(declaration.Span, $"the name \u0060{declaration.Name}\u0060 is declared more than once",
                        isMain ? "keep exactly one \u0060main\u0060 function" : "rename it; Chimera doesn't overload functions", isMain ? "CHI0008" : "CHI0032");
                }
                ValidateName(declaration.Name, declaration.Span);
                Symbol symbol = declaration switch
                {
                    StructDeclaration structure => DeclareType(structure, structure.IsClass ? TypeKind.Class : TypeKind.Struct, structure.IsError),
                    EnumDeclaration enumeration => DeclareType(enumeration, TypeKind.Enum, enumeration.IsError),
                    InterfaceDeclaration contract => DeclareType(contract, TypeKind.Interface, false),
                    FunctionDeclaration callable => DeclareFunction(callable, item),
                    VariableDeclaration variable => DeclareGlobal(variable, item),
                    _ => throw new InvalidOperationException("unknown declaration")
                };
                item.Members.Add(declaration.Name, symbol);
            }
        }
    }

    private void BindDeclarations()
    {
        BindImports();
        foreach (var type in DeclaredTypes.ToArray())
        {
            module = type.Module!;
            Recover(() => { DeclareTypeParameters(type); ApplyTypeAttributes(type); }, () => type.Poisoned = true);
        }
        foreach (var item in Modules)
        {
            module = item;
            foreach (var declaration in item.Syntax.Declarations.Where(declaration => declaration is VariableDeclaration or ExtensionDeclaration && declaration.Attributes.Count > 0))
            {
                // A top-level variable can be exported to C under a name of its own (19.4).
                foreach (var attribute in declaration.Attributes.Where(attribute => declaration is VariableDeclaration && attribute.Name == "export"))
                {
                    if (attribute.Arguments is not [TextLiteral { Value: var symbol }] || !CSymbolName(symbol))
                    { throw Error(attribute.Span, "`@export` needs a C symbol name", "write `@export(\"name\")`, with letters, digits and underscores, starting with a letter or underscore"); }
                }
                if (declaration.Attributes.Count > 1 && declaration.Attributes.All(attribute => attribute.Name == "export"))
                { throw Error(declaration.Attributes[1].Span, "a variable has one C name", "keep one `@export`"); }
                if (declaration.Attributes.FirstOrDefault(attribute => declaration is not VariableDeclaration || attribute.Name != "export") is { } other)
                { throw Error(other.Span, $"\u0060@{other.Name}\u0060 can't be applied here", declaration is VariableDeclaration ? "variables take only `@export(\"name\")` (19.1)" : "use attributes on functions and structs (19.1)"); }
            }
        }
        void EachType(Action<TypeSymbol> pass, Func<TypeSymbol, bool>? applies = null)
        {
            foreach (var type in DeclaredTypes.ToArray().Where(type => !type.Poisoned && (applies?.Invoke(type) ?? true)))
            {
                (module, declaring) = (type.Module!, type);
                Recover(() => pass(type), () => type.Poisoned = true);
            }
            declaring = null;
        }
        void EachExtension(Action<ExtensionSymbol> pass)
        {
            foreach (var item in Modules)
            {
                module = item;
                foreach (var extension in item.Extensions) { Recover(() => pass(extension)); }
            }
        }
        EachType(BindTypeFields);
        fieldsReady = true;
        foreach (var instance in instances.Values.ToArray()) { Fill(instance); }
        EachType(BindInterfaces);
        EachType(DeclareMembers);
        EachExtension(DeclareExtension);
        EachType(CheckTaskFields);
        CheckDeclared();
        EachType(type => CheckRecursiveStruct(type, []), type => type.Kind == TypeKind.Struct);
        foreach (var callable in Functions.ToArray().Where(callable => callable.Declaration is not null && !Poisoned(callable)))
        { Recover(() => BindSignature(callable), () => callable.Poisoned = true); }
        EachType(CheckConformance);
        EachExtension(CheckExtensionConformance);
    }

    // Binds the values of variables and the bodies of functions. The compiler in Chimera goes this far
    // too, so the tests compare what the two find.
    public void BindFunctions(bool includeTests)
    {
        foreach (var variable in Globals.ToArray()) { Recover(() => EnsureGlobal(variable)); }
        foreach (var callable in Functions.ToArray())
        {
            if (callable.Body is null && !callable.Abstract && callable.Intrinsic is null && callable.ExternName is null && !Poisoned(callable))
            { Recover(() => BindFunction(callable, null)); }
        }
        foreach (var item in Modules)
        {
            module = item;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var test in includeTests ? item.Syntax.Tests : [])
            {
                Recover(() =>
                {
                    if (!names.Add(test.Name)) { throw Error(test.Span, $"test \u0060{test.Name}\u0060 is declared twice", "give each test a distinct name", "CHI0032"); }
                    var callable = new FunctionSymbol($"test.{Functions.Count}", item) { Test = test, LinkName = $"chi.{item.Syntax.Key}.test.{Functions.Count}" };
                    Functions.Add(callable);
                    BindFunction(callable, null);
                });
            }
        }
    }

    private void BindBodies(bool requireMain, bool includeTests)
    {
        BindFunctions(includeTests);
        CheckProgram(requireMain);
        Monomorphize();
    }

    // The checks that need the whole program: what functions throw, `mut` access, tasks and warnings.
    public void CheckProgram(bool requireMain)
    {
        // Error sets, concurrency and warnings need complete bodies, so they wait for a clean program.
        ThrowErrors();
        CheckTasks();
        InferErrors();
        CheckCallbacks();
        CheckMutAccess();
        CheckConcurrency();
        var mains = Functions.Where(callable => callable.Declaration?.Name == "main" && callable.Parent is null && callable.OwnerType is null &&
            callable.Module.Syntax.EntryPackage && !callable.Module.Syntax.Standard).ToArray();
        if (mains.Length > 1) { module = mains[1].Module; throw Error(mains[1].Span, "an executable can't have two \u0060main\u0060 functions", "keep exactly one \u0060main\u0060 function", "CHI0008"); }
        Main = mains.SingleOrDefault();
        if (requireMain && Main is null)
        {
            module = Modules[0];
            throw Error(new(0, 0), "an executable needs one \u0060main\u0060 function", "add \u0060function main()\u0060 with a body", "CHI0008");
        }
        if (Main is not null && (Main.ReturnType != Types.Void && !Types.Same(Main.ReturnType, Types.Int) || Main.Generic ||
            Main.Parameters.Count > 1 || Main.Parameters.Count == 1 && (Main.Parameters[0].Mutable || !Types.Same(Main.Parameters[0].Type, Types.List(Types.String)))))
        {
            module = Main.Module;
            throw Error(Main.Span, "\u0060main\u0060 must return \u0060void\u0060 or \u0060int\u0060 and accept either no parameters or \u0060args: string[]\u0060", "use a main signature from section 4.6");
        }
        ReportWarnings();
    }

    private TypeNameSymbol DeclareType(Declaration declaration, TypeKind kind, bool error)
    {
        var type = new TypeSymbol(module.Syntax.Key + "." + declaration.Name, kind)
        { Module = module, Declaration = declaration, IsError = error, Id = ++nextTypeId, IsShared = declaration is StructDeclaration { IsShared: true } };
        DeclaredTypes.Add(type);
        return new(type);
    }
    private FunctionSymbol DeclareFunction(FunctionDeclaration declaration, ModuleSymbol owner)
    {
        var callable = new FunctionSymbol(declaration.Name, owner)
        { Declaration = declaration, LinkName = $"chi.{owner.Syntax.Key}.{declaration.Name}" };
        Functions.Add(callable);
        return callable;
    }
    private VariableSymbol DeclareGlobal(VariableDeclaration declaration, ModuleSymbol owner, TypeSymbol? ownerType = null)
    {
        // `@export("name")` names the variable for C, which uses it even if Chimera code doesn't.
        var exportName = ownerType is null && declaration.Attributes is [{ Name: "export", Arguments: [TextLiteral { Value: var symbol }] }] ? symbol : null;
        var variable = new VariableSymbol(declaration.Name, Types.Void, declaration.Mutable, declaration.Span)
        {
            Global = true, Module = owner, Declaration = declaration, Exported = declaration.Exported || ownerType is not null, OwnerType = ownerType,
            Private = declaration.Private, ExportName = exportName, Used = exportName is not null,
            LinkName = ownerType is null ? exportName : $"chi.{owner.Syntax.Key}.{ownerType.Declaration!.Name}.{declaration.Name}"
        };
        Globals.Add(variable);
        variables.Add(variable);
        return variable;
    }
    // C types (19.6): sized integers, floats, bool, pointers, and structs marked `@layout("C")` or
    // `@packed` whose fields are C types or fixed-size arrays of them. Structs cross by value with the
    // platform's C calling convention.
    // A C function's parameters and result: also `T*?`, a pointer that may be null, which is a plain
    // pointer in Chimera too (19.6). A C struct's fields can't be optional.
    internal static bool CCompatible(TypeSymbol type) => CPlain(type) || NullablePointer(type);
    internal static bool NullablePointer(TypeSymbol type) => type.Kind == TypeKind.Optional && type.Element!.Kind == TypeKind.Pointer;
    private static bool CPlain(TypeSymbol type) => type.Kind is TypeKind.Boolean or TypeKind.Integer or TypeKind.Float or TypeKind.Pointer || CStruct(type);
    private static bool CStruct(TypeSymbol type) =>
        type.Kind == TypeKind.Struct && (type.Root.CLayout || type.Root.Packed) && type.Fields.Count > 0 && type.Fields.All(field => CField(field.Type));
    internal static bool CSymbolName(string symbol) =>
        symbol.Length > 0 && (char.IsAsciiLetter(symbol[0]) || symbol[0] == '_') && symbol.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
    private static bool CField(TypeSymbol type) => CPlain(type) || type.Kind == TypeKind.Array && type.Length > 0 && CField(type.Element!);
    // A C function may take a callback: a function type of C types, with no `mut` and no errors.
    internal static bool CCallback(TypeSymbol type) => type.Kind == TypeKind.Function && type.Elements.All(CCompatible) &&
        (type.Result == Types.Void || type.Result is { } result && CCompatible(result)) && !type.MutableParameters.Any(mutable => mutable) && type.Errors.Count == 0;
    private string CTypeHelp(TypeSymbol type) => type.Kind == TypeKind.Struct
        ? (type.Root.CLayout || type.Root.Packed ? $"give \u0060{Display(type)}\u0060 only fields of C types (19.6)" : $"mark \u0060{Display(type)}\u0060 with \u0060@layout(\"C\")\u0060 and give it only fields of C types")
        : "use the types from section 19.6: sized integers, floats, bool, pointers and \u0060@layout(\"C\")\u0060 structs";
    private static bool ContainsPlainClass(TypeSymbol type, HashSet<TypeSymbol> visited)
    {
        if (!visited.Add(type)) { return false; }
        return type.Kind switch
        {
            TypeKind.Class => !type.IsShared,
            TypeKind.Optional or TypeKind.List or TypeKind.Set or TypeKind.Array => ContainsPlainClass(type.Element!, visited),
            TypeKind.Tuple or TypeKind.Map => type.Elements.Any(element => ContainsPlainClass(element, visited)),
            TypeKind.Struct => type.Fields.Any(field => ContainsPlainClass(field.Type, visited)),
            TypeKind.Enum => type.Cases.SelectMany(item => item.Fields).Any(field => ContainsPlainClass(field.Type, visited)),
            _ => false
        };
    }

    private void BindImports()
    {
        foreach (var item in Modules)
        {
            module = item;
            foreach (var import in item.Syntax.Imports)
            {
                Recover(() => BindImport(item, import), () =>
                {
                    IEnumerable<string> names = import.Names.Count == 0 ? [import.Alias ?? import.Module.Split('.').Last()] : import.Names.Select(name => name.Text);
                    foreach (var name in names) { item.Imports.TryAdd(name, new PoisonSymbol(name)); }
                });
            }
        }
    }

    private void BindImport(ModuleSymbol item, ImportSyntax import)
    {
        {
            {
                var imported = Modules.SingleOrDefault(candidate => candidate.Syntax.Key == (import.ResolvedModule ?? import.Module));
                if (imported is null) { throw Error(import.Span, $"module \u0060{import.Module}\u0060 was not found", "check the module path and package dependencies"); }
                if (import.Names.Count == 0)
                {
                    AddImport(import.Alias ?? import.Module.Split('.').Last(), new ModuleAliasSymbol(import.Alias ?? imported.Name, imported), import.Span);
                }
                else
                {
                    foreach (var name in import.Names)
                    {
                        var symbol = imported.Members.GetValueOrDefault(name.Text) ?? throw Error(name.Span, $"module \u0060{import.Module}\u0060 has no declaration \u0060{name.Text}\u0060", "check the exported name");
                        CheckVisible(symbol, imported, name.Span);
                        AddImport(name.Text, symbol, name.Span);
                    }
                }
            }
        }
    }
    private void AddImport(string name, Symbol symbol, SourceSpan span)
    {
        ValidateName(name, span);
        if (module.Imports.ContainsKey(name) || module.Members.ContainsKey(name) || Types.Names.ContainsKey(name))
        { throw Error(span, $"the imported name \u0060{name}\u0060 is already declared", "use a different module alias", "CHI0032"); }
        module.Imports.Add(name, symbol);
    }
    private void CheckVisible(Symbol symbol, ModuleSymbol owner, SourceSpan span)
    {
        if (owner == module) { return; }
        var exported = symbol switch
        { VariableSymbol variable => variable.Exported, FunctionSymbol callable => callable.Exported, TypeNameSymbol type => type.Type.Declaration?.Exported ?? true, BuiltinSymbol => true, _ => false };
        if (!exported) { throw Error(span, $"\u0060{symbol.Name}\u0060 is private to module \u0060{owner.Name}\u0060", "mark its declaration with \u0060export\u0060"); }
    }
    private void BindTypeFields(TypeSymbol type)
    {
        using var _ = TypeScope(type.TypeParameters);
        if (type.Declaration is StructDeclaration structure)
        {
            foreach (var field in structure.Fields)
            {
                var symbol = BindField(field, type.Fields.Count);
                if (field.Weak && (symbol.Type.Kind != TypeKind.Optional || symbol.Type.Element!.Kind != TypeKind.Class))
                { throw Error(field.Span, "a weak field must have an optional class type", "declare it as \u0060weak mut parent: Node?\u0060"); }
                type.Fields.Add(symbol);
            }
        }
        else if (type.Declaration is EnumDeclaration enumeration)
        {
            if (enumeration.RawType is not null)
            {
                type.RawType = ResolveType(enumeration.RawType);
                if (type.RawType.Kind != TypeKind.Integer) { throw Error(enumeration.RawType.Span, "an enum's raw type must be an integer type", "use a type such as \u0060int\u0060 or \u0060u8\u0060"); }
            }
            var next = System.Numerics.BigInteger.Zero;
            var raws = new HashSet<System.Numerics.BigInteger>();
            foreach (var item in enumeration.Cases)
            {
                if (type.Cases.Any(existing => existing.Name == item.Name)) { throw Error(item.Span, $"enum case \u0060{item.Name}\u0060 is declared twice", "rename the case", "CHI0032"); }
                var fields = item.Fields.Select((field, index) => BindField(field, index)).ToArray();
                if (fields.Select(field => field.Name).Distinct().Count() != fields.Length) { throw Error(item.Span, "an enum case has duplicate field names", "give each field a distinct name", "CHI0032"); }
                var symbol = new EnumCaseSymbol(item.Name, type, fields, type.Cases.Count);
                if (item.RawValue is not null && type.RawType is null) { throw Error(item.Span, "this enum has no raw type", "declare one, such as \u0060enum ExitCode: int\u0060"); }
                if (type.RawType is not null)
                {
                    if (fields.Length != 0) { throw Error(item.Span, "an enum with raw values can't have associated data", "remove the data or the raw type"); }
                    if (item.RawValue is not null)
                    {
                        var value = ConstantEvaluator.Evaluate(Convert(BindExpression(item.RawValue, type.RawType), type.RawType, item.RawValue.Span),
                            this, (span, message) => Error(span, message, "use an integer constant"));
                        next = (System.Numerics.BigInteger)value.Value!;
                    }
                    var limit = System.Numerics.BigInteger.One << (type.RawType.Bits - (type.RawType.Unsigned ? 0 : 1));
                    if (next >= limit)
                    { throw Error(item.Span, $"the raw value of `{item.Name}`, {next}, doesn't fit `{Display(type.RawType)}`", "write a smaller value, or give the enum a larger raw type"); }
                    if (!raws.Add(next)) { throw Error(item.Span, "two enum cases share a raw value", "give each case a distinct value", "CHI0032"); }
                    symbol.RawValue = next;
                    next++;
                }
                type.Cases.Add(symbol);
            }
            if (type.Cases.Count == 0) { throw Error(type.Declaration.Span, "an enum needs at least one case", "add an enum case"); }
        }
        if (type.Fields.Select(field => field.Name).Distinct().Count() != type.Fields.Count) { throw Error(type.Declaration!.Span, "a struct has duplicate field names", "give each field a distinct name", "CHI0032"); }
    }
    private FieldSymbol BindField(FieldSyntax syntax, int index)
    {
        var type = ResolveType(syntax.Type);
        RequireValueType(type, syntax.Span);
        return new(syntax.Name, type, syntax, index);
    }
    private void CheckRecursiveStruct(TypeSymbol type, HashSet<TypeSymbol> visiting)
    {
        if (!visiting.Add(type)) { module = type.Module!; throw Error(type.Declaration!.Span, $"struct \u0060{type.Declaration.Name}\u0060 contains itself", "use a list, an enum or a class reference", "CHI0036"); }
        foreach (var field in type.Fields)
        {
            var nested = field.Type.Kind == TypeKind.Optional ? field.Type.Element! : field.Type;
            while (nested.Kind == TypeKind.Array) { nested = nested.Element!; }
            if (nested.Kind == TypeKind.Tuple) { foreach (var element in nested.Elements.Where(element => element.Kind == TypeKind.Struct)) { CheckRecursiveStruct(element, visiting); } }
            if (nested.Kind == TypeKind.Struct) { CheckRecursiveStruct(nested, visiting); }
        }
        visiting.Remove(type);
    }

    private void BindSignature(FunctionSymbol callable)
    {
        module = callable.Module;
        var syntax = callable.Declaration!;
        DeclareFunctionTypeParameters(callable);
        using var _ = TypeScope(FunctionTypeParameters(callable));
        var previousFunction = function;
        function = callable;
        try
        {
            ApplyFunctionAttributes(callable);
            callable.ReturnType = syntax.Kind == FunctionKind.Constructor ? callable.OwnerType! : syntax.ReturnType is null ? Types.Void : ResolveType(syntax.ReturnType);
            if (syntax.Kind == FunctionKind.Property && callable.ReturnType == Types.Void) { throw Error(syntax.Span, "a property needs a type", "write \u0060name: Type => expression\u0060"); }
            callable.Contract = syntax.Errors.Count == 0 ? null : syntax.Errors.Select(ResolveErrorType).ToArray();
            if (callable.HasThis)
            {
                var owner = callable.OwnerType!;
                var thisType = owner.Generic ? Instantiate(owner, owner.TypeParameters) : owner;
                if (callable.Extension is { } extension && extension.TypeParameters.Count > 0) { thisType = Instantiate(owner, extension.TypeParameters); }
                var mutating = callable.Mutating && owner.Kind is not (TypeKind.Class or TypeKind.Interface);
                if (callable.Mutating && owner.Kind == TypeKind.Class) { throw Error(syntax.Span, "class methods are never \u0060mut\u0060", "declare the fields that change with \u0060mut\u0060 instead"); }
                callable.This = new("this", thisType, mutating, syntax.Span) { Parameter = true, IsThis = true, Owner = callable, Module = module, Used = true };
                callable.Parameters.Add(callable.This);
            }
            foreach (var parameter in syntax.Parameters)
            {
                if (parameter.Name != "_" && callable.Parameters.Any(existing => existing.Name == parameter.Name))
                { throw Error(parameter.Span, $"parameter \u0060{parameter.Name}\u0060 is declared twice", "choose a different name", "CHI0030"); }
                ValidateName(parameter.Name, parameter.Span);
                var type = ResolveType(parameter.Type!);
                RequireValueType(type, parameter.Span);
                if (parameter.Mutable && parameter.Default is not null)
                { throw Error(parameter.Span, "a mutable parameter needs a caller's variable and can't have a default", "remove the default, or make the parameter immutable"); }
                callable.Parameters.Add(new(parameter.Name, type, parameter.Mutable, parameter.Span)
                { Parameter = true, Owner = callable, Module = module });
            }
            if (callable.ExternName is not null || callable.ExportName is not null)
            {
                foreach (var parameter in callable.Parameters.Where(parameter => !CCompatible(parameter.Type) && !(callable.ExternName is not null && CCallback(parameter.Type))))
                {
                    throw Error(parameter.Span, $"\u0060{Display(parameter.Type)}\u0060 isn't a C type", parameter.Type.Kind == TypeKind.Function
                        ? callable.ExternName is not null ? "a callback's parameters and result must be C types, with no `mut` and no errors" : "only `@extern` functions take callbacks"
                        : CTypeHelp(parameter.Type));
                }
                if (callable.ReturnType != Types.Void && !CCompatible(callable.ReturnType))
                { throw Error(syntax.Span, $"\u0060{Display(callable.ReturnType)}\u0060 isn't a C type", callable.ReturnType.Kind == TypeKind.Struct ? CTypeHelp(callable.ReturnType) : "return a sized integer, float, bool, pointer (\u0060T*?\u0060 when it may be null), \u0060@layout(\"C\")\u0060 struct or nothing"); }
                if (callable.Parameters.Any(parameter => parameter.Mutable)) { throw Error(syntax.Span, "C functions take values", "use a pointer parameter instead of \u0060mut\u0060"); }
                if (callable.Generic) { throw Error(syntax.Span, "a C function can't be generic", "remove the type parameters"); }
            }
            if (callable.ExternName is not null || callable.Intrinsic is not null)
            {
                if (syntax.Body is not null || syntax.ExpressionBody is not null) { throw Error(syntax.Span, "an external function has no body", "remove the body, or remove the attribute"); }
                if (callable.Generic) { throw Error(syntax.Span, "an external function can't be generic", "remove the type parameters"); }
                if (callable.Contract is not null && callable.Intrinsic is null) { throw Error(syntax.Span, "\u0060@extern\u0060 functions never throw", "remove the error contract"); }
            }
            else if (syntax.Body is null && syntax.ExpressionBody is null && !callable.Abstract)
            { throw Error(syntax.Span, $"function \u0060{syntax.Name}\u0060 needs a body", "add a block, or mark a C function with \u0060@extern(\"C\")\u0060"); }
        }
        finally { function = previousFunction; }
    }

    private void BindFunction(FunctionSymbol callable, Scope? parent)
    {
        var failuresBefore = failures;
        var previous = (scope, module, function, narrowed, LoopLabels: loops.ToArray(), unsafeDepth, lockDepth);
        scope = new(parent);
        module = callable.Module;
        function = callable;
        narrowed = [];
        unsafeDepth = 0;
        lockDepth = 0;
        loops.Clear();
        using var typeScope = TypeScope(FunctionTypeParameters(callable));
        if (callable.Kind == FunctionKind.Constructor) { BindConstructor(callable); (scope, module, function, narrowed) = (previous.scope, previous.module, previous.function, previous.narrowed); (unsafeDepth, lockDepth) = (previous.unsafeDepth, previous.lockDepth); loops.Clear(); loops.AddRange(previous.LoopLabels); return; }
        var parameters = callable.Declaration?.Parameters ?? callable.Lambda?.Parameters ?? [];
        var offset = callable.HasThis ? 1 : 0;
        for (var index = 0; index < callable.Parameters.Count; index++)
        {
            var parameter = callable.Parameters[index];
            if (!parameter.IsThis) { variables.Add(parameter); }
            // `_` discards a parameter, so several can be named that.
            if (!parameter.IsThis && parameter.Name != "_" && scope.Find(parameter.Name) is VariableSymbol { IsThis: false })
            { throw Error(parameter.Span, $"a local or parameter named \u0060{parameter.Name}\u0060 is already in scope", "choose a different name", "CHI0030"); }
            var defaultValue = index >= offset && parameters[index - offset].Default is { } value ? Convert(BindExpression(value, parameter.Type), parameter.Type, value.Span) : null;
            callable.Defaults.Add(defaultValue);
            if (parameter.Name != "_") { scope.Names[parameter.Name] = parameter; }
        }
        var body = callable.Declaration?.Body ?? callable.Lambda?.Body ?? callable.Test?.Body;
        var expression = callable.Declaration?.ExpressionBody ?? callable.Lambda?.ExpressionBody;
        if (body is not null) { callable.Body = BindBlock(body); }
        else if (expression is not null)
        {
            var value = BindExpression(expression, callable.ReturnType == Types.Never ? null : callable.ReturnType);
            if (callable.ReturnType == Types.Never) { callable.ReturnType = value.Type; }
            var statement = callable.ReturnType == Types.Void ?
                (BoundStatement)new BoundExpressionStatement(Convert(value, Types.Void, expression.Span), expression.Span) :
                new BoundReturn(Convert(value, callable.ReturnType, expression.Span), expression.Span);
            callable.Body = new([statement], scope.Locals.ToArray(), expression.Span);
        }
        if (callable.ReturnType == Types.Never) { callable.ReturnType = Types.Void; }
        // A statement that failed may have been the missing return, so only a clean body is checked.
        if (callable.ReturnType == Types.NoReturn && failures == failuresBefore && !Terminates(callable.Body!))
        {
            throw Error(callable.Span, $"\u0060{callable.Name}\u0060 is declared \u0060never\u0060, but it can reach its end",
                "end every path with a call that doesn't return, a \u0060throw\u0060 or an endless loop", "CHI0023");
        }
        if (callable.ReturnType != Types.Void && failures == failuresBefore && !Terminates(callable.Body!))
        {
            throw Error(callable.Span, $"\u0060{callable.Name}\u0060 can end without returning a \u0060{Display(callable.ReturnType)}\u0060",
                "add a return on every path", "CHI0023");
        }
        (scope, module, function, narrowed) = (previous.scope, previous.module, previous.function, previous.narrowed);
        (unsafeDepth, lockDepth) = (previous.unsafeDepth, previous.lockDepth);
        loops.Clear();
        loops.AddRange(previous.LoopLabels);
    }

    private void EnsureGlobalValue(VariableSymbol variable)
    {
        var previous = (module, scope, function);
        module = variable.Module!;
        scope = null;
        function = null;
        if (!initializing.Add(variable))
        { throw Error(variable.Span, $"initializer for \u0060{variable.Name}\u0060 is part of a cycle", "remove the cycle between top-level initializers", "CHI0007"); }
        var declaration = variable.Declaration!;
        using var typeScope = TypeScope(variable.OwnerType?.TypeParameters ?? []);
        var expected = declaration.Type is null ? null : ResolveType(declaration.Type);
        var value = declaration.Initializer is { } expression ? BindExpression(expression, expected) :
            DefaultOptional(expected, declaration.Span);
        variable.Type = expected ?? value.Type;
        RequireValueType(variable.Type, declaration.Span);
        RequireLocalTask(variable.Type, declaration.Span, "stored in a top-level variable");
        if (variable.Mutable && ContainsPlainClass(variable.Type, []))
        { throw Error(declaration.Span, "a top-level \u0060mut var\u0060 can't hold a plain class instance, because other tasks could use it at the same time", "declare the class as \u0060shared class\u0060", "CHI0035"); }
        if (variable.ExportName is not null && !(CField(variable.Type) || NullablePointer(variable.Type)))
        { throw Error(declaration.Span, $"\u0060{Display(variable.Type)}\u0060 isn't a C type, so C can't use the variable", CTypeHelp(variable.Type)); }
        variable.Initializer = Convert(value, variable.Type, declaration.Span);
        variable.Constant = ConstantEvaluator.Evaluate(variable.Initializer,
            this, (span, message) => Error(span, message, "assign runtime values inside a function; top-level values must be constant", "CHI0007"));
        initializing.Remove(variable);
        (module, scope, function) = previous;
    }

    private BoundBlock BindBlock(BlockStatement syntax, IEnumerable<VariableSymbol>? initial = null)
    {
        var parent = scope;
        scope = new(parent);
        if (initial is not null) { foreach (var variable in initial) { AddLocal(variable); } }
        var statements = BindStatements(syntax.Statements, syntax.Span);
        var result = new BoundBlock(statements, scope.Locals.ToArray(), syntax.Span);
        scope = parent;
        return result;
    }

    // A block's statements, in the current scope. At a `defer`, the rest of the block runs in a
    // `try` whose `finally` is the deferred statement, so it runs however the block ends, and
    // later defers run first (16.6).
    private List<BoundStatement> BindStatements(IReadOnlyList<Statement> list, SourceSpan span)
    {
        var statements = new List<BoundStatement>();
        for (var index = 0; index < list.Count; index++)
        {
            var statement = list[index];
            if (statement is DeferStatement deferred)
            {
                var rest = new BlockStatement(list.Skip(index + 1).ToArray(), span);
                Recover(() => statements.Add(BindDefer(deferred, rest)), () => { });
                break;
            }
            Recover(() => statements.Add(BindStatement(statement)), () =>
            {
                PoisonNames(statement);
                // It ends the block even so, which null checks and a missing `return` depend on.
                if (statement is ReturnStatement) { statements.Add(new BoundReturn(null, statement.Span)); }
            });
        }
        return statements;
    }

    private BoundStatement BindStatement(Statement statement)
    {
        switch (statement)
        {
            case BlockStatement block: return BindBlock(block);
            case DestructureStatement destructure:
            {
                var value = BindExpression(destructure.Initializer);
                if (value.Type.Kind != TypeKind.Tuple || value.Type.Elements.Count != destructure.Names.Count)
                { throw Error(destructure.Span, "tuple destructuring must name every element of a matching tuple", "use one name or underscore per tuple element"); }
                var variables = new VariableSymbol?[destructure.Names.Count];
                for (var index = 0; index < variables.Length; index++)
                {
                    var name = destructure.Names[index];
                    if (name.Text == "_") { continue; }
                    var variable = new VariableSymbol(name.Text, value.Type.Elements[index], destructure.Mutable, name.Span) { Owner = function, Module = module };
                    AddLocal(variable);
                    variables[index] = variable;
                }
                return new BoundDestructure(variables, value, destructure.Span);
            }
            case VariableStatement variableStatement:
            {
                var declaration = variableStatement.Declaration;
                var expected = declaration.Type is null ? null : ResolveType(declaration.Type);
                var value = declaration.Initializer is { } expression ? BindExpression(expression, expected) : DefaultOptional(expected, declaration.Span);
                var type = expected ?? value.Type;
                RequireValueType(type, declaration.Span);
                var variable = new VariableSymbol(declaration.Name, type, declaration.Mutable, declaration.Span)
                { Owner = function, Module = module, Declaration = declaration };
                AddLocal(variable);
                var initializer = Convert(value, type, declaration.Span);
                variable.Initializer = initializer;
                return new BoundVariableStatement(variable, initializer, statement.Span);
            }
            case FunctionStatement localFunction:
            {
                var declaration = localFunction.Declaration;
                var callable = new FunctionSymbol(declaration.Name, module)
                { Parent = function, Declaration = declaration, LinkName = $"chi.{module.Syntax.Key}.{function!.Name}.local.{module.LocalFunctions++}.{declaration.Name}" };
                BindSignature(callable);
                var variable = new VariableSymbol(declaration.Name, callable.Type, false, declaration.Span) { Owner = function, Module = module };
                AddLocal(variable);
                scope!.Names[declaration.Name] = callable;
                callable.LocalVariable = variable;
                Functions.Add(callable);
                BindFunction(callable, scope);
                return new BoundFunctionStatement(variable, callable, statement.Span);
            }
            case ExpressionStatement expression:
            {
                if (expression.Expression is not (CallExpression or ThrowExpression or UnaryExpression { Operator: "await" or "spawn" }))
                { throw Error(expression.Span, "this expression's value isn't used", "assign it to a variable, or remove it", "CHI0025"); }
                return new BoundExpressionStatement(BindExpression(expression.Expression), expression.Span);
            }
            // `(a, b) = value` works out the whole tuple first, then assigns its elements left
            // to right, so `(a, b) = (b, a)` swaps (6.10). It runs as a block that keeps the tuple
            // in a hidden variable.
            case AssignmentStatement { Target: TupleExpression targets } assignment:
            {
                if (assignment.Operator != "=")
                { throw Error(assignment.Span, $"`{assignment.Operator}` can't assign to a tuple of places", "use `=`, or update each place on its own"); }
                if (targets.Labels is not null) { throw Error(targets.Span, "the places a tuple is assigned to have no labels", "remove the labels"); }
                var places = targets.Elements.Select(item => item is NameExpression { Name: "_" } ? null : BindPlace(item)).ToArray();
                for (var index = 0; index < places.Length; index++)
                {
                    if (places[index] is { } place) { RequireMutable(place, targets.Elements[index].Span, false); }
                }
                BoundExpression value;
                if (assignment.Value is TupleExpression literal && literal.Elements.Count == places.Length)
                {
                    // Each element takes its place's type, as literals do in a plain assignment.
                    var elements = literal.Elements.Select((item, index) => places[index] is { } place
                        ? Convert(BindExpression(item, place.Type), place.Type, item.Span) : BindExpression(item)).ToArray();
                    foreach (var element in elements) { RequireValueType(element.Type, element.Span); }
                    value = new BoundAggregate(elements, Types.Tuple(elements.Select(element => element.Type).ToArray()), literal.Span);
                }
                else
                {
                    var expected = places.All(place => place is not null) && assignment.Value is not TupleExpression
                        ? Types.Tuple(places.Select(place => place!.Type).ToArray()) : null;
                    value = BindExpression(assignment.Value, expected);
                }
                if (value.Type.Kind != TypeKind.Tuple || value.Type.Elements.Count != places.Length)
                { throw Error(assignment.Span, "a tuple assignment needs a tuple with one element for each place", "write one place, or `_` to skip an element, per tuple element"); }
                var tuple = new VariableSymbol("(tuple)", value.Type, false, assignment.Span) { Owner = function, Module = module, Used = true };
                var statements = new List<BoundStatement> { new BoundVariableStatement(tuple, value, assignment.Span) };
                for (var index = 0; index < places.Length; index++)
                {
                    if (places[index] is not { } place) { continue; }
                    var label = index < value.Type.Labels.Count && value.Type.Labels[index] is { } named ? named : index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var element = new BoundField(new BoundVariable(tuple, assignment.Span), new(label, value.Type.Elements[index], null, index), targets.Elements[index].Span);
                    statements.Add(new BoundAssignment(place, "=", Convert(element, place.Type, targets.Elements[index].Span), targets.Elements[index].Span));
                    InvalidateNarrowing(place);
                }
                return new BoundBlock(statements, [tuple], assignment.Span);
            }
            case AssignmentStatement assignment:
            {
                var place = BindPlace(assignment.Target);
                RequireMutable(place, assignment.Target.Span, false);
                var type = place.Type;
                var valueType = assignment.Operator == "??=" && type.Kind == TypeKind.Optional ? type.Element! : type;
                var value = Convert(BindExpression(assignment.Value, valueType), valueType, assignment.Value.Span);
                if (assignment.Operator == "??=" && type.Kind != TypeKind.Optional)
                { throw Error(assignment.Span, "\u0060??=\u0060 requires an optional variable", "use \u0060=\u0060 for a non-optional variable"); }
                if (assignment.Operator != "=" && assignment.Operator != "??=") { CheckBinary(place, assignment.Operator[..^1], value, assignment.Span); }
                InvalidateNarrowing(place);
                return new BoundAssignment(place, assignment.Operator, value, assignment.Span);
            }
            case ReturnStatement returned when function?.Kind == FunctionKind.Constructor:
            {
                if (returned.Value is not null) { throw Error(returned.Span, "a constructor returns the value it builds", "write plain \u0060return\u0060"); }
                return new BoundReturn(new BoundVariable(function.This!, returned.Span), returned.Span);
            }
            case ReturnStatement returned when function?.ReturnType == Types.NoReturn:
                throw Error(returned.Span, $"\u0060{function.Name}\u0060 is declared \u0060never\u0060, so it can't return",
                    "end it with a call that doesn't return, a \u0060throw\u0060 or an endless loop, or give it a result type");
            case ReturnStatement returned:
            {
                var value = returned.Value is null ? null : BindExpression(returned.Value, function!.ReturnType == Types.Never ? null : function.ReturnType);
                if (function!.ReturnType == Types.Never) { function.ReturnType = value?.Type ?? Types.Void; }
                if (function.ReturnType == Types.Void && value is not null || function.ReturnType != Types.Void && value is null)
                { throw Error(returned.Span, "this return doesn't match the function's return type", function.ReturnType == Types.Void ? "write plain \u0060return\u0060" : "return a value of the declared type"); }
                return new BoundReturn(value is null ? null : Convert(value, function.ReturnType, returned.Span), returned.Span);
            }
            case IfStatement conditional:
            {
                var condition = RequireBool(BindExpression(conditional.Condition), conditional.Condition.Span);
                var before = new HashSet<(VariableSymbol Root, string Path)>(narrowed);
                ApplyNarrowing(condition, true);
                var then = BindBlock(conditional.Then);
                var afterThen = new HashSet<(VariableSymbol Root, string Path)>(narrowed);
                narrowed = new(before);
                ApplyNarrowing(condition, false);
                var otherwise = conditional.Else is null ? null : BindStatement(conditional.Else);
                if (Terminates(then)) { /* keep facts from the path that continues */ }
                else if (otherwise is not null && Terminates(otherwise)) { narrowed = afterThen; }
                else { narrowed.IntersectWith(afterThen); }
                return new BoundIf(condition, then, otherwise, conditional.Span);
            }
            case WhileStatement loop:
            {
                narrowed.RemoveWhere(place => place.Root.Mutable);
                var condition = RequireBool(BindExpression(loop.Condition), loop.Condition.Span);
                loops.Add(loop.Label);
                // `do` runs its body once before the condition is asked.
                if (!loop.IsDoWhile) { ApplyNarrowing(condition, true); }
                var body = BindBlock(loop.Body);
                loops.RemoveAt(loops.Count - 1);
                narrowed.RemoveWhere(place => place.Root.Mutable);
                return new BoundWhile(condition, body, loop.IsDoWhile, loop.Label, loop.Span);
            }
            case ForStatement loop:
            {
                var collection = BindExpression(loop.Collection);
                CheckNotOptional(collection, loop.Collection.Span);
                if (collection.Type.Kind is not (TypeKind.List or TypeKind.Array or TypeKind.Set or TypeKind.Range or TypeKind.Map) &&
                    IteratorElement(collection.Type) is { } produced)
                { return BindIteratorLoop(loop, collection, produced); }
                var element = collection.Type.Kind switch
                {
                    TypeKind.List or TypeKind.Array or TypeKind.Set => collection.Type.Element!,
                    TypeKind.Range => Types.Int,
                    TypeKind.Map => Types.Tuple([collection.Type.Elements[0], collection.Type.Elements[1]]),
                    _ => throw Error(loop.Collection.Span, "this value can't be iterated", "use a list, array, set, map, range, or a type that implements \u0060Iterator<T>\u0060")
                };
                VariableSymbol?[]? names = null;
                var variable = new VariableSymbol(loop.Name, element, false, loop.Span) { Owner = function, Module = module, Used = loop.Names is not null };
                var initial = new List<VariableSymbol>();
                if (loop.Names is not null)
                {
                    if (element.Kind != TypeKind.Tuple || element.Elements.Count != loop.Names.Count)
                    { throw Error(loop.Span, "the loop's names don't match the tuple elements", "use one name per tuple element"); }
                    names = new VariableSymbol?[loop.Names.Count];
                    variable = new VariableSymbol("(tuple)", element, false, loop.Span) { Owner = function, Module = module, Used = true };
                    for (var index = 0; index < names.Length; index++)
                    {
                        if (loop.Names[index].Text == "_") { continue; }
                        names[index] = new VariableSymbol(loop.Names[index].Text, element.Elements[index], false, loop.Names[index].Span) { Owner = function, Module = module };
                        initial.Add(names[index]!);
                    }
                }
                else { initial.Add(variable); }
                var index2 = loop.IndexName is null ? null : new VariableSymbol(loop.IndexName, Types.Int, false, loop.Span) { Owner = function, Module = module };
                if (index2 is not null) { initial.Add(index2); }
                loops.Add(loop.Label);
                // The body runs again after what it changes.
                narrowed.RemoveWhere(place => place.Root.Mutable);
                var parent = scope;
                scope = new(parent);
                if (names is not null) { scope.Locals.Add(variable); }
                foreach (var item in initial) { AddLocal(item); }
                var statements = BindStatements(loop.Body.Statements, loop.Body.Span);
                var body = new BoundBlock(statements, scope.Locals.ToArray(), loop.Body.Span);
                scope = parent;
                loops.RemoveAt(loops.Count - 1);
                narrowed.RemoveWhere(place => place.Root.Mutable);
                return new BoundFor(variable, index2, collection, body, loop.Label, loop.Span) { Destructure = names };
            }
            case LockStatement locked:
            {
                foreach (var name in locked.Names)
                {
                    if (ResolveSymbol(name.Text, name.Span) is not VariableSymbol { Global: true, Mutable: true } target)
                    { throw Error(name.Span, $"\u0060{name.Text}\u0060 isn't a top-level or static \u0060mut var\u0060", "lock only protected variables"); }
                    target.Used = true;
                }
                lockDepth++;
                var body = BindBlock(locked.Body);
                lockDepth--;
                return new BoundLock(body, locked.Span);
            }
            case UnsafeStatement unsafeBlock:
            {
                unsafeDepth++;
                var body = BindBlock(unsafeBlock.Body);
                unsafeDepth--;
                return body;
            }
            case JumpStatement jump:
                if (loops.Count == 0 || jump.Label is not null && !loops.Contains(jump.Label))
                { throw Error(jump.Span, "this jump has no matching enclosing loop", "put it inside a loop, or check its label"); }
                return new BoundJump(jump.IsBreak, jump.Label, jump.Span);
            case TryStatement guarded:
                return BindTry(guarded);
            case DeferStatement deferred:
                // Alone as a branch's body, it runs when the branch ends.
                return BindBlock(new BlockStatement([deferred], deferred.Span));
            case SwitchStatement switched:
            {
                var subject = BindExpression(switched.Subject);
                return new BoundSwitchStatement(subject, BindArms(subject.Type, switched.Arms, false, null, switched.Span), switched.Span);
            }
            default: throw new InvalidOperationException("unknown statement");
        }
    }
}
