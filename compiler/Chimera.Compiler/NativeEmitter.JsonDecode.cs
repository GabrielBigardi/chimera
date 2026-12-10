using System.Numerics;

namespace Chimera.Compiler;

// Generated `static fromJson(text: string): T or JsonError` (11.9). Each decoder reads one value
// with the runtime's streaming reader, writes it to `%out` and returns whether it succeeded.
internal sealed partial class NativeEmitter
{
    private readonly Dictionary<string, (TypeSymbol Type, string Name)> jsonDecoders = new(StringComparer.Ordinal);
    private int emittedDecoders;

    private string JsonDecoder(TypeSymbol type)
    {
        var key = TypeKey(type);
        if (!jsonDecoders.TryGetValue(key, out var decoder))
        {
            decoder = (type, "chi.jsondecode." + jsonDecoders.Count);
            jsonDecoders.Add(key, decoder);
        }
        return Global(decoder.Name);
    }
    private bool EmitPendingDecoders()
    {
        if (emittedDecoders >= jsonDecoders.Count) { return false; }
        while (emittedDecoders < jsonDecoders.Count)
        {
            var (type, name) = jsonDecoders.Values.ElementAt(emittedDecoders++);
            current = new(null, new(name, "i1", "ptr %reader, ptr %out"), "null");
            var failure = F.Fresh("decode.failed");
            var value = DecodeCore(type, failure);
            if (!F.Dead)
            {
                F.Emit($"store {T(type)} {Take(value)}, ptr %out");
                CleanupAll();
                F.Emit("ret i1 true");
            }
            F.Mark(failure);
            CleanupAll();
            F.Emit("ret i1 false");
            functions.Add(F.ToString());
        }
        return true;
    }
    private void CheckReader(string failure)
    {
        var ok = F.Fresh("decode.ok");
        F.Branch(F.Value($"icmp ne i32 {RawCall("i32", "chi_json_failed", "ptr %reader")}, 0"), failure, ok);
        F.Mark(ok);
    }
    private void FailDecode(string message, string failure)
    {
        RawCall("void", "chi_json_fail", "ptr %reader", "ptr " + String(message));
        F.Branch(failure);
    }
    // Decodes a nested value through its own decoder, returning an owned value.
    private Value DecodeNested(TypeSymbol type, string failure)
    {
        var slot = F.Slot(T(type));
        var ok = F.Value($"call i1 {JsonDecoder(type)}(ptr %reader, ptr {slot})");
        var next = F.Fresh("decode.next");
        F.Branch(ok, next, failure);
        F.Mark(next);
        return Own(F.Value($"load {T(type)}, ptr {slot}"), type);
    }
    private Value DecodeCore(TypeSymbol type, string failure)
    {
        switch (type.Kind)
        {
            case TypeKind.Boolean:
            {
                var raw = RawCall("i32", "chi_json_read_bool", "ptr %reader");
                CheckReader(failure);
                return new(F.Value($"icmp ne i32 {raw}, 0"), type);
            }
            case TypeKind.Integer:
            {
                var minimum = type.Unsigned ? BigInteger.Zero : -(BigInteger.One << (type.Bits - 1));
                var maximum = type.Unsigned ? (type.Bits == 64 ? BigInteger.MinusOne : (BigInteger.One << type.Bits) - 1) : (BigInteger.One << (type.Bits - 1)) - 1;
                var raw = RawCall("i64", "chi_json_read_int", "ptr %reader", "i64 " + minimum, "i64 " + maximum, "i32 " + (type.Unsigned ? 1 : 0));
                CheckReader(failure);
                return new(type.Bits == 64 ? raw : F.Value($"trunc i64 {raw} to {T(type)}"), type);
            }
            case TypeKind.Float:
            {
                var raw = RawCall("double", "chi_json_read_float", "ptr %reader");
                CheckReader(failure);
                return new(type.Bits == 64 ? raw : F.Value($"fptrunc double {raw} to float"), type);
            }
            case TypeKind.Character:
            {
                var raw = RawCall("i64", "chi_json_read_char", "ptr %reader");
                CheckReader(failure);
                return new(F.Value($"trunc i64 {raw} to i32"), type);
            }
            case TypeKind.String:
            {
                var text = Own(RawCall("ptr", "chi_json_read_string", "ptr %reader"), type);
                CheckReader(failure);
                return text;
            }
            case TypeKind.Optional:
            {
                var isNull = F.Value($"icmp eq i64 {RawCall("i64", "chi_json_peek", "ptr %reader")}, 0");
                var slot = F.Slot(T(type));
                current.Temps.Add(new(slot, type));
                var none = F.Fresh("decode.none"); var some = F.Fresh("decode.some"); var end = F.Fresh("decode.optional");
                F.Branch(isNull, none, some);
                F.Mark(none);
                RawCall("i32", "chi_json_read_null", "ptr %reader");
                F.Branch(end);
                F.Mark(some);
                var inner = DecodeNested(type.Element!, failure);
                var present = F.Value($"insertvalue {T(type)} zeroinitializer, i1 true, 0");
                F.Emit($"store {T(type)} {F.Value($"insertvalue {T(type)} {present}, {T(inner.Type)} {Take(inner)}, 1")}, ptr {slot}");
                F.Branch(end);
                F.Mark(end);
                return new(F.Value($"load {T(type)}, ptr {slot}"), type, slot);
            }
            case TypeKind.List: case TypeKind.Set:
            {
                var collection = type.Kind == TypeKind.List ? NewList(type) : Own(NewMap(type), type);
                var begun = RawCall("i32", "chi_json_begin_array", "ptr %reader");
                var start = F.Fresh("decode.items");
                F.Branch(F.Value($"icmp ne i32 {begun}, 0"), start, failure);
                F.Mark(start);
                DecodeItems((index, done) =>
                {
                    var element = DecodeNested(type.Element!, failure);
                    if (type.Kind == TypeKind.List) { RawCall("void", "chi_list_push", "ptr " + collection.Owner!, "ptr " + Address(element)); }
                    else { RawCall("void", "chi_map_put", "ptr " + collection.Owner!, "ptr " + Address(element), "ptr null"); }
                    Release(element);
                }, failure);
                return collection with { Ir = F.Value($"load ptr, ptr {collection.Owner}") };
            }
            case TypeKind.Array: case TypeKind.Tuple:
            {
                var elements = type.Kind == TypeKind.Array ? Enumerable.Repeat(type.Element!, type.Length).ToArray() : type.Elements.ToArray();
                var begun = RawCall("i32", "chi_json_begin_array", "ptr %reader");
                var start = F.Fresh("decode.tuple");
                F.Branch(F.Value($"icmp ne i32 {begun}, 0"), start, failure);
                F.Mark(start);
                var slot = F.Slot(T(type));
                current.Temps.Add(new(slot, type));
                for (var index = 0; index < elements.Length; index++)
                {
                    var more = RawCall("i32", "chi_json_next_item", "ptr %reader", "i64 " + index);
                    var item = F.Fresh("decode.element"); var missing = F.Fresh("decode.short");
                    F.Branch(F.Value($"icmp ne i32 {more}, 0"), item, missing);
                    F.Mark(missing);
                    FailDecode($"expected {elements.Length} elements", failure);
                    F.Mark(item);
                    var element = DecodeNested(elements[index], failure);
                    F.Emit($"store {T(elements[index])} {Take(element)}, ptr {F.Value($"getelementptr {T(type)}, ptr {slot}, i32 0, i32 {index}")}");
                }
                var extra = RawCall("i32", "chi_json_next_item", "ptr %reader", "i64 " + elements.Length);
                var tooLong = F.Fresh("decode.long"); var complete = F.Fresh("decode.complete");
                F.Branch(F.Value($"icmp ne i32 {extra}, 0"), tooLong, complete);
                F.Mark(tooLong);
                FailDecode($"expected {elements.Length} elements", failure);
                F.Mark(complete);
                CheckReader(failure);
                return new(F.Value($"load {T(type)}, ptr {slot}"), type, slot);
            }
            case TypeKind.Map:
            {
                var map = Own(NewMap(type), type);
                var begun = RawCall("i32", "chi_json_begin_object", "ptr %reader");
                var start = F.Fresh("decode.members");
                F.Branch(F.Value($"icmp ne i32 {begun}, 0"), start, failure);
                F.Mark(start);
                DecodeMembers((key, _) =>
                {
                    var value = DecodeNested(type.Elements[1], failure);
                    RawCall("void", "chi_map_put", "ptr " + map.Owner!, "ptr " + Address(key), "ptr " + Address(value));
                    Release(value);
                }, failure);
                return map with { Ir = F.Value($"load ptr, ptr {map.Owner}") };
            }
            case TypeKind.Struct: return DecodeFields(type, type.Fields, failure, null);
            case TypeKind.Enum:
            {
                if (type.Cases.All(item => item.Fields.Count == 0))
                {
                    var name = Own(RawCall("ptr", "chi_json_read_string", "ptr %reader"), Types.String);
                    CheckReader(failure);
                    return EnumByName(type, name, failure, item => new(F.Value($"insertvalue {T(type)} zeroinitializer, i32 {item.Tag}, 0"), type));
                }
                // Find the "case" member first, then decode the object again for that case's fields.
                var position = RawCall("i64", "chi_json_position", "ptr %reader");
                var begun = RawCall("i32", "chi_json_begin_object", "ptr %reader");
                var start = F.Fresh("decode.case");
                F.Branch(F.Value($"icmp ne i32 {begun}, 0"), start, failure);
                F.Mark(start);
                var nameSlot = F.Slot("ptr");
                current.Temps.Add(new(nameSlot, Types.String));
                DecodeMembers((key, _) =>
                {
                    var isCase = F.Value($"icmp eq i32 {RawCall("i32", "chi_string_compare", "ptr " + key.Ir, "ptr " + String("case"))}, 0");
                    var read = F.Fresh("decode.case.name"); var skip = F.Fresh("decode.case.skip"); var next = F.Fresh("decode.case.next");
                    F.Branch(isCase, read, skip);
                    F.Mark(read);
                    var text = Own(RawCall("ptr", "chi_json_read_string", "ptr %reader"), Types.String);
                    Store(new(nameSlot, Types.String), text);
                    F.Branch(next);
                    F.Mark(skip);
                    RawCall("i32", "chi_json_skip", "ptr %reader");
                    F.Branch(next);
                    F.Mark(next);
                    CheckReader(failure);
                }, failure);
                var found = F.Value($"load ptr, ptr {nameSlot}");
                var known = F.Fresh("decode.case.known");
                var missingCase = F.Fresh("decode.case.missing");
                F.Branch(F.Value($"icmp eq ptr {found}, null"), missingCase, known);
                F.Mark(missingCase);
                FailDecode("expected a \"case\" member", failure);
                F.Mark(known);
                RawCall("void", "chi_json_seek", "ptr %reader", "i64 " + position);
                return EnumByName(type, new(found, Types.String), failure, item =>
                {
                    if (item.Fields.Count == 0)
                    {
                        RawCall("i32", "chi_json_skip", "ptr %reader");
                        CheckReader(failure);
                        return new(F.Value($"insertvalue {T(type)} zeroinitializer, i32 {item.Tag}, 0"), type);
                    }
                    var payloadType = PayloadType(item);
                    var payload = DecodeFields(payloadType, item.Fields, failure, "case");
                    var box = RawCall("ptr", "chi_alloc", "i64 " + Size(payloadType), "ptr " + DestroyHelper(payloadType));
                    F.Emit($"store {T(payloadType)} {Take(payload)}, ptr {RawCall("ptr", "chi_data", "ptr " + box)}");
                    var result = F.Value($"insertvalue {T(type)} zeroinitializer, i32 {item.Tag}, 0");
                    return Own(F.Value($"insertvalue {T(type)} {result}, ptr {box}, 1"), type);
                });
            }
            default: throw new InvalidOperationException("this type can't be decoded from JSON");
        }
    }
    private Value EnumByName(TypeSymbol type, Value name, string failure, Func<EnumCaseSymbol, Value> build)
    {
        var slot = F.Slot(T(type));
        if (NeedsRelease(type)) { current.Temps.Add(new(slot, type)); }
        var end = F.Fresh("decode.enum");
        foreach (var item in type.Cases)
        {
            var hit = F.Fresh("decode.hit"); var next = F.Fresh("decode.miss");
            F.Branch(F.Value($"icmp eq i32 {RawCall("i32", "chi_string_compare", "ptr " + name.Ir, "ptr " + String(item.Name))}, 0"), hit, next);
            F.Mark(hit);
            var value = build(item);
            F.Emit($"store {T(type)} {Take(value)}, ptr {slot}");
            F.Branch(end);
            F.Mark(next);
        }
        FailDecode($"unknown case of {type.Declaration!.Name}", failure);
        F.Mark(end);
        return new(F.Value($"load {T(type)}, ptr {slot}"), type, NeedsRelease(type) ? slot : null);
    }
    private void DecodeItems(Action<string, string> body, string failure)
    {
        var index = F.Slot("i64");
        F.Emit($"store i64 0, ptr {index}");
        var check = F.Fresh("decode.check"); var item = F.Fresh("decode.item"); var end = F.Fresh("decode.end");
        F.Branch(check);
        F.Mark(check);
        var at = F.Value($"load i64, ptr {index}");
        var more = RawCall("i32", "chi_json_next_item", "ptr %reader", "i64 " + at);
        F.Branch(F.Value($"icmp ne i32 {more}, 0"), item, end);
        F.Mark(item);
        body(at, end);
        F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {index}");
        F.Branch(check);
        F.Mark(end);
        CheckReader(failure);
    }
    private void DecodeMembers(Action<Value, string> body, string failure)
    {
        var index = F.Slot("i64");
        F.Emit($"store i64 0, ptr {index}");
        var check = F.Fresh("decode.member.check"); var member = F.Fresh("decode.member"); var end = F.Fresh("decode.member.end");
        F.Branch(check);
        F.Mark(check);
        var at = F.Value($"load i64, ptr {index}");
        var key = RawCall("ptr", "chi_json_next_key", "ptr %reader", "i64 " + at);
        F.Branch(F.Value($"icmp ne ptr {key}, null"), member, end);
        F.Mark(member);
        var owned = Own(key, Types.String);
        body(owned, end);
        Release(owned);
        F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {index}");
        F.Branch(check);
        F.Mark(end);
        CheckReader(failure);
    }
    // Objects match members to fields by name; unknown members are skipped and missing optional fields are null.
    private Value DecodeFields(TypeSymbol type, IReadOnlyList<FieldSymbol> fields, string failure, string? ignored)
    {
        var begun = RawCall("i32", "chi_json_begin_object", "ptr %reader");
        var start = F.Fresh("decode.fields");
        F.Branch(F.Value($"icmp ne i32 {begun}, 0"), start, failure);
        F.Mark(start);
        var slots = fields.Select(field => F.Slot(T(field.Type))).ToArray();
        var seen = fields.Select(_ => F.Slot("i1")).ToArray();
        for (var index = 0; index < fields.Count; index++)
        {
            if (NeedsRelease(fields[index].Type)) { current.Temps.Add(new(slots[index], fields[index].Type)); }
        }
        DecodeMembers((key, _) =>
        {
            var done = F.Fresh("decode.field.done");
            for (var index = 0; index < fields.Count; index++)
            {
                var hit = F.Fresh("decode.field"); var next = F.Fresh("decode.field.next");
                F.Branch(F.Value($"icmp eq i32 {RawCall("i32", "chi_string_compare", "ptr " + key.Ir, "ptr " + String(fields[index].Name))}, 0"), hit, next);
                F.Mark(hit);
                var value = DecodeNested(fields[index].Type, failure);
                Store(new(slots[index], fields[index].Type), value);
                F.Emit($"store i1 true, ptr {seen[index]}");
                F.Branch(done);
                F.Mark(next);
            }
            RawCall("i32", "chi_json_skip", "ptr %reader");
            F.Branch(done);
            F.Mark(done);
            CheckReader(failure);
        }, failure);
        var result = "zeroinitializer";
        for (var index = 0; index < fields.Count; index++)
        {
            if (fields[index].Default is { } fallback)
            {
                var present = F.Fresh("decode.present"); var absent = F.Fresh("decode.default");
                F.Branch(F.Value($"load i1, ptr {seen[index]}"), present, absent);
                F.Mark(absent);
                Store(new(slots[index], fields[index].Type), EmitExpression(fallback));
                F.Branch(present);
                F.Mark(present);
            }
            else if (fields[index].Type.Kind != TypeKind.Optional)
            {
                var present = F.Fresh("decode.present"); var absent = F.Fresh("decode.absent");
                F.Branch(F.Value($"load i1, ptr {seen[index]}"), present, absent);
                F.Mark(absent);
                FailDecode($"missing field \"{fields[index].Name}\"", failure);
                F.Mark(present);
            }
        }
        // Every field is present before any value moves out of its slot, so a failure leaks nothing.
        for (var index = 0; index < fields.Count; index++)
        {
            var value = F.Value($"load {T(fields[index].Type)}, ptr {slots[index]}");
            F.Emit($"store {T(fields[index].Type)} zeroinitializer, ptr {slots[index]}");
            result = F.Value($"insertvalue {T(type)} {result}, {T(fields[index].Type)} {value}, {index}");
        }
        _ = ignored;
        return Own(result, type);
    }

    private Value EmitJsonDecode(BoundBuiltin builtin)
    {
        var text = EmitExpression(builtin.Arguments[0]);
        var type = builtin.TypeArgument!;
        var reader = RawCall("ptr", "chi_json_reader_new", "ptr " + text.Ir);
        var slot = F.Slot(T(type));
        var ok = F.Value($"call i1 {JsonDecoder(type)}(ptr {reader}, ptr {slot})");
        var finished = BranchValue(ok, Types.Bool, () => new(F.Value($"icmp ne i32 {RawCall("i32", "chi_json_finish", "ptr " + reader)}, 0"), Types.Bool), () => new("false", Types.Bool));
        var failed = F.Fresh("json.failed"); var ready = F.Fresh("json.ready");
        F.Branch(finished.Ir, ready, failed);
        F.Mark(failed);
        var reason = Own(RawCall("ptr", "chi_json_message", "ptr " + reader), Types.String);
        RawCall("void", "chi_json_reader_free", "ptr " + reader);
        // A successful decode can still fail at trailing text: release what it built.
        var keep = F.Fresh("json.partial"); var skip = F.Fresh("json.empty");
        F.Branch(ok, keep, skip);
        F.Mark(keep);
        ReleaseRaw(F.Value($"load {T(type)}, ptr {slot}"), type);
        F.Branch(skip);
        F.Mark(skip);
        var errorType = B.JsonErrorType!;
        var error = MakeCase(errorType.Cases[0], reason);
        var box = ErrorBox(error);
        F.Emit($"store ptr {box}, ptr {current.Error}");
        ErrorFrame(box, builtin.Span, true);
        PropagateError();
        F.Mark(ready);
        RawCall("void", "chi_json_reader_free", "ptr " + reader);
        Release(text);
        return Own(F.Value($"load {T(type)}, ptr {slot}"), type);
    }
}
