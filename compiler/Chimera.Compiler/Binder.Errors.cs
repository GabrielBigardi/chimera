namespace Chimera.Compiler;

public sealed partial class Binder
{
    private readonly List<(BoundTry Statement, SourceText Source, FunctionSymbol? Owner)> tries = [];
    // Errors of the calls spawned in the function being analyzed; `await` can produce them (17.5).
    private HashSet<TypeSymbol> spawnErrors = [];
    private HashSet<TypeSymbol> SpawnErrors(FunctionSymbol? callable)
    {
        var result = new HashSet<TypeSymbol>();
        if (callable?.Body is null) { return result; }
        var previous = spawnErrors;
        spawnErrors = [];
        foreach (var spawned in StatementNodes(callable.Body).OfType<BoundSpawn>()) { CollectErrors(spawned.Call, result, []); }
        spawnErrors = previous;
        return result;
    }

    // Deferred statements, checked once errors are inferred: none may let an error out (16.6).
    private readonly List<(BoundBlock Body, SourceText Source, FunctionSymbol? Owner, SourceSpan Span)> defers = [];

    private BoundTry BindDefer(DeferStatement deferred, BlockStatement rest)
    {
        CheckDeferredExits(deferred.Body, [], false);
        var cleanup = deferred.Body as BlockStatement ?? new BlockStatement([deferred.Body], deferred.Body.Span);
        var bound = BindTry(new TryStatement(rest, [], cleanup, deferred.Span));
        defers.Add((bound.Finally!, module.Syntax.Source, function, deferred.Span));
        return bound;
    }

    // Deferred code runs to its end: a `return`, or a `break` or `continue` for a loop outside it,
    // would leave the block in the middle of its cleanup. Lambdas and local functions inside are
    // their own functions, so their statements aren't looked at.
    private void CheckDeferredExits(Statement statement, HashSet<string> labels, bool inLoop)
    {
        const string Help = "deferred code always runs to its end; move the decision before `defer`";
        switch (statement)
        {
            case ReturnStatement returned:
                throw Error(returned.Span, "deferred code can't `return`", Help, "CHI0041");
            case JumpStatement jump when !inLoop || jump.Label is not null && !labels.Contains(jump.Label):
                throw Error(jump.Span, $"deferred code can't `{(jump.IsBreak ? "break" : "continue")}` out of itself", Help, "CHI0041");
            case BlockStatement block:
                foreach (var inner in block.Statements) { CheckDeferredExits(inner, labels, inLoop); }
                break;
            case IfStatement branch:
                CheckDeferredExits(branch.Then, labels, inLoop);
                if (branch.Else is not null) { CheckDeferredExits(branch.Else, labels, inLoop); }
                break;
            case WhileStatement loop:
                CheckDeferredExits(loop.Body, loop.Label is null ? labels : [.. labels, loop.Label], true);
                break;
            case ForStatement loop:
                CheckDeferredExits(loop.Body, loop.Label is null ? labels : [.. labels, loop.Label], true);
                break;
            case TryStatement guarded:
                CheckDeferredExits(guarded.Body, labels, inLoop);
                foreach (var handler in guarded.Catches) { CheckDeferredExits(handler.Body, labels, inLoop); }
                if (guarded.Finally is not null) { CheckDeferredExits(guarded.Finally, labels, inLoop); }
                break;
            case SwitchStatement switched:
                foreach (var arm in switched.Arms) { if (arm.Body is not null) { CheckDeferredExits(arm.Body, labels, inLoop); } }
                break;
            case LockStatement locked:
                CheckDeferredExits(locked.Body, labels, inLoop);
                break;
            case UnsafeStatement unsafeBlock:
                CheckDeferredExits(unsafeBlock.Body, labels, inLoop);
                break;
            case DeferStatement nested:
                CheckDeferredExits(nested.Body, labels, inLoop);
                break;
        }
    }

    private BoundTry BindTry(TryStatement syntax)
    {
        var before = new HashSet<(VariableSymbol Root, string Path)>(narrowed);
        var body = BindBlock(syntax.Body);
        var catches = new List<BoundCatch>();
        var seen = new HashSet<TypeSymbol>();
        foreach (var handler in syntax.Catches)
        {
            var type = handler.Type is null ? Types.Error : ResolveErrorType(handler.Type);
            if (seen.Contains(Types.Error) || !seen.Add(type))
            { throw Error(handler.Span, "this catch clause can never run", "remove it, or move it before the catch-all clause", "CHI0012"); }
            narrowed = new(before);
            var variable = handler.Name is null ? null : new VariableSymbol(handler.Name, type, false, handler.Span) { Owner = function, Module = module };
            catches.Add(new(variable, type, BindBlock(handler.Body, variable is null ? [] : [variable]), handler.Span));
        }
        narrowed = new(before);
        var finallyBlock = syntax.Finally is null ? null : BindBlock(syntax.Finally);
        narrowed.RemoveWhere(place => place.Root.Mutable);
        var result = new BoundTry(body, catches, finallyBlock, syntax.Span);
        tries.Add((result, module.Syntax.Source, function));
        return result;
    }

    private void InferErrors()
    {
        bool changed;
        do
        {
            changed = false;
            foreach (var callable in Functions)
            {
                var errors = new HashSet<TypeSymbol>();
                var parameters = new HashSet<VariableSymbol>();
                spawnErrors = SpawnErrors(callable);
                CollectErrors(callable.Body!, errors, parameters);
                foreach (var value in callable.Defaults) { if (value is not null) { CollectErrors(value, errors, parameters); } }
                foreach (var type in errors) { changed |= callable.Errors.Add(type); }
                foreach (var parameter in parameters) { changed |= callable.ErrorParameters.Add(parameter); }
            }
        } while (changed);
        foreach (var callable in Functions)
        {
            if (callable.Contract is not null && !callable.Contract.Contains(Types.Error) &&
                callable.Errors.Any(type => !callable.Contract.Contains(type)))
            {
                module = callable.Module;
                throw Error(callable.Span, $"function \u0060{callable.Name}\u0060 can throw an error outside its contract",
                    "add the error type to the \u0060or\u0060 contract, or catch it", "CHI0013");
            }
        }
        foreach (var callable in Functions.Where(callable => callable.Errors.Count > 0 && (callable.ExportName is not null || callable.Kind == FunctionKind.Destructor)).ToArray())
        {
            module = callable.Module;
            if (callable.ExportName is not null)
            { throw Error(callable.Span, $"\u0060{callable.Name}\u0060 is exported to C but can throw {string.Join(", ", callable.Errors.Select(Display).Order(StringComparer.Ordinal))}", "catch the errors inside the exported function", "CHI0038"); }
            throw Error(callable.Span, "a destructor can't throw", "catch the errors inside the destructor", "CHI0013");
        }
        foreach (var type in DeclaredTypes.Concat(Modules.SelectMany(item => item.Extensions).Where(extension => extension.Target is not null).Select(extension => extension.Target!)).Distinct().ToArray())
        {
            var contracts = type.Interfaces.Concat(extensionInterfaces.GetValueOrDefault(type) ?? []).ToArray();
            foreach (var contract in contracts)
            {
                var definition = contract.Definition ?? contract;
                var map = Substitution(definition.TypeParameters, contract.Arguments);
                foreach (var requirement in definition.Methods.Values)
                {
                    var implementation = FindImplementation(type, requirement.Name, null);
                    if (implementation is null) { continue; }
                    var allowed = (requirement.Contract ?? []).Select(error => Substitute(error, map)).ToHashSet();
                    var thrown = implementation.Contract ?? implementation.Errors.ToArray();
                    if (allowed.Contains(Types.Error)) { continue; }
                    var extra = thrown.Where(error => !allowed.Contains(error)).ToArray();
                    if (extra.Length == 0) { continue; }
                    module = implementation.Module;
                    throw Error(implementation.Span, $"\u0060{implementation.Name}\u0060 can throw {string.Join(", ", extra.Select(Display).Order(StringComparer.Ordinal))}, which \u0060{Display(contract)}\u0060 doesn't declare",
                        $"declare it on the interface member with \u0060or {Display(extra[0])}\u0060, or catch it", "CHI0013");
                }
            }
        }
        foreach (var (body, source, owner, span) in defers)
        {
            spawnErrors = owner is null ? [] : SpawnErrors(owner);
            var escaping = new HashSet<TypeSymbol>();
            CollectErrors(body, escaping, []);
            if (escaping.Count == 0) { continue; }
            throw new CompilationException(new("CHI0042", span,
                $"deferred code can throw {string.Join(", ", escaping.Select(type => $"\u0060{Display(type)}\u0060").Order(StringComparer.Ordinal))}",
                "catch it inside the deferred code, with `try` and `catch`; an error there would replace the one that may be ending the block"), source);
        }
        foreach (var (guarded, source, owner) in tries)
        {
            spawnErrors = SpawnErrors(owner);
            var remaining = new HashSet<TypeSymbol>();
            CollectErrors(guarded.Body, remaining, []);
            foreach (var handler in guarded.Catches)
            {
                if (handler.Type != Types.Error && !remaining.Contains(handler.Type) && !remaining.Contains(Types.Error))
                {
                    throw new CompilationException(new("CHI0011", handler.Span,
                        $"nothing in this \u0060try\u0060 block can throw \u0060{Display(handler.Type)}\u0060",
                        "remove this \u0060catch\u0060; the code in the \u0060try\u0060 block can't fail"), source);
                }
                if (handler.Type == Types.Error) { remaining.Clear(); } else { remaining.Remove(handler.Type); }
            }
        }
        foreach (var conversion in functionConversions)
        {
            var errors = FunctionErrors(conversion.Value);
            if (errors.Count != 0 && (!conversion.Written || !conversion.Expected.Errors.Contains(Types.Error) &&
                errors.Any(type => !conversion.Expected.Errors.Contains(type))))
            {
                throw new CompilationException(new("CHI0026", conversion.Span,
                    "a stored function value must declare the errors it can produce",
                    "write a function type with \u0060or ErrorType\u0060"), conversion.Source);
            }
        }
    }

    private static HashSet<TypeSymbol> FunctionErrors(BoundExpression expression) => expression switch
    {
        BoundFunction callable => (callable.Function.Contract ?? callable.Function.Errors.ToArray()).ToHashSet(),
        BoundConversion conversion => FunctionErrors(conversion.Value),
        _ => expression.Type.Errors.ToHashSet()
    };
    private static VariableSymbol ParameterOrigin(VariableSymbol variable)
    {
        while (variable.Captured)
        {
            variable = variable.Owner!.Captures.Single(capture => capture.Copy == variable).Original;
        }
        return variable;
    }
    private void CollectErrors(BoundStatement statement, HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        switch (statement)
        {
            case BoundBlock block: foreach (var child in block.Statements) { CollectErrors(child, errors, parameters); } break;
            case BoundVariableStatement variable: CollectErrors(variable.Initializer, errors, parameters); break;
            case BoundDestructure destructure: CollectErrors(destructure.Initializer, errors, parameters); break;
            case BoundExpressionStatement expression: CollectErrors(expression.Expression, errors, parameters); break;
            case BoundAssignment assignment: CollectErrors(assignment.Place, errors, parameters); CollectErrors(assignment.Value, errors, parameters); break;
            case BoundReturn returned when returned.Value is not null: CollectErrors(returned.Value, errors, parameters); break;
            case BoundIf conditional: CollectErrors(conditional.Condition, errors, parameters); CollectErrors(conditional.Then, errors, parameters); if (conditional.Else is not null) { CollectErrors(conditional.Else, errors, parameters); } break;
            case BoundWhile loop: CollectErrors(loop.Condition, errors, parameters); CollectErrors(loop.Body, errors, parameters); break;
            case BoundFor loop: CollectErrors(loop.Collection, errors, parameters); CollectErrors(loop.Body, errors, parameters); break;
            case BoundSwitchStatement switched: CollectErrors(switched.Subject, errors, parameters); CollectArmErrors(switched.Arms, errors, parameters); break;
            case BoundLock locked: CollectErrors(locked.Body, errors, parameters); break;
            case BoundTry guarded:
            {
                var inner = new HashSet<TypeSymbol>();
                CollectErrors(guarded.Body, inner, parameters);
                foreach (var handler in guarded.Catches)
                {
                    if (handler.Type == Types.Error) { inner.Clear(); } else { inner.Remove(handler.Type); }
                    CollectErrors(handler.Body, errors, parameters);
                }
                errors.UnionWith(inner);
                if (guarded.Finally is not null) { CollectErrors(guarded.Finally, errors, parameters); }
                break;
            }
        }
    }
    private void CollectErrors(BoundExpression expression, HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        switch (expression)
        {
            case BoundThrow thrown: errors.Add(thrown.Value.Type); CollectErrors(thrown.Value, errors, parameters); break;
            case BoundCall call:
            {
                CollectErrors(call.Callee, errors, parameters);
                foreach (var argument in call.Arguments) { if (argument is not null) { CollectErrors(argument, errors, parameters); } }
                if (call.Direct is { } direct)
                {
                    errors.UnionWith(direct.Contract ?? direct.Errors.ToArray());
                    foreach (var effect in direct.ErrorParameters)
                    {
                        var index = direct.Parameters.IndexOf(effect);
                        if (index < 0) { parameters.Add(effect); }
                        else if (call.Arguments[index] is { } argument) { CollectCallbackErrors(argument, errors, parameters); }
                    }
                }
                else
                {
                    errors.UnionWith(call.Callee.Type.Errors);
                    if (call.Callee is BoundVariable variable && ParameterOrigin(variable.Variable) is { Parameter: true } parameter)
                    { parameters.Add(parameter); }
                }
                break;
            }
            case BoundBuiltin builtin:
                if (builtin.Name == "json.decode" && JsonErrorType is { } jsonError) { errors.Add(jsonError); }
                if (builtin.Receiver is not null) { CollectErrors(builtin.Receiver, errors, parameters); }
                foreach (var argument in builtin.Arguments) { CollectErrors(argument, errors, parameters); }
                if (builtin.Name.StartsWith("list.", StringComparison.Ordinal))
                { foreach (var callback in builtin.Arguments.Where(argument => argument.Type.Kind == TypeKind.Function)) { CollectCallbackErrors(callback, errors, parameters); } }
                break;
            case BoundConversion conversion: CollectErrors(conversion.Value, errors, parameters); break;
            case BoundUnary unary: CollectErrors(unary.Operand, errors, parameters); break;
            case BoundBinary binary: CollectErrors(binary.Left, errors, parameters); CollectErrors(binary.Right, errors, parameters); break;
            case BoundConditional conditional: CollectErrors(conditional.Condition, errors, parameters); CollectErrors(conditional.Then, errors, parameters); CollectErrors(conditional.Else, errors, parameters); break;
            case BoundField field: CollectErrors(field.Receiver, errors, parameters); break;
            case BoundIndex index: CollectErrors(index.Receiver, errors, parameters); CollectErrors(index.Index, errors, parameters); break;
            case BoundUnwrap unwrap: CollectErrors(unwrap.Value, errors, parameters); break;
            case BoundOptionalAccess access: CollectErrors(access.Receiver, errors, parameters); CollectErrors(access.Access, errors, parameters); break;
            case BoundInterpolation interpolation: foreach (var part in interpolation.Parts) { CollectErrors(part, errors, parameters); } break;
            case BoundAggregate aggregate: foreach (var value in aggregate.Values) { CollectErrors(value, errors, parameters); } break;
            case BoundEnum enumeration: foreach (var value in enumeration.Values) { CollectErrors(value, errors, parameters); } break;
            case BoundSwitch switched: CollectErrors(switched.Subject, errors, parameters); CollectArmErrors(switched.Arms, errors, parameters); break;
            // A spawned call's errors reach the spawner through `await`, or when it finishes (17.5).
            case BoundSpawn spawned: CollectErrors(spawned.Call, errors, parameters); break;
            case BoundAwait awaited: CollectErrors(awaited.Task, errors, parameters); errors.UnionWith(spawnErrors); break;
            case BoundNew created: foreach (var value in created.Values) { CollectErrors(value, errors, parameters); } break;
            case BoundIs test: CollectErrors(test.Value, errors, parameters); break;
            case BoundWith with: CollectErrors(with.Value, errors, parameters); foreach (var change in with.Changes) { CollectErrors(change.Value, errors, parameters); } break;
            case BoundMapEntry entry: CollectErrors(entry.Receiver, errors, parameters); CollectErrors(entry.Key, errors, parameters); break;
        }
    }
    private void CollectCallbackErrors(BoundExpression value, HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        errors.UnionWith(FunctionErrors(value));
        if (value is BoundFunction callable) { parameters.UnionWith(callable.Function.ErrorParameters); }
        if (value is BoundVariable variable && ParameterOrigin(variable.Variable) is { Parameter: true } parameter) { parameters.Add(parameter); }
    }
    private void CollectArmErrors(IReadOnlyList<BoundArm> arms, HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        foreach (var arm in arms)
        {
            if (arm.Guard is not null) { CollectErrors(arm.Guard, errors, parameters); }
            if (arm.Value is not null) { CollectErrors(arm.Value, errors, parameters); }
            if (arm.Body is not null) { CollectErrors(arm.Body, errors, parameters); }
        }
    }
}
