namespace Chimera.Compiler;

// Tasks that a function was given. What they throw is up to the function that spawned them, so it
// comes out of the call that was given them, as it does for functions passed to be called (16.9, 17.5).
// And tasks that it spawns: what they throw comes out where they're awaited, or once the function ends.
public sealed partial class Binder
{
    // The function whose code is being looked at: what the calls it spawns throw, its parameters whose
    // errors come out of those calls, and its parameters that hold tasks. A task never leaves the function
    // that spawned it except as an argument (17.3), so every task in the function was spawned there or
    // came in through a parameter.
    private HashSet<TypeSymbol> spawnErrors = [];
    private HashSet<VariableSymbol> spawnParameters = [];
    private VariableSymbol[] taskParameters = [];
    private readonly Dictionary<TypeSymbol, bool> holdingTasks = new(ReferenceEqualityComparer.Instance);

    private void LookAt(FunctionSymbol? callable)
    {
        spawnErrors = [];
        spawnParameters = [];
        taskParameters = callable?.Parameters.Where(parameter => HoldsTask(parameter.Type)).ToArray() ?? [];
        if (callable?.Body is null) { return; }
        var errors = new HashSet<TypeSymbol>();
        var parameters = new HashSet<VariableSymbol>();
        // A default is worked out by the function itself, so the tasks it spawns are the function's too.
        foreach (var call in SpawnedCalls(StatementNodes(callable.Body).Concat(callable.Defaults.OfType<BoundExpression>().SelectMany(Nodes)))) { CallErrors(call, errors, parameters); }
        (spawnErrors, spawnParameters) = (errors, parameters);
    }

    // The spawned calls whose tasks are kept, or dropped. With `await spawn f()` nothing else can happen
    // to the task, so it's a call like any other.
    private static IEnumerable<BoundCall> SpawnedCalls(IEnumerable<BoundExpression> nodes)
    {
        BoundExpression? before = null;
        foreach (var node in nodes)
        {
            // What an `await` waits for comes right after it.
            if (node is BoundSpawn { Call: BoundCall call } && before is not BoundAwait) { yield return call; }
            before = node;
        }
    }

    private bool HoldsTask(TypeSymbol type)
    {
        if (!holdingTasks.TryGetValue(type, out var holds)) { holdingTasks.Add(type, holds = ContainsTask(type, [])); }
        return holds;
    }

    // What awaiting any of the function's tasks can throw.
    private void TaskErrors(HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        errors.UnionWith(spawnErrors);
        parameters.UnionWith(taskParameters);
    }

    // Whether a call of a function value can await a task that the call gives it.
    private bool AwaitsGivenTask(BoundExpression value)
    {
        if ((value is BoundFunction { Function: var named } ? named : LocalFunction(value)) is not { } callable)
        { return FunctionType(value.Type)?.Elements.Any(HoldsTask) == true; }
        consulted.Add(callable);
        return callable.ErrorParameters.Any(parameter => callable.Parameters.Contains(parameter) && HoldsTask(parameter.Type));
    }

    // A field's default is bound on its own, but the function that makes the value works it out, so the tasks
    // that it spawns are the function's.
    private void KeepSpawned(BoundExpression value)
    {
        if (function is not null && Nodes(value).Any(node => node is BoundSpawn)) { function.Spawns = true; }
    }

    // Whether values of the type can be used after the function that made them is done, even if it doesn't
    // return them: an object by all who refer to it, and an error by whoever catches it.
    private static bool OutlivesFunctions(TypeSymbol type) => type.Kind == TypeKind.Class || type.IsError;

    // The fields that a class or an error is declared with can't hold tasks (17.3).
    private void CheckTaskFields(TypeSymbol type)
    {
        if (!OutlivesFunctions(type)) { return; }
        foreach (var field in type.Fields.Concat(type.Cases.SelectMany(item => item.Fields)))
        { RequireLocalTask(field.Type, field.Syntax!.Span, type.Kind == TypeKind.Class ? "stored in a class" : "stored in an error"); }
    }

    // Nor can those that hold one because of a type argument, as in `Node<Task<int>>`.
    private void CheckTaskKeeper(TypeSymbol type, SourceSpan span)
    {
        if (TaskKeeper(type, []) is { } keeper)
        { throw TaskOutlives(span, $"stored in `{Display(keeper)}`, which is {(keeper.Kind == TypeKind.Class ? "a class" : "an error")}"); }
    }

    // The class or error with a field for a task that a value of the type can have in it, if any. Fields
    // are only looked at in types with type arguments, since CheckTaskFields has seen the others.
    private TypeSymbol? TaskKeeper(TypeSymbol type, HashSet<TypeSymbol> visited)
    {
        if (!visited.Add(type)) { return null; }
        var fields = type.Definition is null ? [] : type.Fields.Concat(type.Cases.SelectMany(item => item.Fields)).Select(field => field.Type).ToArray();
        if (OutlivesFunctions(type) && fields.Any(HoldsTask)) { return type; }
        IEnumerable<TypeSymbol?> parts = [type.Element, type.Result, .. type.Elements, .. fields];
        foreach (var part in parts)
        {
            if (part is not null && TaskKeeper(part, visited) is { } keeper) { return keeper; }
        }
        return null;
    }

    // That no task leaves the function that spawned it except as an argument (17.3). What functions throw is
    // worked out from that, so this comes first.
    private void CheckTasks()
    {
        foreach (var callable in Functions.Where(callable => callable.Body is not null && !callable.Module.Syntax.Standard))
        {
            module = callable.Module;
            CheckReturnedTasks(callable);
            CheckTaskPlaces(callable);
            CheckLentTasks(callable);
        }
    }

    // A lambda can return a task that it was given, as in `tasks.filter(...)`. One that it spawned is always done by
    // then, since the lambda waits for it, so `names.map(name => spawn load(name))` would run the calls one by one.
    private void CheckReturnedTasks(FunctionSymbol callable)
    {
        if (callable.Test is not null || !HoldsTask(callable.ReturnType)) { return; }
        if (callable.Lambda is null) { throw TaskOutlives(callable.Span, "returned"); }
        if (!callable.Spawns) { return; }
        foreach (var returned in Statements(callable.Body!).OfType<BoundReturn>())
        {
            if (returned.Value is { } value && HoldsSpawned(value))
            {
                throw Error(value.Span, "a lambda can't return a task that it spawned, because it waits for the task first, so the calls would run one after another",
                    "spawn the calls in a loop, as in `for (item in items) { tasks.push(spawn work(item)) }`, or `await` the task in the lambda", "CHI0018");
            }
        }
    }

    // Lambdas, objects, errors and interface values that would take a task out of a function. In a copy of
    // a generic function, types that said nothing of a task can hold one.
    private void CheckTaskPlaces(FunctionSymbol callable)
    {
        foreach (var (original, _) in callable.Captures)
        {
            if (HoldsTask(original.Type))
            { throw Error(callable.Span, $"a lambda can't capture task `{original.Name}`, because the task could outlive the function that started it", "await the task first, and capture its result", "CHI0018"); }
        }
        foreach (var node in StatementNodes(callable.Body!).Concat(callable.Defaults.OfType<BoundExpression>().SelectMany(Nodes)))
        {
            CheckTaskKeeper(node.Type, node.Span);
            // An interface value can be returned or kept, and nothing in its type says that it holds a task.
            if (node is BoundConversion conversion && HoldsTask(conversion.Value.Type) &&
                (conversion.Target.Kind == TypeKind.Optional ? conversion.Target.Element! : conversion.Target) is { Kind: TypeKind.Interface } contract)
            {
                throw Error(node.Span, $"a `{Display(conversion.Value.Type)}` {(conversion.Value.Type.Kind == TypeKind.Task ? "is" : "can hold")} a task, so it can't be used as a `{Display(contract)}`, which could outlive the function that started the task",
                    "use it as it is, and call only members that its own type has, or `await` the task first", "CHI0018");
            }
        }
    }

    private void CheckTasksInCopies()
    {
        foreach (var callable in Functions.Where(callable => callable.Body is not null && IsCopy(callable)))
        {
            module = callable.Module;
            CheckTaskPlaces(callable);
        }
        static bool IsCopy(FunctionSymbol callable) => callable.TypeArguments.Count > 0 || callable.Parent is { } parent && IsCopy(parent);
    }

    // A task that a function spawned can't go into a `mut` parameter, whose value the caller still has
    // when the function is done (17.3). Tasks that the function was given can.
    private void CheckLentTasks(FunctionSymbol callable)
    {
        if (!callable.Spawns) { return; }
        foreach (var assignment in Statements(callable.Body!).OfType<BoundAssignment>()) { Check(assignment.Place, [assignment.Value], assignment.Span); }
        foreach (var node in StatementNodes(callable.Body!))
        {
            if (node is BoundBuiltin { Receiver: { } receiver } builtin && ChangesReceiver(builtin.Name)) { Check(receiver, builtin.Arguments, builtin.Span); }
            if (node is not BoundCall call) { continue; }
            foreach (var (index, place, _) in MutArguments(call)) { Check(place, call.Arguments.Where((_, other) => other != index), call.Span); }
        }

        void Check(BoundExpression place, IEnumerable<BoundExpression?> values, SourceSpan span)
        {
            if (RootVariable(place) is { Parameter: true, Mutable: true } parameter && HoldsTask(place.Type) && values.Any(value => value is not null && HoldsSpawned(value)))
            { RequireLocalTask(place.Type, span, $"kept in `{parameter.Name}`, which the caller passed"); }
        }
    }

    // Whether a value can hold a task that didn't come from the caller. Local variables count as if they did, but
    // not a task that's awaited on the spot, which leaves only its result.
    private bool HoldsSpawned(BoundExpression value)
    {
        if (!HoldsTask(value.Type)) { return false; }
        BoundExpression? before = null;
        foreach (var node in Nodes(value))
        {
            if (before is not BoundAwait && (node is BoundSpawn || node is BoundVariable { Variable: { Parameter: false } variable } && HoldsTask(variable.Type))) { return true; }
            before = node;
        }
        return false;
    }
}
