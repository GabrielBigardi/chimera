namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    // `T?` of a reference type (a string, list, map, set, object, error or task) is a pointer,
    // null for none, since those are never null; other optionals are a flag and the value. `T*?` is a
    // pointer too, so C can read and write one through its address as it does its own pointers (19.6).
    private static bool Nullable(TypeSymbol type) => type.Kind == TypeKind.Optional && (type.Element!.Heap || type.Element.Kind == TypeKind.Pointer);
    private string HasValue(string optional, TypeSymbol type) =>
        Nullable(type) ? F.Value($"icmp ne ptr {optional}, null") : F.Value($"extractvalue {T(type)} {optional}, 0");
    private string ValueOf(string optional, TypeSymbol type) =>
        Nullable(type) ? optional : F.Value($"extractvalue {T(type)} {optional}, 1");
    // `value`, which the optional takes, as a `T?` holding it.
    private string Wrap(string value, TypeSymbol type) => Nullable(type) ? value :
        F.Value($"insertvalue {T(type)} {F.Value($"insertvalue {T(type)} zeroinitializer, i1 true, 0")}, {T(type.Element!)} {value}, 1");
    // The address of the value inside the optional stored at `address`.
    private string ValueAddress(string address, TypeSymbol type) =>
        Nullable(type) ? address : F.Value($"getelementptr {T(type)}, ptr {address}, i32 0, i32 1");

    private int Helper(TypeSymbol type)
    {
        var key = TypeKey(type);
        if (!helperTypes.TryGetValue(key, out var item))
        { item = (type, helperTypes.Count); helperTypes.Add(key, item); }
        return item.Id;
    }
    private static string TypeKey(TypeSymbol type) => type.Kind switch
    {
        TypeKind.Struct or TypeKind.Enum or TypeKind.Class or TypeKind.Interface when type.Declaration is not null =>
            type.Kind + ":" + type.Module!.Syntax.Key + "." + type.Declaration.Name + (type.Arguments.Count > 0 ? "<" + string.Join(",", type.Arguments.Select(TypeKey)) + ">" : ""),
        TypeKind.Optional or TypeKind.List or TypeKind.Set or TypeKind.Task or TypeKind.Pointer => type.Kind + ":" + TypeKey(type.Element!),
        TypeKind.Array => "array" + type.Length + ":" + TypeKey(type.Element!),
        TypeKind.Tuple or TypeKind.Map => type.Kind + ":" + string.Join(";", type.Elements.Select(TypeKey)),
        TypeKind.Function => "function:" + string.Join(";", type.Elements.Select(TypeKey)) + "=>" + TypeKey(type.Result!),
        _ => type.Kind + ":" + type.Name + (type.Arguments.Count > 0 ? "<" + string.Join(",", type.Arguments.Select(TypeKey)) + ">" : "")
    };
    private string RetainHelper(TypeSymbol type) => NeedsRelease(type) ? Global("chi.retain." + Helper(type)) : "null";
    private string ReleaseHelper(TypeSymbol type) => NeedsRelease(type) ? Global("chi.release." + Helper(type)) : "null";
    private string DestroyHelper(TypeSymbol type) => NeedsRelease(type) ? Global("chi.destroy." + Helper(type)) : "null";
    private void RetainRaw(string value, TypeSymbol type) => MemoryRaw(value, type, true);
    private void ReleaseRaw(string value, TypeSymbol type) => MemoryRaw(value, type, false);
    private void MemoryRaw(string value, TypeSymbol type, bool retain)
    {
        if (!NeedsRelease(type) || F.Dead) { return; }
        var operation = retain ? "chi_retain" : "chi_release";
        // Values that are one reference, or null, are counted directly.
        if (type.Heap || Nullable(type)) { RawCall("void", operation, "ptr " + value); return; }
        if (type.Kind is TypeKind.Enum or TypeKind.Function or TypeKind.Interface)
        {
            RawCall("void", operation, "ptr " + F.Value($"extractvalue {T(type)} {value}, {(type.Kind == TypeKind.Interface ? 0 : 1)}"));
            return;
        }
        // Others go through their type's helper, which takes the value's address: a slot each
        // function keeps for that type, since the helper is done with it when it returns.
        var address = F.Scratch(T(type));
        F.Emit($"store {T(type)} {value}, ptr {address}");
        F.Emit($"call void {(retain ? RetainHelper(type) : ReleaseHelper(type))}(ptr {address})");
    }
    private void EmitTypeHelpers(TypeSymbol type, int id)
    {
        for (var operation = 0; operation < 2; operation++)
        {
            current = new(null, new("chi." + (operation == 0 ? "retain." : "release.") + id, "void", "ptr %address"), "null");
            EmitMemory(type, "%address", operation == 0);
            F.Emit("ret void");
            functions.Add(F.ToString());
        }
        current = new(null, new("chi.destroy." + id, "void", "ptr %object"), "null");
        var data = RawCall("ptr", "chi_data", "ptr %object");
        F.Emit($"call void {Global("chi.release." + id)}(ptr {data})");
        F.Emit("ret void");
        functions.Add(F.ToString());
        current = new(null, new("chi.equal." + id, "i1", "ptr %left, ptr %right"), "null");
        var first = F.Value($"load {T(type)}, ptr %left");
        var second = F.Value($"load {T(type)}, ptr %right");
        var equal = EmitEqualRaw(first, second, type);
        F.Emit("ret i1 " + equal);
        functions.Add(F.ToString());
    }
    private void EmitMemory(TypeSymbol type, string address, bool retain)
    {
        if (!NeedsRelease(type)) { return; }
        var operation = retain ? "chi_retain" : "chi_release";
        if (type.Heap || Nullable(type))
        {
            RawCall("void", operation, "ptr " + F.Value($"load ptr, ptr {address}"));
            return;
        }
        if (type.Kind is TypeKind.Enum or TypeKind.Function or TypeKind.Interface)
        {
            var field = F.Value($"getelementptr {T(type)}, ptr {address}, i32 0, i32 {(type.Kind == TypeKind.Interface ? 0 : 1)}");
            RawCall("void", operation, "ptr " + F.Value($"load ptr, ptr {field}"));
            return;
        }
        if (type.Kind == TypeKind.Array)
        {
            EachArrayElement(address, type, element => F.Emit($"call void {(retain ? RetainHelper(type.Element!) : ReleaseHelper(type.Element!))}(ptr {element})"));
            return;
        }
        if (type.Kind == TypeKind.Optional)
        {
            var flag = F.Value($"getelementptr {T(type)}, ptr {address}, i32 0, i32 0");
            var present = F.Value($"load i1, ptr {flag}");
            var yes = F.Fresh("present");
            var end = F.Fresh("optional");
            F.Branch(present, yes, end);
            F.Mark(yes);
            var element = F.Value($"getelementptr {T(type)}, ptr {address}, i32 0, i32 1");
            F.Emit($"call void {(retain ? RetainHelper(type.Element!) : ReleaseHelper(type.Element!))}(ptr {element})");
            F.Branch(end);
            F.Mark(end);
            return;
        }
        var fields = type.Kind == TypeKind.Struct ? type.Fields.Select(field => field.Type).ToArray() : type.Elements.ToArray();
        for (var index = 0; index < fields.Length; index++)
        {
            if (!NeedsRelease(fields[index])) { continue; }
            var field = F.Value($"getelementptr {T(type)}, ptr {address}, i32 0, i32 {index}");
            F.Emit($"call void {(retain ? RetainHelper(fields[index]) : ReleaseHelper(fields[index]))}(ptr {field})");
        }
    }
    private string Equal(string left, string right, TypeSymbol type)
    {
        if (type == Types.Null) { return "true"; }
        if (type.Kind is TypeKind.Boolean or TypeKind.Integer or TypeKind.Character)
        { return F.Value($"icmp eq {T(type)} {left}, {right}"); }
        if (type.Kind is TypeKind.Pointer or TypeKind.Class) { return F.Value($"icmp eq ptr {left}, {right}"); }
        if (type.Kind == TypeKind.Float) { return F.Value($"fcmp oeq {T(type)} {left}, {right}"); }
        var first = F.Slot(T(type)); var second = F.Slot(T(type));
        F.Emit($"store {T(type)} {left}, ptr {first}"); F.Emit($"store {T(type)} {right}, ptr {second}");
        return F.Value($"call i1 {Global("chi.equal." + Helper(type))}(ptr {first}, ptr {second})");
    }
    private string EmitEqualRaw(string left, string right, TypeSymbol type)
    {
        if (type.Kind is TypeKind.Boolean or TypeKind.Integer or TypeKind.Character or TypeKind.Float) { return Equal(left, right, type); }
        if (type.Kind == TypeKind.String)
        {
            var result = RawCall("i32", "chi_string_compare", "ptr " + left, "ptr " + right);
            return F.Value($"icmp eq i32 {result}, 0");
        }
        if (type.Kind == TypeKind.Null) { return "true"; }
        if (type.Kind == TypeKind.Optional)
        {
            var first = HasValue(left, type);
            var second = HasValue(right, type);
            return BranchValue(F.Value($"icmp eq i1 {first}, {second}"), Types.Bool,
                () => BranchValue(first, Types.Bool,
                    () => new(Equal(ValueOf(left, type), ValueOf(right, type), type.Element!), Types.Bool),
                    () => new("true", Types.Bool)),
                () => new("false", Types.Bool)).Ir;
        }
        if (type.Kind == TypeKind.Enum)
        {
            var first = F.Value($"extractvalue {T(type)} {left}, 0");
            var second = F.Value($"extractvalue {T(type)} {right}, 0");
            return BranchValue(F.Value($"icmp eq i32 {first}, {second}"), Types.Bool, () =>
            {
                var result = F.Slot("i1");
                F.Emit($"store i1 true, ptr {result}");
                var end = F.Fresh("enum.equal");
                foreach (var item in type.Cases.Where(item => item.Fields.Count > 0))
                {
                    var compare = F.Fresh("case");
                    var next = F.Fresh("next");
                    F.Branch(F.Value($"icmp eq i32 {first}, {item.Tag}"), compare, next);
                    F.Mark(compare);
                    var a = RawCall("ptr", "chi_data", "ptr " + F.Value($"extractvalue {T(type)} {left}, 1"));
                    var b = RawCall("ptr", "chi_data", "ptr " + F.Value($"extractvalue {T(type)} {right}, 1"));
                    var payload = PayloadType(item);
                    var valueA = F.Value($"load {T(payload)}, ptr {a}");
                    var valueB = F.Value($"load {T(payload)}, ptr {b}");
                    F.Emit($"store i1 {Equal(valueA, valueB, payload)}, ptr {result}");
                    F.Branch(end);
                    F.Mark(next);
                }
                F.Branch(end);
                F.Mark(end);
                return new(F.Value($"load i1, ptr {result}"), Types.Bool);
            }, () => new("false", Types.Bool)).Ir;
        }
        if (type.Kind == TypeKind.List)
        {
            var firstLength = RawCall("i64", "chi_list_length", "ptr " + left);
            var secondLength = RawCall("i64", "chi_list_length", "ptr " + right);
            return BranchValue(F.Value($"icmp eq i64 {firstLength}, {secondLength}"), Types.Bool, () =>
            {
                var index = F.Slot("i64");
                var result = F.Slot("i1");
                F.Emit($"store i1 true, ptr {result}");
                var check = F.Fresh("check"); var body = F.Fresh("element"); var end = F.Fresh("list.equal");
                F.Branch(check);
                F.Mark(check);
                var at = F.Value($"load i64, ptr {index}");
                F.Branch(F.Value($"icmp slt i64 {at}, {firstLength}"), body, end);
                F.Mark(body);
                var a = RawCall("ptr", "chi_list_at", "ptr " + left, "i64 " + at);
                var b = RawCall("ptr", "chi_list_at", "ptr " + right, "i64 " + at);
                var element = type.Element!;
                var same = Equal(F.Value($"load {T(element)}, ptr {a}"), F.Value($"load {T(element)}, ptr {b}"), element);
                F.Emit($"store i1 {same}, ptr {result}");
                var next = F.Fresh("increment");
                F.Branch(same, next, end);
                F.Mark(next);
                F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {index}");
                F.Branch(check);
                F.Mark(end);
                return new(F.Value($"load i1, ptr {result}"), Types.Bool);
            }, () => new("false", Types.Bool)).Ir;
        }
        if (type.Kind is TypeKind.Map or TypeKind.Set) { return MapEqual(left, right, type); }
        if (type.Kind is TypeKind.Pointer or TypeKind.Class) { return Equal(left, right, type); }
        if (type.Kind == TypeKind.Array)
        {
            var result = "true";
            for (var index = 0; index < type.Length; index++)
            {
                var first = F.Value($"extractvalue {T(type)} {left}, {index}");
                var second = F.Value($"extractvalue {T(type)} {right}, {index}");
                result = F.Value($"and i1 {result}, {Equal(first, second, type.Element!)}");
            }
            return result;
        }
        if (type.Kind is TypeKind.Struct or TypeKind.Tuple)
        {
            var fields = type.Kind == TypeKind.Struct ? type.Fields.Select(field => field.Type).ToArray() : type.Elements.ToArray();
            var result = "true";
            for (var index = 0; index < fields.Length; index++)
            {
                var first = F.Value($"extractvalue {T(type)} {left}, {index}");
                var second = F.Value($"extractvalue {T(type)} {right}, {index}");
                result = F.Value($"and i1 {result}, {Equal(first, second, fields[index])}");
            }
            return result;
        }
        return "false";
    }
    private static TypeSymbol PayloadType(EnumCaseSymbol item) => Types.Tuple(item.Fields.Select(field => field.Type).ToArray());
}
