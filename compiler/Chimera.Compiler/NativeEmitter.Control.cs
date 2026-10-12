namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    private void EmitBlock(BoundBlock block, Action? initialize = null)
    {
        current.Scopes.Add([]);
        foreach (var variable in block.Locals) { AllocateLocal(variable); }
        initialize?.Invoke();
        foreach (var statement in block.Statements)
        {
            if (F.Dead) { break; }
            EmitStatement(statement);
        }
        if (!F.Dead) { CleanupScopes(current.Scopes.Count - 1); }
        current.Scopes.RemoveAt(current.Scopes.Count - 1);
    }
    private void EmitStatement(BoundStatement statement)
    {
        var before = F.Location;
        SetDebugLocation(statement.Span);
        try { EmitStatementCore(statement); }
        finally { F.Location = before; }
    }
    private void EmitStatementCore(BoundStatement statement)
    {
        switch (statement)
        {
            case BoundBlock block: EmitBlock(block); break;
            case BoundDestructure destructure:
            {
                var value = EmitExpression(destructure.Initializer);
                for (var index = 0; index < destructure.Variables.Count; index++)
                {
                    if (destructure.Variables[index] is not { } variable) { continue; }
                    var field = F.Value($"extractvalue {T(value.Type)} {value.Ir}, {index}");
                    RetainRaw(field, variable.Type);
                    Store(VariablePlace(variable), Own(field, variable.Type));
                }
                Release(value);
                break;
            }
            case BoundVariableStatement variable: Store(VariablePlace(variable.Variable), EmitExpression(variable.Initializer)); break;
            case BoundFunctionStatement callable: Store(VariablePlace(callable.Variable), EmitClosure(callable.Function)); break;
            case BoundExpressionStatement expression: Release(EmitExpression(expression.Expression)); break;
            case BoundAssignment assignment:
            {
                var anchors = current.Anchors.Count;
                var place = GetPlace(assignment.Place);
                if (assignment.Operator == "??=")
                {
                    var original = F.Value($"load {T(place.Type)}, ptr {place.Ir}");
                    var flag = F.Value($"extractvalue {T(place.Type)} {original}, 0");
                    var filled = F.Fresh("filled"); var missing = F.Fresh("empty");
                    F.Branch(flag, filled, missing);
                    F.Mark(missing);
                    var item = EmitExpression(assignment.Value);
                    var present = F.Value($"insertvalue {T(place.Type)} zeroinitializer, i1 true, 0");
                    var wrapped = F.Value($"insertvalue {T(place.Type)} {present}, {T(item.Type)} {Take(item)}, 1");
                    Store(place, Own(wrapped, place.Type));
                    F.Branch(filled);
                    F.Mark(filled);
                }
                else
                {
                    var previous = assignment.Operator == "=" ? null : Read(place);
                    var value = EmitExpression(assignment.Value);
                    if (previous is not null)
                    {
                        var op = assignment.Operator[..^1];
                        var combined = place.Type == Types.String ?
                            RawCall("ptr", "chi_string_concat", "ptr " + previous.Ir, "ptr " + value.Ir) :
                            Arithmetic(previous.Ir, value.Ir, place.Type, op);
                        Release(previous); Release(value);
                        value = Own(combined, place.Type);
                    }
                    Store(place, value);
                }
                ReleaseAnchors(anchors);
                break;
            }
            case BoundReturn returned:
            {
                var value = returned.Value is null ? null : EmitExpression(returned.Value);
                EmitFinalizers(0);
                if (F.Dead) { break; }
                var result = value is null ? null : Take(value);
                CleanupAll();
                F.Emit(result is null ? "ret void" : $"ret {T(current.Symbol!.ReturnType)} {result}");
                break;
            }
            case BoundIf conditional:
            {
                var condition = EmitExpression(conditional.Condition);
                var then = F.Fresh("then"); var otherwise = F.Fresh("else"); var end = F.Fresh("if.end");
                F.Branch(condition.Ir, then, otherwise);
                F.Mark(then);
                EmitBlock(conditional.Then);
                var reachable = !F.Dead;
                if (reachable) { F.Branch(end); }
                F.Mark(otherwise);
                if (conditional.Else is not null) { EmitStatement(conditional.Else); }
                reachable |= !F.Dead;
                if (!F.Dead) { F.Branch(end); }
                F.Mark(end);
                if (!reachable) { F.Emit("unreachable"); }
                break;
            }
            case BoundWhile loop: EmitWhile(loop); break;
            case BoundFor loop: EmitFor(loop); break;
            case BoundJump jump:
            {
                var loop = current.Loops.Last(item => jump.Label is null || item.Name == jump.Label);
                var finalizer = current.Finalizers.FindIndex(item => item.ScopeDepth >= loop.ScopeDepth);
                if (finalizer >= 0) { EmitFinalizers(finalizer); }
                if (F.Dead) { break; }
                CleanupScopes(loop.ScopeDepth);
                F.Branch(jump.IsBreak ? loop.Break : loop.Continue);
                break;
            }
            case BoundTry guarded: EmitTry(guarded); break;
            case BoundSwitchStatement switched: EmitSwitchStatement(switched); break;
            default: throw new InvalidOperationException("unsupported native statement");
        }
    }
    private void EmitWhile(BoundWhile loop)
    {
        var check = F.Fresh("while.check"); var body = F.Fresh("while.body"); var end = F.Fresh("while.end");
        F.Branch(loop.IsDoWhile ? body : check);
        F.Mark(check);
        var condition = EmitExpression(loop.Condition);
        if (!F.Dead) { F.Branch(condition.Ir, body, end); }
        F.Mark(body);
        current.Loops.Add(new(loop.Label, end, check, current.Scopes.Count));
        EmitBlock(loop.Body);
        current.Loops.RemoveAt(current.Loops.Count - 1);
        if (!F.Dead) { F.Branch(check); }
        F.Mark(end);
    }
    private void EmitFor(BoundFor loop)
    {
        var collection = EmitExpression(loop.Collection);
        var snapshot = F.Slot(T(collection.Type));
        F.Emit($"store {T(collection.Type)} {Take(collection)}, ptr {snapshot}");
        current.Scopes.Add([new(snapshot, collection.Type)]);
        var index = F.Slot("i64");
        F.Emit($"store i64 0, ptr {index}");
        var cursor = F.Slot("i64");
        string limit;
        string inclusive = "false";
        if (collection.Type == Types.Range)
        {
            var range = F.Value($"load {T(Types.Range)}, ptr {snapshot}");
            F.Emit($"store i64 {F.Value($"extractvalue {T(Types.Range)} {range}, 0")}, ptr {cursor}");
            limit = F.Value($"extractvalue {T(Types.Range)} {range}, 1");
            inclusive = F.Value($"extractvalue {T(Types.Range)} {range}, 2");
        }
        else
        {
            F.Emit($"store i64 0, ptr {cursor}");
            limit = RawCall("i64", "chi_list_length", "ptr " + collection.Ir);
        }
        var check = F.Fresh("for.check"); var body = F.Fresh("for.body"); var step = F.Fresh("for.step"); var end = F.Fresh("for.end");
        F.Branch(check);
        F.Mark(check);
        var at = F.Value($"load i64, ptr {cursor}");
        var before = F.Value($"icmp slt i64 {at}, {limit}");
        var equal = F.Value($"icmp eq i64 {at}, {limit}");
        var condition = F.Value($"or i1 {before}, {F.Value($"and i1 {inclusive}, {equal}")}");
        F.Branch(condition, body, end);
        F.Mark(body);
        current.Loops.Add(new(loop.Label, end, step, current.Scopes.Count));
        EmitBlock(loop.Body, () =>
        {
            Value element;
            if (collection.Type == Types.Range) { element = new(at, Types.Int); }
            else
            {
                var list = F.Value($"load ptr, ptr {snapshot}");
                element = Read(new(RawCall("ptr", "chi_list_at", "ptr " + list, "i64 " + at), loop.Variable.Type));
            }
            Store(VariablePlace(loop.Variable), element);
            if (loop.Index is not null) { Store(VariablePlace(loop.Index), new(F.Value($"load i64, ptr {index}"), Types.Int)); }
        });
        current.Loops.RemoveAt(current.Loops.Count - 1);
        if (!F.Dead) { F.Branch(step); }
        F.Mark(step);
        if (collection.Type == Types.Range)
        {
            var advance = F.Fresh("range.advance");
            F.Branch(F.Value($"icmp eq i64 {at}, {limit}"), end, advance);
            F.Mark(advance);
        }
        F.Emit($"store i64 {Arithmetic(at, "1", Types.Int, "+")}, ptr {cursor}");
        if (loop.Index is not null) { F.Emit($"store i64 {Arithmetic(F.Value($"load i64, ptr {index}"), "1", Types.Int, "+")}, ptr {index}"); }
        F.Branch(check);
        F.Mark(end);
        CleanupScopes(current.Scopes.Count - 1);
        current.Scopes.RemoveAt(current.Scopes.Count - 1);
    }

    private void CheckError(SourceSpan span)
    {
        var error = F.Value($"load ptr, ptr {current.Error}");
        var failed = F.Fresh("call.failed"); var ready = F.Fresh("call.ready");
        F.Branch(F.Value($"icmp ne ptr {error}, null"), failed, ready);
        F.Mark(failed);
        ErrorFrame(error, span, false);
        PropagateError();
        F.Mark(ready);
    }
    private Value EmitThrow(BoundThrow thrown)
    {
        var value = EmitExpression(thrown.Value);
        string error;
        if (value.Type == Types.Error) { error = Take(value); }
        else
        {
            var message = ToText(value, errorName: true);
            var payload = RawCall("ptr", "chi_alloc", "i64 " + Size(value.Type), "ptr " + DestroyHelper(value.Type));
            var data = RawCall("ptr", "chi_data", "ptr " + payload);
            F.Emit($"store {T(value.Type)} {Take(value)}, ptr {data}");
            error = RawCall("ptr", "chi_error_new", "i64 " + value.Type.Id, "ptr " + payload, "ptr " + Take(message));
        }
        F.Emit($"store ptr {error}, ptr {current.Error}");
        ErrorFrame(error, thrown.Span, true);
        PropagateError();
        return new("zeroinitializer", Types.Never);
    }
    private void ErrorFrame(string error, SourceSpan span, bool thrown)
    {
        if (release) { return; }
        var symbol = current.Symbol!;
        var (line, column, _) = symbol.Module.Syntax.Source.GetLine(span);
        RawCall("void", "chi_error_frame", "ptr " + error, "ptr " + String(symbol.Module.Syntax.Source.Path),
            "i64 " + line, "i64 " + column, "ptr " + String(symbol.Declaration?.Name ?? symbol.Test?.Name ?? "lambda"), "i32 " + (thrown ? "1" : "0"));
    }
    private void CleanupTemps(int depth)
    {
        for (var index = current.Temps.Count - 1; index >= depth; index--)
        {
            var temp = current.Temps[index];
            ReleaseRaw(F.Value($"load {T(temp.Type)}, ptr {temp.Ir}"), temp.Type);
            F.Emit($"store {T(temp.Type)} zeroinitializer, ptr {temp.Ir}");
        }
    }
    private void PropagateError()
    {
        var handler = current.Handlers.LastOrDefault();
        EmitFinalizers(handler?.FinallyDepth ?? 0);
        if (F.Dead) { return; }
        if (handler is not null)
        {
            CleanupScopes(handler.ScopeDepth);
            CleanupTemps(handler.TempDepth);
            F.Branch(handler.Label);
        }
        else
        {
            CleanupAll();
            F.Emit(current.Symbol!.ReturnType == Types.Void ? "ret void" : $"ret {T(current.Symbol.ReturnType)} zeroinitializer");
        }
    }
    private void EmitFinalizers(int depth)
    {
        var finalizers = current.Finalizers.ToArray();
        var handlers = current.Handlers.ToArray();
        for (var index = finalizers.Length - 1; index >= depth; index--)
        {
            current.Finalizers.Clear();
            current.Finalizers.AddRange(finalizers.Take(index));
            current.Handlers.Clear();
            current.Handlers.AddRange(handlers.Take(finalizers[index].HandlerDepth));
            var pending = Own(F.Value($"load ptr, ptr {current.Error}"), Types.Error);
            F.Emit($"store ptr null, ptr {current.Error}");
            EmitBlock(finalizers[index].Body);
            if (!F.Dead) { F.Emit($"store ptr {Take(pending)}, ptr {current.Error}"); }
            if (F.Dead) { break; }
        }
        current.Finalizers.Clear(); current.Finalizers.AddRange(finalizers);
        current.Handlers.Clear(); current.Handlers.AddRange(handlers);
    }
    private void EmitTry(BoundTry guarded)
    {
        var dispatch = F.Fresh("catch.dispatch");
        var end = F.Fresh("try.end");
        var finalizerDepth = current.Finalizers.Count;
        if (guarded.Finally is not null)
        { current.Finalizers.Add(new(guarded.Finally, current.Handlers.Count, current.Scopes.Count - 1)); }
        current.Handlers.Add(new(dispatch, current.Scopes.Count, current.Finalizers.Count, current.Temps.Count));
        EmitBlock(guarded.Body);
        current.Handlers.RemoveAt(current.Handlers.Count - 1);
        var reachable = false;
        if (!F.Dead)
        {
            EmitFinalizers(finalizerDepth);
            if (!F.Dead) { reachable = true; F.Branch(end); }
        }
        F.Mark(dispatch);
        var error = Own(F.Value($"load ptr, ptr {current.Error}"), Types.Error);
        F.Emit($"store ptr null, ptr {current.Error}");
        foreach (var handler in guarded.Catches)
        {
            var body = F.Fresh("catch.body");
            var next = F.Fresh("catch.next");
            var match = handler.Type == Types.Error ? "true" : F.Value($"icmp eq i64 {RawCall("i64", "chi_error_type", "ptr " + error.Ir)}, {handler.Type.Id}");
            F.Branch(match, body, next);
            F.Mark(body);
            EmitBlock(handler.Body, () =>
            {
                if (handler.Variable is null) { return; }
                Value value;
                if (handler.Type == Types.Error)
                { RetainRaw(error.Ir, Types.Error); value = Own(error.Ir, Types.Error); }
                else { value = Read(new(RawCall("ptr", "chi_error_payload", "ptr " + error.Ir), handler.Type)); }
                Store(VariablePlace(handler.Variable), value);
            });
            if (!F.Dead)
            {
                Release(error);
                EmitFinalizers(finalizerDepth);
                if (!F.Dead) { reachable = true; F.Branch(end); }
            }
            F.Mark(next);
        }
        F.Emit($"store ptr {Take(error)}, ptr {current.Error}");
        EmitFinalizers(finalizerDepth);
        if (!F.Dead)
        {
            var saved = current.Finalizers.Skip(finalizerDepth).ToArray();
            current.Finalizers.RemoveRange(finalizerDepth, current.Finalizers.Count - finalizerDepth);
            PropagateError();
            current.Finalizers.AddRange(saved);
        }
        current.Finalizers.RemoveRange(finalizerDepth, current.Finalizers.Count - finalizerDepth);
        F.Mark(end);
        if (!reachable) { F.Emit("unreachable"); }
    }
}
