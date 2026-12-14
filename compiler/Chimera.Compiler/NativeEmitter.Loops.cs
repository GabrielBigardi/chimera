namespace Chimera.Compiler;

// Release builds run simple loops over lists the way C runs loops over arrays. Writing an element
// normally makes the list unique first (copy-on-write), and every access reads the list's length
// and elements from memory, which LLVM can't keep in registers because it can't tell elements
// from the list itself. In a loop that calls nothing and never shares, resizes or replaces a list,
// none of that can change while the loop runs: the list is made unique once before the loop, and
// its length and elements are read once, so each access is a range check and a load or store.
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

    // The address of a cached list's element; an index out of range traps, as chi_list_at does.
    private string CachedElement(CachedList cached, string index, TypeSymbol element)
    {
        declarations.TryAdd("chi_list_at", $"declare ptr {Global("chi_list_at")}(ptr, i64)");
        var inside = F.Fresh("in.range"); var outside = F.Fresh("out.of.range");
        F.Branch(F.Value($"icmp ult i64 {index}, {cached.Length}"), inside, outside);
        F.Mark(outside);
        F.Emit($"call ptr {Global("chi_list_at")}(ptr {cached.List}, i64 {index}) noreturn");
        F.Emit("unreachable");
        F.Mark(inside);
        var offset = F.Value($"mul nuw nsw i64 {index}, {Size(element)}");
        return F.Value($"getelementptr inbounds i8, ptr {cached.Data}, i64 {offset}");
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
