namespace Chimera.Compiler;

public sealed partial class Binder
{
    private IReadOnlyList<BoundArm> BindArms(TypeSymbol subject, IReadOnlyList<SwitchArmSyntax> syntax, bool expression, TypeSymbol? expected, SourceSpan keyword)
    {
        var arms = new List<BoundArm>();
        var covered = new HashSet<string>(StringComparer.Ordinal);
        var allCovered = false;
        // Every arm starts from what null checks proved before the switch, and what they prove in all
        // the arms that go on to the code after it holds there.
        var before = new HashSet<(VariableSymbol Root, string Path)>(narrowed);
        HashSet<(VariableSymbol Root, string Path)>? after = null;
        foreach (var arm in syntax)
        {
            narrowed = new(before);
            if (allCovered) { throw Error(arm.Span, "this switch arm can never match", "remove the arm after the wildcard", "CHI0010"); }
            var parent = scope;
            scope = new(parent);
            var patterns = new List<BoundPattern>();
            var bindings = new Dictionary<string, VariableSymbol>();
            foreach (var pattern in arm.Patterns)
            {
                var currentBindings = new Dictionary<string, VariableSymbol>();
                var bound = BindPattern(pattern, subject, bindings, currentBindings);
                if (patterns.Count > 0 && !bindings.Keys.ToHashSet().SetEquals(currentBindings.Keys))
                { throw Error(pattern.Span, "alternative patterns must bind the same names and types", "use the same bindings in every alternative"); }
                foreach (var (name, variable) in currentBindings) { bindings.TryAdd(name, variable); }
                patterns.Add(bound);
                var key = CoverageKey(bound);
                if (arm.Guard is null && key is not null)
                {
                    // After a name has matched every value that isn't `null`, only `null` is left.
                    if (!covered.Add(key) || covered.Contains("nonnull") && key is not ("nonnull" or "null"))
                    { throw Error(pattern.Span, "this switch arm can never match", "remove the duplicate arm", "CHI0010"); }
                    if (key == "*" || covered.Contains("null") && covered.Contains("nonnull")) { allCovered = true; }
                }
            }
            foreach (var variable in bindings.Values) { AddLocal(variable); }
            var guard = arm.Guard is null ? null : RequireBool(BindExpression(arm.Guard), arm.Guard.Span);
            // The next arms run after this guard too, so they can't rely on what it changed.
            before.IntersectWith(narrowed);
            var value = expression ? BindExpression(arm.Value!, expected) : null;
            var body = expression ? null : BindStatement(arm.Body!);
            arms.Add(new(patterns, guard, value, body, scope.Locals.ToArray(), arm.Span));
            if (value is null ? !Terminates(body!) : value.Type.Kind != TypeKind.Never)
            {
                if (after is null) { after = narrowed; } else { after.IntersectWith(narrowed); }
            }
            scope = parent;
        }
        narrowed = after ?? before;
        if (arms.Count == 0) { throw Error(syntax.FirstOrDefault()?.Span ?? new(0, 0), "a switch needs an arm", "add an exhaustive set of arms", "CHI0009"); }
        var core = subject.Kind == TypeKind.Optional ? subject.Element! : subject;
        var complete = allCovered || covered.Contains("nonnull") || core.Kind == TypeKind.Enum && core.Cases.All(item => covered.Contains("case:" + item.Name)) ||
            core == Types.Bool && covered.Contains("literal:True") && covered.Contains("literal:False");
        if (subject.Kind == TypeKind.Optional) { complete = allCovered || complete && covered.Contains("null"); }
        if (!complete)
        {
            var missing = core.Kind == TypeKind.Enum ? core.Cases.Where(item => !covered.Contains("case:" + item.Name))
                .Select(item => "." + item.Name + (item.Fields.Count == 0 ? "" : "(" + string.Join(", ", item.Fields.Select(field => field.Name)) + ")")).ToArray() : [];
            var help = missing.Length == 1 ? $"add an arm for \u0060{missing[0]}\u0060, or \u0060_\u0060 for everything else" :
                missing.Length > 1 ? "add arms for " + string.Join(", ", missing.Select(name => $"\u0060{name}\u0060")) + ", or \u0060_\u0060 for everything else" :
                "add a \u0060_\u0060 arm for the remaining values";
            throw Error(new(keyword.Start, 6), $"this \u0060switch\u0060 doesn't handle every \u0060{Display(subject)}\u0060", help, "CHI0009");
        }
        return arms;
    }

    private BoundPattern BindPattern(PatternSyntax pattern, TypeSymbol subject, Dictionary<string, VariableSymbol> shared, Dictionary<string, VariableSymbol> bindings)
    {
        var core = subject.Kind == TypeKind.Optional ? subject.Element! : subject;
        switch (pattern)
        {
            case BindingPattern binding:
            {
                if (binding.Name == "_") { return new BoundBindingPattern(null, subject, binding.Span); }
                if (bindings.ContainsKey(binding.Name)) { throw Error(binding.Span, "a pattern binds this name more than once", "use distinct names", "CHI0030"); }
                var variable = shared.GetValueOrDefault(binding.Name) ?? new VariableSymbol(binding.Name, core, false, binding.Span) { Owner = function, Module = module };
                if (!Types.Same(variable.Type, core)) { throw Error(binding.Span, "alternative patterns bind incompatible types", "use matching types"); }
                bindings.Add(binding.Name, variable);
                return new BoundBindingPattern(variable, subject, binding.Span);
            }
            case LiteralPattern literal:
            {
                var type = literal.Value is NullLiteral ? subject : core;
                if (literal.Value is NullLiteral && subject.Kind != TypeKind.Optional) { throw Error(literal.Span, "null can't match a non-optional value", "remove this arm", "CHI0010"); }
                var constant = Convert(BindLiteral(literal.Value, literal.Span, type), type, literal.Span);
                return new BoundLiteralPattern(ConstantEvaluator.Evaluate(constant, this, (span, message) => Error(span, message, "use a literal pattern")), literal.Span);
            }
            case RangePattern range:
            {
                if (!core.Numeric && core != Types.Char) { throw Error(range.Span, "range patterns need numbers or characters", "use a compatible literal pattern"); }
                var first = Convert(BindLiteral(range.Start, range.Span, core), core, range.Span);
                var last = Convert(BindLiteral(range.End, range.Span, core), core, range.Span);
                return new BoundRangePattern(ConstantEvaluator.Evaluate(first, this, (span, message) => Error(span, message, "use a literal")),
                    ConstantEvaluator.Evaluate(last, this, (span, message) => Error(span, message, "use a literal")), range.Inclusive, range.Span);
            }
            case CasePattern item:
            {
                if (core.Kind != TypeKind.Enum) { throw Error(item.Span, "an enum case pattern needs an enum subject", "match a value of the enum type"); }
                if (item.TypeName is not null && TryResolveTypeValue(new NameExpression(item.TypeName, item.Span))?.Root != core.Root)
                { throw Error(item.Span, "this enum case belongs to a different type", "use a case of the subject's type"); }
                var enumCase = FindCase(core, item.Name, item.Span);
                if (item.Rest ? item.Fields.Count > enumCase.Fields.Count : item.Fields.Count != enumCase.Fields.Count)
                { throw Error(item.Span, "enum case pattern has the wrong number of fields", item.Rest ? "remove fields the case doesn't have" : "match every associated field, or end the pattern with `..`"); }
                var used = new HashSet<int>();
                var fields = new BoundPattern[enumCase.Fields.Count];
                for (var index = 0; index < item.Fields.Count; index++)
                {
                    var fieldIndex = item.Fields[index].Name is null ? index : enumCase.Fields.ToList().FindIndex(field => field.Name == item.Fields[index].Name);
                    if (fieldIndex < 0 || !used.Add(fieldIndex)) { throw Error(item.Span, "enum pattern field names must match and be unique", "match each case field once"); }
                    fields[fieldIndex] = BindPattern(item.Fields[index].Pattern, enumCase.Fields[fieldIndex].Type, shared, bindings);
                }
                // `..` matches each field not written with a discard.
                for (var index = 0; index < fields.Length; index++)
                { fields[index] ??= BindPattern(new BindingPattern("_", item.Span), enumCase.Fields[index].Type, shared, bindings); }
                return new BoundCasePattern(enumCase, fields, item.Span);
            }
            case TuplePattern tuple:
            {
                if (core.Kind != TypeKind.Tuple || core.Elements.Count != tuple.Elements.Count)
                { throw Error(tuple.Span, "this tuple pattern doesn't match the value's type", "use one pattern per tuple element"); }
                var elements = tuple.Elements.Select((element, index) => BindPattern(element, core.Elements[index], shared, bindings)).ToArray();
                return new BoundTuplePattern(elements, core, tuple.Span);
            }
            default: throw new InvalidOperationException("unknown pattern");
        }
    }

    private static bool Irrefutable(BoundPattern pattern) => pattern switch
    {
        BoundBindingPattern { Type.Kind: not TypeKind.Optional } or BoundBindingPattern { Variable: null } => true,
        BoundTuplePattern tuple => tuple.Elements.All(Irrefutable),
        _ => false
    };
    private static string? CoverageKey(BoundPattern pattern) => pattern switch
    {
        BoundBindingPattern { Variable: null } => "*",
        BoundBindingPattern { Type.Kind: not TypeKind.Optional } => "*",
        BoundBindingPattern => "nonnull",
        BoundLiteralPattern { Value.Value: null } => "null",
        BoundLiteralPattern literal => "literal:" + literal.Value.Value,
        BoundCasePattern item when item.Fields.All(Irrefutable) => "case:" + item.Case.Name,
        BoundTuplePattern tuple when tuple.Elements.All(Irrefutable) => "*",
        _ => null
    };
}
