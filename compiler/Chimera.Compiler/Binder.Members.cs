using System.Numerics;

namespace Chimera.Compiler;

public sealed partial class Binder
{
    private int nextTypeId;
    private bool fieldsReady;

    // Whether a type can be a map key or meets a constraint depends on the fields, constraints and
    // interfaces of types that may be declared later, so while types are being declared these checks wait.
    private bool typesReady;
    private TypeSymbol? declaring;
    private readonly List<(ModuleSymbol Module, TypeSymbol? Declaring, IReadOnlyList<TypeSymbol> Types, Action Check)> laterChecks = [];
    private void CheckOnceDeclared(IReadOnlyList<TypeSymbol> types, Action check)
    {
        if (typesReady) { check(); } else { laterChecks.Add((module, declaring, types, check)); }
    }
    private void CheckDeclared()
    {
        typesReady = true;
        foreach (var (owner, type, types, check) in laterChecks)
        {
            // What a type with an error of its own supports isn't known.
            if (types.Any(HasPoison)) { continue; }
            module = owner;
            Recover(check, () => { if (type is not null) { type.Poisoned = true; } });
        }
        laterChecks.Clear();
    }
    private static bool HasPoison(TypeSymbol type) => type.Poisoned || type.Root.Poisoned || type.Element is { } element && HasPoison(element) ||
        type.Elements.Any(HasPoison) || type.Arguments.Any(HasPoison) || type.Result is { } result && HasPoison(result);

    private int unsafeDepth;
    private int lockDepth;
    private readonly Dictionary<string, TypeSymbol> instances = new(StringComparer.Ordinal);
    private readonly List<Dictionary<string, TypeSymbol>> typeScopes = [];
    private readonly Dictionary<TypeSymbol, List<TypeSymbol>> extensionInterfaces = new(new SameType());

    // Types such as `int[]` are a new symbol each time they're written, so they're compared by what they are.
    private sealed class SameType : IEqualityComparer<TypeSymbol>
    {
        public bool Equals(TypeSymbol? left, TypeSymbol? right) => left is not null && right is not null && Types.Same(left, right);
        public int GetHashCode(TypeSymbol type) => HashCode.Combine(type.Kind, type.Nominal ? type.Root.Id : 0);
    }
    private TypeSymbol? comparable;
    private TypeSymbol? equatable;
    private TypeSymbol? hashable;

    private sealed class Popper(Action action) : IDisposable { public void Dispose() => action(); }
    private IDisposable TypeScope(IEnumerable<TypeSymbol> parameters)
    {
        var names = new Dictionary<string, TypeSymbol>(StringComparer.Ordinal);
        foreach (var parameter in parameters) { names[parameter.Name] = parameter; }
        typeScopes.Add(names);
        return new Popper(() => typeScopes.RemoveAt(typeScopes.Count - 1));
    }
    private TypeSymbol? FindTypeParameter(string name)
    {
        for (var index = typeScopes.Count - 1; index >= 0; index--)
        {
            if (typeScopes[index].TryGetValue(name, out var type)) { return type; }
        }
        return null;
    }
    private static IEnumerable<TypeSymbol> FunctionTypeParameters(FunctionSymbol callable)
    {
        foreach (var parameter in callable.TypeParameters) { yield return parameter; }
        if (callable.OwnerType is { } owner) { foreach (var parameter in owner.TypeParameters) { yield return parameter; } }
        if (callable.Extension is { } extension) { foreach (var parameter in extension.TypeParameters) { yield return parameter; } }
    }

    // Built-in interfaces (13.6) exist per compilation, so extensions can't leak between programs.
    private TypeSymbol BuiltinInterface(string name)
    {
        switch (name)
        {
            case "Comparable":
                if (comparable is null)
                {
                    comparable = new TypeSymbol("Comparable", TypeKind.Interface) { Id = ++nextTypeId, Module = Modules[0] };
                    var parameter = new TypeSymbol("T", TypeKind.TypeParameter) { Id = ++nextTypeId };
                    comparable.TypeParameters.Add(parameter);
                    var compare = new FunctionSymbol("compareTo", Modules[0])
                    { OwnerType = comparable, Kind = FunctionKind.Method, Abstract = true, ReturnType = Types.Int, LinkName = "chi.Comparable.compareTo" };
                    compare.This = new("this", comparable, false, default) { Parameter = true, IsThis = true, Owner = compare, Used = true };
                    compare.Parameters.Add(compare.This);
                    compare.Parameters.Add(new("other", parameter, false, default) { Parameter = true, Owner = compare, Used = true });
                    compare.Defaults.AddRange([null, null]);
                    comparable.Methods.Add("compareTo", compare);
                }
                return comparable;
            case "Equatable": return equatable ??= new TypeSymbol("Equatable", TypeKind.Interface) { Id = ++nextTypeId, Module = Modules[0] };
            default: return hashable ??= new TypeSymbol("Hashable", TypeKind.Interface) { Id = ++nextTypeId, Module = Modules[0] };
        }
    }

    private void DeclareTypeParameters(TypeSymbol type)
    {
        var syntax = type.Declaration switch
        {
            StructDeclaration structure => structure.TypeParameters,
            EnumDeclaration enumeration => enumeration.TypeParameters,
            InterfaceDeclaration contract => contract.TypeParameters,
            _ => []
        };
        foreach (var parameter in syntax)
        {
            if (type.TypeParameters.Any(existing => existing.Name == parameter.Name))
            { throw Error(parameter.Span, $"type parameter `{parameter.Name}` is declared twice", "use distinct names", "CHI0032"); }
            type.TypeParameters.Add(new TypeSymbol(parameter.Name, TypeKind.TypeParameter) { Id = ++nextTypeId, Module = module });
        }
    }
    private void BindConstraints(IReadOnlyList<TypeParameterSyntax> syntax, IReadOnlyList<TypeSymbol> parameters)
    {
        using var _ = TypeScope(parameters);
        for (var index = 0; index < syntax.Count; index++)
        {
            foreach (var constraint in syntax[index].Constraints)
            {
                var type = ResolveType(constraint);
                if (type.Kind != TypeKind.Interface) { throw Error(constraint.Span, $"`{Display(type)}` isn't an interface", "constrain type parameters with interfaces"); }
                parameters[index].Constraints.Add(type);
            }
        }
    }
    private void DeclareFunctionTypeParameters(FunctionSymbol callable)
    {
        var syntax = callable.Declaration?.TypeParameters ?? [];
        if (syntax.Count == 0 || callable.TypeParameters.Count != 0) { return; }
        foreach (var parameter in syntax)
        {
            if (callable.TypeParameters.Any(existing => existing.Name == parameter.Name) || callable.OwnerType?.TypeParameters.Any(existing => existing.Name == parameter.Name) == true)
            { throw Error(parameter.Span, $"type parameter `{parameter.Name}` is declared twice", "use distinct names", "CHI0032"); }
            callable.TypeParameters.Add(new TypeSymbol(parameter.Name, TypeKind.TypeParameter) { Id = ++nextTypeId, Module = module, Owner = callable });
        }
        using var _ = TypeScope(callable.OwnerType?.TypeParameters ?? []);
        BindConstraints(syntax, callable.TypeParameters);
    }

    private static string InstanceKey(TypeSymbol definition, IReadOnlyList<TypeSymbol> arguments) =>
        definition.Id + "<" + string.Join(",", arguments.Select(TypeIdentity)) + ">";
    internal static string TypeIdentity(TypeSymbol type) => type.Kind switch
    {
        TypeKind.Optional or TypeKind.List or TypeKind.Set or TypeKind.Task or TypeKind.Pointer => type.Kind + "(" + TypeIdentity(type.Element!) + ")",
        TypeKind.Array => "array" + type.Length + "(" + TypeIdentity(type.Element!) + ")",
        TypeKind.Map or TypeKind.Tuple => type.Kind + "(" + string.Join(",", type.Elements.Select((item, index) => (type.Labels.Count > index ? type.Labels[index] + ":" : "") + TypeIdentity(item))) + ")",
        TypeKind.Function => "fn(" + string.Join(",", type.Elements.Select((item, index) => (type.MutableParameters[index] ? "mut " : "") + TypeIdentity(item))) + ")" + TypeIdentity(type.Result!) +
            string.Concat(type.Errors.Select(error => "|" + TypeIdentity(error))),
        _ when type.Definition is not null => "#" + type.Definition.Id + "<" + string.Join(",", type.Arguments.Select(TypeIdentity)) + ">",
        _ when type.Nominal || type.Kind == TypeKind.TypeParameter => "#" + type.Id,
        _ => type.Name
    };

    private TypeSymbol Instantiate(TypeSymbol definition, IReadOnlyList<TypeSymbol> arguments)
    {
        if (arguments.Count != definition.TypeParameters.Count)
        { throw new CompilationException(new("CHI0099", default, $"`{Display(definition)}` needs {definition.TypeParameters.Count} type arguments", "write every type argument"), module.Syntax.Source); }
        if (arguments.Count == 0 || arguments.Zip(definition.TypeParameters).All(pair => ReferenceEquals(pair.First, pair.Second))) { return definition; }
        var key = InstanceKey(definition, arguments);
        if (instances.TryGetValue(key, out var existing)) { return existing; }
        var name = (definition.Module?.Syntax.Key ?? "") + "." + (definition.Declaration?.Name ?? definition.Name) + "<" + string.Join(", ", arguments.Select(Display)) + ">";
        var instance = new TypeSymbol(name, definition.Kind)
        { Module = definition.Module, Declaration = definition.Declaration, Definition = definition, Arguments = arguments, IsShared = definition.IsShared, Id = ++nextTypeId };
        instance.IsError = definition.IsError;
        instances.Add(key, instance);
        // A type whose fields need itself with larger arguments, as in `class Node<T> { next: Node<Node<T>>? }`,
        // would need infinitely many. No type anyone writes has this many parts.
        if (arguments.Sum(Parts) > 200) { ReportEndless(definition); }
        if (fieldsReady) { Fill(instance); }
        return instance;
    }

    // The instances still to be given their fields. Filling one in can need others, which wait here instead
    // of being filled in within it, so that a long chain of them doesn't use up the stack.
    private readonly Stack<TypeSymbol> unfilled = [];
    private bool filling;
    private readonly HashSet<TypeSymbol> endless = new(ReferenceEqualityComparer.Instance);
    private void Fill(TypeSymbol instance)
    {
        unfilled.Push(instance);
        if (filling) { return; }
        filling = true;
        while (unfilled.TryPop(out var next))
        {
            if (!endless.Contains(next.Definition!)) { FillInstance(next); }
            if (endless.Contains(next.Definition!)) { Empty(next); }
        }
        filling = false;
    }
    private void ReportEndless(TypeSymbol definition)
    {
        // `Comparable` isn't the one at fault: the type that implements it is.
        if (definition.Declaration is null || !endless.Add(definition)) { return; }
        definition.Poisoned = true;
        // Without fields, its instances don't lead to each other.
        foreach (var instance in instances.Values.Where(instance => instance.Definition == definition)) { Empty(instance); }
        Record(new CompilationException(new("CHI0099", definition.Declaration.Span, "generic instantiation doesn't terminate", "avoid generic recursion that creates ever larger types"),
            definition.Module!.Syntax.Source));
    }

    private static void Empty(TypeSymbol instance)
    {
        instance.Fields.Clear();
        instance.Cases.Clear();
        instance.Interfaces.Clear();
    }
    // How many types a type is written with.
    private static int Parts(TypeSymbol type) =>
        1 + (type.Element is { } element ? Parts(element) : 0) + type.Elements.Sum(Parts) + type.Arguments.Sum(Parts) + (type.Result is { } result ? Parts(result) : 0) + type.Errors.Sum(Parts);
    private void FillInstance(TypeSymbol instance)
    {
        var definition = instance.Definition!;
        var map = Substitution(definition.TypeParameters, instance.Arguments);
        if (instance.Fields.Count == 0)
        { foreach (var field in definition.Fields) { instance.Fields.Add(new(field.Name, Substitute(field.Type, map), field.Syntax, field.Index)); } }
        if (instance.Cases.Count == 0)
        {
            foreach (var item in definition.Cases)
            {
                instance.Cases.Add(new(item.Name, instance, item.Fields.Select(field => new FieldSymbol(field.Name, Substitute(field.Type, map), field.Syntax, field.Index)).ToArray(), item.Tag)
                { RawValue = item.RawValue });
            }
        }
        instance.RawType = definition.RawType;
        if (instance.Interfaces.Count == 0) { instance.Interfaces.AddRange(definition.Interfaces.Select(item => Substitute(item, map))); }
    }
    private static Dictionary<TypeSymbol, TypeSymbol> Substitution(IReadOnlyList<TypeSymbol> parameters, IReadOnlyList<TypeSymbol> arguments)
    {
        var map = new Dictionary<TypeSymbol, TypeSymbol>(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < parameters.Count && index < arguments.Count; index++) { map[parameters[index]] = arguments[index]; }
        return map;
    }
    private TypeSymbol Substitute(TypeSymbol type, IReadOnlyDictionary<TypeSymbol, TypeSymbol> map)
    {
        if (map.Count == 0) { return type; }
        if (map.TryGetValue(type, out var replacement)) { return replacement; }
        switch (type.Kind)
        {
            case TypeKind.Optional: { var element = Substitute(type.Element!, map); return ReferenceEquals(element, type.Element) ? type : Types.Optional(element); }
            case TypeKind.List: { var element = Substitute(type.Element!, map); return ReferenceEquals(element, type.Element) ? type : Types.List(element); }
            case TypeKind.Set: { var element = Substitute(type.Element!, map); return ReferenceEquals(element, type.Element) ? type : Types.Set(element); }
            case TypeKind.Task: { var element = Substitute(type.Element!, map); return ReferenceEquals(element, type.Element) ? type : Types.Task(element); }
            case TypeKind.Pointer: { var element = Substitute(type.Element!, map); return ReferenceEquals(element, type.Element) ? type : Types.Pointer(element); }
            case TypeKind.Array: { var element = Substitute(type.Element!, map); return ReferenceEquals(element, type.Element) ? type : Types.Array(element, type.Length); }
            case TypeKind.Map:
            {
                var key = Substitute(type.Elements[0], map);
                var value = Substitute(type.Elements[1], map);
                return ReferenceEquals(key, type.Elements[0]) && ReferenceEquals(value, type.Elements[1]) ? type : Types.Map(key, value);
            }
            case TypeKind.Tuple:
            {
                var elements = type.Elements.Select(element => Substitute(element, map)).ToArray();
                return elements.Zip(type.Elements).All(pair => ReferenceEquals(pair.First, pair.Second)) ? type : Types.Tuple(elements, type.Labels);
            }
            case TypeKind.Function:
            {
                var elements = type.Elements.Select(element => Substitute(element, map)).ToArray();
                var result = Substitute(type.Result!, map);
                var errors = type.Errors.Select(error => Substitute(error, map)).ToArray();
                return Types.Function(elements, result, type.MutableParameters, errors);
            }
            case TypeKind.Struct or TypeKind.Enum or TypeKind.Class or TypeKind.Interface:
            {
                var definition = type.Definition ?? type;
                if (!definition.Generic) { return type; }
                var arguments = (type.Definition is null ? definition.TypeParameters : type.Arguments).Select(argument => Substitute(argument, map)).ToArray();
                return Instantiate(definition, arguments);
            }
            default: return type;
        }
    }

    private void BindInterfaces(TypeSymbol type)
    {
        var syntax = type.Declaration switch { StructDeclaration structure => structure.Implements, EnumDeclaration enumeration => enumeration.Implements, _ => [] };
        using var _ = TypeScope(type.TypeParameters);
        foreach (var item in syntax)
        {
            if (item is NamedTypeSyntax { Name: "Error", Arguments.Count: 0 }) { type.IsError = true; continue; }
            var contract = ResolveType(item);
            if (contract.Kind != TypeKind.Interface) { throw Error(item.Span, $"`{Display(contract)}` isn't an interface", "list interfaces after `impl`"); }
            if (contract == equatable || contract == hashable) { throw Error(item.Span, $"`{Display(contract)}` is generated automatically", "remove it from the `impl` list"); }
            if (type.Interfaces.Any(existing => Types.Same(existing, contract))) { throw Error(item.Span, "this interface is listed twice", "list it once", "CHI0032"); }
            type.Interfaces.Add(contract);
        }
        foreach (var instance in instances.Values.Where(instance => instance.Definition == type).ToArray()) { instance.Interfaces.Clear(); Fill(instance); }
    }

    private void DeclareMembers(TypeSymbol type)
    {
        IReadOnlyList<FunctionDeclaration> members;
        IReadOnlyList<VariableDeclaration> statics;
        switch (type.Declaration)
        {
            case StructDeclaration structure: members = structure.Members; statics = structure.Statics; BindConstraints(structure.TypeParameters, type.TypeParameters); break;
            case EnumDeclaration enumeration: members = enumeration.Members; statics = enumeration.Statics; BindConstraints(enumeration.TypeParameters, type.TypeParameters); break;
            case InterfaceDeclaration contract:
                BindConstraints(contract.TypeParameters, type.TypeParameters);
                members = contract.Members.Concat(contract.Properties.Select(property => new FunctionDeclaration(property.Name, [], property.Type, [], null, null, false, property.Span) { Kind = FunctionKind.Property })).ToArray();
                statics = [];
                break;
            default: return;
        }
        foreach (var member in members) { DeclareMember(type, null, member, type.Methods, type.Statics); }
        foreach (var variable in statics)
        {
            if (type.Statics.ContainsKey(variable.Name) || type.Methods.ContainsKey(variable.Name) || type.Fields.Any(field => field.Name == variable.Name))
            { throw Error(variable.Span, $"`{variable.Name}` is already declared in this type", "rename it", "CHI0032"); }
            if (type.Generic) { throw Error(variable.Span, "a generic type can't declare static variables", "move the variable to the top level"); }
            ValidateName(variable.Name, variable.Span);
            if (variable.Attributes.Count > 0)
            { throw Error(variable.Attributes[0].Span, $"\u0060@{variable.Attributes[0].Name}\u0060 can't be applied to a static variable", "export a top-level variable instead (19.4)"); }
            type.Statics.Add(variable.Name, DeclareGlobal(variable, module, type));
        }
        type.MembersBound = true;
    }
    private void DeclareMember(TypeSymbol type, ExtensionSymbol? extension, FunctionDeclaration member, Dictionary<string, FunctionSymbol> methods, Dictionary<string, Symbol> statics)
    {
        var typeName = extension is null ? type.Declaration?.Name ?? type.Name : "extension." + Display(type).Replace('<', '(').Replace('>', ')');
        var link = $"chi.{module.Syntax.Key}.{typeName}.{member.Name}";
        switch (member.Kind)
        {
            case FunctionKind.Constructor:
            {
                if (extension is not null || type.Kind is not (TypeKind.Struct or TypeKind.Class)) { throw Error(member.Span, "only structs and classes declare a constructor", "use a static function to build other values"); }
                if (type.Constructor is not null) { throw Error(member.Span, "a type may declare one constructor", "use static functions for other ways to build values", "CHI0032"); }
                type.Constructor = new FunctionSymbol("constructor", module) { Declaration = member, OwnerType = type, Kind = FunctionKind.Constructor, Private = member.Private, LinkName = link };
                Functions.Add(type.Constructor);
                return;
            }
            case FunctionKind.Destructor:
            {
                if (extension is not null || type.Kind != TypeKind.Class) { throw Error(member.Span, "only classes declare a destructor", "use a class to release resources"); }
                if (type.Destructor is not null) { throw Error(member.Span, "a class may declare one destructor", "remove the duplicate", "CHI0032"); }
                type.Destructor = new FunctionSymbol("destructor", module) { Declaration = member, OwnerType = type, Kind = FunctionKind.Destructor, LinkName = link };
                Functions.Add(type.Destructor);
                return;
            }
        }
        ValidateName(member.Name, member.Span);
        if (methods.ContainsKey(member.Name) || statics.ContainsKey(member.Name) || type.Fields.Any(field => field.Name == member.Name) ||
            extension is not null && FindDeclaredMember(type, member.Name) is not null)
        { throw Error(member.Span, $"`{member.Name}` is already declared for this type", "rename it; Chimera doesn't overload methods", "CHI0032"); }
        var callable = new FunctionSymbol(member.Name, module)
        {
            Declaration = member, OwnerType = type, Extension = extension, Kind = member.Kind, Static = member.Static, Mutating = member.Mutating,
            Private = member.Private, Abstract = type.Kind == TypeKind.Interface && member.Body is null && member.ExpressionBody is null, LinkName = link
        };
        Functions.Add(callable);
        if (member.Static) { statics.Add(member.Name, callable); } else { methods.Add(member.Name, callable); }
    }
    private static FunctionSymbol? FindDeclaredMember(TypeSymbol type, string name) =>
        (type.Definition ?? type).Methods.GetValueOrDefault(name) ?? (type.Definition ?? type).Statics.GetValueOrDefault(name) as FunctionSymbol;

    private void DeclareExtension(ExtensionSymbol extension)
    {
        var target = ResolveType(extension.Declaration.Target);
        if (target.Kind is TypeKind.Interface or TypeKind.TypeParameter or TypeKind.Void) { throw Error(extension.Declaration.Span, "this type can't be extended", "extend a concrete type"); }
        if (target.Definition is not null) { throw Error(extension.Declaration.Span, "extensions of generic instances aren't supported", "extend the generic type itself, or a concrete non-generic type"); }
        extension.Target = target;
        if (target.Generic) { extension.TypeParameters.AddRange(target.TypeParameters); }
        using var _ = TypeScope(extension.TypeParameters);
        foreach (var member in extension.Declaration.Members) { DeclareMember(target, extension, member, extension.Methods, extension.Statics); }
        foreach (var variable in extension.Declaration.Statics)
        {
            if (extension.Statics.ContainsKey(variable.Name) || extension.Methods.ContainsKey(variable.Name))
            { throw Error(variable.Span, $"`{variable.Name}` is already declared in this extension", "rename it", "CHI0032"); }
            var symbol = new VariableSymbol(variable.Name, Types.Void, variable.Mutable, variable.Span)
            {
                Global = true, Module = module, Declaration = variable, Exported = true, OwnerType = target, Private = variable.Private,
                LinkName = $"chi.{module.Syntax.Key}.extension.{Display(target)}.{variable.Name}"
            };
            Globals.Add(symbol);
            variables.Add(symbol);
            extension.Statics.Add(variable.Name, symbol);
        }
        foreach (var item in extension.Declaration.Implements)
        {
            var contract = ResolveType(item);
            if (contract.Kind != TypeKind.Interface) { throw Error(item.Span, $"`{Display(contract)}` isn't an interface", "list interfaces after `impl`"); }
            extension.Interfaces.Add(contract);
            if (!extensionInterfaces.TryGetValue(target, out var list)) { extensionInterfaces[target] = list = []; }
            list.Add(contract);
        }
    }

    private bool ImplementsInterface(TypeSymbol type, TypeSymbol contract)
    {
        if (contract == equatable) { return SupportsValueOperation(type, false, []); }
        if (contract == hashable) { return SupportsValueOperation(type, false, []) && !ContainsFloat(type, []); }
        if (contract.Definition == comparable && contract.Arguments.Count == 1 && Types.Same(contract.Arguments[0], type) &&
            (type.Numeric || type.Kind is TypeKind.Character or TypeKind.String || type.Kind == TypeKind.Enum && type.Cases.All(item => item.Fields.Count == 0)))
        { return true; }
        if (type.Kind == TypeKind.TypeParameter) { return type.Constraints.Any(constraint => Types.Same(constraint, contract)); }
        if (Types.Same(type, contract)) { return true; }
        if (type.Interfaces.Any(item => Types.Same(item, contract))) { return true; }
        return extensionInterfaces.TryGetValue(type.Definition ?? type, out var list) && list.Any(item => Types.Same(type.Definition is null ? item : Substitute(item, Substitution(type.Definition.TypeParameters, type.Arguments)), contract));
    }
    private static bool ContainsFloat(TypeSymbol type, HashSet<TypeSymbol> visited)
    {
        if (!visited.Add(type)) { return false; }
        return type.Kind switch
        {
            TypeKind.Float => true,
            TypeKind.Optional or TypeKind.List or TypeKind.Set or TypeKind.Array => ContainsFloat(type.Element!, visited),
            TypeKind.Tuple or TypeKind.Map => type.Elements.Any(element => ContainsFloat(element, visited)),
            TypeKind.Struct => type.Fields.Any(field => ContainsFloat(field.Type, visited)),
            TypeKind.Enum => type.Cases.SelectMany(item => item.Fields).Any(field => ContainsFloat(field.Type, visited)),
            _ => false
        };
    }

    // Every interface member must be implemented, unless the interface supplies a default (CHI0037).
    private void CheckConformance(TypeSymbol type)
    {
        foreach (var contract in type.Interfaces) { CheckImplementation(type, contract, type.Declaration!.Span, null); }
    }
    private void CheckExtensionConformance(ExtensionSymbol extension)
    {
        module = extension.Module;
        foreach (var contract in extension.Interfaces) { CheckImplementation(extension.Target!, contract, extension.Declaration.Span, extension); }
    }
    private void CheckImplementation(TypeSymbol type, TypeSymbol contract, SourceSpan span, ExtensionSymbol? extension)
    {
        var definition = contract.Definition ?? contract;
        var map = Substitution(definition.TypeParameters, contract.Arguments);
        map[definition] = contract;
        var missing = new List<string>();
        foreach (var requirement in definition.Methods.Values)
        {
            var implementation = FindImplementation(type, requirement.Name, extension);
            if (implementation is null && type.Fields.FirstOrDefault(field => field.Name == requirement.Name) is { } field && requirement.Kind == FunctionKind.Property)
            {
                if (!Types.Same(field.Type, Substitute(requirement.ReturnType, map)))
                { throw Error(span, $"field `{field.Name}` doesn't have the type that `{Display(contract)}` requires", $"declare it as `{field.Name}: {Display(Substitute(requirement.ReturnType, map))}`", "CHI0037"); }
                continue;
            }
            if (implementation is null)
            {
                if (!requirement.Abstract)
                {
                    if (contract.Definition is not null) { throw Error(span, $"default member `{requirement.Name}` of a generic interface must be implemented", $"implement `{requirement.Name}`", "CHI0037"); }
                    (extension?.Methods ?? type.Methods).TryAdd(requirement.Name, requirement);
                    continue;
                }
                missing.Add(requirement.Kind == FunctionKind.Property ? $"{requirement.Name}: {Display(Substitute(requirement.ReturnType, map))}" : requirement.Name + "()");
                continue;
            }
            if (implementation.Kind != requirement.Kind && !(implementation.Kind == FunctionKind.Property && requirement.Kind == FunctionKind.Property))
            { throw Error(implementation.Span, $"`{requirement.Name}` must be a {(requirement.Kind == FunctionKind.Property ? "property" : "method")} to implement `{Display(contract)}`", "match the interface declaration", "CHI0037"); }
            var expected = requirement.Parameters.Skip(1).Select(parameter => Substitute(parameter.Type, map)).ToArray();
            var actual = implementation.Parameters.Skip(1).Select(parameter => parameter.Type).ToArray();
            // A `mut` requirement can be met with or without `mut`; other requirements can't be met with it. Whoever calls
            // either one passes an address for a `mut` parameter, so those must be the same.
            if (implementation.Mutating && !requirement.Mutating || implementation.Static || implementation.Generic && implementation.TypeParameters.Count > 0 || expected.Length != actual.Length ||
                !expected.Zip(actual).All(pair => Types.Same(pair.First, pair.Second)) ||
                requirement.Parameters.Zip(implementation.Parameters).Skip(1).Any(pair => pair.First.Mutable != pair.Second.Mutable) || !Types.Same(Substitute(requirement.ReturnType, map), implementation.ReturnType))
            {
                throw Error(implementation.Span, $"`{implementation.Name}` doesn't match `{Display(contract)}`",
                    "use the parameter and return types the interface declares, and `mut` only where it does", "CHI0037");
            }
        }
        if (missing.Count > 0)
        {
            throw Error(span, $"`{Display(type)}` is missing members of `{Display(contract)}`",
                "implement " + string.Join(", ", missing.Select(name => $"`{name}`")), "CHI0037");
        }
    }
    private FunctionSymbol? FindImplementation(TypeSymbol type, string name, ExtensionSymbol? extension)
    {
        var root = type.Definition ?? type;
        if (root.Methods.TryGetValue(name, out var method) && method.OwnerType?.Kind != TypeKind.Interface) { return method; }
        if (extension?.Methods.GetValueOrDefault(name) is { } extended && extended.OwnerType?.Kind != TypeKind.Interface) { return extended; }
        foreach (var item in Modules.SelectMany(candidate => candidate.Extensions).Where(item => item.Target is not null && Types.Same(item.Target, root)))
        {
            if (item.Methods.GetValueOrDefault(name) is { } candidate && candidate.OwnerType?.Kind != TypeKind.Interface) { return candidate; }
        }
        return null;
    }

    // @packed, @layout("C") and @align(n) describe a struct's memory layout (19.1, 19.5).
    private void ApplyTypeAttributes(TypeSymbol type)
    {
        foreach (var attribute in type.Declaration!.Attributes)
        {
            if (type.Kind != TypeKind.Struct) { throw Error(attribute.Span, $"\u0060@{attribute.Name}\u0060 can't be applied to this declaration", "use layout attributes on structs"); }
            switch (attribute.Name)
            {
                case "packed" when attribute.Arguments.Count == 0: type.Packed = true; break;
                case "layout" when attribute.Arguments is [TextLiteral { Value: "C" }]: type.CLayout = true; break;
                case "align" when attribute.Arguments is [IntegerLiteral { Value: var alignment }] && alignment > 0 && alignment <= 4096 && (alignment & (alignment - 1)) == 0: break;
                case "packed": case "layout": case "align":
                    throw Error(attribute.Span, $"\u0060@{attribute.Name}\u0060 has invalid arguments", "write \u0060@packed\u0060, \u0060@layout(\"C\")\u0060 or \u0060@align(8)\u0060 with a power of two");
                default: throw Error(attribute.Span, $"\u0060@{attribute.Name}\u0060 isn't a struct attribute", "use an attribute listed in section 19.1");
            }
        }
    }

    private void ApplyFunctionAttributes(FunctionSymbol callable)
    {
        foreach (var attribute in callable.Declaration?.Attributes ?? [])
        {
            string? Text() => attribute.Arguments is [TextLiteral text] ? text.Value : null;
            switch (attribute.Name)
            {
                case "extern":
                    if (attribute.Arguments is not ([TextLiteral { Value: "C" }] or [TextLiteral { Value: "C" }, TextLiteral]))
                    { throw Error(attribute.Span, "`@extern` needs the C calling convention", "write `@extern(\"C\")`, or `@extern(\"C\", \"symbol\")` to use a different C name"); }
                    if (callable.OwnerType is not null || callable.Parent is not null) { throw Error(attribute.Span, "only top-level functions can be external", "move the declaration to the top level"); }
                    // The second argument names the C symbol, so a binding can follow Chimera's naming convention.
                    var symbol = attribute.Arguments is [_, TextLiteral { Value: var given }] ? given : callable.Name;
                    if (!CSymbolName(symbol))
                    { throw Error(attribute.Span, $"`{symbol}` isn't a valid C symbol name", "use letters, digits and underscores, starting with a letter or underscore"); }
                    callable.ExternName = symbol;
                    callable.LinkName = symbol;
                    break;
                case "export":
                    if (Text() is not { Length: > 0 } name) { throw Error(attribute.Span, "`@export` needs a C symbol name", "write `@export(\"name\")`"); }
                    if (callable.OwnerType is not null || callable.Parent is not null) { throw Error(attribute.Span, "only top-level functions can be exported to C", "move the declaration to the top level"); }
                    callable.ExportName = name;
                    break;
                case "intrinsic" when callable.Module.Syntax.Standard:
                    callable.Intrinsic = Text() ?? callable.Name;
                    break;
                case "property" when callable.Module.Syntax.Standard && callable.OwnerType is null:
                    callable.ModuleProperty = true;
                    break;
                case "inline": case "noinline": case "blocking":
                    if (attribute.Arguments.Count != 0) { throw Error(attribute.Span, $"\u0060@{attribute.Name}\u0060 takes no arguments", "remove the arguments"); }
                    if (attribute.Name == "blocking" && !callable.Declaration!.Attributes.Any(item => item.Name == "extern"))
                    { throw Error(attribute.Span, "\u0060@blocking\u0060 marks a C function", "use it together with \u0060@extern(\"C\")\u0060"); }
                    break;
                default:
                    throw Error(attribute.Span, $"`@{attribute.Name}` can't be applied to a function", "use an attribute listed in section 19.1");
            }
        }
    }

    // A custom constructor starts from the fields' defaults and returns `this` (11.3).
    private void BindConstructor(FunctionSymbol callable)
    {
        var type = callable.OwnerType!;
        var thisType = type.Generic ? Instantiate(type, type.TypeParameters) : type;
        var self = new VariableSymbol("this", thisType, type.Kind != TypeKind.Class, callable.Span) { IsThis = true, Owner = callable, Module = module, Used = true };
        callable.This = self;
        for (var index = 0; index < callable.Parameters.Count; index++)
        {
            var parameter = callable.Parameters[index];
            variables.Add(parameter);
            // `_` discards a parameter, so several can be named that.
            if (parameter.Name != "_" && scope!.Find(parameter.Name) is not null)
            { throw Error(parameter.Span, $"a local or parameter named `{parameter.Name}` is already in scope", "choose a different name", "CHI0030"); }
            var syntax = callable.Declaration!.Parameters[index];
            callable.Defaults.Add(syntax.Default is { } value ? Convert(BindExpression(value, parameter.Type), parameter.Type, value.Span) : null);
            if (parameter.Name != "_") { scope!.Names[parameter.Name] = parameter; }
        }
        scope!.Names["this"] = self;
        var initial = new List<BoundExpression>();
        foreach (var field in thisType.Fields)
        {
            if (field.Syntax?.Default is { } value) { initial.Add(BindFieldDefault(field, value)); KeepSpawned(initial[^1]); }
            else { initial.Add(new BoundDefault(field.Type, callable.Span)); }
        }
        var start = new BoundVariableStatement(self, type.Kind == TypeKind.Class ? new BoundNew(thisType, initial, callable.Span) : new BoundAggregate(initial, thisType, callable.Span), callable.Span);
        var body = BindBlock(callable.Declaration!.Body!);
        var assigned = AssignedFields(body, self);
        var missing = thisType.Fields.Where(field => field.Syntax?.Default is null && field.Type.Kind != TypeKind.Optional && !assigned.Contains(field.Name)).ToArray();
        if (missing.Length > 0)
        {
            throw Error(callable.Span, "the constructor can finish without assigning " + string.Join(", ", missing.Select(field => $"`{field.Name}`")),
                "assign every field without a default on every path", "CHI0024");
        }
        callable.Body = new BoundBlock([start, body, new BoundReturn(new BoundVariable(self, callable.Span), callable.Span)], [self], callable.Span);
    }
    private BoundExpression BindFieldDefault(FieldSymbol field, Expression value)
    {
        var previous = (scope, function, narrowed);
        scope = null;
        function = null;
        narrowed = [];
        try { return Convert(BindExpression(value, field.Type), field.Type, value.Span); }
        finally { (scope, function, narrowed) = previous; }
    }
    // Fields assigned on every path through a constructor body.
    private static HashSet<string> AssignedFields(BoundStatement statement, VariableSymbol self)
    {
        switch (statement)
        {
            case BoundBlock block:
            {
                var result = new HashSet<string>(StringComparer.Ordinal);
                foreach (var child in block.Statements)
                {
                    result.UnionWith(AssignedFields(child, self));
                    if (child is BoundReturn || child is BoundExpressionStatement { Expression.Type.Kind: TypeKind.Never }) { result.UnionWith(AllFields(self)); break; }
                }
                return result;
            }
            case BoundAssignment { Operator: "=" or "??=", Place: BoundField { Receiver: BoundVariable root, Field: var field } } when root.Variable == self:
                return [field.Name];
            case BoundIf conditional when conditional.Else is not null:
            {
                var then = AssignedFields(conditional.Then, self);
                then.IntersectWith(AssignedFields(conditional.Else, self));
                return then;
            }
            case BoundExpressionStatement { Expression: BoundThrow }: return AllFields(self);
            default: return [];
        }
    }
    private static HashSet<string> AllFields(VariableSymbol self) => self.Type.Fields.Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
}
