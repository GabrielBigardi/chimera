namespace Chimera.Compiler;

// Generated `toJson()` (11.9): compact JSON with fields in declaration order.
internal sealed partial class NativeEmitter
{
    private readonly Dictionary<string, (TypeSymbol Type, string Name)> jsonEncoders = new(StringComparer.Ordinal);
    private int emittedJson;

    private Value JsonText(Value value)
    {
        var type = value.Type;
        switch (type.Kind)
        {
            case TypeKind.Boolean: return Own(RawCall("ptr", "chi_bool_string", "i32 " + F.Value($"zext i1 {value.Ir} to i32")), Types.String);
            case TypeKind.Integer:
            {
                var number = type.Bits == 64 ? value.Ir : F.Value($"{(type.Unsigned ? "zext" : "sext")} {T(type)} {value.Ir} to i64");
                return Own(RawCall("ptr", type.Unsigned ? "chi_uint_string" : "chi_int_string", "i64 " + number), Types.String);
            }
            case TypeKind.Float:
            {
                var number = type.Bits == 64 ? value.Ir : F.Value($"fpext float {value.Ir} to double");
                return Own(RawCall("ptr", "chi_json_float", "double " + number, "i32 " + type.Bits), Types.String);
            }
            case TypeKind.Character:
            {
                var text = Own(RawCall("ptr", "chi_char_string", "i32 " + value.Ir), Types.String);
                var quoted = Own(RawCall("ptr", "chi_json_quote", "ptr " + text.Ir), Types.String);
                Release(text);
                return quoted;
            }
            case TypeKind.String: return Own(RawCall("ptr", "chi_json_quote", "ptr " + value.Ir), Types.String);
        }
        var key = TypeKey(type);
        if (!jsonEncoders.TryGetValue(key, out var encoder))
        {
            encoder = (type, "chi.json." + jsonEncoders.Count);
            jsonEncoders.Add(key, encoder);
        }
        return Own(F.Value($"call ptr {Global(encoder.Name)}({T(type)} {value.Ir})"), Types.String);
    }
    private bool EmitPendingJson()
    {
        if (emittedJson >= jsonEncoders.Count) { return false; }
        while (emittedJson < jsonEncoders.Count)
        {
            var (type, name) = jsonEncoders.Values.ElementAt(emittedJson++);
            current = new(null, new(name, "ptr", T(type) + " %value"), "null");
            var text = JsonCore(new("%value", type));
            var result = Take(text);
            CleanupAll();
            F.Emit("ret ptr " + result);
            functions.Add(F.ToString());
        }
        return true;
    }
    private Value Text(string literal) => Own(String(literal), Types.String);
    private Value JsonCore(Value value)
    {
        var type = value.Type;
        switch (type.Kind)
        {
            case TypeKind.Optional:
            {
                var flag = F.Value($"extractvalue {T(type)} {value.Ir}, 0");
                return BranchValue(flag, Types.String, () => JsonText(new(F.Value($"extractvalue {T(type)} {value.Ir}, 1"), type.Element!)), () => Text("null"));
            }
            case TypeKind.Struct:
            {
                var result = Text("{");
                for (var index = 0; index < type.Fields.Count; index++)
                {
                    result = Append(result, Text((index > 0 ? "," : "") + "\"" + JsonEscape(type.Fields[index].Name) + "\":"));
                    result = Append(result, JsonText(new(F.Value($"extractvalue {T(type)} {value.Ir}, {index}"), type.Fields[index].Type)));
                }
                return Append(result, Text("}"));
            }
            case TypeKind.Tuple: case TypeKind.Array:
            {
                var count = type.Kind == TypeKind.Tuple ? type.Elements.Count : type.Length;
                var result = Text("[");
                for (var index = 0; index < count; index++)
                {
                    if (index > 0) { result = Append(result, Text(",")); }
                    result = Append(result, JsonText(new(F.Value($"extractvalue {T(type)} {value.Ir}, {index}"), type.Kind == TypeKind.Tuple ? type.Elements[index] : type.Element!)));
                }
                return Append(result, Text("]"));
            }
            case TypeKind.Enum:
            {
                var plain = type.Cases.All(item => item.Fields.Count == 0);
                var slot = F.Slot("ptr");
                current.Temps.Add(new(slot, Types.String));
                var tag = F.Value($"extractvalue {T(type)} {value.Ir}, 0");
                var end = F.Fresh("json.enum");
                foreach (var item in type.Cases)
                {
                    var body = F.Fresh("json.case"); var next = F.Fresh("json.next");
                    F.Branch(F.Value($"icmp eq i32 {tag}, {item.Tag}"), body, next);
                    F.Mark(body);
                    Value result;
                    if (plain) { result = Text("\"" + JsonEscape(item.Name) + "\""); }
                    else
                    {
                        result = Text("{\"case\":\"" + JsonEscape(item.Name) + "\"");
                        if (item.Fields.Count > 0)
                        {
                            var payload = PayloadType(item);
                            var data = F.Value($"load {T(payload)}, ptr {RawCall("ptr", "chi_data", "ptr " + F.Value($"extractvalue {T(type)} {value.Ir}, 1"))}");
                            for (var index = 0; index < item.Fields.Count; index++)
                            {
                                result = Append(result, Text(",\"" + JsonEscape(item.Fields[index].Name) + "\":"));
                                result = Append(result, JsonText(new(F.Value($"extractvalue {T(payload)} {data}, {index}"), item.Fields[index].Type)));
                            }
                        }
                        result = Append(result, Text("}"));
                    }
                    F.Emit($"store ptr {Take(result)}, ptr {slot}");
                    F.Branch(end);
                    F.Mark(next);
                }
                RawCall("void", "chi_trap_string", "ptr " + String("invalid enum tag"));
                F.Emit("unreachable");
                F.Mark(end);
                return new(F.Value($"load ptr, ptr {slot}"), Types.String, slot);
            }
            case TypeKind.List: case TypeKind.Set: case TypeKind.Map:
            {
                var isMap = type.Kind == TypeKind.Map;
                var slot = F.Slot("ptr");
                F.Emit($"store ptr {Take(Text(isMap ? "{" : "["))}, ptr {slot}");
                current.Temps.Add(new(slot, Types.String));
                var index = F.Slot("i64");
                F.Emit($"store i64 0, ptr {index}");
                var length = type.Kind == TypeKind.List ? RawCall("i64", "chi_list_length", "ptr " + value.Ir) : RawCall("i64", "chi_map_length", "ptr " + value.Ir);
                var check = F.Fresh("json.check"); var body = F.Fresh("json.item"); var end = F.Fresh("json.end");
                F.Branch(check);
                F.Mark(check);
                var at = F.Value($"load i64, ptr {index}");
                F.Branch(F.Value($"icmp slt i64 {at}, {length}"), body, end);
                F.Mark(body);
                var accumulator = new Value(F.Value($"load ptr, ptr {slot}"), Types.String, slot);
                accumulator = BranchValue(F.Value($"icmp sgt i64 {at}, 0"), Types.String, () => Append(accumulator, Text(",")), () => Own(Take(accumulator), Types.String));
                if (isMap)
                {
                    var keyAddress = RawCall("ptr", "chi_map_key_at", "ptr " + value.Ir, "i64 " + at);
                    accumulator = Append(accumulator, JsonText(new(F.Value($"load ptr, ptr {keyAddress}"), Types.String)));
                    accumulator = Append(accumulator, Text(":"));
                    var valueAddress = RawCall("ptr", "chi_map_value_at", "ptr " + value.Ir, "i64 " + at);
                    accumulator = Append(accumulator, JsonText(new(F.Value($"load {T(type.Elements[1])}, ptr {valueAddress}"), type.Elements[1])));
                }
                else
                {
                    var address = type.Kind == TypeKind.List ? RawCall("ptr", "chi_list_at", "ptr " + value.Ir, "i64 " + at) : RawCall("ptr", "chi_map_key_at", "ptr " + value.Ir, "i64 " + at);
                    accumulator = Append(accumulator, JsonText(new(F.Value($"load {T(type.Element!)}, ptr {address}"), type.Element!)));
                }
                F.Emit($"store ptr {Take(accumulator)}, ptr {slot}");
                F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {index}");
                F.Branch(check);
                F.Mark(end);
                return Append(new(F.Value($"load ptr, ptr {slot}"), Types.String, slot), Text(isMap ? "}" : "]"));
            }
            default: throw new InvalidOperationException("value can't be converted to JSON");
        }
    }
    private static string JsonEscape(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}
