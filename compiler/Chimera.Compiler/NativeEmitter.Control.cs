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
    // A statement releases the temporaries it makes before it ends, so once it has ended, exits
    // (CleanupAll, CleanupTemps) needn't release them: only the temporaries of the statements
    // still running, and the locals in scope, can hold anything.
    private void EmitStatement(BoundStatement statement)
    {
        var before = F.Location;
        var temps = current.Temps.Count;
        SetDebugLocation(statement.Span);
        try { EmitStatementCore(statement); }
        finally { F.Location = before; }
        var kept = current.Temps.Skip(temps).Where(temp => current.Kept.Contains(temp.Ir)).ToArray();
        current.Temps.RemoveRange(temps, current.Temps.Count - temps);
        current.Temps.AddRange(kept);
    }
    private void EmitStatementCore(BoundStatement statement)
    {
        switch (statement)
        {
            case BoundBlock assignment when Binder.IsTupleAssignment(assignment): EmitTupleAssignment(assignment); break;
            case BoundBlock block: EmitBlock(block); break;
            case BoundDestructure destructure:
            {
                Value value = null!;
                Protected([destructure.Initializer], () => value = EmitExpression(destructure.Initializer));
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
            case BoundVariableStatement variable: Protected([variable.Initializer], () => Store(VariablePlace(variable.Variable), EmitExpression(variable.Initializer))); break;
            case BoundLock locked: Locked(() => EmitBlock(locked.Body)); break;
            case BoundUnlock: RawCall("void", "chi_global_unlock"); break;
            case BoundFunctionStatement callable: Store(VariablePlace(callable.Variable), EmitClosure(callable.Function)); break;
            case BoundExpressionStatement expression: Protected([expression.Expression], () => Release(EmitExpression(expression.Expression))); break;
            case BoundAssignment assignment: Protected([assignment.Place, assignment.Value], () => EmitAssignment(assignment)); break;
            case BoundReturn returned:
            {
                Value? value = null;
                if (returned.Value is not null) { Protected([returned.Value], () => value = EmitExpression(returned.Value)); }
                EmitFinalizers(0);
                if (F.Dead) { break; }
                var result = value is null ? null : Take(value);
                CleanupAll();
                EmitReturn(result);
                break;
            }
            case BoundIf conditional:
            {
                Value condition = null!;
                Protected([conditional.Condition], () => condition = EmitExpression(conditional.Condition));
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
                // The statements around the jump hold values too: the error of a `catch`, or what a `switch` chooses by.
                CleanupTemps(loop.TempDepth, keepsPointers: true);
                F.Branch(jump.IsBreak ? loop.Break : loop.Continue);
                break;
            }
            case BoundTry guarded: EmitTry(guarded); break;
            case BoundSwitchStatement switched: EmitSwitchStatement(switched); break;
            default: throw new InvalidOperationException("unsupported native statement");
        }
    }
    // `(a, b) = value` is one statement, though it runs as a block that keeps the tuple in a hidden
    // variable (6.10), so it takes the lock once: from the value on when that uses protected
    // variables, and otherwise for assigning the places, because the value may wait for tasks that
    // need the lock. Places that `await`, which mustn't hold it (CHI0019), are assigned one by one.
    private void EmitTupleAssignment(BoundBlock assignment)
    {
        var value = assignment.Statements[0];
        var places = new BoundBlock(assignment.Statements.Skip(1).ToArray(), [], assignment.Span);
        var parts = Binder.StatementNodes(places).ToArray();
        if (parts.Any(part => part is BoundAwait)) { EmitBlock(assignment); }
        else if (Binder.UsesProtected(Binder.StatementNodes(value))) { Locked(() => EmitBlock(assignment)); }
        else if (Binder.UsesProtected(parts)) { EmitBlock(assignment with { Statements = [value, new BoundLock(places, assignment.Span)] }); }
        else { EmitBlock(assignment); }
    }
    private void EmitAssignment(BoundAssignment assignment)
    {
        if (assignment.Place is BoundMapEntry entry) { EmitMapAssignment(entry, assignment); return; }
        if (TryEmitAppend(assignment)) { return; }
        switch (assignment)
        {
            case { } :
            {
                var anchors = current.Anchors.Count;
                // A value that can't call anything can't replace the list or object being
                // assigned into, so the place needs no reference keeping it alive.
                inertAssignment = assignment.Operator is not ("??=" or "+=") && IsInert(assignment.Value)
                    || assignment.Operator == "+=" && IsScalar(assignment.Value.Type) && IsInert(assignment.Value);
                var find = PlaceBefore(assignment.Place, [assignment.Value], usedAtOnce: true);
                inertAssignment = false;
                var place = assignment.Operator == "=" ? null! : find();
                if (assignment.Operator == "??=")
                {
                    var original = F.Value($"load {T(place.Type)}, ptr {place.Ir}");
                    var flag = HasValue(original, place.Type);
                    var filled = F.Fresh("filled"); var missing = F.Fresh("empty");
                    F.Branch(flag, filled, missing);
                    F.Mark(missing);
                    var item = EmitExpression(assignment.Value);
                    var wrapped = Own(Wrap(Take(item), place.Type), place.Type);
                    if (assignment.Place is BoundField { Field.Weak: true }) { wrapped = WeakValue(wrapped); }
                    Store(find(), wrapped);
                    F.Branch(filled);
                    F.Mark(filled);
                }
                else if (assignment.Operator == "+=" && place.Type.Kind == TypeKind.List)
                {
                    // Appends in place, so a loop of `+=` takes time in proportion to what it adds.
                    var items = EmitExpression(assignment.Value);
                    RawCall("void", "chi_list_append", "ptr " + find().Ir, "ptr " + items.Ir);
                    Release(items);
                }
                else
                {
                    var previous = assignment.Operator == "=" ? null : assignment.Place is BoundField { Field.Weak: true } weak ? WeakRead(F.Value($"load {T(place.Type)}, ptr {place.Ir}"), place.Type) : Read(place);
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
                    if (assignment.Place is BoundField { Field.Weak: true }) { value = WeakValue(value); }
                    Store(find(), value);
                }
                ReleaseAnchors(anchors);
                break;
            }
        }
    }
    // `text += more` and `text = text + a + b` on a local string append in place when nothing else
    // holds the text, so building a string in a loop takes linear time. The pieces are evaluated
    // first, which can't change a local, and each is held while it's appended, so appending a
    // string to itself copies it.
    private bool TryEmitAppend(BoundAssignment assignment)
    {
        if (assignment.Place is not BoundVariable { Variable: { Global: false, Parameter: false } variable } || variable.Type != Types.String) { return false; }
        var pieces = new List<BoundExpression>();
        if (assignment.Operator == "+=") { pieces.Add(assignment.Value); }
        else if (assignment.Operator == "=")
        {
            var value = assignment.Value;
            var right = new Stack<BoundExpression>();
            while (value is BoundBinary { Operator: "+" } binary && binary.Type == Types.String) { right.Push(binary.Right); value = binary.Left; }
            if (value is not BoundVariable { Variable: var source } || !ReferenceEquals(source, variable) || right.Count == 0) { return false; }
            pieces.AddRange(right);
        }
        else { return false; }
        var anchors = current.Anchors.Count;
        var values = new List<Value>();
        foreach (var piece in pieces)
        {
            var value = EmitExpression(piece);
            if (value.Owner is null)
            {
                RetainRaw(value.Ir, Types.String);
                value = Own(value.Ir, Types.String);
            }
            values.Add(value);
        }
        var place = VariablePlace(variable);
        var text = F.Value($"load ptr, ptr {place.Ir}");
        foreach (var value in values)
        {
            text = RawCall("ptr", "chi_string_append", "ptr " + text, "ptr " + value.Ir);
            Release(value);
        }
        F.Emit($"store ptr {text}, ptr {place.Ir}");
        ReleaseAnchors(anchors);
        return true;
    }

    private void EmitMapAssignment(BoundMapEntry entry, BoundAssignment assignment)
    {
        var anchors = current.Anchors.Count;
        var find = PlaceBefore(entry.Receiver, [entry.Key, assignment.Value]);
        var key = EmitExpression(entry.Key);
        Value value;
        if (assignment.Operator == "=") { value = EmitExpression(assignment.Value); }
        else
        {
            var found = RawCall("ptr", "chi_map_find", "ptr " + F.Value($"load ptr, ptr {find().Ir}"), "ptr " + Address(key));
            TrapIf(F.Value($"icmp eq ptr {found}, null"), "map key not found");
            var previous = Read(new(found, entry.Type));
            var change = EmitExpression(assignment.Value);
            var op = assignment.Operator[..^1];
            var combined = entry.Type == Types.String ? RawCall("ptr", "chi_string_concat", "ptr " + previous.Ir, "ptr " + change.Ir) :
                entry.Type.Kind == TypeKind.List ? RawCall("ptr", "chi_list_concat", "ptr " + previous.Ir, "ptr " + change.Ir) :
                Arithmetic(previous.Ir, change.Ir, entry.Type, op);
            Release(previous); Release(change);
            value = Own(combined, entry.Type);
        }
        RawCall("void", "chi_map_put", "ptr " + find().Ir, "ptr " + Address(key), "ptr " + Address(value));
        Release(key); Release(value);
        ReleaseAnchors(anchors);
    }
    private void EmitWhile(BoundWhile loop)
    {
        var cached = CacheLoopLists(loop);
        EmitWhileLoop(loop);
        ForgetLoopLists(cached);
    }
    private void EmitWhileLoop(BoundWhile loop)
    {
        var check = F.Fresh("while.check"); var body = F.Fresh("while.body"); var end = F.Fresh("while.end");
        F.Branch(loop.IsDoWhile ? body : check);
        F.Mark(check);
        Value condition = null!;
        Protected([loop.Condition], () => condition = EmitExpression(loop.Condition));
        if (!F.Dead) { F.Branch(condition.Ir, body, end); }
        F.Mark(body);
        current.Loops.Add(new(loop.Label, end, check, current.Scopes.Count, current.Temps.Count));
        EmitBlock(loop.Body);
        current.Loops.RemoveAt(current.Loops.Count - 1);
        if (!F.Dead) { F.Branch(check); }
        F.Mark(end);
    }
    private void EmitFor(BoundFor loop)
    {
        var cached = CacheLoopLists(loop);
        if (HoistableIndexes(loop) is { Count: > 0 } accesses) { EmitVersionedLoop(loop, accesses); }
        else { EmitForLoop(loop); }
        ForgetLoopLists(cached);
    }
    // Only reading the collection is a step that holds the lock (17.6): the loop goes through the
    // value it read, whatever happens to the variable, so its body runs without the lock.
    private Value LoopCollection(BoundFor loop)
    {
        Value collection = null!;
        Protected([loop.Collection], () => collection = EmitExpression(loop.Collection));
        return collection;
    }
    // `evaluated` is the collection when the caller worked it out already: a range, which needs
    // no cleanup, so two copies of a loop can share it (EmitVersionedLoop).
    private void EmitForLoop(BoundFor loop, Value? evaluated = null)
    {
        var collection = evaluated ?? LoopCollection(loop);
        var snapshot = F.Slot(T(collection.Type));
        F.Emit($"store {T(collection.Type)} {Take(collection)}, ptr {snapshot}");
        current.Scopes.Add([new(snapshot, collection.Type)]);
        var index = F.Slot("i64");
        F.Emit($"store i64 0, ptr {index}");
        var cursor = F.Slot("i64");
        string limit;
        string inclusive = "false";
        var kind = collection.Type.Kind;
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
            limit = kind switch
            {
                TypeKind.Array => collection.Type.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                TypeKind.Map or TypeKind.Set => RawCall("i64", "chi_map_length", "ptr " + collection.Ir),
                _ => RawCall("i64", "chi_list_length", "ptr " + collection.Ir)
            };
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
        current.Loops.Add(new(loop.Label, end, step, current.Scopes.Count, current.Temps.Count));
        EmitBlock(loop.Body, () =>
        {
            Value element;
            if (collection.Type == Types.Range) { element = new(at, Types.Int); }
            else if (kind == TypeKind.Array) { element = Read(new(F.Value($"getelementptr {T(collection.Type)}, ptr {snapshot}, i64 0, i64 {at}"), loop.Variable.Type)); }
            else if (kind == TypeKind.Set) { element = Read(new(RawCall("ptr", "chi_map_key_at", "ptr " + F.Value($"load ptr, ptr {snapshot}"), "i64 " + at), loop.Variable.Type)); }
            else if (kind == TypeKind.Map)
            {
                var map = F.Value($"load ptr, ptr {snapshot}");
                var key = Read(new(RawCall("ptr", "chi_map_key_at", "ptr " + map, "i64 " + at), collection.Type.Elements[0]));
                var value = Read(new(RawCall("ptr", "chi_map_value_at", "ptr " + map, "i64 " + at), collection.Type.Elements[1]));
                var pair = F.Value($"insertvalue {T(loop.Variable.Type)} zeroinitializer, {T(key.Type)} {Take(key)}, 0");
                element = Own(F.Value($"insertvalue {T(loop.Variable.Type)} {pair}, {T(value.Type)} {Take(value)}, 1"), loop.Variable.Type);
            }
            else
            {
                var list = F.Value($"load ptr, ptr {snapshot}");
                element = Read(new(ListElement(list, at, collection.Type.Element!), loop.Variable.Type));
            }
            Store(VariablePlace(loop.Variable), element);
            if (loop.Destructure is { } names)
            {
                var tuple = F.Value($"load {T(loop.Variable.Type)}, ptr {VariablePlace(loop.Variable).Ir}");
                for (var position = 0; position < names.Count; position++)
                {
                    if (names[position] is not { } name) { continue; }
                    var field = F.Value($"extractvalue {T(loop.Variable.Type)} {tuple}, {position}");
                    RetainRaw(field, name.Type);
                    Store(VariablePlace(name), Own(field, name.Type));
                }
            }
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
        // The cursor is below its limit here (an inclusive range ended above), so adding one can't
        // overflow, and neither can the index, which counts the same steps from 0.
        F.Emit($"store i64 {F.Value($"add nsw i64 {at}, 1")}, ptr {cursor}");
        if (loop.Index is not null) { F.Emit($"store i64 {F.Value($"add nsw i64 {F.Value($"load i64, ptr {index}")}, 1")}, ptr {index}"); }
        F.Branch(check);
        F.Mark(end);
        CleanupScopes(current.Scopes.Count - 1);
        current.Scopes.RemoveAt(current.Scopes.Count - 1);
    }

    private void CheckError(SourceSpan span)
    {
        LeavesErrorHere();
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
        var error = value.Type == Types.Error ? Take(value) : ErrorBox(value);
        LeavesErrorHere();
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
            "i64 " + line, "i64 " + column, "ptr " + String(symbol.Test?.Name ?? symbol.DisplayName), "i32 " + (thrown ? "1" : "0"));
    }
    private void CleanupTemps(int depth, bool keepsPointers = false)
    {
        for (var index = current.Temps.Count - 1; index >= depth; index--)
        {
            var temp = current.Temps[index];
            // What a pointer points into stays until the function returns.
            if (keepsPointers && current.Kept.Contains(temp.Ir)) { continue; }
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
            EmitReturn(NoValue(current.Symbol!.ReturnType) ? null : "zeroinitializer");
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
