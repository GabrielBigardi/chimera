namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    private string Pattern(BoundPattern pattern, Value value)
    {
        if (value.Type.Kind == TypeKind.Optional)
        {
            var flag = F.Value($"extractvalue {T(value.Type)} {value.Ir}, 0");
            if (pattern is BoundLiteralPattern { Value.Value: null }) { return F.Value($"xor i1 {flag}, true"); }
            if (pattern is BoundBindingPattern { Variable: null }) { return "true"; }
            return BranchValue(flag, Types.Bool,
                () => new(Pattern(pattern, new(F.Value($"extractvalue {T(value.Type)} {value.Ir}, 1"), value.Type.Element!)), Types.Bool),
                () => new("false", Types.Bool)).Ir;
        }
        switch (pattern)
        {
            case BoundBindingPattern binding:
                if (binding.Variable is not null)
                {
                    RetainRaw(value.Ir, value.Type);
                    Store(VariablePlace(binding.Variable), Own(value.Ir, value.Type));
                }
                return "true";
            case BoundLiteralPattern literal: return Equal(value.Ir, Constant(literal.Value), value.Type);
            case BoundRangePattern range:
            {
                var first = Compare(value.Ir, Constant(range.Start), value.Type, ">=");
                var last = Compare(value.Ir, Constant(range.End), value.Type, range.Inclusive ? "<=" : "<");
                return F.Value($"and i1 {first}, {last}");
            }
            case BoundCasePattern item:
            {
                var tag = F.Value($"extractvalue {T(value.Type)} {value.Ir}, 0");
                return BranchValue(F.Value($"icmp eq i32 {tag}, {item.Case.Tag}"), Types.Bool, () =>
                {
                    var result = "true";
                    if (item.Fields.Count != 0)
                    {
                        var data = RawCall("ptr", "chi_data", "ptr " + F.Value($"extractvalue {T(value.Type)} {value.Ir}, 1"));
                        var type = PayloadType(item.Case);
                        var body = F.Value($"load {T(type)}, ptr {data}");
                        for (var index = 0; index < item.Fields.Count; index++)
                        {
                            var field = F.Value($"extractvalue {T(type)} {body}, {index}");
                            result = F.Value($"and i1 {result}, {Pattern(item.Fields[index], new(field, item.Case.Fields[index].Type))}");
                        }
                    }
                    return new(result, Types.Bool);
                }, () => new("false", Types.Bool)).Ir;
            }
            case BoundTuplePattern tuple:
            {
                var result = "true";
                for (var index = 0; index < tuple.Elements.Count; index++)
                {
                    var element = F.Value($"extractvalue {T(value.Type)} {value.Ir}, {index}");
                    result = F.Value($"and i1 {result}, {Pattern(tuple.Elements[index], new(element, value.Type.Elements[index]))}");
                }
                return result;
            }
            default: throw new InvalidOperationException("unsupported native pattern");
        }
    }
    private string ArmCondition(BoundArm arm, Value subject)
    {
        var match = "false";
        foreach (var pattern in arm.Patterns)
        {
            var previous = match;
            match = BranchValue(previous, Types.Bool, () => new("true", Types.Bool),
                () => new(Pattern(pattern, subject), Types.Bool)).Ir;
        }
        if (arm.Guard is not null)
        {
            var previous = match;
            match = BranchValue(previous, Types.Bool, () => EmitExpression(arm.Guard), () => new("false", Types.Bool)).Ir;
        }
        return match;
    }
    private Value EmitSwitchValue(BoundSwitch switched)
    {
        var subject = EmitExpression(switched.Subject);
        var slot = switched.Type.Kind is TypeKind.Void or TypeKind.Never ? null : F.Slot(T(switched.Type));
        if (slot is not null && NeedsRelease(switched.Type)) { current.Temps.Add(new(slot, switched.Type)); }
        var end = F.Fresh("switch.end");
        var reachable = false;
        foreach (var arm in switched.Arms)
        {
            current.Scopes.Add([]);
            foreach (var variable in arm.Variables) { AllocateLocal(variable); }
            var body = F.Fresh("arm.body"); var next = F.Fresh("arm.next");
            F.Branch(ArmCondition(arm, subject), body, next);
            F.Mark(body);
            var value = EmitExpression(arm.Value!);
            if (!F.Dead)
            {
                if (slot is not null) { F.Emit($"store {T(switched.Type)} {Take(value)}, ptr {slot}"); }
                CleanupScopes(current.Scopes.Count - 1);
                reachable = true;
                F.Branch(end);
            }
            F.Mark(next);
            CleanupScopes(current.Scopes.Count - 1);
            current.Scopes.RemoveAt(current.Scopes.Count - 1);
        }
        RawCall("void", "chi_trap_string", "ptr " + String("exhaustive switch reached no arm"));
        F.Emit("unreachable");
        F.Mark(end);
        if (!reachable) { F.Emit("unreachable"); return new("zeroinitializer", switched.Type); }
        Release(subject);
        return slot is null ? new("zeroinitializer", switched.Type) : new(F.Value($"load {T(switched.Type)}, ptr {slot}"), switched.Type, NeedsRelease(switched.Type) ? slot : null);
    }
    private void EmitSwitchStatement(BoundSwitchStatement switched)
    {
        Value subject = null!;
        Protected([switched.Subject], () => subject = EmitExpression(switched.Subject));
        var end = F.Fresh("switch.end");
        var reachable = false;
        foreach (var arm in switched.Arms)
        {
            current.Scopes.Add([]);
            foreach (var variable in arm.Variables) { AllocateLocal(variable); }
            var body = F.Fresh("arm.body"); var next = F.Fresh("arm.next");
            F.Branch(ArmCondition(arm, subject), body, next);
            F.Mark(body);
            EmitStatement(arm.Body!);
            if (!F.Dead) { CleanupScopes(current.Scopes.Count - 1); reachable = true; F.Branch(end); }
            F.Mark(next);
            CleanupScopes(current.Scopes.Count - 1);
            current.Scopes.RemoveAt(current.Scopes.Count - 1);
        }
        RawCall("void", "chi_trap_string", "ptr " + String("exhaustive switch reached no arm"));
        F.Emit("unreachable");
        F.Mark(end);
        if (!reachable) { F.Emit("unreachable"); }
        Release(subject);
    }
}
