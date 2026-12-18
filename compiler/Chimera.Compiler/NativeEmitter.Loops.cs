namespace Chimera.Compiler;

// Release builds run simple loops over lists the way C runs loops over arrays. Writing an element
// normally makes the list unique first (copy-on-write), and every access reads the list's length
// and elements from memory, which LLVM can't keep in registers because it can't tell elements
// from the list itself. In a loop that calls nothing and never shares, resizes or replaces a list,
// none of that can change while the loop runs: the list is made unique once before the loop, and
// its length and elements are read once, so each access is a range check and a load or store.
//
// An innermost loop over a range that indexes such lists with its counter plus a value the loop
// doesn't change, as in `x[i]`, `grid[row * width + i]` or `counts[cells + i]`, is also versioned:
// one check before the loop tells whether every index those accesses can reach is inside their
// lists, and whether working the indexes out can overflow, and if so, a copy of the loop without
// their range and overflow checks runs instead. Otherwise the loop
// runs with them, so it traps where it always would, and a loop that leaves before reaching a bad
// index doesn't trap.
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

    // Whether the check before a versioned loop showed `index` inside its list.
    private bool KnownInRange(BoundIndex index) => current.InRange?.Contains(index) == true;

    // An access a versioned loop checks once, before it runs: `list[counter + offset]`, where the
    // offset is the sum of `Terms`, each added or subtracted, which the loop doesn't change. `Sums`
    // are the additions and subtractions in the index that involve the counter, each the counter,
    // added or subtracted, plus terms of its own.
    private sealed record Hoisted(BoundIndex Index, VariableSymbol List, IReadOnlyList<(bool Add, BoundExpression Term)> Terms, IReadOnlyList<PartialSum> Sums);
    private sealed record PartialSum(BoundBinary Node, bool CounterAdded, IReadOnlyList<(bool Add, BoundExpression Term)> Terms);

    // The accesses an innermost loop over a range can check before it runs: each `list[i]` of a
    // cached list, and each `list[i + offset]` that runs on every pass, since one that runs only
    // on some passes may be out of range on the others without the loop ever trapping. None when
    // the loop can't be versioned.
    private List<Hoisted> HoistableIndexes(BoundFor loop)
    {
        var found = new List<Hoisted>();
        if (!release || loop.Collection.Type != Types.Range || current.InRange is not null || ContainsLoop(loop.Body)) { return found; }
        // The variables that can differ from one pass to the next: those the loop declares.
        var inside = new HashSet<VariableSymbol> { loop.Variable };
        if (loop.Index is not null) { inside.Add(loop.Index); }
        DeclaredIn(loop.Body, inside);
        Statement(loop.Body, false);
        return found;

        void Consider(BoundIndex index, bool sometimes)
        {
            if (index.Receiver is not BoundVariable list || !current.CachedLists.ContainsKey(list.Variable)) { return; }
            if (index.Index is BoundVariable counter && counter.Variable == loop.Variable) { found.Add(new(index, list.Variable, [], [])); return; }
            if (sometimes || index.Index.Type != Types.Int) { return; }
            var sums = new List<PartialSum>();
            if (Decompose(index.Index, sums) is { Sign: 1, Terms: var terms }) { found.Add(new(index, list.Variable, terms, sums)); }

            // `part` as the counter times `Sign` (1, -1, or 0 when it isn't in it) plus terms the
            // loop doesn't change; null when it's something else.
            (int Sign, List<(bool Add, BoundExpression Term)> Terms)? Decompose(BoundExpression part, List<PartialSum> found)
            {
                if (part is BoundVariable variable && variable.Variable == loop.Variable) { return (1, []); }
                if (part is BoundBinary { Operator: "+" or "-" } sum && sum.Type == Types.Int)
                {
                    if (Decompose(sum.Left, found) is not { } left || Decompose(sum.Right, found) is not { } right || left.Sign != 0 && right.Sign != 0) { return null; }
                    var add = sum.Operator == "+";
                    var sign = left.Sign + (add ? right.Sign : -right.Sign);
                    var combined = left.Terms.Concat(right.Terms.Select(term => (add ? term.Add : !term.Add, term.Term))).ToList();
                    if (sign != 0) { found.Add(new(sum, sign > 0, combined)); }
                    return (sign, combined);
                }
                return Invariant(part, inside) ? (0, [(true, part)]) : null;
            }
        }
        void Statement(BoundStatement statement, bool sometimes)
        {
            switch (statement)
            {
                case BoundBlock block: foreach (var item in block.Statements) { Statement(item, sometimes); } break;
                case BoundVariableStatement variable: Expression(variable.Initializer, sometimes); break;
                case BoundExpressionStatement expression: Expression(expression.Expression, sometimes); break;
                case BoundAssignment assignment: Expression(assignment.Place, sometimes); Expression(assignment.Value, sometimes); break;
                case BoundReturn { Value: { } value }: Expression(value, sometimes); break;
                case BoundIf conditional:
                    Expression(conditional.Condition, sometimes);
                    Statement(conditional.Then, true);
                    if (conditional.Else is not null) { Statement(conditional.Else, true); }
                    break;
            }
        }
        void Expression(BoundExpression expression, bool sometimes)
        {
            switch (expression)
            {
                case BoundIndex index:
                    Consider(index, sometimes);
                    Expression(index.Receiver, sometimes);
                    Expression(index.Index, sometimes);
                    break;
                case BoundConditional conditional:
                    Expression(conditional.Condition, sometimes);
                    Expression(conditional.Then, true);
                    Expression(conditional.Else, true);
                    break;
                case BoundBinary binary:
                    Expression(binary.Left, sometimes);
                    Expression(binary.Right, sometimes || binary.Operator is "&&" or "||" or "??");
                    break;
                case BoundUnary unary: Expression(unary.Operand, sometimes); break;
                case BoundConversion conversion: Expression(conversion.Value, sometimes); break;
                case BoundField field: Expression(field.Receiver, sometimes); break;
                case BoundUnwrap unwrap: Expression(unwrap.Value, sometimes); break;
                case BoundConstant or BoundVariable: break;
                // Anything else is looked into as if it ran only sometimes, which is never wrong.
                default: foreach (var node in Binder.Nodes(expression).Skip(1).OfType<BoundIndex>()) { Consider(node, true); } break;
            }
        }
    }

    // Whether the loop can't change `expression`: an integer constant, an immutable variable it
    // doesn't declare, or `+`, `-` and `*` and widening conversions of those.
    private static bool Invariant(BoundExpression expression, HashSet<VariableSymbol> inside) => expression switch
    {
        BoundConstant { Constant.Value: System.Numerics.BigInteger } constant => constant.Type.Kind == TypeKind.Integer,
        BoundVariable variable => variable.Type.Kind == TypeKind.Integer && !variable.Variable.Mutable && !inside.Contains(variable.Variable),
        BoundConversion conversion => Widens(conversion.Value.Type, conversion.Type) && Invariant(conversion.Value, inside),
        BoundBinary { Operator: "+" or "-" or "*" } binary => binary.Type.Kind == TypeKind.Integer &&
            Types.Same(binary.Left.Type, binary.Type) && Types.Same(binary.Right.Type, binary.Type) && Invariant(binary.Left, inside) && Invariant(binary.Right, inside),
        _ => false
    };

    // An integer conversion that every value survives.
    private static bool Widens(TypeSymbol from, TypeSymbol to) =>
        from.Kind == TypeKind.Integer && to.Kind == TypeKind.Integer && to.Bits > from.Bits && (from.Unsigned || !to.Unsigned);

    private static void DeclaredIn(BoundStatement statement, HashSet<VariableSymbol> declared)
    {
        switch (statement)
        {
            case BoundBlock block:
                declared.UnionWith(block.Locals);
                foreach (var item in block.Statements) { DeclaredIn(item, declared); }
                break;
            case BoundVariableStatement variable: declared.Add(variable.Variable); break;
            case BoundIf conditional:
                DeclaredIn(conditional.Then, declared);
                if (conditional.Else is not null) { DeclaredIn(conditional.Else, declared); }
                break;
        }
    }

    private static bool ContainsLoop(BoundStatement statement) => statement switch
    {
        BoundWhile or BoundFor => true,
        BoundBlock block => block.Statements.Any(ContainsLoop),
        BoundIf conditional => ContainsLoop(conditional.Then) || conditional.Else is not null && ContainsLoop(conditional.Else),
        _ => false
    };

    // A value the loop doesn't change, worked out before it runs, and whether working it out
    // overflowed, in which case the loop runs with its checks rather than trap where it wouldn't.
    private (string Value, string Overflowed) InvariantValue(BoundExpression expression)
    {
        switch (expression)
        {
            case BoundConstant constant: return (((System.Numerics.BigInteger)constant.Constant.Value!).ToString(System.Globalization.CultureInfo.InvariantCulture), "false");
            case BoundVariable variable: return (F.Value($"load {T(variable.Type)}, ptr {VariablePlace(variable.Variable).Ir}"), "false");
            case BoundConversion conversion:
            {
                var (inner, overflowed) = InvariantValue(conversion.Value);
                return (F.Value($"{(conversion.Value.Type.Unsigned ? "zext" : "sext")} {T(conversion.Value.Type)} {inner} to {T(conversion.Type)}"), overflowed);
            }
            default:
            {
                var binary = (BoundBinary)expression;
                var (left, leftOverflowed) = InvariantValue(binary.Left);
                var (right, rightOverflowed) = InvariantValue(binary.Right);
                var (value, overflowed) = Checked(binary.Operator, left, right, binary.Type);
                return (value, F.Value($"or i1 {F.Value($"or i1 {leftOverflowed}, {rightOverflowed}")}, {overflowed}"));
            }
        }
    }

    // `left op right` with LLVM's overflow intrinsics: the result, and whether it overflowed.
    private (string Value, string Overflowed) Checked(string op, string left, string right, TypeSymbol type)
    {
        var name = (type.Unsigned ? "u" : "s") + op switch { "+" => "add", "-" => "sub", _ => "mul" };
        var type2 = T(type);
        var pair = RawCall($"{{ {type2}, i1 }}", $"llvm.{name}.with.overflow.{type2}", $"{type2} {left}", $"{type2} {right}");
        return (F.Value($"extractvalue {{ {type2}, i1 }} {pair}, 0"), F.Value($"extractvalue {{ {type2}, i1 }} {pair}, 1"));
    }

    // The sum of `terms`, worked out before a loop, and whether that overflowed.
    private (string Value, string Overflowed) OffsetValue(IReadOnlyList<(bool Add, BoundExpression Term)> terms)
    {
        var (offset, overflowed) = ("0", "false");
        foreach (var (add, term) in terms)
        {
            var (value, termOverflowed) = InvariantValue(term);
            var (sum, sumOverflowed) = Checked(add ? "+" : "-", offset, value, Types.Int);
            offset = sum;
            overflowed = F.Value($"or i1 {overflowed}, {F.Value($"or i1 {termOverflowed}, {sumOverflowed}")}");
        }
        return (offset, overflowed);
    }

    // Runs `loop` without the range checks of `accesses` when every index they can reach is inside
    // their lists, from the range's start plus the offset to its last index plus the offset, and
    // without the overflow checks of the sums in those indexes that involve the counter, when none
    // can overflow: each is the counter or its negation plus a fixed amount, so it lies between its
    // values at the range's first and last index.
    private void EmitVersionedLoop(BoundFor loop, List<Hoisted> accesses)
    {
        var range = EmitExpression(loop.Collection);
        var start = F.Value($"extractvalue {T(Types.Range)} {range.Ir}, 0");
        var limit = F.Value($"extractvalue {T(Types.Range)} {range.Ir}, 1");
        var inclusive = F.Value($"extractvalue {T(Types.Range)} {range.Ir}, 2");
        // The last index: an inclusive range's limit, or the one before an exclusive range's.
        var (previous, previousOverflowed) = Checked("-", limit, "1", Types.Int);
        var lastIndex = F.Value($"select i1 {inclusive}, i64 {limit}, i64 {previous}");
        var inside = F.Value($"xor i1 {F.Value($"and i1 {F.Value($"xor i1 {inclusive}, true")}, {previousOverflowed}")}, true");
        foreach (var access in accesses)
        {
            var (first, last, overflowed) = (start, limit, "false");
            if (access.Terms.Count > 0)
            {
                var (offset, offsetOverflowed) = OffsetValue(access.Terms);
                var (low, lowOverflowed) = Checked("+", start, offset, Types.Int);
                var (high, highOverflowed) = Checked("+", limit, offset, Types.Int);
                (first, last) = (low, high);
                overflowed = F.Value($"or i1 {offsetOverflowed}, {F.Value($"or i1 {lowOverflowed}, {highOverflowed}")}");
            }
            foreach (var sum in access.Sums)
            {
                var (offset, offsetOverflowed) = OffsetValue(sum.Terms);
                var (negatedStart, startNegationOverflowed) = sum.CounterAdded ? (start, "false") : Checked("-", "0", start, Types.Int);
                var (negatedLast, lastNegationOverflowed) = sum.CounterAdded ? (lastIndex, "false") : Checked("-", "0", lastIndex, Types.Int);
                var (_, atStartOverflowed) = Checked("+", negatedStart, offset, Types.Int);
                var (_, atLastOverflowed) = Checked("+", negatedLast, offset, Types.Int);
                var any = F.Value($"or i1 {F.Value($"or i1 {startNegationOverflowed}, {lastNegationOverflowed}")}, {F.Value($"or i1 {atStartOverflowed}, {atLastOverflowed}")}");
                overflowed = F.Value($"or i1 {overflowed}, {F.Value($"or i1 {offsetOverflowed}, {any}")}");
            }
            var length = current.CachedLists[access.List].Length;
            // An inclusive range's last index is its limit, an exclusive one's the one before.
            var fits = F.Value($"select i1 {inclusive}, i1 {F.Value($"icmp slt i64 {last}, {length}")}, i1 {F.Value($"icmp sle i64 {last}, {length}")}");
            var ok = F.Value($"and i1 {F.Value($"icmp sge i64 {first}, 0")}, {fits}");
            inside = F.Value($"and i1 {inside}, {F.Value($"and i1 {ok}, {F.Value($"xor i1 {overflowed}, true")}")}");
        }
        var fast = F.Fresh("loop.unchecked"); var checkedLoop = F.Fresh("loop.checked"); var done = F.Fresh("loop.done");
        F.Branch(inside, fast, checkedLoop);
        F.Mark(fast);
        current.InRange = new HashSet<BoundIndex>(accesses.Select(access => access.Index), ReferenceEqualityComparer.Instance);
        current.NoOverflow = new HashSet<BoundExpression>(accesses.SelectMany(access => access.Sums.Select(sum => (BoundExpression)sum.Node)), ReferenceEqualityComparer.Instance);
        EmitForLoop(loop, range);
        current.InRange = null;
        current.NoOverflow = null;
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
