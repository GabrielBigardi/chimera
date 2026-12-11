namespace Chimera.Compiler;

// Error recovery (23.5): an error is recorded and checking carries on with the next statement,
// declaration or function, so one run reports every error. A name whose declaration failed is
// poisoned: using it fails silently, so one mistake doesn't produce a cascade of reports.
public sealed partial class Binder
{
    private sealed class PoisonSymbol(string name) : Symbol(name);
    private readonly List<DiagnosticWithSource> errors = [];
    // Above zero while binding is only an attempt that its caller may retry differently.
    private int speculation;

    private static bool Poisoned(Symbol? symbol) => symbol switch
    {
        PoisonSymbol => true,
        VariableSymbol variable => variable.Poisoned,
        FunctionSymbol callable => callable.Poisoned || callable.OwnerType is { } owner && (owner.Poisoned || owner.Root.Poisoned),
        TypeNameSymbol named => named.Type.Poisoned || named.Type.Root.Poisoned,
        _ => false
    };

    private T Unpoisoned<T>(T symbol) where T : Symbol? => Poisoned(symbol) ? throw Silent() : symbol;

    private CompilationException Silent() => new(new("CHI0099", default, "an earlier error", ""), module.Syntax.Source) { Silent = true };

    private void Record(CompilationException error)
    {
        if (error.Silent) { return; }
        foreach (var found in error.Errors)
        {
            if (!errors.Any(known => known.Diagnostic.Span == found.Diagnostic.Span && known.Diagnostic.Message == found.Diagnostic.Message && known.Source.Path == found.Source.Path))
            { errors.Add(found); }
        }
    }

    // Runs `action`; on an error, records it, puts the binder's state back and calls `failed`.
    private bool Recover(Action action, Action? failed = null)
    {
        if (speculation > 0) { action(); return true; }
        var saved = (scope, module, function, unsafeDepth, lockDepth, Narrowed: new HashSet<(VariableSymbol Root, string Path)>(narrowed), Loops: loops.ToArray());
        try
        {
            action();
            return true;
        }
        catch (CompilationException error)
        {
            (scope, module, function, unsafeDepth, lockDepth) = (saved.scope, saved.module, saved.function, saved.unsafeDepth, saved.lockDepth);
            narrowed = saved.Narrowed;
            loops.Clear();
            loops.AddRange(saved.Loops);
            Record(error);
            failed?.Invoke();
            return false;
        }
    }

    // Every error found so far, in source order, as one exception.
    private void ThrowErrors()
    {
        if (errors.Count == 0) { return; }
        var order = new Dictionary<SourceText, int>(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < Modules.Count; index++) { order.TryAdd(Modules[index].Syntax.Source, index); }
        var sorted = errors.OrderBy(error => order.GetValueOrDefault(error.Source, int.MaxValue)).ThenBy(error => error.Diagnostic.Span.Start).ToArray();
        throw new CompilationException(errors[0].Diagnostic, errors[0].Source) { Errors = sorted };
    }

    // The names a failed statement would have declared.
    private void PoisonNames(Statement statement)
    {
        IEnumerable<string> names = statement switch
        {
            VariableStatement variable => [variable.Declaration.Name],
            DestructureStatement destructure => destructure.Names.Select(name => name.Text),
            FunctionStatement local => [local.Declaration.Name],
            _ => []
        };
        foreach (var name in names.Where(name => name != "_")) { scope!.Names[name] = new PoisonSymbol(name); }
    }

    // A top-level variable whose initializer fails is poisoned, and the use that needed it fails silently.
    private void EnsureGlobal(VariableSymbol variable)
    {
        if (variable.Poisoned) { throw Silent(); }
        if (variable.Constant is not null) { return; }
        var previous = (module, scope, function);
        try { EnsureGlobalValue(variable); }
        catch (CompilationException error) when (speculation == 0)
        {
            (module, scope, function) = previous;
            initializing.Remove(variable);
            variable.Poisoned = true;
            Record(error);
            throw Silent();
        }
    }
}
