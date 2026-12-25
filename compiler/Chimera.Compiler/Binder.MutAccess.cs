namespace Chimera.Compiler;

public sealed partial class Binder
{
    // A top-level variable, or a field of one, that a function changes by its name, and the function
    // that does it: the one asked about, or one it calls.
    private sealed record NamedChange(PlacePath Place, FunctionSymbol By);

    // A list element that a function reaches through its `mut` parameter and passes on as `mut` to
    // `Target`, by the steps from the parameter to the element.
    private sealed record PassedElement(int[] Steps, FunctionSymbol Target);

    // A list is held while one of its elements is a call's `mut` argument, so a function that also
    // changes the list by name would change a copy, and one of the two changes would be lost (10.2).
    // Calls where that's visible are refused here: the variable is top-level, and the function
    // called, or one it's known to call, changes it. At the others, where an object or a stored
    // function hides it, the program checks after the call (NativeEmitter.HeldPlaces.cs).
    private void CheckMutAccess()
    {
        var bodies = Functions.Where(callable => callable.Body is not null)
            .Select(callable => (Callable: callable, Calls: Calls(callable.Body!).Concat(callable.Defaults.OfType<BoundExpression>().SelectMany(Calls)).ToArray())).ToArray();
        // Only a program that passes some list element of a top-level variable or a parameter can have one.
        if (!bodies.Any(body => body.Calls.Any(call => MutArguments(call).Any(argument => argument.Path is { } path && Shared(path.Root))))) { return; }
        var changes = FindNamedChanges(bodies);
        var passed = FindPassedElements(bodies);
        foreach (var (callable, calls) in bodies)
        {
            foreach (var call in calls)
            {
                if (KnownTarget(call) is not { } target) { continue; }
                foreach (var (index, argument, path) in MutArguments(call))
                {
                    if (path is not { Root.Global: true }) { continue; }
                    if (path.Steps.Contains(-1))
                    {
                        var change = Reached(call, target).SelectMany(ChangesOf).FirstOrDefault(change => change.Place.Overlaps(path));
                        if (change is not null) { throw Lost(callable, call, argument, $"`{target.DisplayName}` is given an element of `{ListName(path)}` as `mut`, but {Changes(change, target)}"); }
                        continue;
                    }
                    foreach (var element in passed.GetValueOrDefault(target.Parameters[index])?.Values ?? Enumerable.Empty<PassedElement>())
                    {
                        var inside = path with { Steps = [.. path.Steps, .. element.Steps] };
                        if (ChangesOf(element.Target).FirstOrDefault(change => change.Place.Overlaps(inside)) is not { } change) { continue; }
                        throw Lost(callable, call, argument, $"`{target.DisplayName}` passes an element of `{ListName(inside)}` on to `{element.Target.DisplayName}` as `mut`, but {Changes(change, element.Target)}");
                    }
                }
            }
        }

        IEnumerable<NamedChange> ChangesOf(FunctionSymbol callable) => changes.GetValueOrDefault(callable)?.Values ?? Enumerable.Empty<NamedChange>();
        static string Changes(NamedChange change, FunctionSymbol target) => change.By == target
            ? $"it also changes `{ListName(change.Place)}` by name"
            : $"it runs `{change.By.DisplayName}`, which changes `{ListName(change.Place)}` by name";
        static CompilationException Lost(FunctionSymbol owner, BoundCall call, BoundExpression argument, string message) =>
            new(new("CHI0022", argument.Span.Length > 0 ? argument.Span : call.Span, message + ", and one of the changes could be lost",
                "change the list only through the `mut` argument, or pass the whole list and an index instead of the element"), owner.Module.Syntax.Source);
    }
    // Whether more than one function can reach the variable's value: a top-level variable, or a
    // `mut` parameter, which may be one.
    private static bool Shared(VariableSymbol variable) => variable.Global || variable.IsThis || variable is { Parameter: true, Mutable: true };

    private static bool ChangesReceiver(string builtin) =>
        builtin.Split('.')[^1] is "push" or "append" or "pop" or "insert" or "removeAt" or "clear" or "add" or "remove";

    private static IEnumerable<(int Index, BoundExpression Argument, PlacePath? Path)> MutArguments(BoundCall call)
    {
        var mutable = call.Callee.Type.MutableParameters;
        for (var index = 0; index < Math.Min(mutable.Count, call.Arguments.Count); index++)
        {
            if (mutable[index] && call.Arguments[index] is { } argument) { yield return (index, argument, PathOf(argument)); }
        }
    }
    private FunctionSymbol? KnownTarget(BoundCall call) =>
        !call.Dispatch && (call.Direct ?? LocalFunction(call.Callee)) is { Body: not null } target ? target : null;

    // The functions a call is known to run: its target, and those passed to it, which it may call.
    private IEnumerable<FunctionSymbol> Reached(BoundCall call, FunctionSymbol? target)
    {
        if (target is not null) { yield return target; }
        foreach (var function in call.Arguments.OfType<BoundExpression>().Select(KnownFunction).OfType<FunctionSymbol>()) { yield return function; }
    }
    private FunctionSymbol? KnownFunction(BoundExpression value) => value switch
    {
        BoundFunction { Function: { Body: not null } callable } => callable,
        BoundVariable when LocalFunction(value) is { } local => local,
        BoundConversion conversion => KnownFunction(conversion.Value),
        _ => null
    };

    private Dictionary<FunctionSymbol, Dictionary<string, NamedChange>> FindNamedChanges(IReadOnlyList<(FunctionSymbol Callable, BoundCall[] Calls)> bodies)
    {
        var changes = bodies.ToDictionary(body => body.Callable, _ => new Dictionary<string, NamedChange>(StringComparer.Ordinal));
        var callers = new Dictionary<FunctionSymbol, HashSet<FunctionSymbol>>();
        foreach (var (callable, calls) in bodies)
        {
            void Changed(BoundExpression place)
            {
                if (PathOf(place) is { Root: { Global: true } } path) { changes[callable].TryAdd(Key(path), new(path, callable)); }
            }
            foreach (var assignment in Statements(callable.Body!).OfType<BoundAssignment>()) { Changed(assignment.Place); }
            foreach (var node in StatementNodes(callable.Body!))
            {
                if (node is BoundBuiltin builtin)
                {
                    if (builtin.Receiver is { } receiver && ChangesReceiver(builtin.Name)) { Changed(receiver); }
                    foreach (var callback in builtin.Arguments.Select(KnownFunction).OfType<FunctionSymbol>()) { Calls(callback); }
                }
            }
            foreach (var call in calls)
            {
                foreach (var (_, argument, _) in MutArguments(call)) { Changed(argument); }
                foreach (var reached in Reached(call, KnownTarget(call))) { Calls(reached); }
            }
            void Calls(FunctionSymbol target)
            {
                if (!callers.TryGetValue(target, out var list)) { callers.Add(target, list = []); }
                list.Add(callable);
            }
        }
        // What a function changes, those that call it change too.
        var pending = new Queue<FunctionSymbol>(changes.Where(item => item.Value.Count > 0).Select(item => item.Key));
        while (pending.TryDequeue(out var target))
        {
            foreach (var caller in callers.GetValueOrDefault(target) ?? [])
            {
                var added = false;
                foreach (var (key, change) in changes[target].ToArray()) { added |= changes[caller].TryAdd(key, change); }
                if (added) { pending.Enqueue(caller); }
            }
        }
        return changes;
    }
    private Dictionary<VariableSymbol, Dictionary<(string Steps, FunctionSymbol Target), PassedElement>> FindPassedElements(IReadOnlyList<(FunctionSymbol Callable, BoundCall[] Calls)> bodies)
    {
        var passed = new Dictionary<VariableSymbol, Dictionary<(string Steps, FunctionSymbol Target), PassedElement>>(ReferenceEqualityComparer.Instance);
        // Calls that pass a `mut` parameter, or a field of it, whole: what those functions do with
        // its elements, this one does with its own parameter's.
        var whole = new List<(VariableSymbol Parameter, int[] Steps, VariableSymbol Target)>();
        foreach (var (_, calls) in bodies)
        {
            foreach (var call in calls)
            {
                if (KnownTarget(call) is not { } target) { continue; }
                foreach (var (index, _, path) in MutArguments(call))
                {
                    if (path is null || path.Root.Global || !Shared(path.Root)) { continue; }
                    if (!path.Steps.Contains(-1)) { whole.Add((path.Root, path.Steps, target.Parameters[index])); continue; }
                    foreach (var reached in Reached(call, target)) { Add(path.Root, new(path.Steps, reached)); }
                }
            }
        }
        bool changed;
        do
        {
            changed = false;
            foreach (var (parameter, steps, target) in whole)
            {
                foreach (var element in passed.GetValueOrDefault(target)?.Values.ToArray() ?? []) { changed |= Add(parameter, element with { Steps = [.. steps, .. element.Steps] }); }
            }
        } while (changed);
        return passed;

        bool Add(VariableSymbol parameter, PassedElement element)
        {
            if (!passed.TryGetValue(parameter, out var elements)) { passed.Add(parameter, elements = []); }
            return elements.TryAdd((string.Join('.', element.Steps), element.Target), element);
        }
    }
    // The place as it's written, up to the first list or map whose element it is: `state.enemies`.
    private static string ListName(PlacePath path)
    {
        var name = path.Root.Name;
        var type = path.Root.Type;
        foreach (var step in path.Steps.TakeWhile(step => step >= 0))
        {
            while (type.Kind == TypeKind.Optional) { type = type.Element!; }
            var field = type.Kind == TypeKind.Tuple ? (Name: type.Labels[step] ?? step.ToString(System.Globalization.CultureInfo.InvariantCulture), Type: type.Elements[step]) : (type.Fields[step].Name, type.Fields[step].Type);
            name += "." + field.Name;
            type = field.Type;
        }
        return name;
    }
    // Steps after an element add nothing: any element of a list counts as every other.
    private static string Key(PlacePath path) => GlobalKey(path.Root) + string.Concat(path.Steps.TakeWhile(step => step >= 0).Select(step => "." + step)) + (path.Steps.Contains(-1) ? ".-" : "");
    private static string GlobalKey(VariableSymbol variable) => variable.Module!.Syntax.Key + ":" + variable.Name;
}
