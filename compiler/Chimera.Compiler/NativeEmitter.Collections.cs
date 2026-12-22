namespace Chimera.Compiler;

// Maps and sets share an insertion-ordered hash table in the runtime; fixed-size arrays are inline values (6.8, 6.9).
internal sealed partial class NativeEmitter
{
    private readonly Dictionary<string, (TypeSymbol Type, int Id)> hashTypes = new(StringComparer.Ordinal);
    private int emittedHashes;

    private int HashHelper(TypeSymbol type)
    {
        var key = TypeKey(type);
        if (!hashTypes.TryGetValue(key, out var item)) { item = (type, hashTypes.Count); hashTypes.Add(key, item); }
        return item.Id;
    }
    private string HashFunction(TypeSymbol type) => Global("chi.hash." + HashHelper(type));
    private string EqualFunction(TypeSymbol type) => Global("chi.equal32." + HashHelper(type));
    private bool EmitPendingCollections()
    {
        if (emittedHashes >= hashTypes.Count) { return false; }
        while (emittedHashes < hashTypes.Count)
        {
            var (type, id) = hashTypes.Values.ElementAt(emittedHashes++);
            current = new(null, new("chi.hash." + id, "i64", "ptr %address"), "null");
            var value = F.Value($"load {T(type)}, ptr %address");
            F.Emit("ret i64 " + Hash(value, type));
            functions.Add(F.ToString());
            current = new(null, new("chi.equal32." + id, "i32", "ptr %left, ptr %right"), "null");
            var equal = Equal(F.Value($"load {T(type)}, ptr %left"), F.Value($"load {T(type)}, ptr %right"), type);
            F.Emit("ret i32 " + F.Value($"zext i1 {equal} to i32"));
            functions.Add(F.ToString());
        }
        return true;
    }
    private string Combine(string hash, string next) => F.Value($"xor i64 {F.Value($"mul i64 {hash}, 1000003")}, {next}");
    private string Hash(string value, TypeSymbol type)
    {
        switch (type.Kind)
        {
            case TypeKind.Boolean: case TypeKind.Integer: case TypeKind.Character:
            {
                var wide = type.Bits == 64 ? value : F.Value($"{(type.Unsigned || type.Kind == TypeKind.Boolean ? "zext" : "sext")} {T(type)} {value} to i64");
                return RawCall("i64", "chi_hash_int", "i64 " + wide);
            }
            case TypeKind.String: return RawCall("i64", "chi_string_hash", "ptr " + value);
            case TypeKind.Pointer: return RawCall("i64", "chi_hash_int", "i64 " + F.Value($"ptrtoint ptr {value} to i64"));
            case TypeKind.Optional:
            {
                var flag = HasValue(value, type);
                return BranchValue(flag, Types.Int, () => new(Combine("1", HashNested(ValueOf(value, type), type.Element!)), Types.Int), () => new("0", Types.Int)).Ir;
            }
            case TypeKind.Struct: case TypeKind.Tuple:
            {
                var fields = type.Kind == TypeKind.Struct ? type.Fields.Select(field => field.Type).ToArray() : type.Elements.ToArray();
                var hash = "17";
                for (var index = 0; index < fields.Length; index++) { hash = Combine(hash, HashNested(F.Value($"extractvalue {T(type)} {value}, {index}"), fields[index])); }
                return hash;
            }
            case TypeKind.Array:
            {
                var hash = "17";
                for (var index = 0; index < type.Length; index++) { hash = Combine(hash, HashNested(F.Value($"extractvalue {T(type)} {value}, {index}"), type.Element!)); }
                return hash;
            }
            case TypeKind.Enum:
            {
                var tag = F.Value($"extractvalue {T(type)} {value}, 0");
                var slot = F.Slot("i64");
                F.Emit($"store i64 {F.Value($"zext i32 {tag} to i64")}, ptr {slot}");
                var end = F.Fresh("hash.enum");
                foreach (var item in type.Cases.Where(item => item.Fields.Count > 0))
                {
                    var body = F.Fresh("hash.case"); var next = F.Fresh("hash.next");
                    F.Branch(F.Value($"icmp eq i32 {tag}, {item.Tag}"), body, next);
                    F.Mark(body);
                    var payload = PayloadType(item);
                    var data = RawCall("ptr", "chi_data", "ptr " + F.Value($"extractvalue {T(type)} {value}, 1"));
                    F.Emit($"store i64 {Combine(F.Value($"load i64, ptr {slot}"), HashNested(F.Value($"load {T(payload)}, ptr {data}"), payload))}, ptr {slot}");
                    F.Branch(end);
                    F.Mark(next);
                }
                F.Branch(end);
                F.Mark(end);
                return F.Value($"load i64, ptr {slot}");
            }
            case TypeKind.List:
            {
                var slot = F.Slot("i64");
                F.Emit($"store i64 17, ptr {slot}");
                EachElement(value, type, (element, _) => F.Emit($"store i64 {Combine(F.Value($"load i64, ptr {slot}"), HashNested(element, type.Element!))}, ptr {slot}"));
                return F.Value($"load i64, ptr {slot}");
            }
            case TypeKind.Set: case TypeKind.Map: return RawCall("i64", "chi_map_length", "ptr " + value);
            default: return "0";
        }
    }
    // Nested values of composite types call their own hash function, so recursive types terminate.
    private string HashNested(string value, TypeSymbol type)
    {
        if (type.Kind is TypeKind.Boolean or TypeKind.Integer or TypeKind.Character or TypeKind.String or TypeKind.Pointer) { return Hash(value, type); }
        var slot = F.Slot(T(type));
        F.Emit($"store {T(type)} {value}, ptr {slot}");
        return F.Value($"call i64 {HashFunction(type)}(ptr {slot})");
    }
    // Visits each element of a list, set or map (as a key) by value, without retaining it.
    private void EachElement(string collection, TypeSymbol type, Action<string, string> body)
    {
        var index = F.Slot("i64");
        F.Emit($"store i64 0, ptr {index}");
        var length = type.Kind == TypeKind.List ? RawCall("i64", "chi_list_length", "ptr " + collection) : RawCall("i64", "chi_map_length", "ptr " + collection);
        var check = F.Fresh("each.check"); var item = F.Fresh("each.item"); var end = F.Fresh("each.end");
        F.Branch(check);
        F.Mark(check);
        var at = F.Value($"load i64, ptr {index}");
        F.Branch(F.Value($"icmp slt i64 {at}, {length}"), item, end);
        F.Mark(item);
        var address = type.Kind == TypeKind.List ? RawCall("ptr", "chi_list_at", "ptr " + collection, "i64 " + at) : RawCall("ptr", "chi_map_key_at", "ptr " + collection, "i64 " + at);
        var element = type.Kind == TypeKind.Map ? type.Elements[0] : type.Element!;
        body(F.Value($"load {T(element)}, ptr {address}"), at);
        F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {index}");
        F.Branch(check);
        F.Mark(end);
    }
    private string NewMap(TypeSymbol type)
    {
        var key = type.Kind == TypeKind.Map ? type.Elements[0] : type.Element!;
        var value = type.Kind == TypeKind.Map ? type.Elements[1] : null;
        return RawCall("ptr", "chi_map_new", "i64 " + Size(key), "i64 " + (value is null ? "0" : Size(value)),
            "ptr " + RetainHelper(key), "ptr " + ReleaseHelper(key), "ptr " + (value is null ? "null" : RetainHelper(value)), "ptr " + (value is null ? "null" : ReleaseHelper(value)),
            "ptr " + HashFunction(key), "ptr " + EqualFunction(key));
    }
    private Value EmitMapLiteral(BoundAggregate aggregate)
    {
        var values = aggregate.Values.Select(EmitExpression).ToArray();
        var map = Own(NewMap(aggregate.Type), aggregate.Type);
        if (aggregate.Type.Kind == TypeKind.Map)
        {
            for (var index = 0; index < values.Length; index += 2)
            {
                RawCall("void", "chi_map_put", "ptr " + map.Owner!, "ptr " + Address(values[index]), "ptr " + Address(values[index + 1]));
                Release(values[index]); Release(values[index + 1]);
            }
        }
        else
        {
            foreach (var value in values) { RawCall("void", "chi_map_put", "ptr " + map.Owner!, "ptr " + Address(value), "ptr null"); Release(value); }
        }
        return map with { Ir = F.Value($"load ptr, ptr {map.Owner}") };
    }
    private Value EmitMapBuiltin(BoundBuiltin builtin, string operation)
    {
        var mutating = operation is "remove" or "clear" or "add";
        var anchorDepth = current.Anchors.Count;
        var find = mutating ? PlaceBefore(builtin.Receiver!, builtin.Arguments) : null;
        // An operation that changes the collection only needs its place.
        var receiver = mutating ? new Value("null", builtin.Receiver!.Type) : EmitExpression(builtin.Receiver!);
        var args = new Value[builtin.Arguments.Count];
        foreach (var index in builtin.EvaluationOrder ?? Enumerable.Range(0, args.Length).ToArray()) { args[index] = EmitExpression(builtin.Arguments[index]); }
        var place = find?.Invoke();
        var type = receiver.Type;
        var isMap = type.Kind == TypeKind.Map;
        Value result;
        switch (operation)
        {
            case "length": result = new(RawCall("i64", "chi_map_length", "ptr " + receiver.Ir), Types.Int); break;
            case "isEmpty": result = new(F.Value($"icmp eq i64 {RawCall("i64", "chi_map_length", "ptr " + receiver.Ir)}, 0"), Types.Bool); break;
            case "get":
            {
                var found = RawCall("ptr", "chi_map_find", "ptr " + receiver.Ir, "ptr " + Address(args[0]));
                result = BranchValue(F.Value($"icmp ne ptr {found}, null"), builtin.Type,
                    () => Optional("true", Read(new(found, type.Elements[1])), builtin.Type), () => new("zeroinitializer", builtin.Type));
                break;
            }
            case "containsKey": case "contains":
                result = new(F.Value($"icmp ne ptr {RawCall("ptr", "chi_map_find", "ptr " + receiver.Ir, "ptr " + Address(args[0]))}, null"), Types.Bool); break;
            case "add": RawCall("void", "chi_map_put", "ptr " + place!.Ir, "ptr " + Address(args[0]), "ptr null"); result = new("zeroinitializer", Types.Void); break;
            case "clear": RawCall("void", "chi_map_clear", "ptr " + place!.Ir); result = new("zeroinitializer", Types.Void); break;
            case "remove":
                if (isMap)
                {
                    var slot = F.Slot(T(type.Elements[1]));
                    var removed = RawCall("i32", "chi_map_remove", "ptr " + place!.Ir, "ptr " + Address(args[0]), "ptr " + slot);
                    var value = new Value(F.Value($"load {T(type.Elements[1])}, ptr {slot}"), type.Elements[1]);
                    result = BranchValue(F.Value($"icmp ne i32 {removed}, 0"), builtin.Type, () => Optional("true", Own(value.Ir, value.Type), builtin.Type), () => new("zeroinitializer", builtin.Type));
                }
                else
                {
                    var removed = RawCall("i32", "chi_map_remove", "ptr " + place!.Ir, "ptr " + Address(args[0]), "ptr null");
                    result = new(F.Value($"icmp ne i32 {removed}, 0"), Types.Bool);
                }
                break;
            case "keys": case "values":
            {
                var element = operation == "keys" ? type.Elements[0] : type.Elements[1];
                var list = NewList(Types.List(element));
                var index = F.Slot("i64");
                F.Emit($"store i64 0, ptr {index}");
                var length = RawCall("i64", "chi_map_length", "ptr " + receiver.Ir);
                var check = F.Fresh("keys.check"); var body = F.Fresh("keys.body"); var end = F.Fresh("keys.end");
                F.Branch(check);
                F.Mark(check);
                var at = F.Value($"load i64, ptr {index}");
                F.Branch(F.Value($"icmp slt i64 {at}, {length}"), body, end);
                F.Mark(body);
                var address = RawCall("ptr", operation == "keys" ? "chi_map_key_at" : "chi_map_value_at", "ptr " + receiver.Ir, "i64 " + at);
                RawCall("void", "chi_list_push", "ptr " + list.Owner!, "ptr " + address);
                F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {index}");
                F.Branch(check);
                F.Mark(end);
                result = list with { Ir = F.Value($"load ptr, ptr {list.Owner}") };
                break;
            }
            case "union": case "intersection": case "difference":
            {
                var other = args[0];
                var set = Own(NewMap(type), type);
                if (operation == "union")
                {
                    EachElement(receiver.Ir, type, (element, _) => RawCall("void", "chi_map_put", "ptr " + set.Owner!, "ptr " + Address(new(element, type.Element!)), "ptr null"));
                    EachElement(other.Ir, type, (element, _) => RawCall("void", "chi_map_put", "ptr " + set.Owner!, "ptr " + Address(new(element, type.Element!)), "ptr null"));
                }
                else
                {
                    EachElement(receiver.Ir, type, (element, _) =>
                    {
                        var address = Address(new(element, type.Element!));
                        var found = F.Value($"icmp ne ptr {RawCall("ptr", "chi_map_find", "ptr " + other.Ir, "ptr " + address)}, null");
                        var keep = operation == "intersection" ? found : F.Value($"xor i1 {found}, true");
                        var add = F.Fresh("set.add"); var skip = F.Fresh("set.skip");
                        F.Branch(keep, add, skip);
                        F.Mark(add);
                        RawCall("void", "chi_map_put", "ptr " + set.Owner!, "ptr " + address, "ptr null");
                        F.Branch(skip);
                        F.Mark(skip);
                    });
                }
                result = set with { Ir = F.Value($"load ptr, ptr {set.Owner}") };
                break;
            }
            default: throw new InvalidOperationException("unsupported map operation " + operation);
        }
        if (!mutating) { Release(receiver); }
        foreach (var arg in args) { Release(arg); }
        ReleaseAnchors(anchorDepth);
        return result;
    }
    private string MapEqual(string left, string right, TypeSymbol type)
    {
        var values = type.Kind == TypeKind.Map ? EqualFunction(type.Elements[1]) : "null";
        return F.Value($"icmp ne i32 {RawCall("i32", "chi_map_equal", "ptr " + left, "ptr " + right, "ptr " + values)}, 0");
    }
    private Value MapText(Value value, bool _)
    {
        var type = value.Type;
        var isMap = type.Kind == TypeKind.Map;
        var slot = F.Slot("ptr");
        F.Emit($"store ptr {Take(Own(String("["), Types.String))}, ptr {slot}");
        current.Temps.Add(new(slot, Types.String));
        var index = F.Slot("i64");
        F.Emit($"store i64 0, ptr {index}");
        var length = RawCall("i64", "chi_map_length", "ptr " + value.Ir);
        var check = F.Fresh("map.text.check"); var body = F.Fresh("map.text.item"); var end = F.Fresh("map.text.end");
        F.Branch(check);
        F.Mark(check);
        var at = F.Value($"load i64, ptr {index}");
        F.Branch(F.Value($"icmp slt i64 {at}, {length}"), body, end);
        F.Mark(body);
        var accumulator = new Value(F.Value($"load ptr, ptr {slot}"), Types.String, slot);
        accumulator = BranchValue(F.Value($"icmp sgt i64 {at}, 0"), Types.String, () => Append(accumulator, Own(String(", "), Types.String)), () => Own(Take(accumulator), Types.String));
        var key = type.Kind == TypeKind.Map ? type.Elements[0] : type.Element!;
        accumulator = Append(accumulator, ToText(new(F.Value($"load {T(key)}, ptr {RawCall("ptr", "chi_map_key_at", "ptr " + value.Ir, "i64 " + at)}"), key), true));
        if (isMap)
        {
            accumulator = Append(accumulator, Own(String(": "), Types.String));
            accumulator = Append(accumulator, ToText(new(F.Value($"load {T(type.Elements[1])}, ptr {RawCall("ptr", "chi_map_value_at", "ptr " + value.Ir, "i64 " + at)}"), type.Elements[1]), true));
        }
        F.Emit($"store ptr {Take(accumulator)}, ptr {slot}");
        F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {index}");
        F.Branch(check);
        F.Mark(end);
        var closing = isMap ? BranchValue(F.Value($"icmp eq i64 {length}, 0"), Types.String, () => Own(String(":]"), Types.String), () => Own(String("]"), Types.String)) : Own(String("]"), Types.String);
        return Append(new(F.Value($"load ptr, ptr {slot}"), Types.String, slot), closing);
    }

    // Fixed-size arrays live inline; indexing checks bounds like lists do.
    private string ArrayElementAddress(string arrayAddress, TypeSymbol type, string index)
    {
        TrapIf(F.Value($"or i1 {F.Value($"icmp slt i64 {index}, 0")}, {F.Value($"icmp sge i64 {index}, {type.Length}")}"), "array index out of range");
        return F.Value($"getelementptr {T(type)}, ptr {arrayAddress}, i64 0, i64 {index}");
    }
    private Value FilledArray(Value element, TypeSymbol type)
    {
        var slot = F.Slot(T(type));
        var index = F.Slot("i64");
        F.Emit($"store i64 0, ptr {index}");
        var check = F.Fresh("fill.check"); var body = F.Fresh("fill.body"); var end = F.Fresh("fill.end");
        F.Branch(check);
        F.Mark(check);
        var at = F.Value($"load i64, ptr {index}");
        F.Branch(F.Value($"icmp slt i64 {at}, {type.Length}"), body, end);
        F.Mark(body);
        RetainRaw(element.Ir, element.Type);
        F.Emit($"store {T(element.Type)} {element.Ir}, ptr {F.Value($"getelementptr {T(type)}, ptr {slot}, i64 0, i64 {at}")}");
        F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {index}");
        F.Branch(check);
        F.Mark(end);
        Release(element);
        return Own(F.Value($"load {T(type)}, ptr {slot}"), type);
    }
    private void EachArrayElement(string address, TypeSymbol type, Action<string> body)
    {
        var index = F.Slot("i64");
        F.Emit($"store i64 0, ptr {index}");
        var check = F.Fresh("array.check"); var item = F.Fresh("array.item"); var end = F.Fresh("array.end");
        F.Branch(check);
        F.Mark(check);
        var at = F.Value($"load i64, ptr {index}");
        F.Branch(F.Value($"icmp slt i64 {at}, {type.Length}"), item, end);
        F.Mark(item);
        body(F.Value($"getelementptr {T(type)}, ptr {address}, i64 0, i64 {at}"));
        F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {index}");
        F.Branch(check);
        F.Mark(end);
    }
}
