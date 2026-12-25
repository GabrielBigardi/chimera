namespace Chimera.Compiler;

public sealed partial class Binder
{
    // Local functions by the variable that holds each one's closure. They're called through it, but
    // it never holds anything else, so their errors are known as a named function's are.
    private readonly Dictionary<VariableSymbol, FunctionSymbol> localFunctions = new(ReferenceEqualityComparer.Instance);

    // Parameters that a function keeps rather than only calls: it stores them, returns them, or puts
    // them in a closure it stores. A caller learns the errors of a function it passes to be called,
    // since they come out of the call, but not of one that's kept and called later, by anyone.
    private readonly HashSet<VariableSymbol> keptParameters = new(ReferenceEqualityComparer.Instance);

    // A function value going where its type is all that will be known of it. `Parameter` is set when
    // that's a parameter of `Target`, which matters only if `Target` keeps it. `Passed` is for a call
    // whose target isn't known, such as an interface method, so neither is what it does with it.
    private sealed record StoredFunction(BoundExpression Value, TypeSymbol Type, FunctionSymbol Owner, FunctionSymbol? Target = null, VariableSymbol? Parameter = null, bool Passed = false);

    private FunctionSymbol? LocalFunction(BoundExpression value) =>
        value is BoundVariable variable ? localFunctions.GetValueOrDefault(ParameterOrigin(variable.Variable)) : null;

    // What comes out of a function value that is called here, or passed to be called.
    private void CalledErrors(BoundExpression value, HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        FunctionErrors(value, errors, parameters);
        if (AwaitsGivenTask(value)) { TaskErrors(errors, parameters); }
    }
    // What calling a function value can throw: the errors known here, and the parameters, whose
    // errors depend on what the caller passed.
    private void FunctionErrors(BoundExpression value, HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        switch (value)
        {
            case BoundFunction { Function: var callable }: Known(callable); break;
            case BoundVariable when LocalFunction(value) is { } local: Known(local); break;
            case BoundVariable variable:
                errors.UnionWith(FunctionType(value.Type)?.Errors ?? []);
                if (ParameterOrigin(variable.Variable) is { Parameter: true } parameter) { parameters.Add(parameter); }
                break;
            case BoundConversion conversion: FunctionErrors(conversion.Value, errors, parameters); break;
            case BoundUnwrap unwrap: FunctionErrors(unwrap.Value, errors, parameters); break;
            case BoundConditional conditional:
                FunctionErrors(conditional.Then, errors, parameters);
                FunctionErrors(conditional.Else, errors, parameters);
                break;
            case BoundBinary { Operator: "??" } either:
                FunctionErrors(either.Left, errors, parameters);
                FunctionErrors(either.Right, errors, parameters);
                break;
            case BoundSwitch switched:
                foreach (var arm in switched.Arms) { if (arm.Value is not null) { FunctionErrors(arm.Value, errors, parameters); } }
                break;
            default: errors.UnionWith(FunctionType(value.Type)?.Errors ?? []); break;
        }
        void Known(FunctionSymbol callable)
        {
            consulted.Add(callable);
            errors.UnionWith(callable.Contract ?? callable.Errors.ToArray());
            // Its own parameters are whoever calls it to fill in.
            parameters.UnionWith(callable.ErrorParameters.Where(parameter => !callable.Parameters.Contains(parameter)));
        }
    }
    private static TypeSymbol? FunctionType(TypeSymbol type) =>
        type.Kind == TypeKind.Function ? type : type.Kind == TypeKind.Optional ? FunctionType(type.Element!) : null;

    // A stored function's type must declare what it can throw (6.11, 16.4): nothing that calls it
    // later can know otherwise, and a `catch` for it would seem to have nothing to catch.
    private void CheckStoredFunctions()
    {
        var stored = Functions.Where(callable => callable.Body is not null).SelectMany(StoredFunctions).ToArray();
        bool changed;
        do
        {
            changed = false;
            foreach (var item in stored.Where(Kept))
            {
                if (Declared(item).Contains(Types.Error)) { continue; }
                var parameters = new HashSet<VariableSymbol>();
                FunctionErrors(item.Value, [], parameters);
                foreach (var parameter in parameters.Where(parameter => FunctionType(parameter.Type) is { Errors.Count: 0 })) { changed |= keptParameters.Add(parameter); }
            }
        } while (changed);
        foreach (var item in stored.Where(Kept))
        {
            var declared = Declared(item);
            var errors = new HashSet<TypeSymbol>();
            FunctionErrors(item.Value, errors, []);
            if (declared.Contains(Types.Error) || errors.All(declared.Contains)) { continue; }
            var extra = errors.Where(type => !declared.Contains(type)).OrderBy(Display, StringComparer.Ordinal).ToArray();
            var names = string.Join(", ", extra.Select(type => $"`{Display(type)}`"));
            var contract = "or " + string.Join(" or ", extra.Select(Display));
            var (message, help) = item is { Target: { } target, Parameter: { } parameter } && FunctionType(parameter.Type) is { Errors.Count: 0 }
                ? ($"this function can throw {names}, but `{target.DisplayName}` keeps the one it's given, and the type of `{parameter.Name}` doesn't declare that",
                    $"add `{contract}` to the parameter's type, or catch the error inside the function you pass")
                : ($"this function can throw {names}, which the type it's {(item.Passed ? "passed" : "stored")} as doesn't declare",
                    $"write a function type that ends in `{contract}`, or catch the error inside the function");
            throw new CompilationException(new("CHI0026", item.Value.Span, message, help), item.Owner.Module.Syntax.Source);
        }
        bool Kept(StoredFunction item) => item.Parameter is not { } parameter || FunctionType(parameter.Type) is not { Errors.Count: 0 } || keptParameters.Contains(parameter);
        static IReadOnlyList<TypeSymbol> Declared(StoredFunction item) => (FunctionType(item.Type) ?? FunctionType(item.Value.Type))!.Errors;
    }

    private static IEnumerable<StoredFunction> StoredFunctions(FunctionSymbol owner)
    {
        var found = new List<StoredFunction>();
        for (var index = 0; index < owner.Defaults.Count; index++)
        {
            if (owner.Defaults[index] is not { } value) { continue; }
            Store(value, owner.Parameters[index + owner.Parameters.Count - owner.Defaults.Count].Type);
            foreach (var node in Nodes(value)) { Expression(node); }
        }
        foreach (var statement in Statements(owner.Body!))
        {
            switch (statement)
            {
                case BoundVariableStatement variable: Store(variable.Initializer, variable.Variable.Type); break;
                case BoundAssignment assignment: Store(assignment.Value, assignment.Place.Type); break;
                case BoundReturn { Value: { } value }: Store(value, owner.ReturnType); break;
            }
        }
        foreach (var node in StatementNodes(owner.Body!)) { Expression(node); }
        return found;

        void Store(BoundExpression value, TypeSymbol type, FunctionSymbol? target = null, VariableSymbol? parameter = null)
        {
            if (FunctionType(value.Type) is not null) { found.Add(new(value, type, owner, target, parameter)); }
        }
        void StoreAll(IReadOnlyList<BoundExpression> values, Func<int, TypeSymbol> type) { for (var index = 0; index < values.Count; index++) { Store(values[index], type(index)); } }
        void Expression(BoundExpression expression)
        {
            switch (expression)
            {
                case BoundAggregate { Type: var type } aggregate:
                    StoreAll(aggregate.Values, type.Kind switch
                    {
                        TypeKind.Struct => index => type.Fields[index].Type,
                        TypeKind.Tuple => index => type.Elements[index],
                        TypeKind.Map => index => type.Elements[index % 2],
                        _ => _ => type.Element!
                    });
                    break;
                case BoundNew created: StoreAll(created.Values, index => created.Type.Fields[index].Type); break;
                case BoundEnum enumeration: StoreAll(enumeration.Values, index => enumeration.Case.Fields[index].Type); break;
                case BoundWith changed: foreach (var (field, value) in changed.Changes) { Store(value, field.Type); } break;
                case BoundBuiltin { Name: "list.push" or "list.insert" } builtin: Store(builtin.Arguments[^1], builtin.Receiver!.Type.Element!); break;
                case BoundBuiltin { Name: "array.filled" } filled: Store(filled.Arguments[0], filled.Type.Element!); break;
                // C can't take errors at all, which CheckCallbacks reports.
                case BoundCall { Direct.ExternName: not null }: break;
                case BoundCall call:
                {
                    // Which function runs is known, so whether it keeps the argument is too.
                    var target = call.Dispatch || call.Direct is { Abstract: true } ? null : call.Direct;
                    for (var index = 0; index < call.Arguments.Count; index++)
                    {
                        if (call.Arguments[index] is not { } argument) { continue; }
                        var parameter = target?.Parameters.ElementAtOrDefault(index);
                        // A type parameter's value can only be kept, and its own type is what was inferred.
                        if (parameter is not null && FunctionType(parameter.Type) is not null) { Store(argument, parameter.Type, target, parameter); }
                        else if (parameter is not null) { Store(argument, parameter.Type); }
                        else if (FunctionType(argument.Type) is not null) { found.Add(new(argument, call.Callee.Type.Elements.ElementAtOrDefault(index) ?? argument.Type, owner, Passed: true)); }
                    }
                    break;
                }
            }
        }
    }
    // Every statement in one, without entering nested functions.
    private static IEnumerable<BoundStatement> Statements(BoundStatement statement)
    {
        yield return statement;
        IEnumerable<BoundStatement?> children = statement switch
        {
            BoundBlock block => block.Statements,
            BoundIf conditional => [conditional.Then, conditional.Else],
            BoundWhile loop => [loop.Body],
            BoundFor loop => [loop.Body],
            BoundTry guarded => [guarded.Body, .. guarded.Catches.Select(handler => handler.Body), guarded.Finally],
            BoundSwitchStatement switched => switched.Arms.Select(arm => arm.Body),
            BoundLock locked => [locked.Body],
            _ => []
        };
        foreach (var child in children)
        {
            if (child is null) { continue; }
            foreach (var inner in Statements(child)) { yield return inner; }
        }
    }
}
