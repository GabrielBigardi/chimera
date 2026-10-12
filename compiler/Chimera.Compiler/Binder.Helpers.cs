namespace Chimera.Compiler;

public sealed partial class Binder
{
    private Symbol ResolveSymbol(string name, SourceSpan span)
    {
        if (name == "_") { throw Error(span, "\u0060_\u0060 is a discard, not a readable variable", "give the value a name if it needs to be read"); }
        var local = scope?.Find(name);
        if (local is not null) { return local; }
        if (module.Members.TryGetValue(name, out var member)) { return member; }
        if (module.Imports.TryGetValue(name, out var imported)) { module.UsedImports.Add(name); return imported; }
        if (name == module.Name.Split('.').Last()) { return new ModuleAliasSymbol(name, module); }
        if (Types.Names.TryGetValue(name, out var type)) { return new TypeNameSymbol(type); }
        if (CoreBuiltins.Contains(name)) { return new BuiltinSymbol(name, name); }
        throw Error(span, $"name \u0060{name}\u0060 isn't declared", "declare it, or import its module");
    }
    private Symbol? TryResolveQualified(MemberExpression member)
    {
        if (member.Receiver is not NameExpression name) { return null; }
        var symbol = scope?.Find(name.Name) ?? module.Members.GetValueOrDefault(name.Name) ?? module.Imports.GetValueOrDefault(name.Name);
        if (symbol is null && name.Name == module.Name.Split('.').Last()) { symbol = new ModuleAliasSymbol(name.Name, module); }
        if (symbol is not ModuleAliasSymbol alias) { return null; }
        if (module.Imports.ContainsKey(name.Name)) { module.UsedImports.Add(name.Name); }
        var result = alias.Module.Members.GetValueOrDefault(member.Name) ??
            throw Error(member.Span, $"module \u0060{alias.Module.Name}\u0060 has no member \u0060{member.Name}\u0060", "check the exported name");
        CheckVisible(result, alias.Module, member.Span);
        return result;
    }
    private TypeSymbol? TryResolveTypeValue(Expression expression)
    {
        if (expression is NameExpression name)
        {
            var symbol = scope?.Find(name.Name) ?? module.Members.GetValueOrDefault(name.Name) ?? module.Imports.GetValueOrDefault(name.Name);
            if (symbol is not null && module.Imports.ContainsKey(name.Name)) { module.UsedImports.Add(name.Name); }
            if (symbol is TypeNameSymbol type) { return type.Type; }
            if (symbol is null && Types.Names.TryGetValue(name.Name, out var builtin)) { return builtin; }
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
                if (named.Arguments.Count != 0) { throw Error(named.Span, "generic type declarations aren't implemented yet", "use a supported concrete type", "CHI0098"); }
                var parts = named.Name.Split('.');
                var symbol = ResolveSymbol(parts[0], named.Span);
                foreach (var part in parts.Skip(1))
                {
                    if (symbol is not ModuleAliasSymbol alias) { throw Error(named.Span, "this qualified type path isn't a module member", "use the imported type name"); }
                    symbol = alias.Module.Members.GetValueOrDefault(part) ?? throw Error(named.Span, $"type \u0060{named.Name}\u0060 isn't declared", "check the type name and import");
                    CheckVisible(symbol, alias.Module, named.Span);
                }
                return symbol is TypeNameSymbol type ? type.Type : throw Error(named.Span, $"\u0060{named.Name}\u0060 isn't a type", "use a type name");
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
        var callable = new FunctionSymbol($"lambda.{Functions.Count}", module)
        { Parent = function, Lambda = syntax, LinkName = $"chi.{module.Name}.lambda.{Functions.Count}" };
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
        if (value.Type.Kind == TypeKind.Function && target.Kind == TypeKind.Function)
        {
            CheckFunctionShape(value.Type, target, span);
            functionConversions.Add((value, target, span, module.Syntax.Source, true));
            return value;
        }
        if (!Types.Lossless(value.Type, target))
        { throw Error(span, $"\u0060{Display(value.Type)}\u0060 can't convert automatically to \u0060{Display(target)}\u0060", "use compatible types, or an explicit checked numeric conversion with \u0060as\u0060", "CHI0021"); }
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
        if (op is "===" or "!==") { throw Error(span, "identity comparison requires class instances", "compare values with \u0060==\u0060", "CHI0016"); }
        if (op is "..<" or "..=")
        { return new BoundBinary(Convert(left, Types.Int, left.Span), op, Convert(right, Types.Int, right.Span), Types.Range, span); }
        if (op == "+" && (left.Type == Types.String || right.Type == Types.String))
        {
            if (left.Type != Types.String || right.Type != Types.String)
            { throw Error(span, "a string can't be added to a non-string", "use interpolation, such as \u0060\"total: {count}\"\u0060", "CHI0020"); }
            return new BoundBinary(left, op, right, Types.String, span);
        }
        if (op is "==" or "!=")
        {
            var type = CommonType(left.Type, right.Type, span);
            if (type.Kind is TypeKind.Void or TypeKind.Function or TypeKind.Error or TypeKind.Range)
            { throw Error(span, "these values don't support equality", "compare supported values"); }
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
    private static bool SupportsValueOperation(TypeSymbol type, bool printable, HashSet<TypeSymbol> visited)
    {
        if (!visited.Add(type)) { return true; }
        if (type.Kind is TypeKind.Void or TypeKind.Never or TypeKind.Function or TypeKind.Range || !printable && type.Kind == TypeKind.Error) { return false; }
        if (type.Kind is TypeKind.Optional or TypeKind.List) { return SupportsValueOperation(type.Element!, printable, visited); }
        if (type.Kind == TypeKind.Tuple) { return type.Elements.All(element => SupportsValueOperation(element, printable, visited)); }
        if (type.Kind == TypeKind.Struct) { return type.Fields.All(field => SupportsValueOperation(field.Type, printable, visited)); }
        if (type.Kind == TypeKind.Enum) { return type.Cases.SelectMany(item => item.Fields).All(field => SupportsValueOperation(field.Type, printable, visited)); }
        return true;
    }
    private void RequireComparable(TypeSymbol type, SourceSpan span)
    {
        if (type.Numeric || type.Kind is TypeKind.Character or TypeKind.String || type.Kind == TypeKind.Enum && type.Cases.All(item => item.Fields.Count == 0)) { return; }
        throw Error(span, $"type \u0060{Display(type)}\u0060 can't be ordered", "compare numeric values, strings, characters or enum cases without data");
    }
    private void CheckNotOptional(BoundExpression value, SourceSpan span)
    {
        if (value.Type.Kind != TypeKind.Optional) { return; }
        var name = value is BoundVariable variable ? variable.Variable.Name : "this value";
        throw Error(value.Span, $"\u0060{name}\u0060 might be \u0060null\u0060",
            $"use \u0060{name}?.toUpper() ?? \"\"\u0060, or check \u0060if ({name} != null)\u0060 first", "CHI0014");
    }
    private BoundExpression BindPlace(Expression expression)
    {
        if (expression is NameExpression name && ResolveSymbol(name.Name, name.Span) is VariableSymbol variable)
        {
            if (variable.Global) { EnsureGlobal(variable); }
            return new BoundVariable(Capture(variable), name.Span);
        }
        if (expression is MemberExpression { Receiver: { } receiver } member)
        {
            if (TryResolveQualified(member) is VariableSymbol global) { EnsureGlobal(global); return new BoundVariable(global, member.Span); }
            var place = BindPlace(receiver);
            if (place.Type.Kind == TypeKind.Optional && NarrowedPlace(place) is { } key && narrowed.Contains(key)) { place = new BoundUnwrap(place, place.Span); }
            CheckNotOptional(place, member.Span);
            var field = place.Type.Fields.SingleOrDefault(field => field.Name == member.Name);
            if (field is not null) { return new BoundField(place, field, member.Span); }
        }
        if (expression is IndexExpression index)
        {
            var place = BindPlace(index.Receiver);
            if (place.Type.Kind == TypeKind.List)
            { return new BoundIndex(place, Convert(BindExpression(index.Index, Types.Int), Types.Int, index.Span), index.Span); }
        }
        throw Error(expression.Span, "this expression isn't an assignable place", "assign to a variable, field or list element");
    }
    private static VariableSymbol? RootVariable(BoundExpression place) => place switch
    { BoundVariable variable => variable.Variable, BoundField field => RootVariable(field.Receiver), BoundIndex index => RootVariable(index.Receiver), BoundUnwrap unwrap => RootVariable(unwrap.Value), _ => null };
    private static (VariableSymbol Root, string Path)? NarrowedPlace(BoundExpression value) => value switch
    {
        BoundVariable variable => (variable.Variable, ""),
        BoundField field when NarrowedPlace(field.Receiver) is { } receiver => (receiver.Root, receiver.Path + "." + field.Field.Index),
        _ => null
    };
    private void InvalidateNarrowing(VariableSymbol variable) => narrowed.RemoveWhere(place => place.Root == variable);
    private void RequireMutable(BoundExpression place, SourceSpan span, bool method)
    {
        var variable = RootVariable(place);
        if (variable is not null) { variable.Used = true; }
        if (variable?.Mutable == true) { return; }
        if (variable is null) { throw Error(span, "this operation needs a mutable place", "use a \u0060mut var\u0060", method ? "CHI0003" : "CHI0002"); }
        string message;
        string help;
        if (variable.Captured)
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
            var sourceLine = declaration is null ? $"var {variable.Name} := 0" : variable.Module!.Syntax.Source.GetLine(declaration.Span).Text.Trim();
            help = method ? $"declare it as \u0060mut {sourceLine}\u0060 to add items" :
                $"declare it as \u0060mut {sourceLine}\u0060 if it needs to change";
        }
        throw Error(new(span.Start, variable.Name.Length), message, help, method ? "CHI0003" : "CHI0002");
    }
    private void ApplyNarrowing(BoundExpression condition, bool truth)
    {
        ApplyNarrowingCore(condition, truth);
        foreach (var variable in ModifiedVariables(condition)) { InvalidateNarrowing(variable); }
    }
    private static IEnumerable<VariableSymbol> ModifiedVariables(BoundExpression expression)
    {
        switch (expression)
        {
            case BoundCall call:
                foreach (var variable in ModifiedVariables(call.Callee)) { yield return variable; }
                for (var index = 0; index < call.Arguments.Count; index++)
                {
                    if (call.Arguments[index] is not { } argument) { continue; }
                    if (call.Callee.Type.MutableParameters[index] && RootVariable(argument) is { } root) { yield return root; }
                    foreach (var variable in ModifiedVariables(argument)) { yield return variable; }
                }
                break;
            case BoundConditional conditional:
                foreach (var variable in ModifiedVariables(conditional.Condition).Concat(ModifiedVariables(conditional.Then)).Concat(ModifiedVariables(conditional.Else))) { yield return variable; }
                break;
            case BoundOptionalAccess optional:
                foreach (var variable in ModifiedVariables(optional.Receiver).Concat(ModifiedVariables(optional.Access))) { yield return variable; }
                break;
            case BoundUnwrap unwrap:
                foreach (var variable in ModifiedVariables(unwrap.Value)) { yield return variable; }
                break;
            case BoundField field:
                foreach (var variable in ModifiedVariables(field.Receiver)) { yield return variable; }
                break;
            case BoundIndex index:
                foreach (var variable in ModifiedVariables(index.Receiver).Concat(ModifiedVariables(index.Index))) { yield return variable; }
                break;
            case BoundBinary binary:
                foreach (var variable in ModifiedVariables(binary.Left).Concat(ModifiedVariables(binary.Right))) { yield return variable; }
                break;
            case BoundUnary unary:
                foreach (var variable in ModifiedVariables(unary.Operand)) { yield return variable; }
                break;
            case BoundConversion conversion:
                foreach (var variable in ModifiedVariables(conversion.Value)) { yield return variable; }
                break;
            case BoundBuiltin builtin:
                if (builtin.Receiver is { } receiver)
                {
                    if (builtin.Name is "list.push" or "list.pop" or "list.insert" or "list.removeAt" or "list.clear" && RootVariable(receiver) is { } root) { yield return root; }
                    foreach (var variable in ModifiedVariables(receiver)) { yield return variable; }
                }
                foreach (var variable in builtin.Arguments.SelectMany(ModifiedVariables)) { yield return variable; }
                break;
        }
    }
    private void ApplyNarrowingCore(BoundExpression condition, bool truth)
    {
        if (condition is BoundUnary { Operator: "!" } unary) { ApplyNarrowingCore(unary.Operand, !truth); }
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
    private static bool Terminates(BoundStatement statement) => statement switch
    {
        BoundReturn or BoundJump => true,
        BoundExpressionStatement { Expression.Type.Kind: TypeKind.Never } => true,
        BoundBlock block => block.Statements.Any(Terminates),
        BoundIf conditional => conditional.Else is not null && Terminates(conditional.Then) && Terminates(conditional.Else),
        BoundTry guarded => guarded.Finally is not null && Terminates(guarded.Finally) || Terminates(guarded.Body) && guarded.Catches.All(handler => Terminates(handler.Body)),
        BoundSwitchStatement switched => switched.Arms.All(arm => arm.Body is not null && Terminates(arm.Body)),
        _ => false
    };
    private EnumCaseSymbol FindCase(TypeSymbol type, string name, SourceSpan span) =>
        type.Cases.SingleOrDefault(item => item.Name == name) ?? throw Error(span, $"enum \u0060{Display(type)}\u0060 has no case \u0060{name}\u0060", "use a declared enum case");
    private static string Display(TypeSymbol type) => type == Types.Int ? "int" : type == Types.Float ? "float" : type.Declaration?.Name ?? type.Name;
    private CompilationException Error(SourceSpan span, string message, string help, string code = "CHI0099") =>
        new(new(code, span, message, help), module.Syntax.Source);
}
