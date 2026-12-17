namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    // Whether a character's code is from `low` to `high`.
    private string CodeBetween(string character, int low, int high) =>
        F.Value($"and i1 {F.Value($"icmp uge i32 {character}, {low}")}, {F.Value($"icmp ule i32 {character}, {high}")}");

    private Value EmitBuiltin(BoundBuiltin builtin)
    {
        if (builtin.Name.StartsWith("list.", StringComparison.Ordinal) && builtin.Name != "list.pointer") { return EmitListBuiltin(builtin); }
        if (builtin.Name.StartsWith("map.", StringComparison.Ordinal) || builtin.Name.StartsWith("set.", StringComparison.Ordinal)) { return EmitMapBuiltin(builtin, builtin.Name[4..]); }
        switch (builtin.Name)
        {
            case "sizeOf": return new(Size(builtin.TypeArgument!), Types.Int);
            case "alignOf": return new($"ptrtoint (ptr getelementptr ({{ i1, {T(builtin.TypeArgument!)} }}, ptr null, i32 0, i32 1) to i64)", Types.Int);
            case "enum.fromRaw":
            {
                var raw = EmitExpression(builtin.Arguments[0]);
                var type = builtin.TypeArgument!;
                var slot = F.Slot(T(builtin.Type));
                var end = F.Fresh("raw.end");
                foreach (var item in type.Cases)
                {
                    var hit = F.Fresh("raw.hit"); var next = F.Fresh("raw.next");
                    F.Branch(F.Value($"icmp eq {T(raw.Type)} {raw.Ir}, {item.RawValue}"), hit, next);
                    F.Mark(hit);
                    var value = F.Value($"insertvalue {T(type)} zeroinitializer, i32 {item.Tag}, 0");
                    F.Emit($"store {T(builtin.Type)} {F.Value($"insertvalue {T(builtin.Type)} {F.Value($"insertvalue {T(builtin.Type)} zeroinitializer, i1 true, 0")}, {T(type)} {value}, 1")}, ptr {slot}");
                    F.Branch(end);
                    F.Mark(next);
                }
                F.Branch(end);
                F.Mark(end);
                return new(F.Value($"load {T(builtin.Type)}, ptr {slot}"), builtin.Type);
            }
            case "enum.rawValue":
            {
                var value = EmitExpression(builtin.Receiver!);
                var type = value.Type;
                var table = Global("chi.raw." + literalId++);
                globals.Add($"{table} = private constant [{type.Cases.Count} x {T(type.RawType!)}] [{string.Join(", ", type.Cases.Select(item => T(type.RawType!) + " " + item.RawValue))}]");
                var tag = F.Value($"extractvalue {T(type)} {value.Ir}, 0");
                var loaded = F.Value($"load {T(type.RawType!)}, ptr {F.Value($"getelementptr {T(type.RawType!)}, ptr {table}, i32 {tag}")}");
                Release(value);
                return new(loaded, type.RawType!);
            }
            case "json.encode":
            {
                var value = EmitExpression(builtin.Receiver!);
                var text = JsonText(value);
                Release(value);
                return text;
            }
            case "string.cString":
            {
                var value = EmitExpression(builtin.Receiver!);
                // The bytes stay valid until the function's temporaries are released (19.3).
                if (value.Owner is not null) { current.Kept.Add(value.Owner); }
                return new(RawCall("ptr", "chi_string_bytes", "ptr " + value.Ir), builtin.Type);
            }
            case "list.pointer":
            {
                var value = EmitExpression(builtin.Receiver!);
                if (value.Owner is not null) { current.Kept.Add(value.Owner); }
                return new(RawCall("ptr", "chi_list_data", "ptr " + value.Ir), builtin.Type);
            }
            case "array.pointer":
            {
                // An array held in a variable, a field or an element is pointed at where it is,
                // so C can fill it in. Any other array is copied to the stack first.
                if (Addressable(builtin.Receiver!)) { return new(GetPlace(builtin.Receiver!).Ir, builtin.Type); }
                var value = EmitExpression(builtin.Receiver!);
                if (value.Owner is not null) { current.Kept.Add(value.Owner); }
                var slot = F.Slot(T(value.Type));
                F.Emit($"store {T(value.Type)} {value.Ir}, ptr {slot}");
                return new(slot, builtin.Type);
            }
            case "array.filled": return FilledArray(EmitExpression(builtin.Arguments[0]), builtin.Type);
            case "json.decode": return EmitJsonDecode(builtin);
            case "capture": return EmitCapture(builtin);
            case "compare":
            {
                var left = EmitExpression(builtin.Receiver!);
                var right = EmitExpression(builtin.Arguments[0]);
                var less = Compare(left.Ir, right.Ir, left.Type, "<");
                var greater = Compare(left.Ir, right.Ir, left.Type, ">");
                var ordering = F.Value($"select i1 {less}, i64 -1, i64 {F.Value($"select i1 {greater}, i64 1, i64 0")}");
                Release(left); Release(right);
                return new(ordering, Types.Int);
            }
        }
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
            case "string.padStart": case "string.padEnd":
                result = Own(RawCall("ptr", "chi_string_pad", "ptr " + receiver!.Ir, "i64 " + arguments[0].Ir, "ptr " + arguments[1].Ir,
                    "i32 " + (builtin.Name == "string.padStart" ? "1" : "0")), Types.String); break;
            case "string.replace":
                result = Own(RawCall("ptr", "chi_string_replace", "ptr " + receiver!.Ir, "ptr " + arguments[0].Ir, "ptr " + arguments[1].Ir), Types.String); break;
            case "string.split":
                result = Own(RawCall("ptr", "chi_string_split", "ptr " + receiver!.Ir, "ptr " + arguments[0].Ir), builtin.Type); break;
            case "string.chars": case "string.bytes":
                result = Own(RawCall("ptr", "chi_string_chars", "ptr " + receiver!.Ir, "i32 " + (builtin.Name == "string.bytes" ? "1" : "0")), builtin.Type); break;
            case "char.code": result = new(F.Value($"zext {T(Types.Char)} {receiver!.Ir} to i64"), Types.Int); break;
            case "char.isDigit": result = new(CodeBetween(receiver!.Ir, 48, 57), Types.Bool); break;
            case "char.isAsciiLetter": result = new(CodeBetween(F.Value($"or i32 {receiver!.Ir}, 32"), 97, 122), Types.Bool); break;
            case "char.isAsciiAlphanumeric":
                result = new(F.Value($"or i1 {CodeBetween(receiver!.Ir, 48, 57)}, {CodeBetween(F.Value($"or i32 {receiver.Ir}, 32"), 97, 122)}"), Types.Bool); break;
            case "char.isWhitespace": case "char.isUpper": case "char.isLower":
            {
                var function = builtin.Name switch { "char.isWhitespace" => "chi_char_is_whitespace", "char.isUpper" => "chi_char_is_upper", _ => "chi_char_is_lower" };
                result = new(F.Value($"icmp ne i32 {RawCall("i32", function, "i32 " + receiver!.Ir)}, 0"), Types.Bool);
                break;
            }
            case "char.toUpper": case "char.toLower":
                result = new(RawCall("i32", builtin.Name == "char.toUpper" ? "chi_char_upper" : "chi_char_lower", "i32 " + receiver!.Ir), Types.Char); break;
            case "range.toList":
            {
                var first = F.Value($"extractvalue {T(Types.Range)} {receiver!.Ir}, 0");
                var last = F.Value($"extractvalue {T(Types.Range)} {receiver.Ir}, 1");
                var inclusive = F.Value($"zext i1 {F.Value($"extractvalue {T(Types.Range)} {receiver.Ir}, 2")} to i32");
                result = Own(RawCall("ptr", "chi_range_list", "i64 " + first, "i64 " + last, "i32 " + inclusive), builtin.Type);
                break;
            }
            case "char.fromCode":
            {
                // A Unicode scalar value: 0 to 0x10FFFF, without the surrogates 0xD800 to 0xDFFF.
                var code = arguments[0].Ir;
                var inRange = F.Value($"icmp ule i64 {code}, 1114111");
                var surrogate = F.Value($"and i1 {F.Value($"icmp uge i64 {code}, 55296")}, {F.Value($"icmp ule i64 {code}, 57343")}");
                var valid = F.Value($"and i1 {inRange}, {F.Value($"xor i1 {surrogate}, true")}");
                var character = F.Value($"trunc i64 {code} to {T(Types.Char)}");
                result = BranchValue(valid, builtin.Type, () => Optional("true", new(character, Types.Char), builtin.Type), () => new("zeroinitializer", builtin.Type));
                break;
            }
            case "string.fromUtf8":
            {
                var valid = F.Value($"icmp ne i32 {RawCall("i32", "chi_list_valid_utf8", "ptr " + arguments[0].Ir)}, 0");
                result = BranchValue(valid, builtin.Type,
                    () => Optional("true", Own(RawCall("ptr", "chi_string_from_list", "ptr " + arguments[0].Ir, "i32 0"), Types.String), builtin.Type),
                    () => new("zeroinitializer", builtin.Type));
                break;
            }
            case "string.fromUtf8Lossy":
                result = Own(RawCall("ptr", "chi_string_from_list", "ptr " + arguments[0].Ir, "i32 1"), Types.String); break;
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
            case "int.format":
            {
                var type = receiver!.Type;
                var value = type.Bits == 64 ? receiver.Ir : F.Value($"{(type.Unsigned ? "zext" : "sext")} i{type.Bits} {receiver.Ir} to i64");
                result = Own(RawCall("ptr", "chi_int_format", "i64 " + value, "i64 " + arguments[0].Ir, "i32 " + (type.Unsigned ? "1" : "0")), Types.String); break;
            }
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
        // A list or map of optionals gives an element that is already optional as it is (`T??` isn't a type).
        if (element.Type.Kind == TypeKind.Optional)
        {
            return BranchValue(flag, type, () => Own(Take(element), type), () =>
            {
                Release(element);
                return new("zeroinitializer", type);
            });
        }
        return BranchValue(flag, type, () => Own(Wrap(Take(element), type), type), () =>
        {
            Release(element);
            return new("zeroinitializer", type);
        });
    }
    private void EmitAssertThrows(Value expected, Value action, SourceSpan span)
    {
        var slot = F.Slot("ptr");
        // The slot is reused when this runs in a loop, so it starts empty for every call.
        F.Emit($"store ptr null, ptr {slot}");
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
    private Value EmitCapture(BoundBuiltin builtin)
    {
        var action = EmitExpression(builtin.Arguments[0]);
        var outcome = builtin.Type;
        var success = outcome.Cases[0];
        var failure = outcome.Cases[1];
        var slot = F.Slot("ptr");
        // The slot is reused when this runs in a loop, so it starts empty for every call.
        F.Emit($"store ptr null, ptr {slot}");
        var code = F.Value($"extractvalue {{ ptr, ptr }} {action.Ir}, 0");
        var environment = F.Value($"extractvalue {{ ptr, ptr }} {action.Ir}, 1");
        var resultType = action.Type.Result!;
        var value = Own(F.Value($"call {T(resultType)} {code}(ptr {environment}, ptr {slot})"), resultType);
        var error = F.Value($"load ptr, ptr {slot}");
        var result = BranchValue(F.Value($"icmp ne ptr {error}, null"), outcome, () =>
        {
            var errorType = failure.Fields[0].Type;
            Value payload;
            if (errorType == Types.Error) { payload = Own(error, Types.Error); }
            else
            {
                payload = Read(new(RawCall("ptr", "chi_error_payload", "ptr " + error), errorType));
                RawCall("void", "chi_release", "ptr " + error);
            }
            return MakeCase(failure, payload);
        }, () =>
        {
            RetainRaw(value.Ir, resultType);
            return MakeCase(success, Own(value.Ir, resultType));
        });
        Release(value);
        Release(action);
        return result;
    }
    private Value MakeCase(EnumCaseSymbol item, Value field)
    {
        var type = PayloadType(item);
        var payload = RawCall("ptr", "chi_alloc", "i64 " + Size(type), "ptr " + DestroyHelper(type));
        F.Emit($"store {T(type)} {F.Value($"insertvalue {T(type)} zeroinitializer, {T(field.Type)} {Take(field)}, 0")}, ptr {RawCall("ptr", "chi_data", "ptr " + payload)}");
        var result = F.Value($"insertvalue {T(item.Type)} zeroinitializer, i32 {item.Tag}, 0");
        return Own(F.Value($"insertvalue {T(item.Type)} {result}, ptr {payload}, 1"), item.Type);
    }
}
