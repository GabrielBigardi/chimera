namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    private Value EmitListBuiltin(BoundBuiltin builtin)
    {
        var operation = builtin.Name[5..];
        var mutating = operation is "push" or "pop" or "insert" or "removeAt" or "clear";
        var anchorDepth = current.Anchors.Count;
        var place = mutating ? GetPlace(builtin.Receiver!) : null;
        var receiver = mutating ? new Value(F.Value($"load ptr, ptr {place!.Ir}"), builtin.Receiver!.Type) : EmitExpression(builtin.Receiver!);
        var element = receiver.Type.Element!;
        var args = new Value[builtin.Arguments.Count];
        foreach (var index in builtin.EvaluationOrder ?? Enumerable.Range(0, args.Length).ToArray()) { args[index] = EmitExpression(builtin.Arguments[index]); }
        Value result;
        switch (operation)
        {
            case "length": result = new(RawCall("i64", "chi_list_length", "ptr " + receiver.Ir), Types.Int); break;
            case "isEmpty": result = new(F.Value($"icmp eq i64 {RawCall("i64", "chi_list_length", "ptr " + receiver.Ir)}, 0"), Types.Bool); break;
            case "push": RawCall("void", "chi_list_push", "ptr " + place!.Ir, "ptr " + Address(args[0])); result = new("zeroinitializer", Types.Void); break;
            case "insert": RawCall("void", "chi_list_insert", "ptr " + place!.Ir, "i64 " + args[0].Ir, "ptr " + Address(args[1])); result = new("zeroinitializer", Types.Void); break;
            case "clear": RawCall("void", "chi_list_clear", "ptr " + place!.Ir); result = new("zeroinitializer", Types.Void); break;
            case "pop":
            {
                var length = RawCall("i64", "chi_list_length", "ptr " + F.Value($"load ptr, ptr {place!.Ir}"));
                result = BranchValue(F.Value($"icmp sgt i64 {length}, 0"), builtin.Type, () =>
                {
                    var index = F.Value($"sub i64 {length}, 1");
                    var value = RemoveElement(place, index, element);
                    return Optional("true", value, builtin.Type);
                }, () => new("zeroinitializer", builtin.Type));
                break;
            }
            case "removeAt": result = RemoveElement(place!, args[0].Ir, element); break;
            case "get": case "first": case "last":
            {
                var length = RawCall("i64", "chi_list_length", "ptr " + receiver.Ir);
                var index = operation == "get" ? args[0].Ir : operation == "first" ? "0" : F.Value($"sub i64 {length}, 1");
                var good = F.Value($"and i1 {F.Value($"icmp sge i64 {index}, 0")}, {F.Value($"icmp slt i64 {index}, {length}")}");
                result = BranchValue(good, builtin.Type,
                    () => Optional("true", Read(new(RawCall("ptr", "chi_list_at", "ptr " + receiver.Ir, "i64 " + index), element)), builtin.Type),
                    () => new("zeroinitializer", builtin.Type));
                break;
            }
            case "part":
            {
                var present = F.Value($"extractvalue {T(args[1].Type)} {args[1].Ir}, 0");
                var given = F.Value($"extractvalue {T(args[1].Type)} {args[1].Ir}, 1");
                var length = RawCall("i64", "chi_list_length", "ptr " + receiver.Ir);
                var end = F.Value($"select i1 {present}, i64 {given}, i64 {length}");
                result = Own(RawCall("ptr", "chi_list_slice", "ptr " + receiver.Ir, "i64 " + args[0].Ir, "i64 " + end), receiver.Type);
                break;
            }
            case "slice":
            {
                var first = F.Value($"extractvalue {T(Types.Range)} {args[0].Ir}, 0");
                var last = F.Value($"extractvalue {T(Types.Range)} {args[0].Ir}, 1");
                var inclusive = F.Value($"extractvalue {T(Types.Range)} {args[0].Ir}, 2");
                var end = BranchValue(inclusive, Types.Int, () => new(Arithmetic(last, "1", Types.Int, "+"), Types.Int), () => new(last, Types.Int));
                result = Own(RawCall("ptr", "chi_list_slice", "ptr " + receiver.Ir, "i64 " + first, "i64 " + end.Ir), receiver.Type);
                break;
            }
            case "map": case "filter": case "reduce": case "find": case "any": case "all": case "count":
            case "contains": case "indexOf": case "sum": case "min": case "max": case "reversed":
                result = EmitListOperation(operation, receiver, args, builtin.Type, builtin.Span); break;
            case "join": result = JoinList(receiver, args[0]); break;
            case "sorted": case "sortBy": result = SortList(receiver, operation == "sortBy" ? args[0] : null,
                operation == "sortBy" ? args[1].Ir : "false", builtin.Span); break;
            default: throw new InvalidOperationException("unsupported list operation " + operation);
        }
        Release(receiver);
        foreach (var arg in args) { Release(arg); }
        ReleaseAnchors(anchorDepth);
        return result;
    }
    private Value RemoveElement(Place place, string index, TypeSymbol element)
    {
        var slot = F.Slot(T(element));
        RawCall("void", "chi_list_remove", "ptr " + place.Ir, "i64 " + index, "ptr " + slot);
        return Own(F.Value($"load {T(element)}, ptr {slot}"), element);
    }
    private Value Invoke(Value callback, IReadOnlyList<Value> args, SourceSpan span)
    {
        var code = F.Value($"extractvalue {{ ptr, ptr }} {callback.Ir}, 0");
        var env = F.Value($"extractvalue {{ ptr, ptr }} {callback.Ir}, 1");
        var arguments = new List<string> { "ptr " + env, "ptr " + current.Error };
        foreach (var arg in args) { arguments.Add(T(arg.Type) + " " + arg.Ir); arguments.Add("i1 true"); }
        var instruction = $"call {T(callback.Type.Result!)} {code}({string.Join(", ", arguments)})";
        var result = callback.Type.Result == Types.Void ? "zeroinitializer" : F.Value(instruction);
        if (callback.Type.Result == Types.Void) { F.Emit(instruction); }
        CheckError(span);
        return Own(result, callback.Type.Result!);
    }
    private Value NewList(TypeSymbol type) => Own(RawCall("ptr", "chi_list_new",
        "i64 " + Size(type.Element!), "ptr " + RetainHelper(type.Element!), "ptr " + ReleaseHelper(type.Element!)), type);
    private Value EmitListOperation(string operation, Value receiver, Value[] args, TypeSymbol resultType, SourceSpan span)
    {
        var resultSlot = F.Slot(T(resultType));
        if (NeedsRelease(resultType)) { current.Temps.Add(new(resultSlot, resultType)); }
        if (operation is "map" or "filter" or "reversed")
        { F.Emit($"store ptr {Take(NewList(resultType))}, ptr {resultSlot}"); }
        else if (operation == "reduce") { RetainRaw(args[0].Ir, args[0].Type); F.Emit($"store {T(resultType)} {args[0].Ir}, ptr {resultSlot}"); }
        else if (operation == "all") { F.Emit($"store i1 true, ptr {resultSlot}"); }
        else { F.Emit($"store {T(resultType)} zeroinitializer, ptr {resultSlot}"); }
        var cursor = F.Slot("i64");
        F.Emit($"store i64 0, ptr {cursor}");
        var length = RawCall("i64", "chi_list_length", "ptr " + receiver.Ir);
        var check = F.Fresh("list.check"); var body = F.Fresh("list.body"); var step = F.Fresh("list.step"); var end = F.Fresh("list.end");
        F.Branch(check);
        F.Mark(check);
        var at = F.Value($"load i64, ptr {cursor}");
        F.Branch(F.Value($"icmp slt i64 {at}, {length}"), body, end);
        F.Mark(body);
        var selected = operation == "reversed" ? F.Value($"sub i64 {F.Value($"sub i64 {length}, 1")}, {at}") : at;
        var address = RawCall("ptr", "chi_list_at", "ptr " + receiver.Ir, "i64 " + selected);
        var element = new Value(F.Value($"load {T(receiver.Type.Element!)}, ptr {address}"), receiver.Type.Element!);
        if (operation == "map")
        {
            var mapped = Invoke(args[0], [element], span);
            RawCall("void", "chi_list_push", "ptr " + resultSlot, "ptr " + Address(mapped));
            Release(mapped);
        }
        else if (operation == "reduce")
        {
            var accumulator = new Value(F.Value($"load {T(resultType)}, ptr {resultSlot}"), resultType);
            Store(new(resultSlot, resultType), Invoke(args[1], [accumulator, element], span));
        }
        else if (operation == "sum")
        { F.Emit($"store {T(resultType)} {Arithmetic(F.Value($"load {T(resultType)}, ptr {resultSlot}"), element.Ir, resultType, "+")}, ptr {resultSlot}"); }
        else if (operation == "reversed") { RawCall("void", "chi_list_push", "ptr " + resultSlot, "ptr " + address); }
        else if (operation is "min" or "max")
        {
            var previous = F.Value($"load {T(resultType)}, ptr {resultSlot}");
            var present = F.Value($"extractvalue {T(resultType)} {previous}, 0");
            var currentValue = F.Value($"extractvalue {T(resultType)} {previous}, 1");
            var better = BranchValue(present, Types.Bool, () => new(Compare(element.Ir, currentValue, element.Type, operation == "min" ? "<" : ">"), Types.Bool), () => new("true", Types.Bool));
            var update = F.Fresh("update");
            F.Branch(better.Ir, update, step);
            F.Mark(update);
            RetainRaw(element.Ir, element.Type);
            Store(new(resultSlot, resultType), Optional("true", Own(element.Ir, element.Type), resultType));
        }
        else
        {
            var predicate = operation is "contains" or "indexOf" ?
                new Value(Equal(element.Ir, args[0].Ir, element.Type), Types.Bool) : Invoke(args[0], [element], span);
            var matches = F.Fresh("matches"); var fails = F.Fresh("does.not.match");
            F.Branch(predicate.Ir, matches, fails);
            F.Mark(matches);
            if (operation == "filter") { RawCall("void", "chi_list_push", "ptr " + resultSlot, "ptr " + address); }
            else if (operation == "count") { F.Emit($"store i64 {Arithmetic(F.Value($"load i64, ptr {resultSlot}"), "1", Types.Int, "+")}, ptr {resultSlot}"); }
            else if (operation is "find" or "indexOf")
            {
                var found = operation == "find" ? Read(new(address, element.Type)) : new Value(at, Types.Int);
                Store(new(resultSlot, resultType), Optional("true", found, resultType));
                F.Branch(end);
            }
            else if (operation is "any" or "contains") { F.Emit($"store i1 true, ptr {resultSlot}"); F.Branch(end); }
            if (!F.Dead) { F.Branch(step); }
            F.Mark(fails);
            if (operation == "all") { F.Emit($"store i1 false, ptr {resultSlot}"); F.Branch(end); }
        }
        if (!F.Dead) { F.Branch(step); }
        F.Mark(step);
        F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {cursor}");
        F.Branch(check);
        F.Mark(end);
        return new(F.Value($"load {T(resultType)}, ptr {resultSlot}"), resultType, NeedsRelease(resultType) ? resultSlot : null);
    }

    private Value JoinList(Value list, Value separator)
    {
        var slot = F.Slot("ptr");
        F.Emit($"store ptr {String("")}, ptr {slot}");
        current.Temps.Add(new(slot, Types.String));
        var index = F.Slot("i64");
        F.Emit($"store i64 0, ptr {index}");
        var length = RawCall("i64", "chi_list_length", "ptr " + list.Ir);
        var check = F.Fresh("join.check"); var body = F.Fresh("join.body"); var end = F.Fresh("join.end");
        F.Branch(check);
        F.Mark(check);
        var at = F.Value($"load i64, ptr {index}");
        F.Branch(F.Value($"icmp slt i64 {at}, {length}"), body, end);
        F.Mark(body);
        var accumulator = new Value(F.Value($"load ptr, ptr {slot}"), Types.String, slot);
        accumulator = BranchValue(F.Value($"icmp sgt i64 {at}, 0"), Types.String, () =>
        {
            RetainRaw(separator.Ir, Types.String);
            return Append(accumulator, Own(separator.Ir, Types.String));
        }, () => Own(Take(accumulator), Types.String));
        var address = RawCall("ptr", "chi_list_at", "ptr " + list.Ir, "i64 " + at);
        var item = Read(new(address, Types.String));
        accumulator = Append(accumulator, item);
        F.Emit($"store ptr {Take(accumulator)}, ptr {slot}");
        F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {index}");
        F.Branch(check);
        F.Mark(end);
        return new(F.Value($"load ptr, ptr {slot}"), Types.String, slot);
    }

    private Value SortList(Value receiver, Value? key, string descending, SourceSpan span)
    {
        var length = RawCall("i64", "chi_list_length", "ptr " + receiver.Ir);
        var result = Own(RawCall("ptr", "chi_list_slice", "ptr " + receiver.Ir, "i64 0", "i64 " + length), receiver.Type);
        var keyType = key?.Type.Result ?? receiver.Type.Element!;
        Value keys;
        if (key is null) { keys = Own(RawCall("ptr", "chi_list_slice", "ptr " + receiver.Ir, "i64 0", "i64 " + length), receiver.Type); }
        else
        {
            keys = NewList(Types.List(keyType));
            var index = F.Slot("i64");
            F.Emit($"store i64 0, ptr {index}");
            var check = F.Fresh("keys.check"); var body = F.Fresh("keys.body"); var end = F.Fresh("keys.end");
            F.Branch(check);
            F.Mark(check);
            var keyIndex = F.Value($"load i64, ptr {index}");
            F.Branch(F.Value($"icmp slt i64 {keyIndex}, {length}"), body, end);
            F.Mark(body);
            var address = RawCall("ptr", "chi_list_at", "ptr " + receiver.Ir, "i64 " + keyIndex);
            var element = new Value(F.Value($"load {T(receiver.Type.Element!)}, ptr {address}"), receiver.Type.Element!);
            var mapped = Invoke(key, [element], span);
            RawCall("void", "chi_list_push", "ptr " + keys.Owner!, "ptr " + Address(mapped));
            Release(mapped);
            F.Emit($"store i64 {F.Value($"add i64 {keyIndex}, 1")}, ptr {index}");
            F.Branch(check);
            F.Mark(end);
            keys = keys with { Ir = F.Value($"load ptr, ptr {keys.Owner}") };
        }
        var outer = F.Slot("i64"); var cursor = F.Slot("i64");
        F.Emit($"store i64 1, ptr {outer}");
        var outerCheck = F.Fresh("sort.outer"); var innerCheck = F.Fresh("sort.inner");
        var compare = F.Fresh("sort.compare"); var swap = F.Fresh("sort.swap");
        var next = F.Fresh("sort.next"); var finished = F.Fresh("sort.end");
        F.Branch(outerCheck);
        F.Mark(outerCheck);
        var atOuter = F.Value($"load i64, ptr {outer}");
        F.Emit($"store i64 {atOuter}, ptr {cursor}");
        F.Branch(F.Value($"icmp slt i64 {atOuter}, {length}"), innerCheck, finished);
        F.Mark(innerCheck);
        var at = F.Value($"load i64, ptr {cursor}");
        F.Branch(F.Value($"icmp sgt i64 {at}, 0"), compare, next);
        F.Mark(compare);
        var previous = F.Value($"sub i64 {at}, 1");
        var leftAddress = RawCall("ptr", "chi_list_at", "ptr " + keys.Ir, "i64 " + previous);
        var rightAddress = RawCall("ptr", "chi_list_at", "ptr " + keys.Ir, "i64 " + at);
        var left = F.Value($"load {T(keyType)}, ptr {leftAddress}");
        var right = F.Value($"load {T(keyType)}, ptr {rightAddress}");
        var reorder = F.Value($"select i1 {descending}, i1 {Compare(left, right, keyType, "<")}, i1 {Compare(left, right, keyType, ">")}");
        F.Branch(reorder, swap, next);
        F.Mark(swap);
        SwapElements(result, previous, at);
        SwapElements(keys, previous, at);
        F.Emit($"store i64 {previous}, ptr {cursor}");
        F.Branch(innerCheck);
        F.Mark(next);
        F.Emit($"store i64 {F.Value($"add i64 {atOuter}, 1")}, ptr {outer}");
        F.Branch(outerCheck);
        F.Mark(finished);
        Release(keys);
        return result;
    }
    private void SwapElements(Value list, string first, string second)
    {
        var a = Read(new(RawCall("ptr", "chi_list_at", "ptr " + list.Ir, "i64 " + first), list.Type.Element!));
        var b = Read(new(RawCall("ptr", "chi_list_at", "ptr " + list.Ir, "i64 " + second), list.Type.Element!));
        RawCall("void", "chi_list_set", "ptr " + list.Owner!, "i64 " + first, "ptr " + Address(b));
        RawCall("void", "chi_list_set", "ptr " + list.Owner!, "i64 " + second, "ptr " + Address(a));
        Release(a); Release(b);
    }
}
