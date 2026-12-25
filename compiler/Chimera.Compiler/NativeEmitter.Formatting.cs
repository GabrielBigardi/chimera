namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    private readonly Dictionary<string, (TypeSymbol Type, bool Nested, bool ErrorName, string Name)> formatters = [];
    private Value ToText(Value value, bool nested = false, bool errorName = false)
    {
        if (errorName && Override(value.Type, "message", 0) is { Kind: FunctionKind.Property } message && message.ReturnType == Types.String)
        { return CallMember(message, value); }
        if (errorName && MessageField(value.Type) is { } own)
        {
            if (value.Type.Kind == TypeKind.Class) { return Read(new(ClassFieldAddress(value.Ir, value.Type, own.Index), own.Type)); }
            var text = F.Value($"extractvalue {T(value.Type)} {value.Ir}, {own.Index}");
            RetainRaw(text, own.Type);
            return Own(text, own.Type);
        }
        if (Override(value.Type, "toString", 0) is { } custom && custom.ReturnType == Types.String && !errorName)
        { return CallMember(custom, value); }
        if (value.Type.Kind == TypeKind.Interface)
        {
            var box = F.Value($"extractvalue {{ ptr, ptr }} {value.Ir}, 0");
            var table = F.Value($"extractvalue {{ ptr, ptr }} {value.Ir}, 1");
            var format = F.Value($"load ptr, ptr {table}");
            return Own(F.Value($"call ptr {format}(ptr {box})"), Types.String);
        }
        if (value.Type.Kind is not (TypeKind.List or TypeKind.Struct or TypeKind.Tuple or TypeKind.Enum or TypeKind.Optional or TypeKind.Map or TypeKind.Set or TypeKind.Array or TypeKind.Class))
        { return ToTextCore(value, nested, errorName); }
        var key = TypeKey(value.Type) + ":" + nested + ":" + errorName;
        if (!formatters.TryGetValue(key, out var formatter))
        {
            formatter = (value.Type, nested, errorName, "chi.format." + formatters.Count);
            formatters.Add(key, formatter);
        }
        return Own(F.Value($"call ptr {Global(formatter.Name)}({T(value.Type)} {value.Ir})"), Types.String);
    }
    // An error's own message can be a field as well as a property, as for any interface (13.2).
    private static FieldSymbol? MessageField(TypeSymbol type) => type.IsError && type.Kind is TypeKind.Struct or TypeKind.Class ?
        type.Fields.FirstOrDefault(field => field.Name == "message" && field.Type == Types.String && field.Syntax?.Private != true) : null;
    private void EmitFormatter((TypeSymbol Type, bool Nested, bool ErrorName, string Name) formatter)
    {
        current = new(null, new(formatter.Name, "ptr", T(formatter.Type) + " %value"), "null");
        var text = ToTextCore(new("%value", formatter.Type), formatter.Nested, formatter.ErrorName);
        var result = Take(text);
        CleanupAll();
        F.Emit("ret ptr " + result);
        functions.Add(F.ToString());
    }
    private Value ToTextCore(Value value, bool nested, bool errorName)
    {
        var type = value.Type;
        switch (type.Kind)
        {
            case TypeKind.Null: return Own(String("null"), Types.String);
            // `print` refuses these, but they can be inside a value behind an interface, in an object's
            // field, or what a type parameter stands for.
            case TypeKind.Function: return Own(String("<function>"), Types.String);
            case TypeKind.Task: return Own(String("<task>"), Types.String);
            case TypeKind.Range: return Own(String("<range>"), Types.String);
            case TypeKind.String:
                if (nested) { return Own(RawCall("ptr", "chi_string_quote", "ptr " + value.Ir), Types.String); }
                RetainRaw(value.Ir, type);
                return Own(value.Ir, type);
            case TypeKind.Boolean:
                return Own(RawCall("ptr", "chi_bool_string", "i32 " + F.Value($"zext i1 {value.Ir} to i32")), Types.String);
            case TypeKind.Character: return Own(RawCall("ptr", "chi_char_string", "i32 " + value.Ir), Types.String);
            case TypeKind.Integer:
            {
                var number = type.Bits == 64 ? value.Ir : F.Value($"{(type.Unsigned ? "zext" : "sext")} {T(type)} {value.Ir} to i64");
                return Own(RawCall("ptr", type.Unsigned ? "chi_uint_string" : "chi_int_string", "i64 " + number), Types.String);
            }
            case TypeKind.Float:
            {
                var number = type.Bits == 64 ? value.Ir : F.Value($"fpext float {value.Ir} to double");
                return Own(RawCall("ptr", "chi_float_string", "double " + number, "i32 " + type.Bits), Types.String);
            }
            case TypeKind.Error: return Own(RawCall("ptr", "chi_error_message", "ptr " + value.Ir), Types.String);
            case TypeKind.Optional:
            {
                var flag = HasValue(value.Ir, type);
                return BranchValue(flag, Types.String,
                    () => ToText(new(ValueOf(value.Ir, type), type.Element!), nested, errorName),
                    () => Own(String("null"), Types.String));
            }
            case TypeKind.Map: case TypeKind.Set: return MapText(value, nested);
            case TypeKind.Array:
            {
                var result = Own(String("["), Types.String);
                for (var index = 0; index < type.Length; index++)
                {
                    if (index > 0) { result = Append(result, Own(String(", "), Types.String)); }
                    result = Append(result, ToText(new(F.Value($"extractvalue {T(type)} {value.Ir}, {index}"), type.Element!), true));
                }
                return Append(result, Own(String("]"), Types.String));
            }
            case TypeKind.Class:
            {
                var entered = RawCall("i32", "chi_format_enter", "ptr " + value.Ir);
                return BranchValue(F.Value($"icmp ne i32 {entered}, 0"), Types.String, () =>
                {
                    var result = Own(String(type.Declaration!.Name + "("), Types.String);
                    for (var index = 0; index < type.Fields.Count; index++)
                    {
                        if (index > 0) { result = Append(result, Own(String(", "), Types.String)); }
                        result = Append(result, Own(String(type.Fields[index].Name + ": "), Types.String));
                        if (type.Fields[index].Weak) { result = Append(result, Own(String("<weak>"), Types.String)); continue; }
                        var field = F.Value($"load {T(type.Fields[index].Type)}, ptr {ClassFieldAddress(value.Ir, type, index)}");
                        result = Append(result, ToText(new(field, type.Fields[index].Type), true));
                    }
                    RawCall("void", "chi_format_leave", "ptr " + value.Ir);
                    return Append(result, Own(String(")"), Types.String));
                }, () => Own(String("<cycle>"), Types.String));
            }
            case TypeKind.Pointer: return Own(RawCall("ptr", "chi_pointer_string", "ptr " + value.Ir), Types.String);
            case TypeKind.Struct:
            case TypeKind.Tuple:
            {
                var fields = type.Kind == TypeKind.Struct ? type.Fields.Select(field => field.Type).ToArray() : type.Elements.ToArray();
                var result = Own(String(type.Kind == TypeKind.Struct ? type.Declaration!.Name + "(" : "("), Types.String);
                for (var index = 0; index < fields.Length; index++)
                {
                    if (index > 0) { result = Append(result, Own(String(", "), Types.String)); }
                    if (type.Kind == TypeKind.Struct) { result = Append(result, Own(String(type.Fields[index].Name + ": "), Types.String)); }
                    var field = F.Value($"extractvalue {T(type)} {value.Ir}, {index}");
                    result = Append(result, ToText(new(field, fields[index]), true));
                }
                return Append(result, Own(String(")"), Types.String));
            }
            case TypeKind.Enum:
            {
                var slot = F.Slot("ptr");
                current.Temps.Add(new(slot, Types.String));
                var tag = F.Value($"extractvalue {T(type)} {value.Ir}, 0");
                var end = F.Fresh("enum.text");
                foreach (var item in type.Cases)
                {
                    var body = F.Fresh("case.text");
                    var next = F.Fresh("next.case");
                    F.Branch(F.Value($"icmp eq i32 {tag}, {item.Tag}"), body, next);
                    F.Mark(body);
                    var result = Own(String((errorName ? type.Declaration!.Name + "." : "") + item.Name + (item.Fields.Count > 0 ? "(" : "")), Types.String);
                    if (item.Fields.Count > 0)
                    {
                        var payload = RawCall("ptr", "chi_data", "ptr " + F.Value($"extractvalue {T(type)} {value.Ir}, 1"));
                        var tuple = PayloadType(item);
                        var data = F.Value($"load {T(tuple)}, ptr {payload}");
                        for (var index = 0; index < item.Fields.Count; index++)
                        {
                            if (index > 0) { result = Append(result, Own(String(", "), Types.String)); }
                            result = Append(result, Own(String(item.Fields[index].Name + ": "), Types.String));
                            var field = F.Value($"extractvalue {T(tuple)} {data}, {index}");
                            result = Append(result, ToText(new(field, item.Fields[index].Type), true));
                        }
                        result = Append(result, Own(String(")"), Types.String));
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
            case TypeKind.List:
            {
                var result = Own(String("["), Types.String);
                var slot = F.Slot("ptr");
                F.Emit($"store ptr {Take(result)}, ptr {slot}");
                current.Temps.Add(new(slot, Types.String));
                var index = F.Slot("i64");
                F.Emit($"store i64 0, ptr {index}");
                var length = RawCall("i64", "chi_list_length", "ptr " + value.Ir);
                var check = F.Fresh("format.check"); var body = F.Fresh("format.item"); var end = F.Fresh("format.end");
                F.Branch(check);
                F.Mark(check);
                var at = F.Value($"load i64, ptr {index}");
                F.Branch(F.Value($"icmp slt i64 {at}, {length}"), body, end);
                F.Mark(body);
                var accumulator = new Value(F.Value($"load ptr, ptr {slot}"), Types.String, slot);
                accumulator = BranchValue(F.Value($"icmp sgt i64 {at}, 0"), Types.String,
                    () => Append(accumulator, Own(String(", "), Types.String)),
                    () => Own(Take(accumulator), Types.String));
                var address = RawCall("ptr", "chi_list_at", "ptr " + value.Ir, "i64 " + at);
                var element = F.Value($"load {T(type.Element!)}, ptr {address}");
                accumulator = Append(accumulator, ToText(new(element, type.Element!), true));
                F.Emit($"store ptr {Take(accumulator)}, ptr {slot}");
                F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {index}");
                F.Branch(check);
                F.Mark(end);
                return Append(new(F.Value($"load ptr, ptr {slot}"), Types.String, slot), Own(String("]"), Types.String));
            }
            default: throw new InvalidOperationException("value can't be formatted");
        }
    }
    // Appends in place when `left` is the only reference to its text, so text built a piece at a
    // time, such as `toJson()` of a long list, takes time in proportion to its length.
    private Value Append(Value left, Value right)
    {
        if (left.Owner is null) { RetainRaw(left.Ir, Types.String); }
        var joined = RawCall("ptr", "chi_string_append", "ptr " + Take(left), "ptr " + right.Ir);
        Release(right);
        return Own(joined, Types.String);
    }
    private string Location(SourceSpan span)
    {
        var source = current.Symbol!.Module.Syntax.Source;
        var (line, column, _) = source.GetLine(span);
        return source.Path + ":" + line + ":" + column + ": ";
    }
    private void FailAssertion(SourceSpan span, Value message)
    {
        var text = Append(Own(String(Location(span)), Types.String), message);
        RawCall("void", "chi_trap_string", "ptr " + text.Ir);
        F.Emit("unreachable");
    }
}
