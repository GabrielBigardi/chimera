namespace Chimera.Compiler;

// Release builds run simple loops over lists the way C runs loops over arrays. Writing an element
// normally makes the list unique first (copy-on-write), and every access reads the list's length
// and elements from memory, which LLVM can't keep in registers because it can't tell elements
// from the list itself. In a loop that calls nothing and never shares, resizes or replaces a list,
// none of that can change while the loop runs: the list is made unique once before the loop, and
// its length and elements are read once, so each access is a range check and a load or store.
//
// An innermost loop over a range that indexes such lists with its counter, as in `x[i]`, is also
// versioned: one check before the loop tells whether every index the range gives is inside each
// of those lists, and if so, a copy of the loop without those accesses' range checks runs instead.
// Otherwise the loop runs with them, so it traps where it always would, and a loop that leaves
// before reaching a bad index doesn't trap.
internal sealed partial class NativeEmitter
{
    private sealed record CachedList(string List, string Length, string Data);

    // Caches the lists `loop` only indexes and measures, before it runs; returns those it cached,
    // to forget once the loop is done.
    private List<VariableSymbol> CacheLoopLists(BoundStatement loop)
    {
        if (!release || F.Dead || SimpleLoopLists(loop) is not { } lists) { return []; }
        var cached = new List<VariableSymbol>();
        foreach (var (variable, written) in lists)
        {
            if (current.CachedLists.ContainsKey(variable)) { continue; }
            var place = VariablePlace(variable);
            if (written) { RawCall("void", "chi_list_unique", "ptr " + place.Ir); }
            var list = F.Value($"load ptr, ptr {place.Ir}");
            var length = RawCall("i64", "chi_list_length", "ptr " + list);
            var data = F.Value($"load ptr, ptr {F.Value($"getelementptr inbounds i8, ptr {list}, i64 {ListElementsOffset}")}");
            current.CachedLists[variable] = new(list, length, data);
            cached.Add(variable);
        }
        return cached;
    }

    private void ForgetLoopLists(List<VariableSymbol> cached)
    {
        foreach (var variable in cached) { current.CachedLists.Remove(variable); }
    }

    // The address of a cached list's element; an index out of range traps, as chi_list_at does,
    // unless the loop's check showed it can't be (`known`).
    private string CachedElement(CachedList cached, string index, TypeSymbol element, bool known = false)
    {
        if (!known)
        {
            declarations.TryAdd("chi_list_at", $"declare ptr {Global("chi_list_at")}(ptr, i64)");
            var inside = F.Fresh("in.range"); var outside = F.Fresh("out.of.range");
            F.Branch(F.Value($"icmp ult i64 {index}, {cached.Length}"), inside, outside);
            F.Mark(outside);
            F.Emit($"call ptr {Global("chi_list_at")}(ptr {cached.List}, i64 {index}) noreturn");
            F.Emit("unreachable");
            F.Mark(inside);
        }
        var offset = F.Value($"mul nuw nsw i64 {index}, {Size(element)}");
        return F.Value($"getelementptr inbounds i8, ptr {cached.Data}, i64 {offset}");
    }

    // Whether `index` is `list[i]` in the unchecked copy of a versioned loop counting with `i`.
    private bool KnownInRange(BoundIndex index) =>
        current.InRange is { } range && index.Index is BoundVariable counter && counter.Variable == range.Counter &&
        index.Receiver is BoundVariable list && range.Lists.Contains(list.Variable);

    // The cached lists an innermost loop over a range indexes with its counter, or none when the
    // loop can't be versioned.
    private HashSet<VariableSymbol> CounterIndexedLists(BoundFor loop)
    {
        if (!release || loop.Collection.Type != Types.Range || current.InRange is not null || ContainsLoop(loop.Body)) { return []; }
        return Binder.StatementNodes(loop.Body).OfType<BoundIndex>()
            .Where(index => index.Index is BoundVariable counter && counter.Variable == loop.Variable)
            .Select(index => index.Receiver is BoundVariable list && current.CachedLists.ContainsKey(list.Variable) ? list.Variable : null)
            .OfType<VariableSymbol>().ToHashSet();
    }

    private static bool ContainsLoop(BoundStatement statement) => statement switch
    {
        BoundWhile or BoundFor => true,
        BoundBlock block => block.Statements.Any(ContainsLoop),
        BoundIf conditional => ContainsLoop(conditional.Then) || conditional.Else is not null && ContainsLoop(conditional.Else),
        _ => false
    };

    // Runs `loop` without the range checks of `lists[i]` when the range's indexes are all inside
    // those lists: when it starts at 0 or above and ends at or below each list's length.
    private void EmitVersionedLoop(BoundFor loop, HashSet<VariableSymbol> lists)
    {
        var range = EmitExpression(loop.Collection);
        var start = F.Value($"extractvalue {T(Types.Range)} {range.Ir}, 0");
        var limit = F.Value($"extractvalue {T(Types.Range)} {range.Ir}, 1");
        var inclusive = F.Value($"extractvalue {T(Types.Range)} {range.Ir}, 2");
        var inside = F.Value($"icmp sge i64 {start}, 0");
        foreach (var list in lists)
        {
            var length = current.CachedLists[list].Length;
            // An inclusive range's last index is its limit, an exclusive one's the one before.
            var fits = F.Value($"select i1 {inclusive}, i1 {F.Value($"icmp slt i64 {limit}, {length}")}, i1 {F.Value($"icmp sle i64 {limit}, {length}")}");
            inside = F.Value($"and i1 {inside}, {fits}");
        }
        var fast = F.Fresh("loop.unchecked"); var checkedLoop = F.Fresh("loop.checked"); var done = F.Fresh("loop.done");
        F.Branch(inside, fast, checkedLoop);
        F.Mark(fast);
        current.InRange = (loop.Variable, lists);
        EmitForLoop(loop, range);
        current.InRange = null;
        if (!F.Dead) { F.Branch(done); }
        F.Mark(checkedLoop);
        EmitForLoop(loop, range);
        if (!F.Dead) { F.Branch(done); }
        F.Mark(done);
    }

    private CachedList? Cached(BoundExpression receiver) =>
        receiver is BoundVariable variable && current.CachedLists.TryGetValue(variable.Variable, out var cached) ? cached : null;

    // The local list variables a loop only indexes and measures, each with whether it writes
    // them, or null when the loop does something that could share, resize or replace a list:
    // anything but arithmetic, element reads and writes, `length`, std.math and control flow.
    private static List<(VariableSymbol Variable, bool Written)>? SimpleLoopLists(BoundStatement loop)
    {
        var written = new Dictionary<VariableSymbol, bool>();
        var excluded = new HashSet<VariableSymbol>();
        if (!Statement(loop)) { return null; }
        return written.Where(pair => !excluded.Contains(pair.Key) && !pair.Key.Global).Select(pair => (pair.Key, pair.Value)).ToList();

        bool Use(VariableSymbol variable, bool write)
        {
            written[variable] = write || written.GetValueOrDefault(variable);
            return true;
        }
        // A list declared in the loop, read whole or assigned whole isn't cached.
        bool Exclude(VariableSymbol variable)
        {
            if (variable.Type.Kind == TypeKind.List) { excluded.Add(variable); }
            return true;
        }
        bool Statement(BoundStatement statement) => statement switch
        {
            BoundBlock block => block.Locals.All(Exclude) && block.Statements.All(Statement),
            BoundVariableStatement variable => Exclude(variable.Variable) && Expression(variable.Initializer),
            BoundExpressionStatement expression => Expression(expression.Expression),
            BoundAssignment assignment => Place(assignment.Place) && Expression(assignment.Value),
            BoundIf conditional => Expression(conditional.Condition) && Statement(conditional.Then) && (conditional.Else is null || Statement(conditional.Else)),
            BoundWhile inner => Expression(inner.Condition) && Statement(inner.Body),
            BoundFor inner => Exclude(inner.Variable) && (inner.Index is null || Exclude(inner.Index)) &&
                (inner.Destructure ?? []).OfType<VariableSymbol>().All(Exclude) && Expression(inner.Collection) && Statement(inner.Body),
            BoundJump => true,
            BoundReturn returned => returned.Value is null || Expression(returned.Value),
            _ => false
        };
        bool Place(BoundExpression place) => place switch
        {
            BoundVariable variable => Exclude(variable.Variable),
            BoundIndex { Receiver: BoundVariable list } index when list.Type.Kind == TypeKind.List => Use(list.Variable, true) && Expression(index.Index),
            BoundIndex index when index.Receiver.Type.Kind is TypeKind.List or TypeKind.Array => Place(index.Receiver) && Expression(index.Index),
            BoundField field => field.Receiver.Type.Kind == TypeKind.Class ? Expression(field.Receiver) : Place(field.Receiver),
            BoundUnwrap unwrap => Place(unwrap.Value),
            _ => false
        };
        bool Expression(BoundExpression expression) => expression switch
        {
            BoundConstant => true,
            BoundVariable variable => Exclude(variable.Variable),
            BoundIndex { Receiver: BoundVariable list } index when list.Type.Kind == TypeKind.List => Use(list.Variable, false) && Expression(index.Index),
            BoundIndex index when index.Receiver.Type.Kind is TypeKind.List or TypeKind.Array => Expression(index.Receiver) && Expression(index.Index),
            BoundBuiltin { Name: "list.length" or "list.isEmpty", Receiver: BoundVariable list } => Use(list.Variable, false),
            BoundBuiltin builtin => IsScalar(builtin.Type) && (builtin.Receiver is null || IsScalar(builtin.Receiver.Type) && Expression(builtin.Receiver)) &&
                builtin.Arguments.All(argument => IsScalar(argument.Type) && Expression(argument)),
            BoundCall { Direct.Intrinsic: { } name } call when name.StartsWith("chi_math_", StringComparison.Ordinal) => call.Arguments.All(argument => argument is null || Expression(argument)),
            BoundConversion conversion => Expression(conversion.Value),
            BoundUnary unary => Expression(unary.Operand),
            BoundBinary binary => Expression(binary.Left) && Expression(binary.Right),
            BoundConditional conditional => Expression(conditional.Condition) && Expression(conditional.Then) && Expression(conditional.Else),
            BoundField field => Expression(field.Receiver),
            BoundUnwrap unwrap => Expression(unwrap.Value),
            _ => false
        };
    }
}
