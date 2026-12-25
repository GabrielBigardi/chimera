using System.Globalization;

namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    private Value EmitExpression(BoundExpression expression)
    {
        var before = F.Location;
        SetDebugLocation(expression.Span);
        try { return EmitExpressionCore(expression); }
        finally { F.Location = before; }
    }
    private Value EmitExpressionCore(BoundExpression expression)
    {
        if (F.Dead) { return new("zeroinitializer", expression.Type); }
        // Evaluating an index or an object is no part of the place it's for.
        if (current.Held is { } held)
        {
            current.Held = null;
            try { return EmitExpressionCore(expression); }
            finally { current.Held = held; }
        }
        if (current.Overrides.TryGetValue(expression, out var overridden))
        { RetainRaw(overridden.Ir, overridden.Type); return Own(overridden.Ir, overridden.Type); }
        switch (expression)
        {
            // Constants live in the program's data and are never freed (their counts are
            // negative), so they need no reference and no cleanup. Nor do the values of
            // module-level constants, which are constants too.
            case BoundConstant constant: return new(Constant(constant.Constant), constant.Type);
            case BoundVariable { Variable: { Global: true, Mutable: false } } variable:
            {
                var place = VariablePlace(variable.Variable);
                return new(F.Value($"load {T(place.Type)}, ptr {place.Ir}"), place.Type);
            }
            case BoundVariable variable: return Read(VariablePlace(variable.Variable));
            case BoundFunction callable: return EmitClosure(callable.Function);
            case BoundConversion conversion: return EmitConversion(conversion);
            case BoundUnary unary: return EmitUnary(unary);
            case BoundBinary binary: return EmitBinary(binary);
            case BoundConditional conditional:
            {
                var condition = EmitExpression(conditional.Condition);
                var result = BranchValue(condition.Ir, conditional.Type, () => EmitExpression(conditional.Then), () => EmitExpression(conditional.Else));
                Release(condition);
                return result;
            }
            case BoundUnwrap unwrap:
            {
                var optional = EmitExpression(unwrap.Value);
                var value = ValueOf(optional.Ir, optional.Type);
                RetainRaw(value, unwrap.Type);
                Release(optional);
                return Own(value, unwrap.Type);
            }
            case BoundOptionalAccess access:
            {
                var anchorDepth = current.Anchors.Count;
                var mutating = access.Access is BoundBuiltin { Name: "list.push" or "list.pop" or "list.insert" or "list.removeAt" or "list.clear" };
                var find = mutating ? PlaceBefore(access.Receiver, ((BoundBuiltin)access.Access).Arguments) : null;
                var receiver = find is null ? EmitExpression(access.Receiver) : Read(find());
                var flag = HasValue(receiver.Ir, receiver.Type);
                var result = BranchValue(flag, access.Type, () =>
                {
                    current.Overrides.Add(access.Receiver, receiver with { Owner = null });
                    if (find is not null) { current.PlaceOverrides.Add(access.Receiver, find); }
                    var value = EmitExpression(access.Access);
                    current.Overrides.Remove(access.Receiver);
                    if (find is not null) { current.PlaceOverrides.Remove(access.Receiver); }
                    if (access.Type == Types.Void || access.Access.Type.Kind == TypeKind.Optional) { return value; }
                    return Own(Wrap(Take(value), access.Type), access.Type);
                }, () => new("zeroinitializer", access.Type));
                Release(receiver);
                ReleaseAnchors(anchorDepth);
                return result;
            }
            case BoundField field when field.Receiver.Type.Kind == TypeKind.Class: return EmitClassField(field);
            case BoundIndex index when index.Receiver.Type.Kind == TypeKind.Array:
            {
                var receiver = EmitExpression(index.Receiver);
                var at = EmitExpression(index.Index);
                var value = Read(new(ArrayElementAddress(Address(receiver), receiver.Type, at.Ir), index.Type));
                Release(at); Release(receiver);
                return value;
            }
            case BoundDefault value: return DefaultValue(value.Type);
            case BoundNew created: return EmitNew(created);
            case BoundIs test:
            {
                var value = EmitExpression(test.Value);
                var result = Pattern(test.Pattern, value);
                Release(value);
                return new(result, Types.Bool);
            }
            case BoundWith with:
            {
                var value = EmitExpression(with.Value);
                var result = Take(value);
                foreach (var (field, change) in with.Changes)
                {
                    var replacement = EmitExpression(change);
                    ReleaseRaw(F.Value($"extractvalue {T(with.Type)} {result}, {field.Index}"), field.Type);
                    result = F.Value($"insertvalue {T(with.Type)} {result}, {T(field.Type)} {Take(replacement)}, {field.Index}");
                }
                return Own(result, with.Type);
            }
            case BoundSpawn spawned: return EmitSpawn(spawned);
            case BoundAwait awaited: return EmitAwait(awaited);
            case BoundField field:
            {
                var receiver = EmitReceiver(field.Receiver);
                var value = F.Value($"extractvalue {T(receiver.Type)} {receiver.Ir}, {field.Field.Index}");
                RetainRaw(value, field.Type);
                Release(receiver);
                return Own(value, field.Type);
            }
            case BoundIndex index when Cached(index.Receiver) is { } cached:
            {
                var at = EmitExpression(index.Index);
                var value = Read(new(CachedElement(cached, at.Ir, index.Receiver.Type.Element!, KnownInRange(index)), index.Type));
                Release(at);
                return value;
            }
            case BoundIndex index:
            {
                var receiver = EmitReceiver(index.Receiver, index.Index);
                var at = EmitExpression(index.Index);
                var address = ListElement(receiver.Ir, at.Ir, receiver.Type.Element!);
                var value = Read(new(address, index.Type));
                Release(at); Release(receiver);
                return value;
            }
            case BoundAggregate aggregate: return EmitAggregate(aggregate);
            case BoundEnum enumeration: return EmitEnum(enumeration);
            case BoundInterpolation interpolation: return EmitInterpolation(interpolation);
            case BoundCall call:
            {
                var result = EmitCall(call);
                // A call to a `never` function doesn't come back.
                if (call.Type.Kind == TypeKind.Never && !F.Dead) { F.Emit("unreachable"); }
                return call.Type.Kind == TypeKind.Never ? new("zeroinitializer", call.Type) : result;
            }
            case BoundBuiltin builtin: return EmitBuiltin(builtin);
            case BoundThrow thrown: return EmitThrow(thrown);
            case BoundSwitch switched: return EmitSwitchValue(switched);
            default: throw new InvalidOperationException("unsupported expression reached native lowering");
        }
    }
    private Place VariablePlace(VariableSymbol variable) => variable.Global ?
        new(Global(GlobalName(variable)), variable.Type) : current.Variables[variable];
    // A receiver that is only looked into, like `list` in `list[i]` or `point` in `point.x`. A
    // variable is read without taking a reference when the code that runs before the receiver is
    // used (`between`) can't call anything, so nothing can change the variable meanwhile.
    private Value EmitReceiver(BoundExpression receiver, params BoundExpression[] between)
    {
        if (receiver is not BoundVariable variable || !between.All(IsInert) || current.Overrides.ContainsKey(receiver)) { return EmitExpression(receiver); }
        var place = VariablePlace(variable.Variable);
        return new(F.Value($"load {T(place.Type)}, ptr {place.Ir}"), place.Type);
    }
    // A variable's value, or an optional variable's unwrapped value, without taking a reference,
    // for a use that ends before anything can change the variable: a comparison, or an argument,
    // which the function called takes a reference to as it starts (EmitFunction). Null for
    // anything else.
    private Value? Borrowed(BoundExpression expression)
    {
        if (F.Dead || current.Overrides.ContainsKey(expression)) { return null; }
        switch (expression)
        {
            case BoundVariable variable:
            {
                var place = VariablePlace(variable.Variable);
                return new(F.Value($"load {T(place.Type)}, ptr {place.Ir}"), place.Type);
            }
            case BoundUnwrap { Value: BoundVariable variable } unwrap when !current.Overrides.ContainsKey(unwrap.Value):
            {
                var place = VariablePlace(variable.Variable);
                var optional = F.Value($"load {T(place.Type)}, ptr {place.Ir}");
                return new(ValueOf(optional, place.Type), unwrap.Type);
            }
            default: return null;
        }
    }
    private static bool IsInert(BoundExpression expression) => expression switch
    {
        BoundConstant or BoundVariable => true,
        BoundConversion { Value: BoundConstant { Constant.Value: null } } => true,
        BoundField field => IsInert(field.Receiver),
        BoundIndex index => index.Receiver.Type.Kind is TypeKind.List or TypeKind.Array && IsInert(index.Receiver) && IsInert(index.Index),
        BoundConversion conversion => IsScalar(conversion.Value.Type) && IsScalar(conversion.Type) && IsInert(conversion.Value),
        BoundUnary unary => IsScalar(unary.Operand.Type) && IsInert(unary.Operand),
        BoundBinary binary => IsScalar(binary.Left.Type) && IsScalar(binary.Right.Type) && IsInert(binary.Left) && IsInert(binary.Right),
        _ => false,
    };
    private static bool IsScalar(TypeSymbol type) => type.Kind is TypeKind.Boolean or TypeKind.Integer or TypeKind.Float or TypeKind.Character;
    // Whether GetPlace can find where the expression's value is stored.
    private static bool Addressable(BoundExpression expression) => expression switch
    {
        BoundVariable => true,
        BoundUnary { Operator: "*" } => true,
        BoundField field => field.Receiver.Type.Kind == TypeKind.Class || Addressable(field.Receiver),
        BoundIndex index => Addressable(index.Receiver),
        _ => false,
    };
    // Prepares a place that is written once `later` has been evaluated, and returns how to find it.
    // What the place needs, such as an index, is evaluated now, but an element of a list is found
    // when the result is called: `later` may write, grow or replace the list, and the element must
    // be the one in the list it leaves. It can be called more than once. `usedAtOnce` says no code
    // runs between finding the place and being done with it, so nothing needs to hold its list.
    private Func<Place> PlaceBefore(BoundExpression expression, IEnumerable<BoundExpression?> later, bool usedAtOnce = false)
    {
        if (!CanMove(expression) || later.All(item => item is null || IsInert(item)))
        {
            var place = GetPlace(expression);
            return () => place;
        }
        var operands = new List<(BoundExpression Expression, Value Value)>();
        EvaluatePlaceOperands(expression, operands);
        return () =>
        {
            var before = current.PlaceMayBeNull;
            current.PlaceMayBeNull = true;
            // An optional call registers this very function as the way to find its receiver.
            var overridden = current.PlaceOverrides.Remove(expression, out var registered);
            foreach (var (operand, value) in operands) { current.Overrides[operand] = value; }
            inertAssignment = usedAtOnce;
            var place = GetPlace(expression);
            inertAssignment = false;
            foreach (var (operand, _) in operands) { current.Overrides.Remove(operand); }
            if (overridden) { current.PlaceOverrides.Add(expression, registered!); }
            current.PlaceMayBeNull = before;
            return place;
        };
    }
    // Whether running other code can move the place or make it null: it's in a list or an optional.
    private bool CanMove(BoundExpression expression) => expression switch
    {
        BoundUnwrap => true,
        BoundField field => field.Receiver.Type.Kind != TypeKind.Class && CanMove(field.Receiver),
        BoundIndex index => index.Receiver.Type.Kind != TypeKind.Array && Cached(index.Receiver) is null || CanMove(index.Receiver),
        _ => current.PlaceOverrides.ContainsKey(expression),
    };
    private void EvaluatePlaceOperands(BoundExpression expression, List<(BoundExpression, Value)> operands)
    {
        if (current.PlaceOverrides.ContainsKey(expression)) { return; }
        switch (expression)
        {
            case BoundUnwrap unwrap: EvaluatePlaceOperands(unwrap.Value, operands); break;
            case BoundField { Receiver.Type.Kind: TypeKind.Class } field: Keep(field.Receiver); break;
            case BoundField field: EvaluatePlaceOperands(field.Receiver, operands); break;
            case BoundUnary { Operator: "*" } dereference: Keep(dereference.Operand); break;
            case BoundIndex index: EvaluatePlaceOperands(index.Receiver, operands); Keep(index.Index); break;
        }
        void Keep(BoundExpression operand)
        {
            var value = EmitExpression(operand);
            current.Anchors.Add(value);
            operands.Add((operand, value with { Owner = null }));
        }
    }
    private Place GetPlace(BoundExpression expression)
    {
        if (current.PlaceOverrides.TryGetValue(expression, out var selected)) { return selected(); }
        switch (expression)
        {
            case BoundVariable variable: return VariablePlace(variable.Variable);
            case BoundUnwrap unwrap:
            {
                var optional = GetPlace(unwrap.Value);
                if (current.PlaceMayBeNull)
                {
                    var flag = HasValue(F.Value($"load {T(optional.Type)}, ptr {optional.Ir}"), optional.Type);
                    TrapIf(F.Value($"xor i1 {flag}, true"), "a value being changed became null");
                }
                return new(ValueAddress(optional.Ir, optional.Type), unwrap.Type);
            }
            case BoundField field when field.Receiver.Type.Kind == TypeKind.Class:
            {
                var receiver = inertAssignment && !NeedsRelease(field.Type) ? EmitReceiver(field.Receiver) : EmitExpression(field.Receiver);
                current.Anchors.Add(receiver);
                return new(ClassFieldAddress(receiver.Ir, field.Receiver.Type, field.Field.Index), field.Type);
            }
            case BoundField field:
            {
                var receiver = GetPlace(field.Receiver);
                return new(F.Value($"getelementptr {T(receiver.Type)}, ptr {receiver.Ir}, i32 0, i32 {field.Field.Index}"), field.Type);
            }
            case BoundUnary { Operator: "*" } dereference:
            {
                var pointer = EmitExpression(dereference.Operand);
                return new(pointer.Ir, dereference.Type);
            }
            case BoundIndex index when index.Receiver.Type.Kind == TypeKind.Array:
            {
                var receiver = GetPlace(index.Receiver);
                var at = EmitExpression(index.Index);
                var address = ArrayElementAddress(receiver.Ir, receiver.Type, at.Ir);
                Release(at);
                return new(address, index.Type);
            }
            case BoundIndex index when Cached(index.Receiver) is { } cached:
            {
                // The loop made the list unique, and nothing in it can share or replace the list.
                var at = EmitExpression(index.Index);
                var address = CachedElement(cached, at.Ir, index.Receiver.Type.Element!, KnownInRange(index));
                Release(at);
                return new(address, index.Type);
            }
            case BoundIndex index:
            {
                var receiver = GetPlace(index.Receiver);
                var at = EmitExpression(index.Index);
                RawCall("void", "chi_list_unique", "ptr " + receiver.Ir);
                var list = F.Value($"load ptr, ptr {receiver.Ir}");
                var address = ListElement(list, at.Ir, receiver.Type.Element!);
                // Keep the selected buffer alive even if the right-hand side replaces the variable.
                if (!inertAssignment || NeedsRelease(receiver.Type.Element!))
                {
                    RetainRaw(list, receiver.Type);
                    current.Anchors.Add(Own(list, receiver.Type));
                    current.Held?.Add(new(receiver.Ir, list, receiver.Type.Element!));
                }
                Release(at);
                return new(address, index.Type);
            }
            default: throw new InvalidOperationException("invalid native place");
        }
    }
    private Value EmitAggregate(BoundAggregate aggregate)
    {
        if (aggregate.Type.Kind is TypeKind.Map or TypeKind.Set) { return EmitMapLiteral(aggregate); }
        var values = new Value[aggregate.Values.Count];
        foreach (var index in aggregate.EvaluationOrder ?? Enumerable.Range(0, values.Length).ToArray())
        { values[index] = EmitExpression(aggregate.Values[index]); }
        if (aggregate.Type.Kind is TypeKind.Map or TypeKind.Set)
        {
            foreach (var value in values) { Release(value); }
            return EmitMapLiteral(aggregate);
        }
        if (aggregate.Type.Kind == TypeKind.List)
        {
            var element = aggregate.Type.Element!;
            var list = Own(RawCall("ptr", "chi_list_new", "i64 " + Size(element), "ptr " + RetainHelper(element), "ptr " + ReleaseHelper(element)), aggregate.Type);
            foreach (var value in values)
            { RawCall("void", "chi_list_push", "ptr " + list.Owner!, "ptr " + Address(value)); Release(value); }
            return list with { Ir = F.Value($"load ptr, ptr {list.Owner}") };
        }
        var result = "zeroinitializer";
        for (var index = 0; index < values.Length; index++)
        { result = F.Value($"insertvalue {T(aggregate.Type)} {result}, {T(values[index].Type)} {Take(values[index])}, {index}"); }
        return Own(result, aggregate.Type);
    }
    private Value EmitEnum(BoundEnum enumeration)
    {
        var values = new Value[enumeration.Values.Count];
        foreach (var index in enumeration.EvaluationOrder ?? Enumerable.Range(0, values.Length).ToArray())
        { values[index] = EmitExpression(enumeration.Values[index]); }
        var payload = "null";
        if (values.Length != 0)
        {
            var type = PayloadType(enumeration.Case);
            payload = RawCall("ptr", "chi_alloc", "i64 " + Size(type), "ptr " + DestroyHelper(type));
            var data = RawCall("ptr", "chi_data", "ptr " + payload);
            var body = "zeroinitializer";
            for (var index = 0; index < values.Length; index++)
            { body = F.Value($"insertvalue {T(type)} {body}, {T(values[index].Type)} {Take(values[index])}, {index}"); }
            F.Emit($"store {T(type)} {body}, ptr {data}");
        }
        var result = F.Value($"insertvalue {T(enumeration.Type)} zeroinitializer, i32 {enumeration.Case.Tag}, 0");
        result = F.Value($"insertvalue {T(enumeration.Type)} {result}, ptr {payload}, 1");
        return Own(result, enumeration.Type);
    }
    private Value EmitClosure(FunctionSymbol callable)
    {
        // A function that captures nothing is a constant, which takes no reference to release.
        if (callable.Captures.Count == 0) { return new($"{{ ptr {Global(callable.LinkName)}, ptr null }}", callable.Type); }
        var environment = "null";
        if (callable == current.Symbol)
        { environment = "%env"; RawCall("void", "chi_retain", "ptr " + environment); }
        else
        {
            var type = Types.Tuple(callable.Captures.Select(capture => capture.Copy.Type).ToArray());
            environment = RawCall("ptr", "chi_alloc", "i64 " + Size(type), "ptr " + DestroyHelper(type));
            var data = RawCall("ptr", "chi_data", "ptr " + environment);
            var body = "zeroinitializer";
            for (var index = 0; index < callable.Captures.Count; index++)
            {
                var captured = Read(VariablePlace(callable.Captures[index].Original));
                body = F.Value($"insertvalue {T(type)} {body}, {T(captured.Type)} {Take(captured)}, {index}");
            }
            F.Emit($"store {T(type)} {body}, ptr {data}");
        }
        var result = F.Value($"insertvalue {{ ptr, ptr }} zeroinitializer, ptr {Global(callable.LinkName)}, 0");
        result = F.Value($"insertvalue {{ ptr, ptr }} {result}, ptr {environment}, 1");
        return Own(result, callable.Type);
    }

    private Value EmitCall(BoundCall call)
    {
        if (Dispatches(call)) { return DispatchCall(call); }
        if (call.Direct?.ExternName is not null) { return ExternCall(call); }
        if (call.Direct?.Intrinsic is not null) { return IntrinsicCall(call); }
        var anchorDepth = current.Anchors.Count;
        var callee = EmitExpression(call.Callee);
        var arguments = new Value?[call.Arguments.Count];
        var places = new HeldPlace?[call.Arguments.Count];
        var order = call.EvaluationOrder.ToArray();
        for (var position = 0; position < order.Length; position++)
        {
            var index = order[position];
            if (callee.Type.MutableParameters[index]) { places[index] = HoldPlace(call.Arguments[index]!, order.Skip(position + 1).Select(next => call.Arguments[next])); continue; }
            // A variable needs no reference of its own when the arguments after it can't call
            // anything, which could change the variable before the call starts.
            var later = order.Skip(position + 1).Select(next => call.Arguments[next]);
            arguments[index] = (later.All(argument => argument is null || IsInert(argument)) ? Borrowed(call.Arguments[index]!) : null)
                ?? EmitExpression(call.Arguments[index]!);
        }
        var code = F.Value($"extractvalue {{ ptr, ptr }} {callee.Ir}, 0");
        var env = F.Value($"extractvalue {{ ptr, ptr }} {callee.Ir}, 1");
        var values = new List<string> { "ptr " + env, "ptr " + current.Error };
        for (var index = 0; index < arguments.Length; index++)
        {
            var mutable = callee.Type.MutableParameters[index];
            var value = mutable ? places[index] is { } held ? FindHeld(held, call.Arguments[index]!).Ir : null : arguments[index]?.Ir;
            values.Add((mutable ? "ptr" : T(callee.Type.Elements[index])) + " " + (value ?? "zeroinitializer"));
            values.Add("i1 " + (call.Arguments[index] is null ? "false" : "true"));
        }
        var instruction = $"call {T(call.Type)} {(call.Direct is { } direct ? Global(direct.LinkName) : code)}({string.Join(", ", values)})";
        var result = NoValue(call.Type) ? "zeroinitializer" : F.Value(instruction);
        if (NoValue(call.Type)) { F.Emit(instruction); }
        CheckHeld(places);
        if (call.Direct is null || !release || CanThrow(call.Direct)) { CheckError(call.Span); }
        foreach (var argument in arguments) { if (argument is not null) { Release(argument); } }
        Release(callee);
        ReleaseAnchors(anchorDepth);
        return Own(result, call.Type);
    }
    private void ReleaseAnchors(int depth)
    {
        for (var index = current.Anchors.Count - 1; index >= depth; index--) { Release(current.Anchors[index]); }
        current.Anchors.RemoveRange(depth, current.Anchors.Count - depth);
    }
    private Value EmitConversion(BoundConversion conversion)
    {
        var value = EmitExpression(conversion.Value);
        if (F.Dead) { return new("zeroinitializer", conversion.Type); }
        var from = value.Type;
        var to = conversion.Type;
        if (Types.Same(from, to)) { return value; }
        if (to.Kind == TypeKind.Optional)
        {
            if (from == Types.Null) { return new("zeroinitializer", to); }
            if (from.Kind == TypeKind.Optional)
            {
                var flag = HasValue(value.Ir, from);
                var result = BranchValue(flag, to, () =>
                {
                    var inner = ValueOf(value.Ir, from);
                    RetainRaw(inner, from.Element!);
                    var converted = ConvertValue(Own(inner, from.Element!), to.Element!, conversion.Checked);
                    return Own(Wrap(Take(converted), to), to);
                }, () => new("zeroinitializer", to));
                Release(value);
                return result;
            }
            var item = ConvertValue(value, to.Element!, conversion.Checked);
            return Own(Wrap(Take(item), to), to);
        }
        return ConvertValue(value, to, conversion.Checked && !(to.Kind == TypeKind.Float && to.Bits == 32 && FitsSingle(conversion.Value)));
    }
    // Whether a float is always in an f32's range (or infinite, or not a number), so converting it
    // needs no check. A check reads the float itself, which keeps LLVM from working out
    // `math.sqrt(x as float) as f32` as the f32 square root it equals, a much faster instruction.
    private static bool FitsSingle(BoundExpression value) => value switch
    {
        BoundConversion { Value.Type: { Kind: TypeKind.Integer } or { Kind: TypeKind.Float, Bits: 32 } } => true,
        BoundUnary { Operator: "-" } unary => FitsSingle(unary.Operand),
        BoundCall { Direct.Intrinsic: { } name, Arguments: [{ } argument] } => MathInstructions.ContainsKey(name) && FitsSingle(argument),
        _ => false,
    };
    private Value ConvertValue(Value value, TypeSymbol to, bool check)
    {
        var from = value.Type;
        if (Types.Same(from, to)) { return value; }
        if (from.Kind == TypeKind.Never || F.Dead) { return new("zeroinitializer", to); }
        if (to.Kind == TypeKind.Interface && from.Kind != TypeKind.Interface) { return BoxInterface(value, to); }
        if (to == Types.Error && from.IsError) { return Own(ErrorBox(value), Types.Error); }
        // Function types that differ only in the errors they declare are the same at run time.
        if (from.Kind == TypeKind.Function && to.Kind == TypeKind.Function) { return value with { Type = to }; }
        if (from.Kind == TypeKind.List && to.Kind == TypeKind.List) { return ConvertList(value, to, check); }
        if (from.Kind == TypeKind.Array && to.Kind == TypeKind.Array) { return ConvertArray(value, to, check); }
        if (from.Kind == TypeKind.Pointer && to.Kind == TypeKind.Pointer) { return value with { Type = to }; }
        if (from.Kind == TypeKind.Pointer) { return new(F.Value($"ptrtoint ptr {value.Ir} to i64"), to); }
        if (to.Kind == TypeKind.Pointer) { return new(F.Value($"inttoptr i64 {value.Ir} to ptr"), to); }
        if (from.Kind == TypeKind.Float && to.Kind == TypeKind.Float)
        {
            var converted = F.Value($"{(to.Bits > from.Bits ? "fpext" : "fptrunc")} {T(from)} {value.Ir} to {T(to)}");
            if (check && to.Bits < from.Bits)
            {
                var first = RawCall(T(from), "llvm.fabs.f" + from.Bits, T(from) + " " + value.Ir);
                var last = RawCall(T(to), "llvm.fabs.f" + to.Bits, T(to) + " " + converted);
                var finite = F.Value($"fcmp olt {T(from)} {first}, {FloatConstant(double.PositiveInfinity)}");
                var overflow = F.Value($"fcmp oeq {T(to)} {last}, {FloatConstant(double.PositiveInfinity)}");
                TrapIf(F.Value($"and i1 {finite}, {overflow}"), "numeric conversion out of range");
            }
            return new(converted, to);
        }
        if (from.Kind == TypeKind.Integer && to.Kind == TypeKind.Float)
        { return new(F.Value($"{(from.Unsigned ? "uitofp" : "sitofp")} {T(from)} {value.Ir} to {T(to)}"), to); }
        if (from.Kind == TypeKind.Float && to.Kind == TypeKind.Integer)
        {
            if (check && target.IsX64 && !(to.Unsigned && to.Bits == 64)) { return new(FloatToInteger(value, to), to); }
            if (check)
            {
                // The value fits when its whole part, toward zero, is from the type's minimum to
                // its maximum, which is when the value itself is above minimum - 1 and below
                // maximum + 1. Comparing the value directly spares truncating it, which x86-64
                // without SSE4.1 can only do by calling truncf.
                var lowest = to.Unsigned ? System.Numerics.BigInteger.MinusOne : -(System.Numerics.BigInteger.One << (to.Bits - 1)) - 1;
                var upper = Math.Pow(2, to.Unsigned ? to.Bits : to.Bits - 1);
                var goodLow = F.Value($"fcmp ogt {T(from)} {value.Ir}, {FloatConstant(AtOrBelow(lowest, from.Bits))}");
                var goodHigh = F.Value($"fcmp olt {T(from)} {value.Ir}, {FloatConstant(upper)}");
                TrapIf(F.Value($"xor i1 {F.Value($"and i1 {goodLow}, {goodHigh}")}, true"), "numeric conversion out of range");
            }
            return new(F.Value($"{(to.Unsigned ? "fptoui" : "fptosi")} {T(from)} {value.Ir} to {T(to)}"), to);
        }
        if (from.Kind == TypeKind.Integer && to.Kind == TypeKind.Integer)
        {
            if (check)
            {
                // One trap for both ends, which LLVM makes a single comparison.
                var below = from.Unsigned || !to.Unsigned && to.Bits >= from.Bits ? null :
                    F.Value($"icmp slt {T(from)} {value.Ir}, {(to.Unsigned ? 0 : -(System.Numerics.BigInteger.One << (to.Bits - 1)))}");
                var above = to.Bits < from.Bits || from.Unsigned && !to.Unsigned && to.Bits <= from.Bits ?
                    F.Value($"icmp {(from.Unsigned ? "ugt" : "sgt")} {T(from)} {value.Ir}, {(System.Numerics.BigInteger.One << (to.Unsigned ? to.Bits : to.Bits - 1)) - 1}") : null;
                if ((below is not null && above is not null ? F.Value($"or i1 {below}, {above}") : below ?? above) is { } outside)
                { TrapIf(outside, "numeric conversion out of range"); }
            }
            var result = to.Bits == from.Bits ? value.Ir : F.Value($"{(to.Bits < from.Bits ? "trunc" : from.Unsigned ? "zext" : "sext")} {T(from)} {value.Ir} to {T(to)}");
            return new(result, to);
        }
        throw new InvalidOperationException("invalid lowered conversion");
    }
    // A checked conversion to any integer type but u64 on x86-64, whose instruction for it returns
    // the least i64 when the value doesn't fit an i64. Checking the integer it returns takes one
    // comparison, where checking the float before takes two.
    private string FloatToInteger(Value value, TypeSymbol to)
    {
        var single = value.Type.Bits == 32;
        var vector = single ? "<4 x float>" : "<2 x double>";
        var name = single ? "llvm.x86.sse.cvttss2si64" : "llvm.x86.sse2.cvttsd2si64";
        declarations.TryAdd(name, $"declare i64 {Global(name)}({vector})");
        var operand = F.Value($"insertelement {vector} poison, {T(value.Type)} {value.Ir}, i64 0");
        var whole = F.Value($"call i64 {Global(name)}({vector} {operand})");
        if (to.Bits < 64)
        {
            var least = to.Unsigned ? System.Numerics.BigInteger.Zero : -(System.Numerics.BigInteger.One << (to.Bits - 1));
            var offset = F.Value($"sub i64 {whole}, {least}");
            TrapIf(F.Value($"icmp ugt i64 {offset}, {(System.Numerics.BigInteger.One << to.Bits) - 1}"), "numeric conversion out of range");
            return F.Value($"trunc i64 {whole} to {T(to)}");
        }
        // The least i64 is also the right answer for the one float equal to it.
        var suspect = F.Fresh("convert.suspect"); var converted = F.Fresh("convert.done");
        var minimum = F.Value($"icmp eq i64 {whole}, {long.MinValue}");
        F.Branch(RawCall("i1", "llvm.expect.i1", "i1 " + minimum, "i1 false"), suspect, converted);
        F.Mark(suspect);
        TrapIf(F.Value($"fcmp une {T(value.Type)} {value.Ir}, {FloatConstant(long.MinValue)}"), "numeric conversion out of range");
        F.Branch(converted);
        F.Mark(converted);
        return whole;
    }
    // `values as f32[]`: a new list of each number converted, checked as one `as` is.
    private Value ConvertList(Value list, TypeSymbol to, bool check)
    {
        var from = list.Type.Element!;
        var result = F.Slot("ptr");
        F.Emit($"store ptr {Take(NewList(to))}, ptr {result}");
        var length = RawCall("i64", "chi_list_length", "ptr " + list.Ir);
        var cursor = F.Slot("i64");
        F.Emit($"store i64 0, ptr {cursor}");
        var next = F.Fresh("convert.check"); var body = F.Fresh("convert.body"); var end = F.Fresh("convert.end");
        F.Branch(next);
        F.Mark(next);
        var at = F.Value($"load i64, ptr {cursor}");
        F.Branch(F.Value($"icmp slt i64 {at}, {length}"), body, end);
        F.Mark(body);
        var item = new Value(F.Value($"load {T(from)}, ptr {ListElement(list.Ir, at, from)}"), from);
        RawCall("void", "chi_list_push", "ptr " + result, "ptr " + Address(ConvertValue(item, to.Element!, check)));
        F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {cursor}");
        F.Branch(next);
        F.Mark(end);
        Release(list);
        return Own(F.Value($"load ptr, ptr {result}"), to);
    }
    // `values as f32[4]`: each element of a fixed-size array of numbers converted.
    private Value ConvertArray(Value array, TypeSymbol to, bool check)
    {
        var from = array.Type;
        var source = Address(array);
        var result = F.Slot(T(to));
        var cursor = F.Slot("i64");
        F.Emit($"store i64 0, ptr {cursor}");
        var next = F.Fresh("convert.check"); var body = F.Fresh("convert.body"); var end = F.Fresh("convert.end");
        F.Branch(next);
        F.Mark(next);
        var at = F.Value($"load i64, ptr {cursor}");
        F.Branch(F.Value($"icmp slt i64 {at}, {to.Length}"), body, end);
        F.Mark(body);
        var item = new Value(F.Value($"load {T(from.Element!)}, ptr {F.Value($"getelementptr {T(from)}, ptr {source}, i64 0, i64 {at}")}"), from.Element!);
        var converted = ConvertValue(item, to.Element!, check);
        F.Emit($"store {T(to.Element!)} {converted.Ir}, ptr {F.Value($"getelementptr {T(to)}, ptr {result}, i64 0, i64 {at}")}");
        F.Emit($"store i64 {F.Value($"add i64 {at}, 1")}, ptr {cursor}");
        F.Branch(next);
        F.Mark(end);
        return new(F.Value($"load {T(to)}, ptr {result}"), to);
    }
    private static string FloatConstant(double value) => "0x" + unchecked((ulong)BitConverter.DoubleToInt64Bits(value)).ToString("X16", CultureInfo.InvariantCulture);
    // The largest float of `bits` bits (32 or 64) that is at most `whole`. A value is above
    // `whole` exactly when it is above that float, since no float lies between the two.
    private static double AtOrBelow(System.Numerics.BigInteger whole, int bits)
    {
        if (bits == 32)
        {
            var single = (float)whole;
            return new System.Numerics.BigInteger(single) > whole ? MathF.BitDecrement(single) : single;
        }
        var number = (double)whole;
        return new System.Numerics.BigInteger(number) > whole ? Math.BitDecrement(number) : number;
    }
    private Value EmitUnary(BoundUnary unary)
    {
        if (unary.Operator == "&")
        {
            var place = GetPlace(unary.Operand);
            return new(place.Ir, unary.Type);
        }
        if (unary.Operator == "*")
        {
            var pointer = EmitExpression(unary.Operand);
            return Read(new(pointer.Ir, unary.Type));
        }
        var operand = EmitExpression(unary.Operand);
        if (unary.Operator == "+") { return operand; }
        if (unary.Operator == "!") { return new(F.Value($"xor i1 {operand.Ir}, true"), Types.Bool); }
        if (unary.Operator == "~") { return new(F.Value($"xor {T(operand.Type)} {operand.Ir}, -1"), operand.Type); }
        if (operand.Type.Kind == TypeKind.Float) { return new(F.Value($"fneg {T(operand.Type)} {operand.Ir}"), operand.Type); }
        return new(Arithmetic("0", operand.Ir, operand.Type, "-"), operand.Type);
    }
    private Value EmitBinary(BoundBinary binary)
    {
        // Comparing needs no reference to an operand while nothing can run between reading it and
        // comparing it: only a user's compareTo, which takes references of its own.
        var comparison = binary.Operator is "==" or "!=" or "===" or "!==" or "<" or ">" or "<=" or ">=";
        var left = (comparison && IsInert(binary.Right) ? Borrowed(binary.Left) : null) ?? EmitExpression(binary.Left);
        if (binary.Operator is "&&" or "||")
        {
            return BranchValue(left.Ir, Types.Bool,
                () => binary.Operator == "&&" ? EmitExpression(binary.Right) : new("true", Types.Bool),
                () => binary.Operator == "||" ? EmitExpression(binary.Right) : new("false", Types.Bool));
        }
        if (binary.Operator == "??")
        {
            var flag = HasValue(left.Ir, left.Type);
            var result = BranchValue(flag, binary.Type, () =>
            {
                var value = ValueOf(left.Ir, left.Type);
                RetainRaw(value, left.Type.Element!);
                var inner = Own(value, left.Type.Element!);
                if (binary.Type.Kind != TypeKind.Optional) { return inner; }
                return Own(Wrap(Take(inner), binary.Type), binary.Type);
            }, () => EmitExpression(binary.Right));
            Release(left);
            return result;
        }
        var right = (comparison ? Borrowed(binary.Right) : null) ?? EmitExpression(binary.Right);
        if (F.Dead) { return new("zeroinitializer", binary.Type); }
        string output;
        if (binary.Operator is "===" or "!==")
        {
            var first = left.Type.Kind == TypeKind.Optional ? ValueOf(left.Ir, left.Type) : left.Ir;
            var second = right.Type.Kind == TypeKind.Optional ? ValueOf(right.Ir, right.Type) : right.Ir;
            output = F.Value($"icmp {(binary.Operator == "===" ? "eq" : "ne")} ptr {first}, {second}");
            Release(left); Release(right);
            return new(output, Types.Bool);
        }
        if (binary.Type.Kind == TypeKind.Pointer)
        {
            var offset = binary.Operator == "-" ? F.Value($"sub i64 0, {right.Ir}") : right.Ir;
            return new(F.Value($"getelementptr {T(binary.Type.Element!)}, ptr {left.Ir}, i64 {offset}"), binary.Type);
        }
        if (binary.Operator is "==" or "!=" && left.Type.Kind == TypeKind.Optional && (IsNull(binary.Left) || IsNull(binary.Right)))
        {
            var flag = IsNull(binary.Left) ? HasValue(right.Ir, right.Type) : HasValue(left.Ir, left.Type);
            output = binary.Operator == "==" ? F.Value($"xor i1 {flag}, true") : flag;
        }
        else if (binary.Operator is "==" or "!=")
        {
            output = Equal(left.Ir, right.Ir, left.Type);
            if (binary.Operator == "!=") { output = F.Value($"xor i1 {output}, true"); }
        }
        else if (binary.Operator is "<" or ">" or "<=" or ">=") { output = Compare(left.Ir, right.Ir, left.Type, binary.Operator); }
        else if (binary.Type == Types.String) { output = RawCall("ptr", "chi_string_concat", "ptr " + left.Ir, "ptr " + right.Ir); }
        else if (binary.Type.Kind == TypeKind.List) { output = RawCall("ptr", "chi_list_concat", "ptr " + left.Ir, "ptr " + right.Ir); }
        else if (binary.Type == Types.Range)
        {
            output = F.Value($"insertvalue {T(Types.Range)} zeroinitializer, i64 {left.Ir}, 0");
            output = F.Value($"insertvalue {T(Types.Range)} {output}, i64 {right.Ir}, 1");
            output = F.Value($"insertvalue {T(Types.Range)} {output}, i1 {(binary.Operator == "..=" ? "true" : "false")}, 2");
        }
        // A sum in an index the check before a versioned loop found can't overflow (NativeEmitter.Loops.cs).
        else if (current.NoOverflow?.Contains(binary) == true) { output = F.Value($"{(binary.Operator == "+" ? "add" : "sub")} nsw i64 {left.Ir}, {right.Ir}"); }
        else { output = Arithmetic(left.Ir, right.Ir, left.Type, binary.Operator, right.Type); }
        Release(left); Release(right);
        return Own(output, binary.Type);
    }

    private string Arithmetic(string left, string right, TypeSymbol type, string op, TypeSymbol? rightType = null)
    {
        if (type.Kind == TypeKind.Float)
        {
            var operation = op switch { "+" => "fadd", "-" => "fsub", "*" => "fmul", "/" => "fdiv", "%" => "frem", _ => throw new InvalidOperationException("invalid float operator") };
            return F.Value($"{operation} {T(type)} {left}, {right}");
        }
        if (op is "+" or "-" or "*")
        {
            var operation = op == "+" ? "add" : op == "-" ? "sub" : "mul";
            var intrinsic = $"llvm.{(type.Unsigned ? "u" : "s")}{operation}.with.overflow.i{type.Bits}";
            var pairType = "{ " + T(type) + ", i1 }";
            var pair = RawCall(pairType, intrinsic, T(type) + " " + left, T(type) + " " + right);
            var overflow = F.Value($"extractvalue {pairType} {pair}, 1");
            TrapIf(overflow, "integer overflow");
            return F.Value($"extractvalue {pairType} {pair}, 0");
        }
        if (op is "/" or "%")
        {
            TrapIf(F.Value($"icmp eq {T(type)} {right}, 0"), "division by zero");
            if (!type.Unsigned)
            {
                var minimum = -(System.Numerics.BigInteger.One << (type.Bits - 1));
                var atMinimum = F.Value($"icmp eq {T(type)} {left}, {minimum}");
                var negativeOne = F.Value($"icmp eq {T(type)} {right}, -1");
                TrapIf(F.Value($"and i1 {atMinimum}, {negativeOne}"), "integer division overflow");
            }
            return F.Value($"{(type.Unsigned ? "u" : "s")}{(op == "/" ? "div" : "rem")} {T(type)} {left}, {right}");
        }
        if (op is "<<" or ">>")
        {
            rightType ??= type;
            if (!rightType.Unsigned) { TrapIf(F.Value($"icmp slt {T(rightType)} {right}, 0"), "shift amount out of range"); }
            TrapIf(F.Value($"icmp uge {T(rightType)} {right}, {type.Bits}"), "shift amount out of range");
            var amount = rightType.Bits == type.Bits ? right : F.Value($"{(rightType.Bits > type.Bits ? "trunc" : "zext")} {T(rightType)} {right} to {T(type)}");
            return F.Value($"{(op == "<<" ? "shl" : type.Unsigned ? "lshr" : "ashr")} {T(type)} {left}, {amount}");
        }
        var wrapping = op switch { "&+" => "add", "&-" => "sub", "&*" => "mul", "&" => "and", "|" => "or", "^" => "xor", _ => throw new InvalidOperationException("invalid integer operator") };
        return F.Value($"{wrapping} {T(type)} {left}, {right}");
    }
    private static bool IsNull(BoundExpression expression) =>
        expression is BoundConstant { Constant.Value: null } or BoundConversion { Value: BoundConstant { Constant.Value: null } };
    private string Compare(string left, string right, TypeSymbol type, string op)
    {
        var suffix = op switch { "<" => "lt", ">" => "gt", "<=" => "le", ">=" => "ge", _ => throw new InvalidOperationException("invalid comparison") };
        if (B.OrderOf(type) is { } compare)
        {
            var result = CallMember(compare, new(left, type), new Value(right, type));
            return F.Value($"icmp s{suffix} i64 {result.Ir}, 0");
        }
        if (type.Kind == TypeKind.Float) { return F.Value($"fcmp o{suffix} {T(type)} {left}, {right}"); }
        if (type == Types.String)
        {
            var compared = RawCall("i32", "chi_string_compare", "ptr " + left, "ptr " + right);
            return F.Value($"icmp s{suffix} i32 {compared}, 0");
        }
        if (type.Kind == TypeKind.Enum)
        {
            var first = F.Value($"extractvalue {T(type)} {left}, 0");
            var second = F.Value($"extractvalue {T(type)} {right}, 0");
            return F.Value($"icmp u{suffix} i32 {first}, {second}");
        }
        return F.Value($"icmp {(type.Unsigned ? "u" : "s")}{suffix} {T(type)} {left}, {right}");
    }
    // What `compareTo` returns: -1, 0 or 1, as an integer of the LLVM type `result`.
    private string Ordering(string left, string right, TypeSymbol type, string result)
    {
        var less = Compare(left, right, type, "<");
        var greater = Compare(left, right, type, ">");
        return F.Value($"select i1 {less}, {result} -1, {result} {F.Value($"select i1 {greater}, {result} 1, {result} 0")}");
    }
    private Value DefaultValue(TypeSymbol type)
    {
        switch (type.Kind)
        {
            case TypeKind.String: return new(String(""), type);
            case TypeKind.List: return NewList(type);
            case TypeKind.Map: case TypeKind.Set: return Own(NewMap(type), type);
            case TypeKind.Struct: case TypeKind.Tuple:
            {
                var fields = type.Kind == TypeKind.Struct ? type.Fields.Select(field => field.Type).ToArray() : type.Elements.ToArray();
                var result = "zeroinitializer";
                for (var index = 0; index < fields.Length; index++) { result = F.Value($"insertvalue {T(type)} {result}, {T(fields[index])} {Take(DefaultValue(fields[index]))}, {index}"); }
                return Own(result, type);
            }
            case TypeKind.Array: return FilledArray(DefaultValue(type.Element!), type);
            default: return new("zeroinitializer", type);
        }
    }
    private string ErrorBox(Value value)
    {
        var message = ToText(value, errorName: true);
        var payload = RawCall("ptr", "chi_alloc", "i64 " + Size(value.Type), "ptr " + DestroyHelper(value.Type));
        var data = RawCall("ptr", "chi_data", "ptr " + payload);
        F.Emit($"store {T(value.Type)} {Take(value)}, ptr {data}");
        return RawCall("ptr", "chi_error_new", "i64 " + value.Type.Id, "ptr " + payload, "ptr " + Take(message));
    }
    // Standard-library functions implemented by the C runtime take Chimera values directly.
    // The parts are evaluated first, then written into the result by one runtime call, which
    // formats integers and characters itself (chi_text_join), so the text is allocated once.
    private Value EmitInterpolation(BoundInterpolation interpolation)
    {
        var pieces = new List<(int Kind, string Value)>();
        var held = new List<Value>();
        foreach (var part in interpolation.Parts)
        {
            if (part is BoundConstant { Constant.Value: string { Length: 0 } }) { continue; }
            var value = EmitExpression(part);
            if (F.Dead) { return new("zeroinitializer", Types.String); }
            switch (value.Type.Kind)
            {
                case TypeKind.Integer:
                    pieces.Add((value.Type.Unsigned ? 2 : 1, value.Type.Bits == 64 ? value.Ir : F.Value($"{(value.Type.Unsigned ? "zext" : "sext")} {T(value.Type)} {value.Ir} to i64")));
                    break;
                case TypeKind.Character:
                    pieces.Add((3, F.Value($"zext i32 {value.Ir} to i64")));
                    break;
                default:
                    var text = ToText(value);
                    held.Add(value); held.Add(text);
                    pieces.Add((0, F.Value($"ptrtoint ptr {text.Ir} to i64")));
                    break;
            }
        }
        if (pieces.Count == 0) { return new(String(""), Types.String); }
        var array = F.Scratch($"[{pieces.Count} x {{ i64, i64 }}]");
        for (var index = 0; index < pieces.Count; index++)
        {
            F.Emit($"store i64 {pieces[index].Kind}, ptr {F.Value($"getelementptr [{pieces.Count} x {{ i64, i64 }}], ptr {array}, i64 0, i64 {index}, i32 0")}");
            F.Emit($"store i64 {pieces[index].Value}, ptr {F.Value($"getelementptr [{pieces.Count} x {{ i64, i64 }}], ptr {array}, i64 0, i64 {index}, i32 1")}");
        }
        var joined = Own(RawCall("ptr", "chi_text_join", "ptr " + array, "i64 " + pieces.Count), Types.String);
        foreach (var value in held) { Release(value); }
        return joined;
    }
    private Value IntrinsicCall(BoundCall call)
    {
        var target = call.Direct!;
        var arguments = new Value[call.Arguments.Count];
        foreach (var index in call.EvaluationOrder) { arguments[index] = EmitExpression(call.Arguments[index]!); }
        var parameterTypes = target.Parameters.Select(parameter => IntrinsicType(parameter.Type)).ToArray();
        var values = arguments.Select((argument, index) => parameterTypes[index] + " " + (argument.Type == Types.Bool ? F.Value($"zext i1 {argument.Ir} to i32") : argument.Ir)).ToArray();
        var returnType = IntrinsicType(target.ReturnType);
        var raw = RawCall(returnType, target.Intrinsic!, values);
        foreach (var argument in arguments) { Release(argument); }
        if (NoValue(target.ReturnType)) { return new("zeroinitializer", Types.Void); }
        if (target.ReturnType == Types.Bool) { return new(F.Value($"icmp ne i32 {raw}, 0"), Types.Bool); }
        return Own(raw, target.ReturnType);
    }
    private string IntrinsicType(TypeSymbol type) => type == Types.Bool ? "i32" : T(type);
}
