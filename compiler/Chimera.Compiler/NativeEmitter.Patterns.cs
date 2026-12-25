namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    private string Pattern(BoundPattern pattern, Value value)
    {
        if (value.Type.Kind == TypeKind.Optional)
        {
            var flag = HasValue(value.Ir, value.Type);
            if (pattern is BoundLiteralPattern { Value.Value: null }) { return F.Value($"xor i1 {flag}, true"); }
            if (pattern is BoundBindingPattern { Variable: null }) { return "true"; }
            return BranchValue(flag, Types.Bool,
                () => new(Pattern(pattern, new(ValueOf(value.Ir, value.Type), value.Type.Element!)), Types.Bool),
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
    // The guard of a `switch` statement's arm is a step of its own (17.6), like the subject before
    // it; those of a `switch` expression are part of the statement the expression is in.
    private string ArmCondition(BoundArm arm, Value subject, bool statement)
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
            match = BranchValue(previous, Types.Bool, () =>
            {
                Value guard = null!;
                if (statement) { Protected([arm.Guard], () => guard = EmitExpression(arm.Guard)); }
                else { guard = EmitExpression(arm.Guard); }
                return guard;
            }, () => new("false", Types.Bool)).Ir;
        }
        return match;
    }
    // Labels for the arms when every pattern is an integer or `_`: one LLVM switch then goes straight
    // to the right arm. LLVM rebuilds only parts of such a switch from tests made one after another.
    private string[]? SwitchTable(IReadOnlyList<BoundArm> arms, Value subject)
    {
        if (subject.Type.Kind != TypeKind.Integer || F.Dead) { return null; }
        if (arms.Any(arm => arm.Guard is not null || !arm.Patterns.All(pattern => pattern is BoundLiteralPattern or BoundBindingPattern { Variable: null }))) { return null; }
        var labels = arms.Select(_ => F.Fresh("arm.body")).ToArray();
        var targets = new Dictionary<string, string>();
        string? otherwise = null;
        for (var index = 0; index < arms.Count && otherwise is null; index++)
        {
            foreach (var literal in arms[index].Patterns.OfType<BoundLiteralPattern>()) { targets.TryAdd(Constant(literal.Value), labels[index]); }
            if (arms[index].Patterns.Any(pattern => pattern is BoundBindingPattern)) { otherwise = labels[index]; }
        }
        var missing = F.Fresh("arm.missing");
        var type = T(subject.Type);
        F.Emit($"switch {type} {subject.Ir}, label %{otherwise ?? missing} [ {string.Join(" ", targets.Select(target => $"{type} {target.Key}, label %{target.Value}"))} ]");
        return [.. labels, missing];
    }
    private Value EmitSwitchValue(BoundSwitch switched)
    {
        var subject = EmitExpression(switched.Subject);
        var slot = switched.Type.Kind is TypeKind.Void or TypeKind.Never ? null : F.Slot(T(switched.Type));
        if (slot is not null && NeedsRelease(switched.Type)) { current.Temps.Add(new(slot, switched.Type)); }
        var end = F.Fresh("switch.end");
        var reachable = false;
        var table = SwitchTable(switched.Arms, subject);
        for (var index = 0; index < switched.Arms.Count; index++)
        {
            var arm = switched.Arms[index];
            current.Scopes.Add([]);
            foreach (var variable in arm.Variables) { AllocateLocal(variable); }
            var body = table?[index] ?? F.Fresh("arm.body"); var next = table?[index + 1] ?? F.Fresh("arm.next");
            if (table is null) { F.Branch(ArmCondition(arm, subject, statement: false), body, next); F.Mark(body); }
            else if (index == 0) { F.Mark(body); }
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
        var table = SwitchTable(switched.Arms, subject);
        for (var index = 0; index < switched.Arms.Count; index++)
        {
            var arm = switched.Arms[index];
            current.Scopes.Add([]);
            foreach (var variable in arm.Variables) { AllocateLocal(variable); }
            var body = table?[index] ?? F.Fresh("arm.body"); var next = table?[index + 1] ?? F.Fresh("arm.next");
            if (table is null) { F.Branch(ArmCondition(arm, subject, statement: true), body, next); F.Mark(body); }
            else if (index == 0) { F.Mark(body); }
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
