namespace Chimera.Compiler;

// What functions and interface values take into tasks and top-level variables (17.4). Their types don't say
// what's in them, so each one that gets there is followed back to where it was made: a function to what it
// captures, an interface value to the type it was made from. A parameter leads on to the function's callers.
// This looks at finished copies of generic functions, where every type and nearly every call is known.
public sealed partial class Binder
{
    // Something that a variable or a task is given: a value, or what a call does to a `mut` argument.
    private sealed record Given(FunctionSymbol Owner, BoundExpression Value, BoundCall? Changer = null, int Index = 0);

    // A call whose result is being followed into the function it calls, so its parameters are what this call gave.
    private sealed class Frame(FunctionSymbol function, IReadOnlyList<BoundExpression?>? arguments, FunctionSymbol owner, SourceSpan span, Frame? outer)
    {
        public FunctionSymbol Function => function;
        // Null for a function that a built-in method calls, whose parameters are in `givenTo`.
        public IReadOnlyList<BoundExpression?>? Arguments => arguments;
        // Where the call is.
        public FunctionSymbol Owner => owner;
        public SourceSpan Span => span;
        public Frame? Outer => outer;
    }

    // How a value gets to a task or a top-level variable: the last function that was given it on the way, and the
    // parameter it was given as.
    private sealed record Route(bool Kept, FunctionSymbol? Through = null, VariableSymbol? Parameter = null);

    private readonly Dictionary<VariableSymbol, List<Given>> givenTo = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<FunctionSymbol, List<(FunctionSymbol Caller, BoundCall Call)>> callsOf = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<FunctionSymbol, List<(FunctionSymbol Owner, SourceSpan Span)>> usedAsValues = new(ReferenceEqualityComparer.Instance);
    private readonly List<(Given Given, bool Kept)> arrivals = [];
    private readonly Dictionary<TypeSymbol, bool> hiding = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<(VariableSymbol, Frame?)> followed = [];
    // Where something was refused. The same value can be sent more than once, which is one mistake.
    private readonly HashSet<(ModuleSymbol, SourceSpan)> refused = [];

    private void CheckSent()
    {
        foreach (var callable in Functions) { if (callable.LocalVariable is { } held) { localFunctions.TryAdd(held, callable); } }
        foreach (var callable in Functions.Where(callable => callable.Body is not null)) { FindGiven(callable); }
        foreach (var (given, kept) in arrivals)
        {
            followed.Clear();
            var route = new Route(kept);
            // Outside generic functions this was already checked as the call was bound.
            if (!kept && !Sendable(given.Value.Type, [])) { Refuse(given.Owner, given.Value.Span, null, $"a `{Display(given.Value.Type)}`", route); continue; }
            Follow(given, null, route);
        }
        ThrowErrors();
    }

    // Whether values of the type can have a function or an interface value in them. An object can too, but
    // only shared ones can be sent, and what those hold is up to them (14.6).
    private bool Hides(TypeSymbol type)
    {
        if (hiding.TryGetValue(type, out var known)) { return known; }
        var hides = HidesAny(type, []);
        hiding.Add(type, hides);
        return hides;
    }
    private static bool HidesAny(TypeSymbol type, HashSet<TypeSymbol> visited)
    {
        if (!visited.Add(type)) { return false; }
        return type.Kind switch
        {
            TypeKind.Function or TypeKind.Interface => true,
            TypeKind.Optional or TypeKind.List or TypeKind.Set or TypeKind.Array => HidesAny(type.Element!, visited),
            TypeKind.Tuple or TypeKind.Map => type.Elements.Any(element => HidesAny(element, visited)),
            TypeKind.Struct => type.Fields.Any(field => HidesAny(field.Type, visited)),
            TypeKind.Enum => type.Cases.SelectMany(item => item.Fields).Any(field => HidesAny(field.Type, visited)),
            _ => false
        };
    }

    // Finds what a function gives to variables, tasks and other functions, as far as that can hide something.
    private void FindGiven(FunctionSymbol owner)
    {
        foreach (var statement in Statements(owner.Body!))
        {
            switch (statement)
            {
                case BoundVariableStatement variable: Give(variable.Variable, variable.Initializer); break;
                case BoundDestructure parts: foreach (var part in parts.Variables) { Give(part, parts.Initializer); } break;
                case BoundFor loop:
                    Give(loop.Variable, loop.Collection);
                    foreach (var part in loop.Destructure ?? []) { Give(part, loop.Collection); }
                    break;
                case BoundSwitchStatement switched: GiveArms(switched.Subject, switched.Arms); break;
                case BoundAssignment assignment: Change(assignment.Place, assignment.Value); break;
            }
        }
        // Functions that are called, or given to a built-in method that calls them, by where they're written.
        var called = new HashSet<(FunctionSymbol, int, int)>();
        var named = new List<(FunctionSymbol Function, SourceSpan Span)>();
        foreach (var node in StatementNodes(owner.Body!).Concat(owner.Defaults.OfType<BoundExpression>().SelectMany(Nodes)))
        {
            switch (node)
            {
                case BoundSwitch switched: GiveArms(switched.Subject, switched.Arms); break;
                case BoundIs test: foreach (var variable in PatternVariables(test.Pattern)) { Give(variable, test.Value); } break;
                case BoundSpawn { Call: BoundCall call }:
                    foreach (var argument in call.Arguments.OfType<BoundExpression>()) { arrivals.Add((new(owner, argument), false)); }
                    arrivals.Add((new(owner, call.Callee), false));
                    break;
                case BoundCall call:
                    if (Named(call.Callee) is { } callee) { called.Add((callee, call.Callee.Span.Start, call.Callee.Span.Length)); }
                    foreach (var target in Targets(call))
                    {
                        if (!callsOf.TryGetValue(target, out var calls)) { callsOf.Add(target, calls = []); }
                        calls.Add((owner, call));
                    }
                    foreach (var (index, place, _) in MutArguments(call)) { Change(place, place, call, index); }
                    break;
                case BoundBuiltin builtin:
                    if (builtin.Receiver is { } receiver && ChangesReceiver(builtin.Name)) { foreach (var argument in builtin.Arguments) { Change(receiver, argument); } }
                    var functions = builtin.Arguments.Select(Named).OfType<FunctionSymbol>().ToArray();
                    if (Keeps(builtin)) { break; }
                    foreach (var argument in builtin.Arguments) { if (Named(argument) is { } function) { called.Add((function, argument.Span.Start, argument.Span.Length)); } }
                    // Such a method calls the function with what the list has in it, or with what it returned before.
                    foreach (var parameter in functions.SelectMany(function => function.Parameters))
                    {
                        foreach (var value in builtin.Arguments.Prepend(builtin.Receiver).OfType<BoundExpression>().Where(value => value.Type.Kind != TypeKind.Function)) { Give(parameter, value); }
                        foreach (var function in functions) { foreach (var value in Returned(function)) { Put(parameter, new(function, value)); } }
                    }
                    break;
                case BoundFunction or BoundVariable when Named(node) is { } function: named.Add((function, node.Span)); break;
            }
        }
        foreach (var (function, span) in named)
        {
            if (called.Contains((function, span.Start, span.Length))) { continue; }
            if (!usedAsValues.TryGetValue(function, out var uses)) { usedAsValues.Add(function, uses = []); }
            uses.Add((owner, span));
        }

        void Give(VariableSymbol? variable, BoundExpression value) => Put(variable, new(owner, value));
        void GiveArms(BoundExpression subject, IReadOnlyList<BoundArm> arms) { foreach (var variable in arms.SelectMany(arm => arm.Variables)) { Give(variable, subject); } }
        void Put(VariableSymbol? variable, Given given)
        {
            if (variable is null || !Hides(variable.Type) || !Hides(given.Value.Type)) { return; }
            if (!givenTo.TryGetValue(variable, out var all)) { givenTo.Add(variable, all = []); }
            all.Add(given);
        }
        void Change(BoundExpression place, BoundExpression value, BoundCall? changer = null, int index = 0)
        {
            if (RootVariable(place) is not { } root || !Hides(value.Type)) { return; }
            if (root.Global) { arrivals.Add((new(owner, value, changer, index), true)); } else { Put(root, new(owner, value, changer, index)); }
        }
    }

    // Whether a built-in keeps a function it's given, instead of calling it.
    private static bool Keeps(BoundBuiltin builtin) => builtin.Name == "array.filled" || ChangesReceiver(builtin.Name);
    private FunctionSymbol? Named(BoundExpression value) => value is BoundFunction { Function: var function } ? function : LocalFunction(value);
    private static IEnumerable<BoundExpression> Returned(FunctionSymbol function) =>
        function.Body is null ? [] : Statements(function.Body).OfType<BoundReturn>().Select(returned => returned.Value).OfType<BoundExpression>();

    // The functions that a call can run, if they're known. Through an interface that's what the types that are
    // ever used as one have for the member.
    private IEnumerable<FunctionSymbol> Targets(BoundCall call)
    {
        if (!call.Dispatch) { return (call.Direct ?? LocalFunction(call.Callee)) is { Body: not null } target ? [target] : []; }
        return Implementations(call).Select(entry => entry.Method).OfType<FunctionSymbol>().Where(method => method.Body is not null).Distinct();
    }
    private IEnumerable<VTableEntry> Implementations(BoundCall call)
    {
        var contract = call.Direct!.OwnerType!.Root;
        var index = contract.Methods.Values.ToList().IndexOf(call.Direct);
        return index < 0 ? [] : vtables.Values.Where(table => table.Interface.Root == contract).Select(table => table.Entries[index]);
    }

    private void Follow(Given given, Frame? frame, Route route)
    {
        if (given.Changer is not { } changer) { Follow(given.Value, given.Owner, frame, route); return; }
        // What the function puts in its `mut` parameter.
        var targets = Targets(changer).ToArray();
        if (targets.Length == 0) { Unknown(given.Value, given.Owner, frame, route); }
        foreach (var target in targets)
        {
            if (Inside(frame, target)) { FollowArguments(changer, given.Owner, frame, route); continue; }
            var inner = new Frame(target, changer.Arguments, given.Owner, given.Value.Span, frame);
            foreach (var inside in givenTo.GetValueOrDefault(target.Parameters[given.Index]) ?? []) { Follow(inside, inner, route); }
        }
    }

    private void Follow(BoundExpression value, FunctionSymbol owner, Frame? frame, Route route)
    {
        if (!Hides(value.Type)) { return; }
        switch (value)
        {
            case BoundConstant or BoundDefault or BoundThrow: break;
            case BoundFunction made: FollowCaptures(made.Function, value.Span, owner, frame, route); break;
            case BoundVariable variable: FollowVariable(variable.Variable, value.Span, owner, frame, route); break;
            case BoundConversion conversion:
                if (HidesType(conversion) && !Sendable(conversion.Value.Type, []))
                { Refuse(owner, value.Span, frame, $"a `{Display(conversion.Value.Type)}`", route); break; }
                Follow(conversion.Value, owner, frame, route);
                break;
            case BoundUnwrap unwrap: Follow(unwrap.Value, owner, frame, route); break;
            // What's in an object can have been put there anywhere.
            case BoundField field when field.Receiver.Type.Kind != TypeKind.Class: Follow(field.Receiver, owner, frame, route); break;
            case BoundIndex index: Follow(index.Receiver, owner, frame, route); break;
            case BoundMapEntry entry: Follow(entry.Receiver, owner, frame, route); break;
            case BoundOptionalAccess access: Follow(access.Access, owner, frame, route); break;
            case BoundConditional conditional: All([conditional.Then, conditional.Else]); break;
            case BoundBinary binary: All([binary.Left, binary.Right]); break;
            case BoundSwitch switched: All(switched.Arms.Select(arm => arm.Value)); break;
            case BoundAggregate aggregate: All(aggregate.Values); break;
            case BoundEnum enumeration: All(enumeration.Values); break;
            case BoundWith with: All([with.Value, .. with.Changes.Select(change => change.Value)]); break;
            case BoundBuiltin builtin:
                All(builtin.Arguments.Prepend(builtin.Receiver).Where(part => part is not null && (part.Type.Kind != TypeKind.Function || Keeps(builtin))));
                foreach (var argument in Keeps(builtin) ? [] : builtin.Arguments.Where(argument => argument.Type.Kind == TypeKind.Function))
                {
                    // `map` gives what the function returns.
                    if (Named(argument) is not { } function) { Unknown(value, owner, frame, route); continue; }
                    if (Inside(frame, function)) { continue; }
                    foreach (var returned in Returned(function)) { Follow(returned, function, new(function, null, owner, value.Span, frame), route); }
                }
                break;
            case BoundCall call: FollowResult(call, owner, frame, route); break;
            default: Unknown(value, owner, frame, route); break;
        }
        void All(IEnumerable<BoundExpression?> values) { foreach (var part in values) { if (part is not null) { Follow(part, owner, frame, route); } } }
    }

    // Whether a conversion makes an interface value, whose type doesn't say what it was made from.
    private static bool HidesType(BoundConversion conversion)
    {
        static TypeSymbol Inner(TypeSymbol type) => type.Kind == TypeKind.Optional ? type.Element! : type;
        return Inner(conversion.Target).Kind == TypeKind.Interface && Inner(conversion.Value.Type).Kind != TypeKind.Interface;
    }

    private void FollowCaptures(FunctionSymbol function, SourceSpan span, FunctionSymbol owner, Frame? frame, Route route)
    {
        foreach (var (original, _) in function.Captures)
        {
            if (!Sendable(original.Type, [])) { Refuse(owner, span, frame, $"this function uses `{original.Name}`, a `{Display(original.Type)}`, so it", route, whole: true); }
            else if (Hides(original.Type)) { FollowVariable(original, span, owner, frame, route); }
        }
    }

    private void FollowVariable(VariableSymbol variable, SourceSpan span, FunctionSymbol owner, Frame? frame, Route route)
    {
        var origin = ParameterOrigin(variable);
        // What a top-level variable is given was checked on its way there.
        if (origin.Global) { return; }
        // A lambda's copy is of a variable in a function around it.
        var (home, place) = origin.Owner is { } declared && declared != owner ? (declared, FrameOf(frame, declared)) : (owner, frame);
        if (!followed.Add((origin, place))) { return; }
        if (localFunctions.TryGetValue(origin, out var local)) { FollowCaptures(local, span, home, place, route); return; }
        var given = givenTo.GetValueOrDefault(origin) ?? [];
        foreach (var item in given) { Follow(item, item.Owner == home ? place : FrameOf(place, item.Owner), route); }
        if (!origin.Parameter) { if (given.Count == 0) { Unknown(new BoundVariable(origin, span), owner, frame, route); } return; }

        var index = home.Parameters.IndexOf(origin);
        if (place?.Arguments is { } arguments) { FollowArgument(arguments[index], home, index, place.Owner, place.Outer, place, route); return; }
        if (home.Lambda is not null && usedAsValues.ContainsKey(home)) { Unknown(new BoundVariable(origin, span), owner, frame, route); return; }
        var next = route with { Through = home, Parameter = origin };
        foreach (var (user, use) in usedAsValues.GetValueOrDefault(home) ?? [])
        { Refuse(user, use, null, $"`{home.DisplayName}` can't be used as a function value, because whoever calls it can't know that what it's given", next, whole: true, passes: true); }
        foreach (var (caller, call) in callsOf.GetValueOrDefault(home) ?? []) { FollowArgument(call.Arguments[index], home, index, caller, null, null, next); }
    }

    // One left out is the parameter's default, which the function works out itself.
    private void FollowArgument(BoundExpression? argument, FunctionSymbol target, int index, FunctionSymbol caller, Frame? outer, Frame? own, Route route)
    {
        if (argument is not null) { Follow(argument, caller, outer, route); }
        else if (target.Defaults.ElementAtOrDefault(index - (target.Parameters.Count - target.Defaults.Count)) is { } value) { Follow(value, target, own, route); }
    }

    private void FollowResult(BoundCall call, FunctionSymbol owner, Frame? frame, Route route)
    {
        var targets = Targets(call).ToArray();
        var fields = call.Dispatch && Implementations(call).Any(entry => entry.Method is null);
        if (fields) { Follow(call.Arguments[0]!, owner, frame, route); }
        if (targets.Length == 0 && !fields) { Unknown(call, owner, frame, route); }
        foreach (var target in targets)
        {
            if (Inside(frame, target)) { FollowArguments(call, owner, frame, route); continue; }
            foreach (var returned in Returned(target)) { Follow(returned, target, new(target, call.Arguments, owner, call.Span, frame), route); }
        }
    }
    // A function that calls itself can give back anything it's given.
    private void FollowArguments(BoundCall call, FunctionSymbol owner, Frame? frame, Route route)
    { foreach (var argument in call.Arguments.OfType<BoundExpression>()) { Follow(argument, owner, frame, route); } }

    private static bool Inside(Frame? frame, FunctionSymbol function) => FrameOf(frame, function) is not null;
    private static Frame? FrameOf(Frame? frame, FunctionSymbol function)
    {
        while (frame is not null && frame.Function != function) { frame = frame.Outer; }
        return frame;
    }

    private void Unknown(BoundExpression value, FunctionSymbol owner, Frame? frame, Route route) =>
        Refuse(owner, value.Span, frame, FunctionType(value.Type) is not null ? "what this function uses isn't known here, so it" : $"what's in this `{Display(value.Type)}` isn't known here, so it", route, whole: true, unknown: true);

    // Reports what can't be sent where it's written, or where the function was called that made it.
    private void Refuse(FunctionSymbol owner, SourceSpan span, Frame? frame, string what, Route route, bool whole = false, bool unknown = false, bool passes = false)
    {
        for (; frame is not null; frame = frame.Outer) { (owner, span) = (frame.Owner, frame.Span); }
        // What the library does with functions of its own can't be changed by who uses it.
        if (owner.Module.Syntax.Standard || !refused.Add((owner.Module, span))) { return; }
        module = owner.Module;
        var goal = route.Kept ? "kept in a top-level `mut var`, where other tasks could use it" : "sent to another task";
        var message = passes ? $"{what} is {goal}" : $"{what} can't be {goal}" +
            (route is { Through: { } function, Parameter: { } parameter } ? $", which `{function.DisplayName}` does{(parameter.IsThis ? "" : $" with `{parameter.Name}`")}" : "");
        var help = passes ? "call it by its name, or write a function that does" :
            unknown ? "send a function or an object straight from where it's made, or make it in the task" : "use a `shared class`, or copy the data into a struct";
        Record(Error(span, message, help, route.Kept ? "CHI0035" : "CHI0017"));
    }
}
