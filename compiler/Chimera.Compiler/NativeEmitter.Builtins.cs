namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    private Value EmitBuiltin(BoundBuiltin builtin)
    {
        if (builtin.Name.StartsWith("list.", StringComparison.Ordinal)) { return EmitListBuiltin(builtin); }
        var receiver = builtin.Receiver is null ? null : EmitExpression(builtin.Receiver);
        var arguments = new Value[builtin.Arguments.Count];
        foreach (var index in builtin.EvaluationOrder ?? Enumerable.Range(0, arguments.Length).ToArray())
        { arguments[index] = EmitExpression(builtin.Arguments[index]); }
        Value result;
        switch (builtin.Name)
        {
            case "print":
            case "printError":
            {
                var text = ToText(arguments[0]);
                RawCall("void", "chi_print_string", "ptr " + text.Ir, "i32 " + (builtin.Name == "printError" ? "1" : "0"));
                Release(text);
                result = new("zeroinitializer", Types.Void);
                break;
            }
            case "panic":
                RawCall("void", "chi_trap_string", "ptr " + arguments[0].Ir);
                F.Emit("unreachable");
                return new("zeroinitializer", Types.Never);
            case "assert":
            {
                var failed = F.Fresh("assert.failed");
                var end = F.Fresh("assert.passed");
                F.Branch(arguments[0].Ir, end, failed);
                F.Mark(failed);
                RetainRaw(arguments[1].Ir, Types.String);
                FailAssertion(builtin.Span, Own(arguments[1].Ir, Types.String));
                F.Mark(end);
                result = new("zeroinitializer", Types.Void);
                break;
            }
            case "assertEqual":
            {
                var failed = F.Fresh("equal.failed");
                var end = F.Fresh("equal.passed");
                F.Branch(Equal(arguments[0].Ir, arguments[1].Ir, arguments[0].Type), end, failed);
                F.Mark(failed);
                var message = Append(Own(String("expected "), Types.String), ToText(arguments[1], true));
                message = Append(message, Own(String(", but got "), Types.String));
                message = Append(message, ToText(arguments[0], true));
                FailAssertion(builtin.Span, message);
                F.Mark(end);
                result = new("zeroinitializer", Types.Void);
                break;
            }
            case "assertThrows":
                EmitAssertThrows(arguments[0], arguments[1], builtin.Span);
                result = new("zeroinitializer", Types.Void);
                break;
            case "toString":
                result = ToText(receiver!);
                break;
            case "error.message":
                result = ToText(receiver!, errorName: true);
                break;
            case "string.length": case "string.byteLength":
                result = new(RawCall("i64", "chi_string_length", "ptr " + receiver!.Ir, "i32 " + (builtin.Name == "string.byteLength" ? "1" : "0")), Types.Int);
                break;
            case "string.isEmpty":
                result = new(F.Value($"icmp eq i64 {RawCall("i64", "chi_string_length", "ptr " + receiver!.Ir, "i32 1")}, 0"), Types.Bool);
                break;
            case "string.trim": case "string.trimStart": case "string.trimEnd":
                result = Own(RawCall("ptr", "chi_string_trim", "ptr " + receiver!.Ir, "i32 " + (builtin.Name == "string.trimStart" ? "1" : builtin.Name == "string.trimEnd" ? "2" : "0")), Types.String);
                break;
            case "string.toLower": case "string.toUpper":
                result = Own(RawCall("ptr", "chi_string_case", "ptr " + receiver!.Ir, "i32 " + (builtin.Name == "string.toUpper" ? "1" : "0")), Types.String);
                break;
            case "string.contains": case "string.startsWith": case "string.endsWith":
            {
                var value = RawCall("i32", "chi_string_contains", "ptr " + receiver!.Ir, "ptr " + arguments[0].Ir, "i32 " + (builtin.Name == "string.startsWith" ? "1" : builtin.Name == "string.endsWith" ? "2" : "0"));
                result = new(F.Value($"icmp ne i32 {value}, 0"), Types.Bool);
                break;
            }
            case "string.indexOf":
            {
                var index = RawCall("i64", "chi_string_index", "ptr " + receiver!.Ir, "ptr " + arguments[0].Ir);
                result = Optional(F.Value($"icmp sge i64 {index}, 0"), new(index, Types.Int), builtin.Type);
                break;
            }
            case "string.slice":
            {
                var present = F.Value($"extractvalue {T(arguments[1].Type)} {arguments[1].Ir}, 0");
                var value = F.Value($"extractvalue {T(arguments[1].Type)} {arguments[1].Ir}, 1");
                TrapIf(F.Value($"and i1 {present}, {F.Value($"icmp slt i64 {value}, 0")}"), "string slice out of range");
                var end = F.Value($"select i1 {present}, i64 {value}, i64 -1");
                result = Own(RawCall("ptr", "chi_string_slice", "ptr " + receiver!.Ir, "i64 " + arguments[0].Ir, "i64 " + end), Types.String);
                break;
            }
            case "string.repeat":
                result = Own(RawCall("ptr", "chi_string_repeat", "ptr " + receiver!.Ir, "i64 " + arguments[0].Ir), Types.String); break;
            case "string.replace":
                result = Own(RawCall("ptr", "chi_string_replace", "ptr " + receiver!.Ir, "ptr " + arguments[0].Ir, "ptr " + arguments[1].Ir), Types.String); break;
            case "string.split":
                result = Own(RawCall("ptr", "chi_string_split", "ptr " + receiver!.Ir, "ptr " + arguments[0].Ir), builtin.Type); break;
            case "string.chars": case "string.bytes":
                result = Own(RawCall("ptr", "chi_string_chars", "ptr " + receiver!.Ir, "i32 " + (builtin.Name == "string.bytes" ? "1" : "0")), builtin.Type); break;
            case "int.parse": case "float.parse":
            {
                var type = builtin.Type.Element!;
                var address = F.Slot(T(type));
                var parsed = RawCall("i32", builtin.Name == "int.parse" ? "chi_int_parse" : "chi_float_parse", "ptr " + arguments[0].Ir, "ptr " + address);
                result = Optional(F.Value($"icmp ne i32 {parsed}, 0"), new(F.Value($"load {T(type)}, ptr {address}"), type), builtin.Type);
                break;
            }
            case "number.abs":
            {
                var type = receiver!.Type;
                if (type.Kind == TypeKind.Float) { result = new(RawCall(T(type), "llvm.fabs.f" + type.Bits, T(type) + " " + receiver.Ir), type); }
                else if (type.Unsigned) { result = new(receiver.Ir, type); }
                else { result = BranchValue(F.Value($"icmp slt {T(type)} {receiver.Ir}, 0"), type, () => new(Arithmetic("0", receiver.Ir, type, "-"), type), () => new(receiver.Ir, type)); }
                break;
            }
            case "number.min": case "number.max":
                result = new(F.Value($"select i1 {Compare(receiver!.Ir, arguments[0].Ir, receiver.Type, builtin.Name == "number.min" ? "<" : ">")}, {T(receiver.Type)} {receiver.Ir}, {T(receiver.Type)} {arguments[0].Ir}"), receiver.Type); break;
            case "float.format":
            {
                var value = receiver!.Type.Bits == 64 ? receiver.Ir : F.Value($"fpext float {receiver.Ir} to double");
                result = Own(RawCall("ptr", "chi_float_format", "double " + value, "i64 " + arguments[0].Ir), Types.String); break;
            }
            default: throw new InvalidOperationException("unsupported native built-in " + builtin.Name);
        }
        if (receiver is not null) { Release(receiver); }
        foreach (var argument in arguments) { Release(argument); }
        return result;
    }
    private Value Optional(string flag, Value element, TypeSymbol type)
    {
        return BranchValue(flag, type, () =>
        {
            var present = F.Value($"insertvalue {T(type)} zeroinitializer, i1 true, 0");
            return Own(F.Value($"insertvalue {T(type)} {present}, {T(element.Type)} {Take(element)}, 1"), type);
        }, () =>
        {
            Release(element);
            return new("zeroinitializer", type);
        });
    }
    private void EmitAssertThrows(Value expected, Value action, SourceSpan span)
    {
        var slot = F.Slot("ptr");
        var code = F.Value($"extractvalue {{ ptr, ptr }} {action.Ir}, 0");
        var environment = F.Value($"extractvalue {{ ptr, ptr }} {action.Ir}, 1");
        var instruction = $"call {T(action.Type.Result!)} {code}(ptr {environment}, ptr {slot})";
        if (action.Type.Result == Types.Void) { F.Emit(instruction); }
        else { Release(Own(F.Value(instruction), action.Type.Result!)); }
        var error = Own(F.Value($"load ptr, ptr {slot}"), Types.Error);
        F.Emit($"store ptr null, ptr {slot}");
        var missing = F.Fresh("error.missing"); var caught = F.Fresh("error.caught"); var end = F.Fresh("assert.error");
        F.Branch(F.Value($"icmp eq ptr {error.Ir}, null"), missing, caught);
        F.Mark(missing);
        var message = Append(Own(String("expected "), Types.String), ToText(expected, errorName: true));
        message = Append(message, Own(String(", but nothing was thrown"), Types.String));
        FailAssertion(span, message);
        F.Mark(caught);
        var actualType = RawCall("i64", "chi_error_type", "ptr " + error.Ir);
        var expectedType = expected.Type == Types.Error ? RawCall("i64", "chi_error_type", "ptr " + expected.Ir) : expected.Type.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var matches = BranchValue(F.Value($"icmp eq i64 {actualType}, {expectedType}"), Types.Bool, () =>
        {
            if (expected.Type == Types.Error)
            {
                var actualText = ToText(error);
                var expectedText = ToText(expected);
                var equal = Equal(actualText.Ir, expectedText.Ir, Types.String);
                Release(actualText); Release(expectedText);
                return new(equal, Types.Bool);
            }
            var data = RawCall("ptr", "chi_error_payload", "ptr " + error.Ir);
            return new(Equal(F.Value($"load {T(expected.Type)}, ptr {data}"), expected.Ir, expected.Type), Types.Bool);
        }, () => new("false", Types.Bool));
        var mismatch = F.Fresh("error.mismatch");
        F.Branch(matches.Ir, end, mismatch);
        F.Mark(mismatch);
        message = Append(Own(String("expected "), Types.String), ToText(expected, errorName: true));
        message = Append(message, Own(String(", but got "), Types.String));
        message = Append(message, ToText(error));
        FailAssertion(span, message);
        F.Mark(end);
        Release(error);
    }
}
