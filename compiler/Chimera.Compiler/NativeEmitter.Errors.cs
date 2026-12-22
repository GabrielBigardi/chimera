namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    // Functions that never leave an error for their caller, so a call of one needs no check after it.
    // This is worked out from the code emitted rather than from the errors inferred for users
    // (Binder.Errors.cs), which don't follow every function value: any call whose target isn't
    // known here counts as one that can throw. Only release builds use it: debug builds compile each
    // module on its own, and what a function in one can throw mustn't change the code of another.
    // Null until the first call needs it.
    private HashSet<FunctionSymbol>? neverThrow;

    private bool CanThrow(FunctionSymbol callable) => !(neverThrow ??= FindNeverThrowing()).Contains(callable);

    private HashSet<FunctionSymbol> FindNeverThrowing()
    {
        var result = new HashSet<FunctionSymbol>();
        var callers = new Dictionary<FunctionSymbol, List<FunctionSymbol>>();
        foreach (var callable in unit.Functions)
        {
            // Extern and intrinsic functions get no place to leave an error in.
            if (callable.Body is null) { if (callable.ExternName is not null || callable.Intrinsic is not null) { result.Add(callable); } continue; }
            if (callable.Spawns) { continue; }
            var nodes = Binder.StatementNodes(callable.Body).Concat(callable.Defaults.OfType<BoundExpression>().SelectMany(Binder.Nodes)).ToArray();
            if (nodes.Any(LeavesError)) { continue; }
            result.Add(callable);
            foreach (var target in nodes.OfType<BoundCall>().Select(call => call.Direct!).Distinct())
            {
                if (!callers.TryGetValue(target, out var list)) { callers.Add(target, list = []); }
                list.Add(callable);
            }
        }
        // A function that calls one that can throw can throw too.
        var pending = new Stack<FunctionSymbol>(callers.Keys.Where(target => target.ExternName is null && target.Intrinsic is null && !result.Contains(target)));
        while (pending.TryPop(out var target))
        {
            foreach (var caller in callers.GetValueOrDefault(target) ?? []) { if (result.Remove(caller)) { pending.Push(caller); } }
        }
        return result;
    }
    // Whether the expression itself can leave an error, other than by calling a known function.
    private static bool LeavesError(BoundExpression expression) => expression switch
    {
        BoundThrow or BoundAwait or BoundSpawn => true,
        BoundCall call => call.Direct is null || call.Dispatch,
        BoundBuiltin builtin => builtin.Name == "json.decode" || builtin.Arguments.Any(argument => argument.Type.Kind == TypeKind.Function || argument.Type.Element?.Kind == TypeKind.Function),
        _ => false,
    };
    // Every place that leaves an error calls this. If FindNeverThrowing missed one, callers would go
    // on as if nothing had been thrown, so the compiler stops instead of building such a program.
    private void LeavesErrorHere()
    {
        if (release && current.Symbol is { } symbol && !CanThrow(symbol))
        { throw new InvalidOperationException($"`{symbol.DisplayName}` can throw, but its callers were told it can't"); }
    }
}
