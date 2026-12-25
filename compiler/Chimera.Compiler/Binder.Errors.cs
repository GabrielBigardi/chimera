namespace Chimera.Compiler;

public sealed partial class Binder
{
    private readonly List<(BoundTry Statement, SourceText Source, FunctionSymbol? Owner)> tries = [];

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
        // A handler runs after any part of the body, so what the body changes isn't known there; nor is
        // what the body and the handlers change in the `finally` block.
        var before = new HashSet<(VariableSymbol Root, string Path)>(narrowed);
        var start = changes.Count;
        void ForgetChanges() => before.RemoveWhere(place => changes.Skip(start).Any(change => change.Affects(place)));
        var body = BindBlock(syntax.Body);
        ForgetChanges();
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
        ForgetChanges();
        narrowed = new(before);
        var finallyBlock = syntax.Finally is null ? null : BindBlock(syntax.Finally);
        narrowed.RemoveWhere(place => place.Root.Mutable);
        var result = new BoundTry(body, catches, finallyBlock, syntax.Span);
        tries.Add((result, module.Syntax.Source, function));
        return result;
    }

    // The functions whose errors were asked for, since this was last emptied.
    private HashSet<FunctionSymbol> consulted = new(ReferenceEqualityComparer.Instance);

    private void InferErrors()
    {
        foreach (var callable in Functions) { if (callable.LocalVariable is { } held) { localFunctions.TryAdd(held, callable); } }
        // Another look at a function finds something new only if a function it consulted has changed since the last one.
        var looks = new Dictionary<FunctionSymbol, (int Time, HashSet<FunctionSymbol> Consulted)>(ReferenceEqualityComparer.Instance);
        var changedAt = new Dictionary<FunctionSymbol, int>(ReferenceEqualityComparer.Instance);
        var time = 0;
        bool changed;
        do
        {
            changed = false;
            foreach (var callable in Functions)
            {
                if (looks.TryGetValue(callable, out var last) && !last.Consulted.Any(other => changedAt.GetValueOrDefault(other) > last.Time)) { continue; }
                consulted = new(ReferenceEqualityComparer.Instance);
                looks[callable] = (++time, consulted);
                var before = callable.Errors.Count + callable.ErrorParameters.Count;
                LookAt(callable);
                // An error that nobody awaited is thrown when the function ends, after any `try` that the
                // task was spawned in (17.5).
                var errors = new HashSet<TypeSymbol>(spawnErrors);
                var parameters = new HashSet<VariableSymbol>(spawnParameters);
                CollectErrors(callable.Body!, errors, parameters);
                foreach (var value in callable.Defaults) { if (value is not null) { CollectErrors(value, errors, parameters); } }
                callable.Errors.UnionWith(errors);
                callable.ErrorParameters.UnionWith(parameters);
                if (callable.Errors.Count + callable.ErrorParameters.Count == before) { continue; }
                changed = true;
                changedAt[callable] = ++time;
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
            LookAt(owner);
            var escaping = new HashSet<TypeSymbol>();
            CollectErrors(body, escaping, []);
            if (escaping.Count == 0) { continue; }
            throw new CompilationException(new("CHI0042", span,
                $"deferred code can throw {string.Join(", ", escaping.Select(type => $"\u0060{Display(type)}\u0060").Order(StringComparer.Ordinal))}",
                "catch it inside the deferred code, with `try` and `catch`; an error there would replace the one that may be ending the block"), source);
        }
        // Before the `catch` clauses: one for an undeclared error of a stored function would be
        // reported as catching nothing, which hides the actual mistake.
        CheckStoredFunctions();
        foreach (var (guarded, source, owner) in tries)
        {
            LookAt(owner);
            var remaining = new HashSet<TypeSymbol>();
            var parameters = new HashSet<VariableSymbol>();
            CollectErrors(guarded.Body, remaining, parameters);
            // Nothing here says what a task that was passed in throws, so any `catch` can be for it.
            if (parameters.Any(parameter => HoldsTask(parameter.Type))) { remaining.Add(Types.Error); }
            foreach (var handler in guarded.Catches)
            {
                if (handler.Type != Types.Error && !remaining.Contains(handler.Type) && !remaining.Contains(Types.Error))
                {
                    var later = new HashSet<TypeSymbol>();
                    foreach (var call in SpawnedCalls(StatementNodes(guarded.Body))) { CallErrors(call, later, []); }
                    throw new CompilationException(new("CHI0011", handler.Span,
                        $"nothing in this \u0060try\u0060 block can throw \u0060{Display(handler.Type)}\u0060",
                        later.Contains(handler.Type) || later.Contains(Types.Error)
                            ? "\u0060await\u0060 the task in the \u0060try\u0060 block; a spawned call's error is thrown there, or when the function ends"
                            : "remove this \u0060catch\u0060; the code in the \u0060try\u0060 block can't fail"), source);
                }
                if (handler.Type == Types.Error) { remaining.Clear(); } else { remaining.Remove(handler.Type); }
            }
        }
    }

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
                var innerParameters = new HashSet<VariableSymbol>();
                CollectErrors(guarded.Body, inner, innerParameters);
                foreach (var handler in guarded.Catches)
                {
                    if (handler.Type == Types.Error) { inner.Clear(); innerParameters.Clear(); } else { inner.Remove(handler.Type); }
                    CollectErrors(handler.Body, errors, parameters);
                }
                errors.UnionWith(inner);
                parameters.UnionWith(innerParameters);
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
            case BoundCall call: OperandErrors(call, errors, parameters); CallErrors(call, errors, parameters); break;
            case BoundBuiltin builtin:
                if (builtin.Name == "json.decode" && JsonErrorType is { } jsonError) { errors.Add(jsonError); }
                if (builtin.Receiver is not null) { CollectErrors(builtin.Receiver, errors, parameters); }
                foreach (var argument in builtin.Arguments) { CollectErrors(argument, errors, parameters); }
                if (builtin.Name.StartsWith("list.", StringComparison.Ordinal) && builtin.Name is not ("list.push" or "list.insert"))
                { foreach (var callback in builtin.Arguments.Where(argument => argument.Type.Kind == TypeKind.Function)) { CalledErrors(callback, errors, parameters); } }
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
            // The arguments are worked out here; the call's own errors come out of an `await`, or later (17.5).
            case BoundSpawn { Call: BoundCall call }: OperandErrors(call, errors, parameters); break;
            case BoundSpawn spawned: CollectErrors(spawned.Call, errors, parameters); break;
            case BoundAwait { Task: BoundSpawn spawned }: CollectErrors(spawned.Call, errors, parameters); break;
            case BoundAwait awaited: CollectErrors(awaited.Task, errors, parameters); TaskErrors(errors, parameters); break;
            case BoundNew created: foreach (var value in created.Values) { CollectErrors(value, errors, parameters); } break;
            case BoundIs test: CollectErrors(test.Value, errors, parameters); break;
            case BoundWith with: CollectErrors(with.Value, errors, parameters); foreach (var change in with.Changes) { CollectErrors(change.Value, errors, parameters); } break;
            case BoundMapEntry entry: CollectErrors(entry.Receiver, errors, parameters); CollectErrors(entry.Key, errors, parameters); break;
        }
    }
    // What working out a call's arguments throws, and the function, if that's a value.
    private void OperandErrors(BoundCall call, HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        CollectErrors(call.Callee, errors, parameters);
        foreach (var argument in call.Arguments) { if (argument is not null) { CollectErrors(argument, errors, parameters); } }
    }
    // What the call itself throws.
    private void CallErrors(BoundCall call, HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        if ((call.Direct ?? LocalFunction(call.Callee)) is not { } direct) { CalledErrors(call.Callee, errors, parameters); return; }
        consulted.Add(direct);
        errors.UnionWith(direct.Contract ?? direct.Errors.ToArray());
        foreach (var effect in direct.ErrorParameters)
        {
            var index = direct.Parameters.IndexOf(effect);
            if (index < 0) { parameters.Add(effect); }
            else if (call.Arguments[index] is { } argument)
            {
                if (HoldsTask(effect.Type)) { TaskErrors(errors, parameters); } else { CalledErrors(argument, errors, parameters); }
            }
        }
        // Which implementation runs isn't known, so neither is whether it awaits what it's given.
        if ((call.Dispatch || direct.Abstract) && call.Arguments.Any(argument => argument is not null && HoldsTask(argument.Type))) { TaskErrors(errors, parameters); }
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
