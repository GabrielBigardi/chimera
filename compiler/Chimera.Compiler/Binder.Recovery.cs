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

    // An error that says what a type lacks, which isn't known when the type has an error of its own.
    private CompilationException ErrorAbout(TypeSymbol type, SourceSpan span, string message, string help, string code = "CHI0099") =>
        HasPoison(type) ? Silent() : Error(span, message, help, code);

    // How many statements and declarations have failed, with a report or silently.
    private int failures;

    private void Record(CompilationException error)
    {
        failures++;
        if (error.Silent) { return; }
        foreach (var found in error.Errors)
        {
            if (!errors.Any(known => known.Diagnostic.Span == found.Diagnostic.Span && known.Diagnostic.Message == found.Diagnostic.Message && known.Source.Path == found.Source.Path))
            { errors.Add(found); }
        }
    }

    // What puts the binder back to what it's binding now, after an error somewhere inside it.
    private Action Checkpoint()
    {
        var saved = (scope, module, function, unsafeDepth, lockDepth, Narrowed: new HashSet<(VariableSymbol Root, string Path)>(narrowed), Loops: loops.ToArray());
        return () =>
        {
            (scope, module, function, unsafeDepth, lockDepth) = (saved.scope, saved.module, saved.function, saved.unsafeDepth, saved.lockDepth);
            narrowed = saved.Narrowed;
            loops.Clear();
            loops.AddRange(saved.Loops);
        };
    }

    // Runs `action`; on an error, records it, puts the binder's state back and calls `failed`.
    private bool Recover(Action action, Action? failed = null)
    {
        if (speculation > 0) { action(); return true; }
        var goBack = Checkpoint();
        try
        {
            action();
            return true;
        }
        catch (CompilationException error)
        {
            goBack();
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

    // Functions passed to C as callbacks (19.3). C has no room for captured values or errors.
    private readonly List<(FunctionSymbol Function, SourceSpan Span, ModuleSymbol Module)> callbacks = [];

    internal static FunctionSymbol? CallbackFunction(BoundExpression value) => value switch
    {
        BoundConversion conversion => CallbackFunction(conversion.Value),
        BoundFunction function => function.Function,
        _ => null
    };

    private void RequireCallback(BoundExpression value, SourceSpan span)
    {
        var function = CallbackFunction(value);
        if (function is null)
        { throw Error(span, "a C callback must be a function, written by name or as a lambda", "pass the function itself rather than a variable that holds one"); }
        if (function.Captures.Count > 0)
        {
            throw Error(span, $"a C callback can't capture values, and this one uses \u0060{function.Captures[0].Original.Name}\u0060",
                "pass state through the C function's user-data pointer, or use a top-level variable");
        }
        if (function.Generic || function.HasThis) { throw Error(span, "a C callback must be a plain function", "use a top-level function or a lambda"); }
        callbacks.Add((function, span, module));
    }

    private void CheckCallbacks()
    {
        foreach (var (function, span, owner) in callbacks.Where(callback => callback.Function.Errors.Count > 0))
        {
            module = owner;
            Recover(() => throw Error(span, $"a C callback can't throw, but this one can throw \u0060{Display(function.Errors.First())}\u0060",
                "catch its errors inside the function, since C can't handle them", "CHI0038"));
        }
        ThrowErrors();
    }
}
