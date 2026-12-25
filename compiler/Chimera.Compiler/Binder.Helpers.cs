namespace Chimera.Compiler;

public sealed partial class Binder
{
    private sealed class ThisMemberSymbol(string name, VariableSymbol self) : Symbol(name) { public VariableSymbol Self { get; } = self; }
    internal static readonly HashSet<string> StringMembers = ["length", "byteLength", "isEmpty", "chars", "bytes", "contains", "startsWith", "endsWith", "indexOf", "slice", "split", "replace", "trim", "trimStart", "trimEnd", "toLower", "toUpper", "repeat", "padStart", "padEnd", "toString", "cString"];
    internal static readonly HashSet<string> ListMembers = ["length", "isEmpty", "first", "last", "get", "slice", "contains", "indexOf", "find", "any", "all", "count", "filter", "map", "reduce", "sortBy", "sorted", "reversed", "join", "sum", "min", "max", "push", "append", "pop", "insert", "removeAt", "clear", "toString", "findIndex", "flatten"];
    internal static readonly HashSet<string> CharMembers = ["code", "isDigit", "isAsciiLetter", "isAsciiAlphanumeric", "isWhitespace", "isUpper", "isLower", "toUpper", "toLower", "toString"];
    internal static readonly HashSet<string> RangeMembers = ["toList", "map", "filter", "reduce", "contains", "any", "all", "count", "find", "sum", "min", "max", "reversed", "join"];
    internal static readonly HashSet<string> NumberMembers = ["abs", "min", "max", "format", "toString"];
    private Symbol ResolveSymbol(string name, SourceSpan span) => Unpoisoned(FindSymbol(name, span));
    private Symbol FindSymbol(string name, SourceSpan span)
    {
        if (name == "_") { throw Error(span, "\u0060_\u0060 is a discard, not a readable variable", "give the value a name if it needs to be read"); }
        var local = scope?.Find(name);
        if (local is not null) { return local; }
        foreach (var (root, path) in narrowed) { if (path == "#bind" && root.Name == name) { return root; } }
        if (name == "this") { throw Error(span, "\u0060this\u0060 is only available inside methods, properties and constructors", "use a parameter, or move the code into a method"); }
        var self = scope?.Find("this") as VariableSymbol;
        if (self is not null && (self.Type.Kind is TypeKind.Struct or TypeKind.Class && self.Type.Fields.Any(field => field.Name == name) || FindMethod(self.Type, name) is not null))
        { return new ThisMemberSymbol(name, self); }
        if (CurrentOwnerType() is { } owner && FindStatic(owner, name) is { } staticMember) { return staticMember; }
        if (module.Members.TryGetValue(name, out var member)) { return member; }
        if (module.Imports.TryGetValue(name, out var imported)) { module.UsedImports.Add(name); return imported; }
        if (name == module.Name.Split('.').Last()) { return new ModuleAliasSymbol(name, module); }
        if (Types.Names.TryGetValue(name, out var type)) { return new TypeNameSymbol(type); }
        if (name is "Comparable" or "Equatable" or "Hashable") { return new TypeNameSymbol(BuiltinInterface(name)); }
        if (CoreBuiltins.Contains(name)) { return new BuiltinSymbol(name, name); }
        if (Modules.FirstOrDefault(item => item.Syntax.Key == "std.prelude")?.Members.GetValueOrDefault(name) is { } prelude) { return prelude; }
        if (self is not null && (self.Type == Types.String && StringMembers.Contains(name) || self.Type.Kind == TypeKind.List && ListMembers.Contains(name) || self.Type.Numeric && NumberMembers.Contains(name)))
        { return new ThisMemberSymbol(name, self); }
        throw Error(span, $"name \u0060{name}\u0060 isn't declared", "declare it, or import its module");
    }
    private TypeSymbol? CurrentOwnerType()
    {
        for (var current = function; current is not null; current = current.Parent)
        {
            if (current.OwnerType is { } owner) { return owner; }
        }
        return null;
    }
    // The values a type gives `for` through the prelude's `Iterator<T>` (8.4), or null.
    private TypeSymbol? IteratorElement(TypeSymbol type)
    {
        if (Modules.FirstOrDefault(item => item.Syntax.Key == "std.prelude")?.Members.GetValueOrDefault("Iterator") is not TypeNameSymbol { Type: var iterator })
        { return null; }
        var contracts = new List<TypeSymbol>(type.Interfaces);
        if (type.Definition is { } definition)
        {
            var map = Substitution(definition.TypeParameters, type.Arguments);
            contracts.AddRange(definition.Interfaces.Select(item => Substitute(item, map)));
        }
        if (type.Kind == TypeKind.TypeParameter) { contracts.AddRange(type.Constraints); }
        if (type.Kind == TypeKind.Interface) { contracts.Add(type); }
        if (extensionInterfaces.TryGetValue(type.Definition ?? type, out var extended))
        {
            contracts.AddRange(type.Definition is null ? extended : extended.Select(item => Substitute(item, Substitution(type.Definition.TypeParameters, type.Arguments))));
        }
        return contracts.FirstOrDefault(item => ReferenceEquals(item.Definition ?? item, iterator) && item.Arguments.Count == 1)?.Arguments[0];
    }

    private int hiddenNames;

    // `for (item in iterator)` runs as this, on a copy of the iterator, so `break`, `continue`,
    // labels, destructuring and index names work as they do for lists:
    //
    //     mut var $iterator := iterator
    //     while (true)
    //     {
    //         var $next := $iterator.next()
    //         if ($next == null) { break }
    //         var item := $next
    //         ...
    //     }
    private BoundStatement BindIteratorLoop(ForStatement loop, BoundExpression collection, TypeSymbol element)
    {
        if (element.Kind == TypeKind.Optional)
        {
            throw Error(loop.Collection.Span, "a loop can't take values from an iterator of optionals",
                "\u0060next\u0060 can't tell the end from a \u0060null\u0060 value; give values that aren't optional");
        }
        var span = loop.Span;
        var number = ++hiddenNames;
        var parent = scope;
        scope = new(parent);
        var iterator = new VariableSymbol($"$iterator{number}", collection.Type, true, span) { Owner = function, Module = module, Used = true };
        AddLocal(iterator);
        var statements = new List<BoundStatement> { new BoundVariableStatement(iterator, collection, span) };
        var counter = $"$index{number}";
        if (loop.IndexName is not null)
        {
            var index = new VariableSymbol(counter, Types.Int, true, span) { Owner = function, Module = module, Used = true };
            AddLocal(index);
            statements.Add(new BoundVariableStatement(index, new BoundConstant(new(Types.Int, System.Numerics.BigInteger.Zero), span), span));
        }
        var next = $"$next{number}";
        var body = new List<Statement>
        {
            new VariableStatement(new VariableDeclaration(next, false, null,
                new CallExpression(new MemberExpression(new NameExpression(iterator.Name, span), "next", false, span), [], span), false, span)),
            new IfStatement(new BinaryExpression(new NameExpression(next, span), "==", new LiteralExpression(new NullLiteral(), span), span),
                new BlockStatement([new JumpStatement(true, null, span)], span), null, span),
            loop.Names is not null
                ? new DestructureStatement(loop.Names, false, new NameExpression(next, span), span)
                : new VariableStatement(new VariableDeclaration(loop.Name, false, null, new NameExpression(next, span), false, span)),
        };
        if (loop.IndexName is not null)
        {
            body.Add(new VariableStatement(new VariableDeclaration(loop.IndexName, false, null, new NameExpression(counter, span), false, span)));
            body.Add(new AssignmentStatement(new NameExpression(counter, span), "+=", new LiteralExpression(new IntegerLiteral(1), span), span));
        }
        body.AddRange(loop.Body.Statements);
        statements.Add(BindStatement(new WhileStatement(new LiteralExpression(new BooleanLiteral(true), span), new BlockStatement(body, loop.Body.Span), false, loop.Label, span)));
        var block = new BoundBlock(statements.ToArray(), scope.Locals.ToArray(), span);
        scope = parent;
        return block;
    }

    // `private` members are usable anywhere in the module that declares their type (11.7).
    private bool InsideType(TypeSymbol owner)
    {
        var root = owner.Definition ?? owner;
        if (root.Module is { } declared && ReferenceEquals(module, declared)) { return true; }
        for (var current = function; current is not null; current = current.Parent)
        {
            if (current.Test is not null && current.Module == root.Module) { return true; }
            if (current.OwnerType is { } type && ReferenceEquals(type.Definition ?? type, root) && (current.Extension is null || current.Module == root.Module)) { return true; }
        }
        return false;
    }
    private void CheckPrivate(bool isPrivate, TypeSymbol owner, SourceSpan span, string name)
    {
        if (!isPrivate || InsideType(owner)) { return; }
        throw Error(span, $"\u0060{name}\u0060 is private to \u0060{Display(owner)}\u0060", "use it in the module that declares the type, or remove \u0060private\u0060");
    }
    // Whether `name` means a narrowed binding, a member of `this` or a static member of the type
    // being declared, which hide imports and the module's own name as they do in FindSymbol: a
    // field named `net` is the field even where std.net is imported.
    private bool HidesModuleNames(string name)
    {
        foreach (var (root, path) in narrowed) { if (path == "#bind" && root.Name == name) { return true; } }
        var self = scope?.Find("this") as VariableSymbol;
        if (self is not null && (self.Type.Kind is TypeKind.Struct or TypeKind.Class && self.Type.Fields.Any(field => field.Name == name) || FindMethod(self.Type, name) is not null))
        { return true; }
        return CurrentOwnerType() is { } owner && FindStatic(owner, name) is not null;
    }
    private Symbol? TryResolveQualified(MemberExpression member)
    {
        if (member.Receiver is not NameExpression name) { return null; }
        var local = scope?.Find(name.Name);
        if (local is null && HidesModuleNames(name.Name)) { return null; }
        var symbol = Unpoisoned(local ?? module.Members.GetValueOrDefault(name.Name) ?? module.Imports.GetValueOrDefault(name.Name));
        if (symbol is null && name.Name == module.Name.Split('.').Last()) { symbol = new ModuleAliasSymbol(name.Name, module); }
        if (symbol is not ModuleAliasSymbol alias) { return null; }
        if (module.Imports.ContainsKey(name.Name)) { module.UsedImports.Add(name.Name); }
        var result = alias.Module.Members.GetValueOrDefault(member.Name) ??
            throw Error(member.Span, $"module \u0060{alias.Module.Name}\u0060 has no member \u0060{member.Name}\u0060", "check the exported name");
        CheckVisible(result, alias.Module, member.Span);
        return Unpoisoned(result);
    }
    private TypeSymbol? TryResolveTypeValue(Expression expression)
    {
        if (expression is NameExpression name)
        {
            var local = scope?.Find(name.Name);
            if (local is null && HidesModuleNames(name.Name)) { return null; }
            var symbol = Unpoisoned(local ?? module.Members.GetValueOrDefault(name.Name) ?? module.Imports.GetValueOrDefault(name.Name));
            if (symbol is not null && module.Imports.ContainsKey(name.Name)) { module.UsedImports.Add(name.Name); }
            if (symbol is TypeNameSymbol type) { return type.Type; }
            if (symbol is null && Types.Names.TryGetValue(name.Name, out var builtin)) { return builtin; }
            if (symbol is null && FindTypeParameter(name.Name) is { } parameter) { return parameter; }
        }
        if (expression is MemberExpression member && TryResolveQualified(member) is TypeNameSymbol qualified) { return qualified.Type; }
        return null;
    }
    private TypeSymbol ResolveType(TypeSyntax syntax)
    {
        switch (syntax)
        {
            case NamedTypeSyntax named:
            {
                var parts = named.Name.Split('.');
                var arguments = named.Arguments.Select(ResolveType).ToArray();
                if (parts.Length == 1)
                {
                    if (FindTypeParameter(parts[0]) is { } parameter)
                    {
                        if (arguments.Length != 0) { throw Error(named.Span, "a type parameter takes no type arguments", "remove the type arguments"); }
                        return parameter;
                    }
                    var shadowed = module.Members.ContainsKey(parts[0]) || module.Imports.ContainsKey(parts[0]);
                    if (!shadowed && parts[0] is "Map" or "Set" or "Task" or "Comparable" or "Equatable" or "Hashable")
                    {
                        var count = parts[0] switch { "Map" => 2, "Equatable" or "Hashable" => 0, _ => 1 };
                        if (arguments.Length != count) { throw Error(named.Span, $"\u0060{parts[0]}\u0060 needs {count} type argument{(count == 1 ? "" : "s")}", "write every type argument"); }
                        foreach (var argument in arguments.Where(argument => !(parts[0] == "Task" && argument == Types.Void))) { RequireValueType(argument, named.Span); }
                        switch (parts[0])
                        {
                            case "Map": CheckOnceDeclared(arguments, () => RequireHashable(arguments[0], named.Span)); return Types.Map(arguments[0], arguments[1]);
                            case "Set": CheckOnceDeclared(arguments, () => RequireHashable(arguments[0], named.Span)); return Types.Set(arguments[0]);
                            case "Task": return Types.Task(arguments[0]);
                            case "Comparable": return Instantiate(BuiltinInterface("Comparable"), arguments);
                            default: return BuiltinInterface(parts[0]);
                        }
                    }
                }
                var symbol = ResolveSymbol(parts[0], named.Span);
                foreach (var part in parts.Skip(1))
                {
                    if (symbol is not ModuleAliasSymbol alias) { throw Error(named.Span, "this qualified type path isn't a module member", "use the imported type name"); }
                    symbol = alias.Module.Members.GetValueOrDefault(part) ?? throw Error(named.Span, $"type \u0060{named.Name}\u0060 isn't declared", "check the type name and import");
                    CheckVisible(symbol, alias.Module, named.Span);
                    symbol = Unpoisoned(symbol);
                }
                if (symbol is not TypeNameSymbol found) { throw Error(named.Span, $"\u0060{named.Name}\u0060 isn't a type", "use a type name"); }
                var resolved = found.Type;
                if (resolved.Generic)
                {
                    if (arguments.Length != resolved.TypeParameters.Count)
                    { throw Error(named.Span, $"\u0060{Display(resolved)}\u0060 needs {resolved.TypeParameters.Count} type argument{(resolved.TypeParameters.Count == 1 ? "" : "s")}", $"write \u0060{Display(resolved)}<...>\u0060 with every type argument"); }
                    foreach (var argument in arguments) { RequireValueType(argument, named.Span); }
                    var instance = Instantiate(resolved, arguments);
                    CheckOnceDeclared([resolved, .. arguments], () =>
                    {
                        var map = Substitution(resolved.TypeParameters, arguments);
                        for (var index = 0; index < arguments.Length; index++) { CheckTypeArgument(resolved.TypeParameters[index], arguments[index], map, named.Span); }
                        CheckTaskKeeper(instance, named.Span);
                    });
                    return instance;
                }
                if (arguments.Length != 0) { throw Error(named.Span, $"\u0060{Display(resolved)}\u0060 isn't generic", "remove the type arguments"); }
                return resolved;
            }
            case ArrayTypeSyntax array:
            {
                var element = ResolveType(array.Element);
                RequireValueType(element, array.Span);
                return Types.Array(element, array.Length);
            }
            case PointerTypeSyntax pointer:
            {
                var element = ResolveType(pointer.Element);
                if (element.Kind is TypeKind.Never or TypeKind.Null) { throw Error(pointer.Span, "this pointer needs a concrete element type", "use a type such as \u0060u8*\u0060"); }
                return Types.Pointer(element);
            }
            case OptionalTypeSyntax optional:
            {
                var element = ResolveType(optional.Element);
                RequireValueType(element, optional.Span);
                if (element.Kind == TypeKind.Optional) { throw Error(optional.Span, "an optional can't be optional again", "use one \u0060?\u0060"); }
                return Types.Optional(element);
            }
            case ListTypeSyntax list:
            {
                var element = ResolveType(list.Element);
                RequireValueType(element, list.Span);
                return Types.List(element);
            }
            case TupleTypeSyntax tuple:
            {
                var elements = tuple.Elements.Select(item => ResolveType(item.Type)).ToArray();
                foreach (var element in elements) { RequireValueType(element, tuple.Span); }
                var labels = tuple.Elements.Select(item => item.Name).ToArray();
                if (labels.Where(label => label is not null).Distinct().Count() != labels.Count(label => label is not null))
                { throw Error(tuple.Span, "tuple labels must be distinct", "give each labeled element a unique name", "CHI0032"); }
                return Types.Tuple(elements, labels);
            }
            case FunctionTypeSyntax callable:
            {
                var parameters = callable.Parameters.Select(ResolveType).ToArray();
                foreach (var parameter in parameters) { RequireValueType(parameter, callable.Span); }
                return Types.Function(parameters, ResolveType(callable.Result), errors: callable.Errors.Select(ResolveErrorType).ToArray());
            }
            default: throw new InvalidOperationException("unknown type syntax");
        }
    }
    private TypeSymbol ResolveErrorType(TypeSyntax syntax)
    {
        var type = ResolveType(syntax);
        if (!type.IsError) { throw Error(syntax.Span, $"\u0060{Display(type)}\u0060 doesn't implement \u0060Error\u0060", "declare it with \u0060impl Error\u0060"); }
        return type;
    }
    private VariableSymbol Capture(VariableSymbol variable)
    {
        if (function is null || variable.Global || variable.Owner == function) { return variable; }
        return CaptureInto(function, variable);
    }
    private VariableSymbol CaptureInto(FunctionSymbol owner, VariableSymbol variable)
    {
        if (variable.Owner == owner || variable.Global) { return variable; }
        var source = owner.Parent is not null && variable.Owner != owner.Parent ? CaptureInto(owner.Parent, variable) : variable;
        var existing = owner.Captures.FirstOrDefault(capture => capture.Original == source);
        if (existing.Copy is not null) { return existing.Copy; }
        var copy = new VariableSymbol(source.Name, source.Type, false, source.Span)
        { Captured = true, Owner = owner, Module = source.Module };
        owner.Captures.Add((source, copy));
        return copy;
    }
    private BoundExpression BindLambda(LambdaExpression syntax, TypeSymbol? expected)
    {
        if (expected is not null && expected.Kind != TypeKind.Function) { expected = null; }
        if (expected is not null && syntax.Parameters.Count != expected.Elements.Count)
        { throw Error(syntax.Span, "lambda parameter count doesn't match its expected type", "use the expected number of parameters"); }
        var number = module.LocalFunctions++;
        var callable = new FunctionSymbol($"lambda.{number}", module)
        { Parent = function, Lambda = syntax, LinkName = $"chi.{module.Syntax.Key}.lambda.{number}" };
        foreach (var (parameter, index) in syntax.Parameters.Select((parameter, index) => (parameter, index)))
        {
            if (parameter.Mutable) { throw Error(parameter.Span, "lambda parameters are immutable", "use a named function for mutable parameters"); }
            var type = parameter.Type is null ? expected?.Elements[index] ??
                throw Error(parameter.Span, "this lambda parameter needs a type", "write its type, or provide an expected function type") : ResolveType(parameter.Type);
            RequireValueType(type, parameter.Span);
            callable.Parameters.Add(new(parameter.Name, type, false, parameter.Span) { Parameter = true, Owner = callable, Module = module });
        }
        callable.ReturnType = syntax.ReturnType is null ? expected?.Result ?? Types.Never : ResolveType(syntax.ReturnType);
        Functions.Add(callable);
        BindFunction(callable, scope);
        return new BoundFunction(callable, syntax.Span);
    }
    private void AddLocal(VariableSymbol variable)
    {
        variables.Add(variable);
        ValidateName(variable.Name, variable.Span);
        if (variable.Name != "_" && scope!.Find(variable.Name) is not null)
        { throw Error(variable.Span, $"a local or parameter named \u0060{variable.Name}\u0060 is already in scope", "choose a different name", "CHI0030"); }
        if (variable.Name != "_") { scope!.Names.Add(variable.Name, variable); }
        scope!.Locals.Add(variable);
    }
    private void ValidateName(string name, SourceSpan span)
    {
        if (Types.Names.ContainsKey(name) || Reserved.Contains(name))
        { throw Error(span, $"\u0060{name}\u0060 is reserved and can't be redeclared", "choose a different name", "CHI0032"); }
    }
    private BoundExpression DefaultOptional(TypeSymbol? type, SourceSpan span)
    {
        if (type?.Kind != TypeKind.Optional) { throw Error(span, "this variable needs an initializer", "initialize it here, or declare an optional type"); }
        return new BoundConstant(new(type, null), span);
    }
    private BoundExpression Convert(BoundExpression value, TypeSymbol target, SourceSpan span)
    {
        if (Types.Same(value.Type, target)) { return value; }
        if (target.Kind == TypeKind.Interface && value.Type.Kind != TypeKind.Interface && ImplementsInterface(value.Type, target))
        {
            if (value.Type.Kind == TypeKind.TypeParameter || target == equatable || target == hashable) { throw Error(span, "this value can't be stored as an interface value", "use a concrete type"); }
            return new BoundConversion(value, target, false, span);
        }
        if (target.Kind == TypeKind.Optional && target.Element!.Kind == TypeKind.Interface && value.Type.Kind is not (TypeKind.Optional or TypeKind.Null) &&
            value.Type.Kind != TypeKind.Interface && ImplementsInterface(value.Type, target.Element))
        { return new BoundConversion(Convert(value, target.Element, span), target, false, span); }
        if (target == Types.Error && value.Type.IsError && value.Type != Types.Error) { return new BoundConversion(value, target, false, span); }
        if (value.Type.Kind == TypeKind.Function && target.Kind == TypeKind.Function)
        {
            CheckFunctionShape(value.Type, target, span);
            return value;
        }
        if (value.Type.Kind == TypeKind.Function && target is { Kind: TypeKind.Optional, Element.Kind: TypeKind.Function })
        { return new BoundConversion(Convert(value, target.Element, span), target, false, span); }
        if (!Types.Lossless(value.Type, target))
        { throw ErrorAbout(value.Type, span, $"\u0060{Display(value.Type)}\u0060 can't convert automatically to \u0060{Display(target)}\u0060", "use compatible types, or an explicit checked numeric conversion with \u0060as\u0060", "CHI0021"); }
        return new BoundConversion(value, target, false, span);
    }
    private void CheckFunctionShape(TypeSymbol actual, TypeSymbol expected, SourceSpan span)
    {
        if (actual.Kind != TypeKind.Function || actual.Elements.Count != expected.Elements.Count ||
            !actual.Elements.Zip(expected.Elements).All(pair => Types.Same(pair.First, pair.Second)) ||
            expected.Result != Types.Never && !Types.Same(actual.Result!, expected.Result!) ||
            !actual.MutableParameters.SequenceEqual(expected.MutableParameters))
        { throw Error(span, "this function doesn't match the expected parameter and return types", "use the expected function signature", "CHI0021"); }
    }
    // `T??` isn't a type (6.7): an element that is already optional is given as it is.
    internal static TypeSymbol Maybe(TypeSymbol type) => type.Kind == TypeKind.Optional ? type : Types.Optional(type);
    private TypeSymbol CommonType(TypeSymbol left, TypeSymbol right, SourceSpan span)
    {
        if (Types.Lossless(left, right)) { return right; }
        if (Types.Lossless(right, left)) { return left; }
        if (left == Types.Null) { return Types.Optional(right); }
        if (right == Types.Null) { return Types.Optional(left); }
        throw Error(span, $"values of type \u0060{Display(left)}\u0060 and \u0060{Display(right)}\u0060 aren't compatible", "use the same type, or an explicit numeric conversion", "CHI0021");
    }

    private BoundExpression CheckBinary(BoundExpression left, string op, BoundExpression right, SourceSpan span)
    {
        if (op is "===" or "!==")
        {
            var leftCore = left.Type.Kind == TypeKind.Optional ? left.Type.Element! : left.Type;
            var rightCore = right.Type.Kind == TypeKind.Optional ? right.Type.Element! : right.Type;
            if (leftCore.Kind == TypeKind.Class && (rightCore.Kind == TypeKind.Class || right.Type == Types.Null) || left.Type == Types.Null && rightCore.Kind == TypeKind.Class)
            {
                var type = CommonType(left.Type, right.Type, span);
                return new BoundBinary(Convert(left, type, left.Span), op, Convert(right, type, right.Span), Types.Bool, span);
            }
            throw Error(span, "\u0060===\u0060 asks whether two references are the same object, so it needs class instances", "compare values with \u0060==\u0060", "CHI0016");
        }
        if (left.Type.Kind == TypeKind.Pointer && op is "+" or "-" && right.Type.Kind == TypeKind.Integer)
        {
            RequireUnsafe(span, "pointer arithmetic");
            return new BoundBinary(left, op, Convert(right, Types.Int, right.Span), left.Type, span);
        }
        if (op is "..<" or "..=")
        { return new BoundBinary(Convert(left, Types.Int, left.Span), op, Convert(right, Types.Int, right.Span), Types.Range, span); }
        if (op == "+" && (left.Type.Kind == TypeKind.List || right.Type.Kind == TypeKind.List))
        {
            if (left.Type.Kind != TypeKind.List || right.Type.Kind != TypeKind.List)
            { throw Error(span, "a list can only be added to another list", "add one element with \u0060push\u0060, or put it in a list: \u0060items + [item]\u0060"); }
            var joined = CommonType(left.Type, right.Type, span);
            return new BoundBinary(Convert(left, joined, left.Span), op, Convert(right, joined, right.Span), joined, span);
        }
        if (op == "+" && (left.Type == Types.String || right.Type == Types.String))
        {
            if (left.Type != Types.String || right.Type != Types.String)
            { throw Error(span, "a string can't be added to a non-string", "use interpolation, such as \u0060\"total: {count}\"\u0060", "CHI0020"); }
            return new BoundBinary(left, op, right, Types.String, span);
        }
        if (op is "==" or "!=" && (left.Type == Types.Null && right.Type.Kind is TypeKind.Optional or TypeKind.Class || right.Type == Types.Null && left.Type.Kind is TypeKind.Optional or TypeKind.Class))
        {
            // Asking whether an optional is null never compares the values inside it. It can be asked
            // again of one that a check has shown isn't.
            var optional = Maybe(left.Type == Types.Null ? right.Type : left.Type);
            return new BoundBinary(Convert(left, optional, left.Span), op, Convert(right, optional, right.Span), Types.Bool, span);
        }
        if (op is "==" or "!=")
        {
            var type = CommonType(left.Type, right.Type, span);
            if (type.Kind is TypeKind.Void or TypeKind.Function or TypeKind.Error or TypeKind.Range)
            { throw Error(span, "these values don't support equality", "compare supported values"); }
            if (type.Kind == TypeKind.Class || type.Kind == TypeKind.Optional && type.Element!.Kind == TypeKind.Class)
            { throw Error(span, "classes don't support \u0060==\u0060", "use \u0060===\u0060 to ask whether two references are the same object, or compare fields"); }
            RequireEquality(type, span);
            return new BoundBinary(Convert(left, type, left.Span), op, Convert(right, type, right.Span), Types.Bool, span);
        }
        if (op is "<" or ">" or "<=" or ">=")
        {
            var type = CommonType(left.Type, right.Type, span);
            RequireComparable(type, span);
            return new BoundBinary(Convert(left, type, left.Span), op, Convert(right, type, right.Span), Types.Bool, span);
        }
        CheckNotOptional(left, left.Span);
        CheckNotOptional(right, right.Span);
        if (!left.Type.Numeric || !right.Type.Numeric)
        { throw Error(span, $"operator \u0060{op}\u0060 needs numeric operands", "use compatible numeric values"); }
        if (op is "<<" or ">>")
        {
            if (left.Type.Kind != TypeKind.Integer || right.Type.Kind != TypeKind.Integer) { throw Error(span, "shifts require integers", "use integer operands"); }
            return new BoundBinary(left, op, right, left.Type, span);
        }
        var common = CommonType(left.Type, right.Type, span);
        if (common.Kind == TypeKind.Float && op is "&" or "|" or "^" or "&+" or "&-" or "&*")
        { throw Error(span, "bitwise and wrapping operators require integers", "use integer operands"); }
        return new BoundBinary(Convert(left, common, left.Span), op, Convert(right, common, right.Span), common, span);
    }
    private BoundExpression RequireBool(BoundExpression expression, SourceSpan span)
    {
        if (expression.Type != Types.Bool) { throw Error(span, "a condition must be a \u0060bool\u0060", "use an explicit comparison, such as \u0060!items.isEmpty\u0060", "CHI0015"); }
        return expression;
    }
    private void RequireValueType(TypeSymbol type, SourceSpan span)
    {
        if (type.Kind is TypeKind.Void or TypeKind.Never or TypeKind.Null)
        { throw Error(span, "this value needs a concrete non-void type", "write a type annotation; use an optional type for \u0060null\u0060"); }
    }
    private void RequireValueOrVoid(TypeSymbol type, SourceSpan span)
    {
        if (type.Kind is TypeKind.Null) { RequireValueType(type, span); }
    }
    private void RequirePrintable(TypeSymbol type, SourceSpan span)
    {
        if (!SupportsValueOperation(type, true, []))
        { throw Error(span, "this value doesn't support \u0060toString()\u0060", "print a value that supports text conversion"); }
    }
    private void RequireEquality(TypeSymbol type, SourceSpan span)
    {
        if (!SupportsValueOperation(type, false, []))
        { throw Error(span, "this value or one of its fields doesn't support equality", "compare values whose elements and fields support equality"); }
    }
    private void RequireHashable(TypeSymbol type, SourceSpan span)
    {
        if (!ImplementsInterface(type, BuiltinInterface("Hashable")))
        { throw Error(span, $"\u0060{Display(type)}\u0060 can't be a map key or set element", "use a type whose fields support equality and contain no floating-point values"); }
    }
    private bool SupportsValueOperation(TypeSymbol type, bool printable, HashSet<TypeSymbol> visited)
    {
        if (!visited.Add(type)) { return true; }
        if (type.Kind is TypeKind.Void or TypeKind.Never or TypeKind.Function or TypeKind.Range or TypeKind.Task || !printable && type.Kind is TypeKind.Error or TypeKind.Class or TypeKind.Interface) { return false; }
        if (type.Kind == TypeKind.Pointer) { return !printable; }
        if (type.Kind == TypeKind.TypeParameter)
        {
            return printable || type.Constraints.Any(constraint => constraint == equatable || constraint == hashable || comparable is not null && constraint.Definition == comparable);
        }
        if (type.Kind is TypeKind.Optional or TypeKind.List or TypeKind.Set or TypeKind.Array) { return SupportsValueOperation(type.Element!, printable, visited); }
        if (type.Kind is TypeKind.Tuple or TypeKind.Map) { return type.Elements.All(element => SupportsValueOperation(element, printable, visited)); }
        if (type.Kind == TypeKind.Struct) { return type.Fields.All(field => SupportsValueOperation(field.Type, printable, visited)); }
        if (type.Kind == TypeKind.Class) { return true; }
        if (type.Kind == TypeKind.Enum) { return type.Cases.SelectMany(item => item.Fields).All(field => SupportsValueOperation(field.Type, printable, visited)); }
        return true;
    }
    private void RequireComparable(TypeSymbol type, SourceSpan span)
    {
        if (type.Numeric || type.Kind is TypeKind.Character or TypeKind.String || type.Kind == TypeKind.Enum && type.Cases.All(item => item.Fields.Count == 0)) { return; }
        if (ImplementsInterface(type, Instantiate(BuiltinInterface("Comparable"), [type]))) { return; }
        throw Error(span, $"type \u0060{Display(type)}\u0060 can't be ordered", "compare numeric values, strings, characters, enum cases without data, or types that implement \u0060Comparable\u0060");
    }
    private void RequireUnsafe(SourceSpan span, string operation)
    {
        if (unsafeDepth == 0) { throw Error(span, $"{operation} requires an \u0060unsafe\u0060 block", "wrap the operation in \u0060unsafe { }\u0060", "CHI0031"); }
    }
    private void RequireSendable(TypeSymbol type, SourceSpan span)
    {
        if (!Sendable(type, []))
        { throw Error(span, $"a \u0060{Display(type)}\u0060 can't be sent to another task", "use a \u0060shared class\u0060, or copy the data into a struct", "CHI0017"); }
    }
    private static bool Sendable(TypeSymbol type, HashSet<TypeSymbol> visited)
    {
        if (!visited.Add(type)) { return true; }
        return type.Kind switch
        {
            TypeKind.Class => type.IsShared,
            TypeKind.Pointer or TypeKind.Task => false,
            TypeKind.Optional or TypeKind.List or TypeKind.Set or TypeKind.Array => Sendable(type.Element!, visited),
            TypeKind.Tuple or TypeKind.Map => type.Elements.All(element => Sendable(element, visited)),
            TypeKind.Struct => type.Fields.All(field => Sendable(field.Type, visited)),
            TypeKind.Enum => type.Cases.SelectMany(item => item.Fields).All(field => Sendable(field.Type, visited)),
            _ => true
        };
    }
    // Whether a value of the type can hold a task. Objects of classes and errors can't (17.3), which
    // CheckTaskFields and TaskKeeper make sure of.
    private static bool ContainsTask(TypeSymbol type, HashSet<TypeSymbol> visited)
    {
        if (!visited.Add(type) || OutlivesFunctions(type)) { return false; }
        return type.Kind switch
        {
            TypeKind.Task => true,
            TypeKind.Optional or TypeKind.List or TypeKind.Set or TypeKind.Array => ContainsTask(type.Element!, visited),
            TypeKind.Tuple or TypeKind.Map => type.Elements.Any(element => ContainsTask(element, visited)),
            TypeKind.Struct => type.Fields.Any(field => ContainsTask(field.Type, visited)),
            TypeKind.Enum => type.Cases.SelectMany(item => item.Fields).Any(field => ContainsTask(field.Type, visited)),
            _ => false
        };
    }
    private void RequireLocalTask(TypeSymbol type, SourceSpan span, string where)
    {
        if (ContainsTask(type, [])) { throw TaskOutlives(span, where); }
    }
    private CompilationException TaskOutlives(SourceSpan span, string where) =>
        Error(span, $"a task can't be {where}, because it would outlive the function that started it", "keep the task in a local variable and \u0060await\u0060 it before returning", "CHI0018");
    private void RequireJson(TypeSymbol type, SourceSpan span)
    {
        if (!JsonSupported(type, []))
        { throw Error(span, $"\u0060{Display(type)}\u0060 can't be converted to JSON", "use structs, enums, lists, sets, optionals, numbers, strings and maps with string keys"); }
    }
    private static bool JsonSupported(TypeSymbol type, HashSet<TypeSymbol> visited)
    {
        if (!visited.Add(type)) { return true; }
        return type.Kind switch
        {
            TypeKind.Boolean or TypeKind.Integer or TypeKind.Float or TypeKind.String or TypeKind.Character => true,
            TypeKind.Optional or TypeKind.List or TypeKind.Set or TypeKind.Array => JsonSupported(type.Element!, visited),
            TypeKind.Map => type.Elements[0] == Types.String && JsonSupported(type.Elements[1], visited),
            TypeKind.Tuple => type.Elements.All(element => JsonSupported(element, visited)),
            TypeKind.Struct => type.Fields.All(field => JsonSupported(field.Type, visited)),
            TypeKind.Enum => type.Cases.SelectMany(item => item.Fields).All(field => JsonSupported(field.Type, visited)),
            _ => false
        };
    }
    private void CheckNotOptional(BoundExpression value, SourceSpan span, string? access = null)
    {
        if (value.Type.Kind != TypeKind.Optional) { return; }
        var name = value switch { BoundVariable variable => variable.Variable.Name, BoundField field => field.Field.Name, _ => "this value" };
        var help = access is null ? $"use \u0060?.\u0060 or \u0060??\u0060, or check \u0060if ({name} != null)\u0060 first" :
            $"use \u0060{name}?.{access} ?? \"\"\u0060, or check \u0060if ({name} != null)\u0060 first";
        throw Error(value.Span, $"\u0060{name}\u0060 might be \u0060null\u0060", help, "CHI0014");
    }
    private BoundExpression BindPlace(Expression expression)
    {
        if (expression is NameExpression name)
        {
            var symbol = ResolveSymbol(name.Name, name.Span);
            if (symbol is VariableSymbol variable)
            {
                if (variable.Global) { EnsureGlobal(variable); }
                if (variable.OwnerType is not null) { CheckPrivate(variable.Private, variable.OwnerType, name.Span, variable.Name); }
                return new BoundVariable(Capture(variable), name.Span);
            }
            if (symbol is ThisMemberSymbol member)
            {
                var self = new BoundVariable(Capture(member.Self), name.Span);
                var field = self.Type.Kind is TypeKind.Struct or TypeKind.Class ? self.Type.Fields.SingleOrDefault(field => field.Name == member.Name) : null;
                if (field is not null) { return new BoundField(self, field, name.Span); }
            }
        }
        if (expression is MemberExpression { Receiver: { } receiver } memberExpression)
        {
            if (TryResolveQualified(memberExpression) is VariableSymbol global) { EnsureGlobal(global); return new BoundVariable(global, memberExpression.Span); }
            if (TryResolveTypeValue(receiver) is { } staticType && FindStatic(staticType, memberExpression.Name) is VariableSymbol staticVariable)
            {
                EnsureGlobal(staticVariable);
                CheckPrivate(staticVariable.Private, staticType, memberExpression.Span, staticVariable.Name);
                return new BoundVariable(staticVariable, memberExpression.Span);
            }
            BoundExpression place;
            BoundExpression? attempt = null;
            CompilationException? notPlace = null;
            var goBack = Checkpoint();
            speculation++;
            try { attempt = BindPlace(receiver); }
            catch (CompilationException error)
            {
                goBack();
                notPlace = error;
            }
            finally { speculation--; }
            if (attempt is not null) { place = attempt; }
            else
            {
                place = BindExpression(receiver);
                var core = place.Type.Kind == TypeKind.Optional ? place.Type.Element! : place.Type;
                if (core.Kind != TypeKind.Class) { throw notPlace!; }
            }
            if (place.Type.Kind == TypeKind.Optional && NarrowedPlace(place) is { } key && narrowed.Contains(key)) { place = new BoundUnwrap(place, place.Span); }
            CheckNotOptional(place, memberExpression.Span);
            var field = place.Type.Kind is TypeKind.Struct or TypeKind.Class ? place.Type.Fields.SingleOrDefault(field => field.Name == memberExpression.Name) : null;
            if (field is not null)
            {
                CheckPrivate(field.Private, place.Type, memberExpression.Span, field.Name);
                return new BoundField(place, field, memberExpression.Span);
            }
            if (place.Type.Kind == TypeKind.Tuple && place.Type.Labels.ToList().IndexOf(memberExpression.Name) is var labeled and >= 0)
            { return new BoundField(place, new(memberExpression.Name, place.Type.Elements[labeled], null, labeled), memberExpression.Span); }
        }
        if (expression is IndexExpression index)
        {
            var place = BindPlace(index.Receiver);
            if (place.Type.Kind == TypeKind.Optional && NarrowedPlace(place) is { } known && narrowed.Contains(known)) { place = new BoundUnwrap(place, place.Span); }
            CheckNotOptional(place, index.Receiver.Span);
            if (place.Type.Kind is TypeKind.List or TypeKind.Array)
            { return new BoundIndex(place, Convert(BindExpression(index.Index, Types.Int), Types.Int, index.Span), index.Span); }
            if (place.Type.Kind == TypeKind.Map)
            { return new BoundMapEntry(place, Convert(BindExpression(index.Index, place.Type.Elements[0]), place.Type.Elements[0], index.Index.Span), index.Span); }
            if (place.Type.Kind == TypeKind.Pointer)
            {
                RequireUnsafe(index.Span, "writing through a pointer");
                MarkUsed(place);
                return new BoundUnary("*", new BoundBinary(place, "+", Convert(BindExpression(index.Index, Types.Int), Types.Int, index.Span), place.Type, index.Span), place.Type.Element!, index.Span);
            }
        }
        if (expression is UnaryExpression { Operator: "*" } dereference)
        {
            RequireUnsafe(dereference.Span, "writing through a pointer");
            var pointer = BindExpression(dereference.Operand);
            if (NullablePointer(pointer.Type)) { CheckNotOptional(pointer, dereference.Operand.Span); }
            if (pointer.Type.Kind != TypeKind.Pointer) { throw Error(dereference.Span, "only pointers can be dereferenced", "use a pointer value"); }
            return new BoundUnary("*", pointer, pointer.Type.Element!, dereference.Span);
        }
        throw Error(expression.Span, "this expression isn't an assignable place", "assign to a variable, field or list element");
    }
    // A place as its variable and the steps into it: a field's index, or -1 for a list element or
    // a map entry, which can be any of them. Places in class objects and behind pointers have none,
    // as they have no root variable.
    private sealed record PlacePath(VariableSymbol Root, int[] Steps)
    {
        // The mutating method called on this place, when it's the receiver rather than an argument.
        public string? ChangedBy { get; init; }

        // Whether the places can share memory: one is the other or contains it. Distinct fields
        // don't. Anything in the same list does, whatever the elements: their indexes can be
        // equal, and passing an element makes the list unique while the call holds it, which
        // passing another element would undo by copying the list.
        public bool Overlaps(PlacePath other)
        {
            if (Root != other.Root) { return false; }
            foreach (var (first, second) in Steps.Zip(other.Steps))
            {
                if (first < 0 || second < 0) { return true; }
                if (first != second) { return false; }
            }
            return true;
        }
    }
    private static PlacePath? PathOf(BoundExpression place)
    {
        var steps = new List<int>();
        while (true)
        {
            switch (place)
            {
                case BoundVariable variable: steps.Reverse(); return new(variable.Variable, [.. steps]);
                case BoundField field when field.Receiver.Type.Kind != TypeKind.Class: steps.Add(field.Field.Index); place = field.Receiver; break;
                case BoundIndex index: steps.Add(-1); place = index.Receiver; break;
                case BoundMapEntry entry: steps.Add(-1); place = entry.Receiver; break;
                case BoundUnwrap unwrap: place = unwrap.Value; break;
                default: return null;
            }
        }
    }
    private static VariableSymbol? RootVariable(BoundExpression place) => place switch
    {
        BoundVariable variable => variable.Variable,
        BoundField field when field.Receiver.Type.Kind == TypeKind.Class => null,
        BoundField field => RootVariable(field.Receiver), BoundIndex index => RootVariable(index.Receiver),
        BoundMapEntry entry => RootVariable(entry.Receiver), BoundUnwrap unwrap => RootVariable(unwrap.Value), _ => null
    };
    private static (VariableSymbol Root, string Path)? NarrowedPlace(BoundExpression value) => value switch
    {
        BoundVariable variable => (variable.Variable, ""),
        // Class fields are never narrowed: another task could change them (7.12).
        BoundField field when field.Receiver.Type.Kind != TypeKind.Class && NarrowedPlace(field.Receiver) is { } receiver => (receiver.Root, receiver.Path + "." + field.Field.Index),
        _ => null
    };
    // Marks the variable a place is in, or is reached through, as used (CHI0302).
    private static void MarkUsed(BoundExpression place)
    {
        for (var item = place; ;)
        {
            switch (item)
            {
                case BoundVariable { Variable: var variable }: variable.Used = true; return;
                case BoundField field: item = field.Receiver; break;
                case BoundIndex index: item = index.Receiver; break;
                case BoundMapEntry entry: item = entry.Receiver; break;
                case BoundUnwrap unwrap: item = unwrap.Value; break;
                default: return;
            }
        }
    }
    // A place that may have changed, with what's in it, or, if `Inside`, only what's in it: a `mut` method
    // can change a value's fields, but not make the variable it's in `null`. The path is NarrowedPlace's.
    private sealed record Change(VariableSymbol Root, string Path, bool Inside)
    {
        public bool Affects((VariableSymbol Root, string Path) proved) =>
            proved.Root == Root && (proved.Path.StartsWith(Path + ".", StringComparison.Ordinal) || !Inside && proved.Path == Path);
    }
    // Every change so far, in the order the code makes them.
    private readonly List<Change> changes = [];
    private static Change? ChangeOf(BoundExpression place, bool inside) => place switch
    {
        BoundVariable variable => new(variable.Variable, "", inside),
        BoundField field when field.Receiver.Type.Kind != TypeKind.Class && ChangeOf(field.Receiver, false) is { } outer =>
            outer.Inside ? outer : new(outer.Root, outer.Path + "." + field.Field.Index, inside),
        BoundIndex index => ChangeOf(index.Receiver, true),
        BoundMapEntry entry => ChangeOf(entry.Receiver, true),
        BoundUnwrap unwrap => ChangeOf(unwrap.Value, true),
        _ => null
    };
    // Forgets what null checks proved about a place that changes.
    private void InvalidateNarrowing(BoundExpression place, bool inside = false)
    {
        if (ChangeOf(place, inside) is not { } change) { return; }
        changes.Add(change);
        narrowed.RemoveWhere(change.Affects);
    }
    private void RequireMutable(BoundExpression place, SourceSpan span, bool method)
    {
        for (var item = place; ;)
        {
            if (item is BoundField { Receiver.Type.Kind: TypeKind.Class } classField)
            {
                // Changing an object through a variable uses that variable.
                MarkUsed(classField.Receiver);
                if (classField.Field.Mutable) { return; }
                throw Error(span, $"field \u0060{classField.Field.Name}\u0060 can't be changed because it isn't declared \u0060mut\u0060",
                    $"declare it as \u0060mut {classField.Field.Name}: {Display(classField.Field.Type)}\u0060 in the class", method ? "CHI0003" : "CHI0002");
            }
            if (item is BoundUnary { Operator: "*" }) { return; }
            if (item is BoundField field) { item = field.Receiver; }
            else if (item is BoundIndex index) { item = index.Receiver; }
            else if (item is BoundMapEntry entry) { item = entry.Receiver; }
            else if (item is BoundUnwrap unwrap) { item = unwrap.Value; }
            else { break; }
        }
        var variable = RootVariable(place);
        if (variable is not null) { variable.Used = true; }
        if (variable?.Mutable == true) { return; }
        if (variable is null) { throw Error(span, "this operation needs a mutable place", "use a \u0060mut var\u0060", method ? "CHI0003" : "CHI0002"); }
        string message;
        string help;
        if (variable.IsThis)
        {
            message = "\u0060this\u0060 can't be changed because the method isn't \u0060mut\u0060";
            help = "mark the method \u0060mut\u0060, as in \u0060mut increment()\u0060, and call it on a mutable value";
        }
        else if (variable.Captured)
        {
            message = $"\u0060{variable.Name}\u0060 is a captured copy and can't be changed";
            help = "return a new value; captures are immutable snapshots taken when the function is created";
        }
        else if (variable.Parameter)
        {
            message = $"\u0060{variable.Name}\u0060 can't be changed because parameters are immutable";
            help = "use a \u0060mut\u0060 parameter with \u0060mut\u0060 at the call site";
        }
        else
        {
            message = $"\u0060{variable.Name}\u0060 can't be changed because it was declared with \u0060var\u0060";
            var declaration = variable.Declaration;
            var sourceLine = declaration is null ? $"mut var {variable.Name} := 0" : ChangeableLine(variable.Module!.Syntax.Source, declaration.Span.Start);
            help = method ? $"declare it as \u0060{sourceLine}\u0060 to add items" : $"declare it as \u0060{sourceLine}\u0060 if it needs to change";
        }
        throw Error(new(span.Start, variable.Name.Length), message, help, method ? "CHI0003" : "CHI0002");
    }
    // The line that declares the variable whose name is at `start`, with `mut` before its `var`, which
    // `export` or `static` can come before.
    private static string ChangeableLine(SourceText source, int start)
    {
        var text = source.Text;
        var first = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
        var last = text.IndexOf('\n', start) is var end and >= 0 ? end : text.Length;
        var word = text.LastIndexOf("var", start, start - first + 1, StringComparison.Ordinal);
        return (text[first..Math.Max(first, word)] + "mut " + text[Math.Max(first, word)..last]).Trim();
    }
    private void ApplyNarrowing(BoundExpression condition, bool truth)
    {
        ApplyNarrowingCore(condition, truth);
        foreach (var change in ChangesIn(condition)) { narrowed.RemoveWhere(change.Affects); }
    }
    // What working out an expression may change.
    private static IEnumerable<Change> ChangesIn(BoundExpression expression)
    {
        foreach (var node in Nodes(expression))
        {
            if (node is BoundUnary { Operator: "&" } unary && ChangeOf(unary.Operand, false) is { Root.Mutable: true } addressed) { yield return addressed; }
            if (node is not BoundCall call) { continue; }
            for (var index = 0; index < call.Arguments.Count; index++)
            {
                if (call.Arguments[index] is { } argument && call.Callee.Type.MutableParameters[index] &&
                    ChangeOf(argument, index == 0 && call.Direct?.HasThis == true) is { } change) { yield return change; }
            }
        }
    }
    private void ApplyNarrowingCore(BoundExpression condition, bool truth)
    {
        if (condition is BoundUnary { Operator: "!" } unary) { ApplyNarrowingCore(unary.Operand, !truth); }
        if (condition is BoundIs test && truth)
        {
            foreach (var variable in PatternVariables(test.Pattern)) { narrowed.Add((variable, "#bind")); }
            if (test.Pattern is not BoundLiteralPattern { Value.Value: null } && test.Value.Type.Kind == TypeKind.Optional && NarrowedPlace(test.Value) is { } place && !(place.Root.Global && place.Root.Mutable))
            { narrowed.Add(place); }
        }
        if (condition is BoundBinary binary)
        {
            if (binary.Operator == "&&" && truth || binary.Operator == "||" && !truth)
            { ApplyNarrowingCore(binary.Left, truth); ApplyNarrowingCore(binary.Right, truth); }
            if (binary.Operator is "==" or "!=")
            {
                var left = binary.Left is BoundConversion converted ? converted.Value : binary.Left;
                var right = binary.Right is BoundConversion other ? other.Value : binary.Right;
                var value = right is BoundConstant { Constant.Value: null } ? left : left is BoundConstant { Constant.Value: null } ? right : null;
                if (value is not null && value.Type.Kind == TypeKind.Optional && NarrowedPlace(value) is { } place && !(place.Root.Global && place.Root.Mutable) &&
                    truth == (binary.Operator == "!=")) { narrowed.Add(place); }
            }
        }
    }
    internal static IEnumerable<VariableSymbol> PatternVariables(BoundPattern pattern)
    {
        switch (pattern)
        {
            case BoundBindingPattern { Variable: { } variable }: yield return variable; break;
            case BoundCasePattern item: foreach (var variable in item.Fields.SelectMany(PatternVariables)) { yield return variable; } break;
            case BoundTuplePattern tuple: foreach (var variable in tuple.Elements.SelectMany(PatternVariables)) { yield return variable; } break;
        }
    }
    private static bool Terminates(BoundStatement statement) => statement switch
    {
        BoundReturn or BoundJump => true,
        BoundExpressionStatement { Expression.Type.Kind: TypeKind.Never } => true,
        BoundBlock block => block.Statements.Any(Terminates),
        BoundLock locked => Terminates(locked.Body),
        BoundIf conditional => conditional.Else is not null && Terminates(conditional.Then) && Terminates(conditional.Else),
        BoundTry guarded => guarded.Finally is not null && Terminates(guarded.Finally) || Terminates(guarded.Body) && guarded.Catches.All(handler => Terminates(handler.Body)),
        BoundSwitchStatement switched => switched.Arms.All(arm => arm.Body is not null && Terminates(arm.Body)),
        // `while (true)` with no `break` in it never ends.
        BoundWhile { Condition: BoundConstant { Constant.Value: true } } loop => !Breaks(loop.Body),
        _ => false
    };
    private static bool Breaks(BoundStatement statement) => statement switch
    {
        BoundJump jump => jump.IsBreak,
        BoundBlock block => block.Statements.Any(Breaks),
        BoundLock locked => Breaks(locked.Body),
        BoundIf conditional => Breaks(conditional.Then) || conditional.Else is not null && Breaks(conditional.Else),
        BoundWhile loop => Breaks(loop.Body),
        BoundFor loop => Breaks(loop.Body),
        BoundTry guarded => Breaks(guarded.Body) || guarded.Catches.Any(handler => Breaks(handler.Body)) || guarded.Finally is not null && Breaks(guarded.Finally),
        BoundSwitchStatement switched => switched.Arms.Any(arm => arm.Body is not null && Breaks(arm.Body)),
        _ => false
    };
    private EnumCaseSymbol FindCase(TypeSymbol type, string name, SourceSpan span) =>
        type.Cases.SingleOrDefault(item => item.Name == name) ?? throw Error(span, $"enum \u0060{Display(type)}\u0060 has no case \u0060{name}\u0060", "use a declared enum case");
    private static string Display(TypeSymbol type) => Types.Display(type);
    private CompilationException Error(SourceSpan span, string message, string help, string code = "CHI0099") =>
        new(new(code, span, message, help), module.Syntax.Source);
}
