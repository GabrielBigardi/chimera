namespace Chimera.Compiler;

// Tasks, structured waiting and protected top-level variables (17). The runtime runs one task at a
// time and switches only when a task waits, so reference counts need no atomic operations.
internal sealed partial class NativeEmitter
{
    // Without a call, the only argument is the result.
    private readonly List<(BoundCall? Call, string Name, TypeSymbol? Arguments, bool[] Present, bool Closure)> spawnThunks = [];
    private int emittedSpawns;
    private static readonly BoundBlock UnlockBlock = new([new BoundUnlock(default)], [], default);

    private Value EmitSpawn(BoundSpawn spawn)
    {
        var call = spawn.Call as BoundCall;
        var closure = call is not null && (call.Direct is null || call.Callee is not BoundFunction);
        var values = new List<Value>();
        bool[] present = [];
        if (call is null)
        {
            // A comparison of built-in values can't wait or throw, so nobody can tell that it's done here
            // and that the task only gives the result.
            values.Add(EmitExpression(spawn.Call));
        }
        else
        {
            if (closure) { values.Add(EmitExpression(call.Callee)); }
            var arguments = new Value?[call.Arguments.Count];
            foreach (var index in call.EvaluationOrder) { arguments[index] = EmitExpression(call.Arguments[index]!); }
            values.AddRange(arguments.Where(argument => argument is not null)!);
            present = call.Arguments.Select(argument => argument is not null).ToArray();
        }
        TypeSymbol? tuple = values.Count == 0 ? null : Types.Tuple(values.Select(value => value.Type).ToArray());
        var block = "null";
        if (tuple is not null)
        {
            block = RawCall("ptr", "chi_alloc", "i64 " + Size(tuple), "ptr " + DestroyHelper(tuple));
            var body = "zeroinitializer";
            for (var index = 0; index < values.Count; index++) { body = F.Value($"insertvalue {T(tuple)} {body}, {T(values[index].Type)} {Take(values[index])}, {index}"); }
            F.Emit($"store {T(tuple)} {body}, ptr {RawCall("ptr", "chi_data", "ptr " + block)}");
        }
        var name = "chi.spawn." + spawnThunks.Count;
        spawnThunks.Add((call, name, tuple, present, closure));
        var result = spawn.Call.Type is { Kind: TypeKind.Void or TypeKind.Never } ? null : spawn.Call.Type;
        var task = RawCall("ptr", "chi_task_spawn", "ptr " + Global(name), "ptr " + block, "i64 " + (result is null ? "0" : Size(result)), "ptr " + (result is null ? "null" : ReleaseHelper(result)));
        return Own(task, spawn.Type);
    }
    private bool EmitPendingTasks()
    {
        if (emittedSpawns >= spawnThunks.Count) { return false; }
        while (emittedSpawns < spawnThunks.Count)
        {
            var (call, name, tuple, present, closure) = spawnThunks[emittedSpawns++];
            current = new(null, new(name, "void", "ptr %task"), "null");
            var slot = F.Slot("ptr");
            var values = new List<string>();
            if (tuple is not null)
            {
                var block = RawCall("ptr", "chi_task_arguments", "ptr %task");
                var data = F.Value($"load {T(tuple)}, ptr {RawCall("ptr", "chi_data", "ptr " + block)}");
                for (var index = 0; index < tuple.Elements.Count; index++) { values.Add(F.Value($"extractvalue {T(tuple)} {data}, {index}")); }
            }
            if (call is null)
            {
                // The task keeps its arguments too, so the result needs a reference of its own.
                var type = tuple!.Elements[0];
                RetainRaw(values[0], type);
                F.Emit($"store {T(type)} {values[0]}, ptr {RawCall("ptr", "chi_task_result", "ptr %task")}");
                F.Emit("ret void");
                functions.Add(F.ToString());
                continue;
            }
            var position = 0;
            var dispatches = Dispatches(call);
            string code;
            string environment;
            if (closure)
            {
                var callee = values[position++];
                code = F.Value($"extractvalue {{ ptr, ptr }} {callee}, 0");
                environment = F.Value($"extractvalue {{ ptr, ptr }} {callee}, 1");
            }
            else if (dispatches) { (environment, code) = TableFunction(values[position++], call.Direct!); }
            else { code = Global(call.Direct!.LinkName); environment = "null"; }
            var calleeType = call.Callee.Type;
            var arguments = new List<string> { "ptr " + environment, "ptr " + slot };
            // A table's functions have the box in place of the receiver.
            for (var index = dispatches ? 1 : 0; index < present.Length; index++)
            {
                arguments.Add($"{(dispatches ? ArgumentType(call, index) : T(calleeType.Elements[index]))} {(present[index] ? values[position++] : "zeroinitializer")}");
                arguments.Add("i1 " + (present[index] ? "true" : "false"));
            }
            var instruction = $"call {T(call.Type)} {code}({string.Join(", ", arguments)})";
            var output = call.Type is { Kind: TypeKind.Void or TypeKind.Never } ? null : F.Value(instruction);
            if (output is null) { F.Emit(instruction); }
            var error = F.Value($"load ptr, ptr {slot}");
            var failed = F.Fresh("task.failed"); var done = F.Fresh("task.done");
            F.Branch(F.Value($"icmp ne ptr {error}, null"), failed, done);
            F.Mark(failed);
            RawCall("void", "chi_task_fail", "ptr %task", "ptr " + error);
            F.Emit("ret void");
            F.Mark(done);
            if (output is not null) { F.Emit($"store {T(call.Type)} {output}, ptr {RawCall("ptr", "chi_task_result", "ptr %task")}"); }
            F.Emit("ret void");
            functions.Add(F.ToString());
        }
        return true;
    }
    private Value EmitAwait(BoundAwait awaited)
    {
        var task = EmitExpression(awaited.Task);
        RawCall("void", "chi_task_await", "ptr " + task.Ir);
        var error = RawCall("ptr", "chi_task_error", "ptr " + task.Ir);
        var failed = F.Fresh("await.failed"); var ready = F.Fresh("await.ready");
        F.Branch(F.Value($"icmp ne ptr {error}, null"), failed, ready);
        F.Mark(failed);
        LeavesErrorHere();
        F.Emit($"store ptr {error}, ptr {current.Error}");
        ErrorFrame(error, awaited.Span, false);
        PropagateError();
        F.Mark(ready);
        Value result = awaited.Type is { Kind: TypeKind.Void or TypeKind.Never } ? new("zeroinitializer", awaited.Type) :
            Read(new(RawCall("ptr", "chi_task_result", "ptr " + task.Ir), awaited.Type));
        Release(task);
        return result;
    }

    // Each statement that touches a protected variable runs as one step (17.6).
    private void Protected(IEnumerable<BoundExpression> expressions, Action body)
    {
        if (unit.Concurrent && Binder.UsesProtected(expressions.SelectMany(Binder.Nodes))) { Locked(body); }
        else { body(); }
    }
    private void Locked(Action body)
    {
        if (!unit.Concurrent) { body(); return; }
        RawCall("void", "chi_global_lock");
        current.Finalizers.Add(new(UnlockBlock, current.Handlers.Count, current.Scopes.Count - 1));
        body();
        current.Finalizers.RemoveAt(current.Finalizers.Count - 1);
        if (!F.Dead) { RawCall("void", "chi_global_unlock"); }
    }
}
