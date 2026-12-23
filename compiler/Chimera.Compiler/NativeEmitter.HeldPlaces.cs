namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    // A list held while one of its elements is a call's `mut` argument: where the list is kept, and
    // the list itself. A list in a list has one of these for each.
    private sealed record HeldList(string Slot, string List, TypeSymbol Element);

    // While a call holds a list, anything else that changes it copies it first, since it's shared
    // with the call. The variable then has a list the call's argument isn't in, and what the call
    // writes there would be lost. Binder.MutAccess.cs refuses the calls it can tell do that; this
    // stops the program at the others, such as a change through a class object or a stored function.
    private sealed record HeldPlace(Func<Place> Find, List<HeldList> Lists)
    {
        public Place? Found { get; set; }
    }

    // How to find a `mut` argument's place, noting the lists held to reach it if anything but the
    // call can change them: no function can reach a local variable of the one calling it.
    private HeldPlace HoldPlace(BoundExpression argument, IEnumerable<BoundExpression?> later)
    {
        var lists = new List<HeldList>();
        var outer = current.Held;
        current.Held = ReachableElsewhere(argument) ? lists : null;
        var find = PlaceBefore(argument, later);
        current.Held = outer;
        return new(find, lists);
    }
    private Place FindHeld(HeldPlace held, BoundExpression argument)
    {
        var outer = current.Held;
        // A place found before the other arguments was noted then, and is only returned here.
        current.Held = ReachableElsewhere(argument) ? held.Lists : null;
        held.Found = held.Find();
        current.Held = outer;
        return held.Found;
    }
    private static bool ReachableElsewhere(BoundExpression place) => place switch
    {
        BoundVariable { Variable: var variable } => variable.Global || variable.IsThis || variable is { Parameter: true, Mutable: true },
        BoundField field => field.Receiver.Type.Kind == TypeKind.Class || ReachableElsewhere(field.Receiver),
        BoundIndex index => ReachableElsewhere(index.Receiver),
        BoundUnwrap unwrap => ReachableElsewhere(unwrap.Value),
        _ => true
    };

    // After the call: the program goes on if every list is still where it was. If one isn't, the
    // argument's value is looked for in the list there now, and it's a trap if it isn't the same.
    private void CheckHeld(IEnumerable<HeldPlace?> places)
    {
        foreach (var held in places)
        {
            if (held is not { Found: { } place, Lists.Count: > 0 }) { continue; }
            var moved = "false";
            foreach (var list in held.Lists)
            {
                var different = F.Value($"icmp ne ptr {F.Value($"load ptr, ptr {list.Slot}")}, {list.List}");
                moved = moved == "false" ? different : F.Value($"or i1 {moved}, {different}");
            }
            var look = F.Fresh("held.moved"); var ready = F.Fresh("held.ready");
            F.Branch(moved, look, ready);
            F.Mark(look);
            const string Message = "a list changed while a `mut` argument was one of its elements";
            var slot = held.Lists[0].Slot;
            for (var index = 0; index < held.Lists.Count; index++)
            {
                var list = held.Lists[index];
                var inside = index + 1 < held.Lists.Count ? held.Lists[index + 1].Slot : place.Ir;
                slot = F.Value($"call ptr {Follow()}(ptr {F.Value($"load ptr, ptr {slot}")}, ptr {list.List}, ptr {inside}, i64 {Size(list.Element)})");
                TrapIf(F.Value($"icmp eq ptr {slot}, null"), Message);
            }
            TrapIf(F.Value($"call i1 {BytesDiffer()}(ptr {slot}, ptr {place.Ir}, i64 {Size(place.Type)})"), Message);
            F.Branch(ready);
            F.Mark(ready);
        }
    }
    // Where the address `inside` the held list's elements is in the list there now, or null when
    // that one is too short.
    private string Follow()
    {
        var name = Global("chi.held.follow");
        declarations.TryAdd("chi.held.follow", $$"""
            define internal ptr {{name}}(ptr %now, ptr %held, ptr %inside, i64 %size) noinline cold {
              %gone = icmp eq ptr %now, null
              br i1 %gone, label %none, label %look
            look:
              %heldField = getelementptr inbounds i8, ptr %held, i64 {{ListElementsOffset}}
              %heldElements = load ptr, ptr %heldField
              %nowField = getelementptr inbounds i8, ptr %now, i64 {{ListElementsOffset}}
              %nowElements = load ptr, ptr %nowField
              %lengthField = getelementptr inbounds i8, ptr %now, i64 16
              %length = load i64, ptr %lengthField
              %address = ptrtoint ptr %inside to i64
              %start = ptrtoint ptr %heldElements to i64
              %offset = sub i64 %address, %start
              %end = mul i64 %length, %size
              %present = icmp ult i64 %offset, %end
              br i1 %present, label %found, label %none
            found:
              %result = getelementptr inbounds i8, ptr %nowElements, i64 %offset
              ret ptr %result
            none:
              ret ptr null
            }
            """);
        return name;
    }
    private string BytesDiffer()
    {
        var name = Global("chi.held.differ");
        declarations.TryAdd("chi.held.differ", $$"""
            define internal i1 {{name}}(ptr %left, ptr %right, i64 %size) noinline cold {
              br label %check
            check:
              %at = phi i64 [ 0, %0 ], [ %next, %same ]
              %more = icmp ult i64 %at, %size
              br i1 %more, label %compare, label %equal
            compare:
              %leftByte = getelementptr inbounds i8, ptr %left, i64 %at
              %rightByte = getelementptr inbounds i8, ptr %right, i64 %at
              %first = load i8, ptr %leftByte
              %second = load i8, ptr %rightByte
              %next = add i64 %at, 1
              %match = icmp eq i8 %first, %second
              br i1 %match, label %same, label %different
            same:
              br label %check
            equal:
              ret i1 false
            different:
              ret i1 true
            }
            """);
        return name;
    }
}
