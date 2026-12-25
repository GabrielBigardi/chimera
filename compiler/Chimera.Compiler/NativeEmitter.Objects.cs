using System.Globalization;

namespace Chimera.Compiler;

// Classes, weak references, interface values with function tables, and C interop (13.4, 14, 19).
internal sealed partial class NativeEmitter
{
    private Binder B => unit.Binder;
    private readonly Dictionary<string, (TypeSymbol Type, string Raw)> classDestroys = new(StringComparer.Ordinal);
    private readonly List<(TypeSymbol Type, string Raw)> classDestroyQueue = [];
    private readonly Dictionary<string, string> vtableNames = new(StringComparer.Ordinal);
    private readonly List<(VTable Table, string Name)> vtableQueue = [];
    private int emittedFormatters, emittedHelpers, emittedClassDestroys, emittedVtables;

    private bool EmitPendingHelpers()
    {
        var progress = false;
        while (true)
        {
            if (emittedFormatters < formatters.Count) { EmitFormatter(formatters.Values.ElementAt(emittedFormatters++)); progress = true; continue; }
            if (emittedHelpers < helperTypes.Count) { var helper = helperTypes.Values.ElementAt(emittedHelpers++); EmitTypeHelpers(helper.Type, helper.Id); progress = true; continue; }
            if (emittedClassDestroys < classDestroyQueue.Count) { EmitClassDestroy(classDestroyQueue[emittedClassDestroys++]); progress = true; continue; }
            if (emittedVtables < vtableQueue.Count) { EmitVTable(vtableQueue[emittedVtables++]); progress = true; continue; }
            if (EmitPendingCollections() || EmitPendingJson() || EmitPendingDecoders() || EmitPendingTasks() || EmitPendingComparators()) { progress = true; continue; }
            return progress;
        }
    }

    // Class objects start with hidden words before their fields: one that points at their weak
    // cell and lock once they need either (chi_object_extra), and in debug builds one for the
    // leak report (leaks.c).
    private int HiddenWords => release ? 1 : 2;
    private string ClassType(TypeSymbol type) => LayoutName(type, "chi.class.", classTypes);
    private static string SizeOf(string llvmType) => $"ptrtoint (ptr getelementptr ({llvmType}, ptr null, i32 1) to i64)";
    private string ClassFieldAddress(string instance, TypeSymbol type, int index)
    {
        var data = RawCall("ptr", "chi_data", "ptr " + instance);
        return F.Value($"getelementptr {ClassType(type)}, ptr {data}, i32 0, i32 {index + HiddenWords}");
    }
    private string ClassDestroy(TypeSymbol type)
    {
        var key = TypeKey(type);
        if (!classDestroys.TryGetValue(key, out var entry))
        {
            entry = (type, "chi.class.destroy." + key);
            classDestroys.Add(key, entry);
            classDestroyQueue.Add(entry);
        }
        return Global(entry.Raw);
    }
    // Runs the destructor, clears weak references to the object, then releases its fields (14.4, 14.5).
    // In debug builds, the leak report also runs it as a dry run that only finds what the fields
    // hold (18.5): the destructor and weak clearing are skipped, and each field is named first.
    private void EmitClassDestroy((TypeSymbol Type, string Raw) item)
    {
        var type = item.Type;
        current = new(null, new(item.Raw, "void", "ptr %object"), "null");
        var fields = F.Fresh("fields");
        if (!release)
        {
            var dying = F.Fresh("dying");
            F.Branch(F.Value($"icmp ne i32 {RawCall("i32", "chi_leak_tracing")}, 0"), fields, dying);
            F.Mark(dying);
        }
        if (type.Destructor is { } destructor)
        {
            var slot = F.Slot("ptr");
            F.Emit($"call void {Global(destructor.LinkName)}(ptr null, ptr {slot}, ptr %object, i1 true)");
            RawCall("void", "chi_release", "ptr " + F.Value($"load ptr, ptr {slot}"));
        }
        if (!release) { RawCall("void", "chi_leak_untrack", "ptr %object"); }
        RawCall("void", "chi_weak_clear", "ptr %object");
        F.Branch(fields);
        F.Mark(fields);
        for (var index = 0; index < type.Fields.Count; index++)
        {
            if (!NeedsRelease(type.Fields[index].Type)) { continue; }
            if (!release) { RawCall("void", "chi_leak_field", "ptr " + String(type.Fields[index].Name)); }
            var address = ClassFieldAddress("%object", type, index);
            F.Emit($"call void {ReleaseHelper(type.Fields[index].Type)}(ptr {address})");
        }
        F.Emit("ret void");
        functions.Add(F.ToString());
    }
    private Value EmitNew(BoundNew created)
    {
        var type = created.Type;
        var values = new Value[created.Values.Count];
        foreach (var index in created.EvaluationOrder ?? Enumerable.Range(0, values.Length).ToArray()) { values[index] = EmitExpression(created.Values[index]); }
        var instance = RawCall("ptr", "chi_alloc", "i64 " + SizeOf(ClassType(type)), "ptr " + ClassDestroy(type));
        if (!release) { RawCall("void", "chi_leak_track", "ptr " + instance, "ptr " + String(Types.Display(type)), "ptr " + String(CreationSite(created.Span))); }
        var owned = Own(instance, type);
        for (var index = 0; index < values.Length; index++)
        {
            var address = ClassFieldAddress(instance, type, index);
            var field = type.Fields[index];
            F.Emit($"store {T(field.Type)} {(field.Weak ? Take(WeakValue(values[index])) : Take(values[index]))}, ptr {address}");
        }
        return owned;
    }
    // Where an instance is created, for the leak report: `main.chi:12:16 in makeTree`.
    private string CreationSite(SourceSpan span)
    {
        if (current.Symbol is not { } symbol) { return "an unknown place"; }
        var source = symbol.Module.Syntax.Source;
        var (line, column, _) = source.GetLine(span);
        return $"{source.Path}:{line}:{column} in {symbol.Test?.Name ?? symbol.DisplayName}";
    }
    // A weak field stores a reference to the object's weak cell, which the object clears when it is freed.
    // An object reference `T?` is a pointer, null for none (Nullable): a weak one points at the
    // cell instead, and both chi_weak_of and chi_weak_load give null for null.
    private Value WeakValue(Value strong)
    {
        var cell = RawCall("ptr", "chi_weak_of", "ptr " + ValueOf(strong.Ir, strong.Type));
        Release(strong);
        return Own(cell, strong.Type);
    }
    private Value WeakRead(string stored, TypeSymbol type) => Own(RawCall("ptr", "chi_weak_load", "ptr " + ValueOf(stored, type)), type);
    private Value EmitClassField(BoundField field)
    {
        var receiver = EmitReceiver(field.Receiver);
        var address = ClassFieldAddress(receiver.Ir, field.Receiver.Type, field.Field.Index);
        Value value;
        if (field.Field.Weak) { value = WeakRead(F.Value($"load {T(field.Type)}, ptr {address}"), field.Type); }
        else { value = Read(new(address, field.Type)); }
        Release(receiver);
        return value;
    }

    // Interface values box the concrete value and point at its function table (13.4).
    private Value BoxInterface(Value value, TypeSymbol contract)
    {
        var box = RawCall("ptr", "chi_alloc", "i64 " + Size(value.Type), "ptr " + DestroyHelper(value.Type));
        var data = RawCall("ptr", "chi_data", "ptr " + box);
        F.Emit($"store {T(value.Type)} {Take(value)}, ptr {data}");
        var table = VTableName(value.Type, contract);
        var result = F.Value($"insertvalue {{ ptr, ptr }} zeroinitializer, ptr {box}, 0");
        return Own(F.Value($"insertvalue {{ ptr, ptr }} {result}, ptr {table}, 1"), contract);
    }
    private string VTableName(TypeSymbol type, TypeSymbol contract)
    {
        var key = Binder.TypeIdentity(type) + "|" + Binder.TypeIdentity(contract);
        if (!vtableNames.TryGetValue(key, out var name))
        {
            name = Global("chi.vtable." + vtableNames.Count);
            vtableNames.Add(key, name);
            vtableQueue.Add((B.VTableFor(type, contract), name));
        }
        return name;
    }
    private static int InterfaceSlot(FunctionSymbol member)
    {
        var definition = member.OwnerType!.Definition ?? member.OwnerType;
        var index = 0;
        foreach (var item in definition.Methods.Values)
        {
            if (item.Name == member.Name) { return index; }
            index++;
        }
        throw new InvalidOperationException("interface member not found");
    }
    private void EmitVTable((VTable Table, string Name) item)
    {
        var (table, name) = item;
        var thunks = new List<string>();
        var prefix = "chi.vtable.item." + vtableNames.Values.ToList().IndexOf(name);
        current = new(null, new(prefix + ".format", "ptr", "ptr %box"), "null");
        var data = RawCall("ptr", "chi_data", "ptr %box");
        var text = ToText(new(F.Value($"load {T(table.Type)}, ptr {data}"), table.Type));
        var result = Take(text);
        CleanupAll();
        F.Emit("ret ptr " + result);
        functions.Add(F.ToString());
        thunks.Add(Global(prefix + ".format"));
        var definition = table.Interface.Definition ?? table.Interface;
        var requirements = definition.Methods.Values.ToArray();
        for (var index = 0; index < table.Entries.Count; index++)
        {
            var entry = table.Entries[index];
            var requirement = requirements[index];
            var thunk = prefix + "." + index;
            thunks.Add(Global(thunk));
            var target = entry.Method;
            var compares = target is null && entry.Field is null;
            // A `mut` parameter takes its argument's address, as the method behind it does (Signature).
            string[] parameters = compares ? [T(table.Type)] : target is null ? [] : target.Parameters.Skip(1).Select(parameter => parameter.Mutable ? "ptr" : T(parameter.Type)).ToArray();
            var returnType = compares ? Types.Int : target?.ReturnType ?? entry.Field!.Type;
            var signature = "ptr %env, ptr %error" + string.Concat(parameters.Select((parameter, position) => $", {parameter} %a{position}, i1 %h{position}"));
            current = new(null, new(thunk, T(returnType), signature), "%error");
            var self = RawCall("ptr", "chi_data", "ptr %env");
            var arguments = string.Concat(parameters.Select((parameter, position) => $", {parameter} %a{position}, i1 %h{position}"));
            if (compares) { F.Emit($"ret i64 {Ordering(F.Value($"load {T(table.Type)}, ptr {self}"), "%a0", table.Type, "i64")}"); }
            else if (target is null)
            {
                var value = F.Value($"load {T(table.Type)}, ptr {self}");
                Value field;
                if (table.Type.Kind == TypeKind.Class) { field = Read(new(ClassFieldAddress(value, table.Type, entry.Field!.Index), entry.Field.Type)); }
                else
                {
                    var raw = F.Value($"extractvalue {T(table.Type)} {value}, {entry.Field!.Index}");
                    RetainRaw(raw, entry.Field.Type);
                    field = new(raw, entry.Field.Type);
                }
                F.Emit($"ret {T(returnType)} {field.Ir}");
            }
            else if (target.OwnerType?.Kind == TypeKind.Interface)
            {
                var receiver = F.Value($"insertvalue {{ ptr, ptr }} zeroinitializer, ptr %env, 0");
                receiver = F.Value($"insertvalue {{ ptr, ptr }} {receiver}, ptr {name}, 1");
                var call = $"call {T(returnType)} {Global(target.LinkName)}(ptr null, ptr %error, {{ ptr, ptr }} {receiver}, i1 true{arguments})";
                if (NoValue(returnType)) { F.Emit(call); F.Emit("ret void"); } else { F.Emit($"ret {T(returnType)} {F.Value(call)}"); }
            }
            else
            {
                // Interface values can't call `mut` methods, but the table still names them: they get the boxed value's address.
                var self2 = target.Parameters[0].Mutable ? "ptr " + self : $"{T(table.Type)} {F.Value($"load {T(table.Type)}, ptr {self}")}";
                var call = $"call {T(returnType)} {Global(target.LinkName)}(ptr null, ptr %error, {self2}, i1 true{arguments})";
                if (NoValue(returnType)) { F.Emit(call); F.Emit("ret void"); } else { F.Emit($"ret {T(returnType)} {F.Value(call)}"); }
            }
            _ = requirement;
            functions.Add(F.ToString());
        }
        globals.Add($"{name} = private constant [{thunks.Count} x ptr] [{string.Join(", ", thunks.Select(thunk => "ptr " + thunk))}]");
    }
    // Whether what a call runs is only known from its receiver's table.
    private static bool Dispatches(BoundCall call) => call.Dispatch && call.Arguments[0]?.Type.Kind == TypeKind.Interface;
    // An interface value's box, which its table's functions take as their environment, and the one for a member.
    private (string Box, string Code) TableFunction(string receiver, FunctionSymbol member)
    {
        var box = F.Value($"extractvalue {{ ptr, ptr }} {receiver}, 0");
        var table = F.Value($"extractvalue {{ ptr, ptr }} {receiver}, 1");
        var slot = F.Value($"getelementptr ptr, ptr {table}, i64 {InterfaceSlot(member) + 1}");
        return (box, F.Value($"load ptr, ptr {slot}"));
    }
    // An argument that's left out has a type too, which in a generic interface depends on the receiver's.
    private string ArgumentType(BoundCall call, int index) =>
        T(call.Arguments[index]?.Type ?? B.ParameterType(call.Direct!.Parameters[index], call.Arguments[0]!.Type));
    private Value DispatchCall(BoundCall call)
    {
        var anchorDepth = current.Anchors.Count;
        var receiver = EmitExpression(call.Arguments[0]!);
        var arguments = new Value?[call.Arguments.Count];
        var places = new HeldPlace?[call.Arguments.Count];
        var order = call.EvaluationOrder.Where(index => index > 0).ToArray();
        for (var position = 0; position < order.Length; position++)
        {
            var index = order[position];
            if (call.Direct!.Parameters[index].Mutable) { places[index] = HoldPlace(call.Arguments[index]!, order.Skip(position + 1).Select(next => call.Arguments[next])); }
            else { arguments[index] = EmitExpression(call.Arguments[index]!); }
        }
        var (box, code) = TableFunction(receiver.Ir, call.Direct!);
        var values = new List<string> { "ptr " + box, "ptr " + current.Error };
        for (var index = 1; index < arguments.Length; index++)
        {
            values.Add(call.Direct!.Parameters[index].Mutable
                ? $"ptr {(places[index] is { } held ? FindHeld(held, call.Arguments[index]!).Ir : "null")}"
                : $"{ArgumentType(call, index)} {arguments[index]?.Ir ?? "zeroinitializer"}");
            values.Add("i1 " + (call.Arguments[index] is null ? "false" : "true"));
        }
        var instruction = $"call {T(call.Type)} {code}({string.Join(", ", values)})";
        var result = NoValue(call.Type) ? "zeroinitializer" : F.Value(instruction);
        if (NoValue(call.Type)) { F.Emit(instruction); }
        CheckHeld(places);
        CheckError(call.Span);
        foreach (var argument in arguments) { if (argument is not null) { Release(argument); } }
        Release(receiver);
        ReleaseAnchors(anchorDepth);
        return Own(result, call.Type);
    }

    // A user-declared member that replaces a generated one, such as `toString()` (11.9).
    private FunctionSymbol? Override(TypeSymbol type, string name, int parameters)
    {
        if (type.Kind is not (TypeKind.Struct or TypeKind.Enum or TypeKind.Class)) { return null; }
        var member = B.MemberFor(type, name);
        if (member is null || member.OwnerType?.Kind == TypeKind.Interface || member.Parameters.Count != parameters + 1 || member.Generic) { return null; }
        return member;
    }
    private Value CallMember(FunctionSymbol member, Value receiver, params Value[] arguments)
    {
        var slot = F.Slot("ptr");
        F.Emit($"store ptr null, ptr {slot}");
        var values = new List<string> { "ptr null", "ptr " + slot, $"{T(receiver.Type)} {receiver.Ir}", "i1 true" };
        foreach (var argument in arguments) { values.Add($"{T(argument.Type)} {argument.Ir}"); values.Add("i1 true"); }
        var result = F.Value($"call {T(member.ReturnType)} {Global(member.LinkName)}({string.Join(", ", values)})");
        var error = F.Value($"load ptr, ptr {slot}");
        TrapIf(F.Value($"icmp ne ptr {error}, null"), member.Name + " threw an error");
        return Own(result, member.ReturnType);
    }

    // C interop (19.3, 19.4, 19.6).
    private static string CType(TypeSymbol type) => type.Kind switch
    {
        TypeKind.Boolean => "i1 zeroext",
        TypeKind.Integer when type.Bits < 32 => $"i{type.Bits} {(type.Unsigned ? "zeroext" : "signext")}",
        TypeKind.Void => "void",
        _ => TypeName(type)
    };
    private static string TypeName(TypeSymbol type) => type.Kind switch
    {
        TypeKind.Boolean => "i1",
        TypeKind.Integer or TypeKind.Character => "i" + type.Bits,
        TypeKind.Float => type.Bits == 32 ? "float" : "double",
        TypeKind.Pointer => "ptr",
        TypeKind.Void => "void",
        _ => throw new InvalidOperationException("this type isn't C-compatible")
    };
    private CAbi? abi;
    private CAbi Abi => abi ??= new(target.Triple);
    // Return attributes go before the type in LLVM, parameter attributes after it.
    private static string CResult(TypeSymbol type) => type.Kind switch
    {
        TypeKind.Boolean => "zeroext i1",
        TypeKind.Integer when type.Bits < 32 => $"{(type.Unsigned ? "zeroext" : "signext")} i{type.Bits}",
        _ => TypeName(type)
    };
    private string ByValue(TypeSymbol type, CValue lowered) => lowered.ByValue ? $"ptr byval({T(type)}) align 8" : "ptr";
    private string ResultPointer(TypeSymbol type) => $"ptr sret({T(type)}) align {Abi.LayoutOf(type).Alignment}";
    // Memory large enough for a struct and its coerced parts, so neither read goes out of bounds.
    private string CoercionSlot(TypeSymbol type, IReadOnlyList<string> parts) => F.Slot($"[{(Abi.CoercedBytesOf(type, parts) + 7) / 8} x i64]");
    private string PartAddress(string slot, int part) => part == 0 ? slot : F.Value($"getelementptr i8, ptr {slot}, i64 8");

    // Functions passed to C, each with a C-ABI wrapper emitted after the program's own functions.
    private readonly Dictionary<FunctionSymbol, string> callbackWrappers = new(ReferenceEqualityComparer.Instance);
    private string CallbackWrapper(FunctionSymbol function)
    {
        if (!callbackWrappers.TryGetValue(function, out var name)) { callbackWrappers[function] = name = "chi.callback." + function.LinkName; }
        return Global(name);
    }

    // `T*?` is a plain pointer to C, null when it's absent, which is how Chimera stores it too.
    private static TypeSymbol CSide(TypeSymbol type) => Binder.NullablePointer(type) ? type.Element! : type;

    private Value ExternCall(BoundCall call)
    {
        var target = call.Direct!;
        var arguments = new Value?[call.Arguments.Count];
        foreach (var index in call.EvaluationOrder)
        {
            // A callback is passed as its wrapper's address, so its value isn't needed.
            if (target.Parameters[index].Type.Kind == TypeKind.Function) { continue; }
            arguments[index] = EmitExpression(call.Arguments[index]!);
        }
        var returnCType = CSide(target.ReturnType);
        var (result, lowered) = Abi.Classify(returnCType, target.Parameters.Select(parameter => CSide(parameter.Type)).ToArray());
        var parameterTypes = new List<string>();
        var operands = new List<string>();
        string? resultSlot = null;
        if (result.Kind == CPassing.Indirect)
        {
            resultSlot = F.Slot(T(target.ReturnType));
            parameterTypes.Add(ResultPointer(target.ReturnType));
            operands.Add($"{ResultPointer(target.ReturnType)} {resultSlot}");
        }
        for (var index = 0; index < arguments.Length; index++)
        {
            var type = target.Parameters[index].Type;
            if (type.Kind == TypeKind.Function)
            {
                parameterTypes.Add("ptr");
                operands.Add("ptr " + CallbackWrapper(Binder.CallbackFunction(call.Arguments[index]!)!));
                continue;
            }
            switch (lowered[index].Kind)
            {
                case CPassing.Direct:
                    parameterTypes.Add(CType(CSide(type)));
                    operands.Add($"{CType(CSide(type))} {arguments[index]!.Ir}");
                    break;
                case CPassing.Coerced:
                    var slot = CoercionSlot(type, lowered[index].Parts);
                    F.Emit($"store {T(type)} {arguments[index]!.Ir}, ptr {slot}");
                    for (var part = 0; part < lowered[index].Parts.Count; part++)
                    {
                        var partType = lowered[index].Parts[part];
                        parameterTypes.Add(partType);
                        operands.Add($"{partType} {F.Value($"load {partType}, ptr {PartAddress(slot, part)}")}");
                    }
                    break;
                default:
                    var copy = F.Slot(T(type));
                    F.Emit($"store {T(type)} {arguments[index]!.Ir}, ptr {copy}");
                    parameterTypes.Add(ByValue(type, lowered[index]));
                    operands.Add($"{ByValue(type, lowered[index])} {copy}");
                    break;
            }
        }
        var returnType = result.Kind switch
        {
            CPassing.Direct => target.ReturnType == Types.Void ? "void" : CResult(returnCType),
            CPassing.Coerced => CAbi.Joined(result.Parts),
            _ => "void"
        };
        declarations.TryAdd(target.ExternName!, $"declare {returnType} {Global(target.ExternName!)}({string.Join(", ", parameterTypes)})");
        var instruction = $"call {returnType} {Global(target.ExternName!)}({string.Join(", ", operands)})";
        string value;
        if (returnType == "void") { F.Emit(instruction); value = resultSlot is null ? "zeroinitializer" : F.Value($"load {T(target.ReturnType)}, ptr {resultSlot}"); }
        else if (result.Kind == CPassing.Coerced)
        {
            var slot = CoercionSlot(target.ReturnType, result.Parts);
            F.Emit($"store {returnType} {F.Value(instruction)}, ptr {slot}");
            value = F.Value($"load {T(target.ReturnType)}, ptr {slot}");
        }
        else { value = F.Value(instruction); }
        foreach (var argument in arguments.OfType<Value>()) { Release(argument); }
        return new(value, call.Type);
    }
    private void EmitExport(FunctionSymbol function) => EmitCFunction(function, function.ExportName!);
    private void EmitCallbacks()
    {
        foreach (var (function, name) in callbackWrappers.ToArray()) { EmitCFunction(function, name); }
    }

    // A function with the C calling convention, under `symbol`, that calls a Chimera function.
    private void EmitCFunction(FunctionSymbol function, string symbol)
    {
        var (result, lowered) = Abi.Classify(CSide(function.ReturnType), function.Parameters.Select(parameter => CSide(parameter.Type)).ToArray());
        var parameters = new List<string>();
        if (result.Kind == CPassing.Indirect) { parameters.Add($"{ResultPointer(function.ReturnType)} %result"); }
        for (var index = 0; index < function.Parameters.Count; index++)
        {
            var type = function.Parameters[index].Type;
            switch (lowered[index].Kind)
            {
                case CPassing.Direct: parameters.Add($"{CType(CSide(type))} %c{index}"); break;
                case CPassing.Coerced: parameters.AddRange(lowered[index].Parts.Select((part, number) => $"{part} %c{index}.{number}")); break;
                default: parameters.Add($"{ByValue(type, lowered[index])} %c{index}"); break;
            }
        }
        var returnType = result.Kind switch
        {
            CPassing.Direct => function.ReturnType == Types.Void ? "void" : CResult(CSide(function.ReturnType)),
            CPassing.Coerced => CAbi.Joined(result.Parts),
            _ => "void"
        };
        current = new(null, new(symbol, returnType, string.Join(", ", parameters)), "null");
        var values = new string[function.Parameters.Count];
        for (var index = 0; index < function.Parameters.Count; index++)
        {
            var type = function.Parameters[index].Type;
            switch (lowered[index].Kind)
            {
                case CPassing.Direct: values[index] = $"%c{index}"; break;
                case CPassing.Coerced:
                    var slot = CoercionSlot(type, lowered[index].Parts);
                    for (var part = 0; part < lowered[index].Parts.Count; part++) { F.Emit($"store {lowered[index].Parts[part]} %c{index}.{part}, ptr {PartAddress(slot, part)}"); }
                    values[index] = F.Value($"load {T(type)}, ptr {slot}");
                    break;
                default: values[index] = F.Value($"load {T(type)}, ptr %c{index}"); break;
            }
        }
        var errorSlot = F.Slot("ptr");
        var arguments = string.Concat(function.Parameters.Select((parameter, index) => $", {T(parameter.Type)} {values[index]}, i1 true"));
        var call = $"call {T(function.ReturnType)} {Global(function.LinkName)}(ptr null, ptr {errorSlot}{arguments})";
        if (function.ReturnType == Types.Void) { F.Emit(call); F.Emit("ret void"); }
        else if (result.Kind == CPassing.Indirect) { F.Emit($"store {T(function.ReturnType)} {F.Value(call)}, ptr %result"); F.Emit("ret void"); }
        else if (result.Kind == CPassing.Coerced)
        {
            var slot = CoercionSlot(function.ReturnType, result.Parts);
            F.Emit($"store {T(function.ReturnType)} {F.Value(call)}, ptr {slot}");
            F.Emit($"ret {returnType} {F.Value($"load {returnType}, ptr {slot}")}");
        }
        else { F.Emit($"ret {T(CSide(function.ReturnType))} {F.Value(call)}"); }
        functions.Add(F.ToString());
    }
    private static string Hex(long value) => value.ToString(CultureInfo.InvariantCulture);
}
