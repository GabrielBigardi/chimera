namespace Chimera.Compiler;

// Checks for tasks and protected top-level variables (17.3 to 17.6).
public sealed partial class Binder
{
    private static readonly HashSet<string> WaitingIntrinsics = new(StringComparer.Ordinal)
    {
        "chi_time_sleep", "chi_fs_read", "chi_fs_write", "chi_fs_append", "chi_fs_delete", "chi_fs_exists", "chi_io_read_line",
        "chi_file_open", "chi_file_read_line", "chi_file_write", "chi_fs_list", "chi_fs_create_directory", "chi_fs_delete_directory",
        "chi_fs_rename", "chi_fs_copy", "chi_process_run", "chi_http_request", "chi_fs_read_bytes", "chi_fs_write_bytes", "chi_fs_append_bytes",
        "chi_net_connect", "chi_net_listen", "chi_net_accept", "chi_net_read", "chi_net_read_line", "chi_net_write", "chi_net_udp", "chi_net_send_to", "chi_net_receive_from", "chi_net_connect_tls",
        "chi_child_write", "chi_child_read", "chi_child_read_line", "chi_child_wait"
    };
    private HashSet<FunctionSymbol> waiting = [];

    private void CheckConcurrency()
    {
        ComputeWaiting();
        foreach (var callable in Functions.Where(callable => callable.Body is not null && !callable.Module.Syntax.Standard).ToArray())
        {
            module = callable.Module;
            var reads = new Dictionary<VariableSymbol, int>(ReferenceEqualityComparer.Instance);
            var warned = new HashSet<VariableSymbol>(ReferenceEqualityComparer.Instance);
            ScanProtected(callable.Body!, reads, warned, false);
        }
    }

    private void ComputeWaiting()
    {
        waiting = Functions.Where(callable => callable.Intrinsic is not null && WaitingIntrinsics.Contains(callable.Intrinsic)).ToHashSet();
        bool changed;
        do
        {
            changed = false;
            foreach (var callable in Functions.Where(callable => callable.Body is not null && !waiting.Contains(callable)).ToArray())
            {
                if (Calls(callable.Body!).Any(call => call.Direct is { } target && waiting.Contains(target)) || Awaits(callable.Body!))
                { waiting.Add(callable); changed = true; }
            }
        } while (changed);
    }

    private void ScanProtected(BoundStatement statement, Dictionary<VariableSymbol, int> reads, HashSet<VariableSymbol> warned, bool locked)
    {
        switch (statement)
        {
            // One step, as nothing gives the lock back before the last place is assigned. If a place awaits,
            // the value and each place are steps of their own (NativeEmitter.EmitTupleAssignment).
            case BoundBlock assignment when IsTupleAssignment(assignment) && !assignment.Statements.Skip(1).Any(Awaits):
                RecordStep([.. assignment.Statements.Select(part => part is BoundAssignment place ? (place.Value, place, place.Span)
                    : (((BoundVariableStatement)part).Initializer, (BoundAssignment?)null, part.Span))], reads, warned, locked);
                return;
            case BoundBlock block: foreach (var child in block.Statements) { ScanProtected(child, reads, warned, locked); } return;
            case BoundLock guarded:
                foreach (var call in Calls(guarded.Body).Where(call => call.Direct is { } target && waiting.Contains(target)))
                {
                    Warn(module.Syntax.Source, "CHI0303", call.Span, $"`{call.Direct!.Name}` can wait while this `lock` is held, which stalls every task that needs it",
                        "move the call that waits outside the `lock` block");
                }
                ScanProtected(guarded.Body, [], warned, true);
                return;
            case BoundIf conditional:
                Record(conditional.Condition, null, reads, warned, locked, conditional.Span);
                ScanProtected(conditional.Then, reads, warned, locked);
                if (conditional.Else is not null) { ScanProtected(conditional.Else, reads, warned, locked); }
                return;
            case BoundWhile loop:
                Record(loop.Condition, null, reads, warned, locked, loop.Span);
                ScanProtected(loop.Body, reads, warned, locked);
                return;
            case BoundFor loop:
                Record(loop.Collection, null, reads, warned, locked, loop.Span);
                ScanProtected(loop.Body, reads, warned, locked);
                return;
            case BoundTry guarded:
                ScanProtected(guarded.Body, reads, warned, locked);
                foreach (var handler in guarded.Catches) { ScanProtected(handler.Body, reads, warned, locked); }
                if (guarded.Finally is not null) { ScanProtected(guarded.Finally, reads, warned, locked); }
                return;
            case BoundSwitchStatement switched:
                Record(switched.Subject, null, reads, warned, locked, switched.Span);
                foreach (var arm in switched.Arms)
                {
                    if (arm.Guard is not null) { Record(arm.Guard, null, reads, warned, locked, arm.Guard.Span); }
                    if (arm.Body is not null) { ScanProtected(arm.Body, reads, warned, locked); }
                }
                return;
            case BoundAssignment assignment:
                Record(assignment.Value, assignment, reads, warned, locked, assignment.Span);
                return;
            case BoundVariableStatement variable: Record(variable.Initializer, null, reads, warned, locked, variable.Span); return;
            case BoundDestructure destructure: Record(destructure.Initializer, null, reads, warned, locked, destructure.Span); return;
            case BoundExpressionStatement expression: Record(expression.Expression, null, reads, warned, locked, expression.Span); return;
            case BoundReturn returned when returned.Value is not null: Record(returned.Value, null, reads, warned, locked, returned.Span); return;
        }
    }

    private void Record(BoundExpression expression, BoundAssignment? assignment, Dictionary<VariableSymbol, int> reads, HashSet<VariableSymbol> warned, bool locked, SourceSpan span) =>
        RecordStep([(expression, assignment, span)], reads, warned, locked);

    // Notes what one step reads and changes, which no other task can come between (17.6). Each part is an
    // expression, with the assignment it's the value of, if any.
    private void RecordStep(IReadOnlyList<(BoundExpression Expression, BoundAssignment? Assignment, SourceSpan Span)> parts, Dictionary<VariableSymbol, int> reads, HashSet<VariableSymbol> warned, bool locked)
    {
        var checkedOn = new Dictionary<VariableSymbol, int>(ReferenceEqualityComparer.Instance);
        var changed = new HashSet<VariableSymbol>(ReferenceEqualityComparer.Instance);
        // Whatever uses a protected variable first takes the lock, except that all of a tuple assignment's places
        // are assigned under it if any of them needs it (NativeEmitter.EmitTupleAssignment).
        var uses = parts.Select(part => UsesProtected(PartNodes(part.Expression, part.Assignment))).ToArray();
        for (var index = 0; index < parts.Count; index++)
        {
            var (expression, assignment, span) = parts[index];
            var (read, written) = CheckPart(expression, assignment, reads, warned, uses[0] || index > 0 && uses.Contains(true), locked, span);
            foreach (var variable in read) { checkedOn.TryAdd(variable, module.Syntax.Source.GetLine(span).Line); }
            changed.UnionWith(written);
        }
        foreach (var (variable, line) in checkedOn)
        {
            if (!changed.Contains(variable)) { reads.TryAdd(variable, line); }
        }
    }

    // An assignment finds its place as part of the step, too.
    private static IEnumerable<BoundExpression> PartNodes(BoundExpression expression, BoundAssignment? assignment) => assignment is null ? Nodes(expression) : StatementNodes(assignment);

    // Checks part of a step, given what the steps before it read, and returns the protected variables it uses.
    // `holds` is whether the step has the lock by then, and `locked` whether a `lock` block around it does.
    private (HashSet<VariableSymbol> Read, HashSet<VariableSymbol> Written) CheckPart(BoundExpression expression, BoundAssignment? assignment, Dictionary<VariableSymbol, int> reads,
        HashSet<VariableSymbol> warned, bool holds, bool locked, SourceSpan span)
    {
        var read = new HashSet<VariableSymbol>(ReferenceEqualityComparer.Instance);
        var written = new HashSet<VariableSymbol>(ReferenceEqualityComparer.Instance);
        CollectProtected(expression, read, written);
        VariableSymbol? target = null;
        if (assignment is not null)
        {
            target = RootVariable(assignment.Place);
            if (target is { Global: true, Mutable: true })
            {
                written.Add(target);
                if (assignment.Operator != "=") { read.Add(target); }
            }
            CollectProtected(assignment.Place, read, written, skipRoot: true);
        }
        var nodes = PartNodes(expression, assignment);
        if (holds && nodes.Any(node => node is BoundAwait))
        {
            throw Error(span, "this statement waits for a task while it uses a protected variable", "move the `await` into its own statement", "CHI0019");
        }
        if (holds && !locked)
        {
            foreach (var call in nodes.OfType<BoundCall>().Where(call => call.Direct is { } callee && waiting.Contains(callee)))
            {
                Warn(module.Syntax.Source, "CHI0303", call.Span, $"`{call.Direct!.Name}` can wait while this statement holds the lock of a protected variable",
                    "split the statement so the waiting call runs on its own line");
            }
        }
        if (locked) { return (read, written); }
        foreach (var variable in written)
        {
            if (reads.TryGetValue(variable, out var line) && warned.Add(variable))
            {
                var place = assignment?.Place.Span ?? span;
                var changed = module.Syntax.Source.GetLine(place).Line;
                Warn(module.Syntax.Source, "CHI0304", new(place.Start, variable.Name.Length),
                    $"`{variable.Name}` is checked on line {line} and changed on line {changed}, and another task could change it in between",
                    $"put both inside `lock ({variable.Name})`");
            }
        }
        return (read, written);
    }

    private static void CollectProtected(BoundExpression expression, HashSet<VariableSymbol> read, HashSet<VariableSymbol> written, bool skipRoot = false)
    {
        foreach (var node in Nodes(expression))
        {
            if (node is BoundVariable { Variable: { Global: true, Mutable: true } variable } && !(skipRoot && ReferenceEquals(node, RootNode(expression)))) { read.Add(variable); }
            if (node is BoundBuiltin { Receiver: { } receiver } builtin && builtin.Name.Split('.')[^1] is "push" or "append" or "pop" or "insert" or "removeAt" or "clear" or "add" or "remove" &&
                RootVariable(receiver) is { Global: true, Mutable: true } changed)
            { written.Add(changed); }
            if (node is BoundCall call)
            {
                for (var index = 0; index < call.Arguments.Count; index++)
                {
                    if (call.Callee.Type.MutableParameters.Count > index && call.Callee.Type.MutableParameters[index] && call.Arguments[index] is { } argument &&
                        RootVariable(argument) is { Global: true, Mutable: true } passed)
                    { written.Add(passed); }
                }
            }
        }
    }
    private static BoundExpression RootNode(BoundExpression place) => place switch
    {
        BoundField field => RootNode(field.Receiver), BoundIndex index => RootNode(index.Receiver), BoundMapEntry entry => RootNode(entry.Receiver),
        BoundUnwrap unwrap => RootNode(unwrap.Value), _ => place
    };

    // `(a, b) = value`, which runs as a block that keeps the tuple in a hidden variable (6.10).
    internal static bool IsTupleAssignment(BoundBlock block) => block is { Locals: [{ Name: "(tuple)" }], Statements: [BoundVariableStatement, ..] };
    // Whether a step with these nodes takes the global lock, in a program with tasks.
    internal static bool UsesProtected(IEnumerable<BoundExpression> nodes) => nodes.Any(node => node is BoundVariable { Variable: { Global: true, Mutable: true } });
    private static bool Awaits(BoundStatement statement) => StatementNodes(statement).Any(node => node is BoundAwait);
    private static IEnumerable<BoundCall> Calls(BoundStatement statement) => StatementNodes(statement).OfType<BoundCall>();
    private static IEnumerable<BoundCall> Calls(BoundExpression expression) => Nodes(expression).OfType<BoundCall>();

    // Every expression node in a statement, without entering nested functions.
    internal static IEnumerable<BoundExpression> StatementNodes(BoundStatement statement)
    {
        switch (statement)
        {
            case BoundBlock block: foreach (var node in block.Statements.SelectMany(StatementNodes)) { yield return node; } break;
            case BoundVariableStatement variable: foreach (var node in Nodes(variable.Initializer)) { yield return node; } break;
            case BoundDestructure destructure: foreach (var node in Nodes(destructure.Initializer)) { yield return node; } break;
            case BoundExpressionStatement expression: foreach (var node in Nodes(expression.Expression)) { yield return node; } break;
            case BoundAssignment assignment: foreach (var node in Nodes(assignment.Place).Concat(Nodes(assignment.Value))) { yield return node; } break;
            case BoundReturn { Value: { } value }: foreach (var node in Nodes(value)) { yield return node; } break;
            case BoundIf conditional:
                foreach (var node in Nodes(conditional.Condition).Concat(StatementNodes(conditional.Then))) { yield return node; }
                if (conditional.Else is not null) { foreach (var node in StatementNodes(conditional.Else)) { yield return node; } }
                break;
            case BoundWhile loop: foreach (var node in Nodes(loop.Condition).Concat(StatementNodes(loop.Body))) { yield return node; } break;
            case BoundFor loop: foreach (var node in Nodes(loop.Collection).Concat(StatementNodes(loop.Body))) { yield return node; } break;
            case BoundTry guarded:
                foreach (var node in StatementNodes(guarded.Body)) { yield return node; }
                foreach (var node in guarded.Catches.SelectMany(handler => StatementNodes(handler.Body))) { yield return node; }
                if (guarded.Finally is not null) { foreach (var node in StatementNodes(guarded.Finally)) { yield return node; } }
                break;
            case BoundSwitchStatement switched:
                foreach (var node in Nodes(switched.Subject)) { yield return node; }
                foreach (var arm in switched.Arms)
                {
                    if (arm.Guard is not null) { foreach (var node in Nodes(arm.Guard)) { yield return node; } }
                    if (arm.Body is not null) { foreach (var node in StatementNodes(arm.Body)) { yield return node; } }
                }
                break;
            case BoundLock locked: foreach (var node in StatementNodes(locked.Body)) { yield return node; } break;
        }
    }
    internal static IEnumerable<BoundExpression> Nodes(BoundExpression expression)
    {
        yield return expression;
        IEnumerable<BoundExpression?> children = expression switch
        {
            BoundConversion conversion => [conversion.Value],
            BoundUnary unary => [unary.Operand],
            BoundBinary binary => [binary.Left, binary.Right],
            BoundConditional conditional => [conditional.Condition, conditional.Then, conditional.Else],
            BoundField field => [field.Receiver],
            BoundIndex index => [index.Receiver, index.Index],
            BoundMapEntry entry => [entry.Receiver, entry.Key],
            BoundUnwrap unwrap => [unwrap.Value],
            BoundOptionalAccess access => [access.Receiver, access.Access],
            BoundCall call => call.Arguments.Prepend(call.Callee),
            BoundBuiltin builtin => builtin.Arguments.Cast<BoundExpression?>().Prepend(builtin.Receiver),
            BoundInterpolation interpolation => interpolation.Parts,
            BoundAggregate aggregate => aggregate.Values,
            BoundEnum enumeration => enumeration.Values,
            BoundThrow thrown => [thrown.Value],
            BoundSwitch switched => switched.Arms.SelectMany(arm => new[] { arm.Guard, arm.Value }).Prepend(switched.Subject),
            BoundNew created => created.Values,
            BoundIs test => [test.Value],
            BoundWith with => [with.Value, .. with.Changes.Select(change => change.Value)],
            BoundSpawn spawned => [spawned.Call],
            BoundAwait awaited => [awaited.Task],
            _ => []
        };
        foreach (var child in children)
        {
            if (child is null) { continue; }
            foreach (var node in Nodes(child)) { yield return node; }
        }
    }
}
