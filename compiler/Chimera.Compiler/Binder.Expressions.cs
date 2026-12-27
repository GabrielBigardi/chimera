using System.Numerics;

namespace Chimera.Compiler;

public sealed partial class Binder
{
    private int expressionDepth;
    private BoundExpression BindExpression(Expression expression, TypeSymbol? expected = null)
    {
        if (++expressionDepth > 256) { throw Error(expression.Span, "expression is too deeply nested", "split it into smaller expressions"); }
        try { return BindExpressionCore(expression, expected); }
        finally { expressionDepth--; }
    }
    private BoundExpression BindExpressionCore(Expression expression, TypeSymbol? expected)
    {
        if (expected?.Kind == TypeKind.Optional && expression is not LiteralExpression { Value: NullLiteral }) { expected = expected.Element; }
        switch (expression)
        {
            case LiteralExpression literal: return BindLiteral(literal.Value, literal.Span, expected);
            case NameExpression name:
            {
                var symbol = ResolveSymbol(name.Name, name.Span);
                return BindSymbolValue(symbol, name.Span);
            }
            case UnaryExpression unary: return BindUnary(unary, expected);
            case BinaryExpression binary:
            {
                // A numeric literal takes its type from the other operand, or from the context (3.6).
                var arithmetic = binary.Operator is "+" or "-" or "*" or "/" or "%" or "&+" or "&-" or "&*" or "&" or "|" or "^" or "<<" or ">>";
                var contextual = arithmetic && expected is { Numeric: true } ? expected : null;
                if (IsNumericLiteral(binary.Left) && !IsNumericLiteral(binary.Right) && binary.Operator is not ("&&" or "||" or "??" or "..<" or "..=" or "<<" or ">>"))
                {
                    var right = BindExpression(binary.Right, contextual);
                    var literal = BindExpression(binary.Left, right.Type.Numeric ? right.Type : right.Type.Kind == TypeKind.Optional && right.Type.Element!.Numeric ? right.Type.Element : contextual);
                    return CheckBinary(literal, binary.Operator, right, binary.Span);
                }
                var left = BindExpression(binary.Left, contextual);
                if (binary.Operator is "&&" or "||")
                {
                    RequireBool(left, binary.Left.Span);
                    var before = new HashSet<(VariableSymbol Root, string Path)>(narrowed);
                    ApplyNarrowing(left, binary.Operator == "&&");
                    var right = RequireBool(BindExpression(binary.Right), binary.Right.Span);
                    // The right side may not run, so nothing it proves holds after, nor what it changes.
                    narrowed.IntersectWith(before);
                    return new BoundBinary(left, binary.Operator, right, Types.Bool, binary.Span);
                }
                if (binary.Operator == "??")
                {
                    if (left.Type.Kind != TypeKind.Optional) { throw Error(binary.Left.Span, "`??` needs an optional value on its left", "use an optional type, or remove `??`"); }
                    var right = BindExpression(binary.Right, left.Type.Element);
                    var result = right.Type.Kind == TypeKind.Optional ? left.Type : left.Type.Element!;
                    return new BoundBinary(left, "??", Convert(right, result, binary.Right.Span), result, binary.Span);
                }
                var rightExpected = left.Type == Types.Null ? null : binary.Operator is "<<" or ">>" ? null : left.Type;
                var other = BindExpression(binary.Right, rightExpected?.Kind == TypeKind.Optional ? rightExpected.Element : rightExpected);
                return CheckBinary(left, binary.Operator, other, binary.Span);
            }
            case ConditionalExpression conditional:
            {
                var condition = RequireBool(BindExpression(conditional.Condition), conditional.Condition.Span);
                var before = new HashSet<(VariableSymbol Root, string Path)>(narrowed);
                ApplyNarrowing(condition, true);
                var then = BindExpression(conditional.Then, expected);
                var afterThen = narrowed;
                narrowed = new(before);
                ApplyNarrowing(condition, false);
                var otherwise = BindExpression(conditional.Else, expected ?? (then.Type.Kind == TypeKind.Never ? null : then.Type));
                // What was known before holds after, unless either side changed it.
                narrowed.IntersectWith(before);
                narrowed.IntersectWith(afterThen);
                var type = CommonType(then.Type, otherwise.Type, conditional.Span);
                return new BoundConditional(condition, Convert(then, type, then.Span), Convert(otherwise, type, otherwise.Span), type, conditional.Span);
            }
            case CastExpression cast:
            {
                var type = ResolveType(cast.Type);
                var value = BindExpression(cast.Value);
                if (value.Type.Kind == TypeKind.Pointer || type.Kind == TypeKind.Pointer)
                {
                    RequireUnsafe(cast.Span, "converting pointers");
                    var valid = value.Type.Kind == TypeKind.Pointer && (type.Kind == TypeKind.Pointer || type.Kind == TypeKind.Integer && type.Bits == 64) ||
                        type.Kind == TypeKind.Pointer && value.Type.Kind == TypeKind.Integer && value.Type.Bits == 64;
                    if (!valid) { throw Error(cast.Span, "pointers convert to other pointers, `usize` or `isize`", "use a pointer or a 64-bit integer"); }
                    return new BoundConversion(value, type, true, cast.Span);
                }
                if (value.Type.Kind == TypeKind.Enum && value.Type.RawType is not null && type.Numeric)
                {
                    var raw = new BoundBuiltin("enum.rawValue", value, [], value.Type.RawType, cast.Span);
                    return Types.Same(raw.Type, type) ? raw : new BoundConversion(raw, type, true, cast.Span);
                }
                if (!Convertible(value.Type, type))
                { throw Error(cast.Span, "`as` converts numbers, and lists and fixed-size arrays of them", "use a compatible numeric type, or a list or array of one"); }
                return new BoundConversion(value, type, true, cast.Span);
            }
            case InterpolationExpression interpolation:
            {
                var parts = interpolation.Parts.Select(part => BindExpression(part)).ToArray();
                foreach (var part in parts) { RequirePrintable(part.Type, part.Span); }
                return new BoundInterpolation(parts, interpolation.Span);
            }
            case ListExpression list: return BindListLiteral(list, expected);
            case MapExpression map: return BindMapLiteral(map, expected);
            case TupleExpression tuple:
            {
                var values = tuple.Elements.Select((item, index) => BindExpression(item,
                    expected?.Kind == TypeKind.Tuple && index < expected.Elements.Count ? expected.Elements[index] : null)).ToArray();
                if (tuple.Labels is not null) { CheckTupleLabels(tuple, expected); }
                var type = expected?.Kind == TypeKind.Tuple ? expected : Types.Tuple(values.Select(value => value.Type).ToArray(), tuple.Labels?.ToArray());
                if (values.Length != type.Elements.Count) { throw Error(tuple.Span, "tuple element count doesn't match its type", "provide every tuple element"); }
                foreach (var value in values) { RequireValueType(value.Type, value.Span); }
                return new BoundAggregate(values.Select((value, index) => Convert(value, type.Elements[index], value.Span)).ToArray(), type, tuple.Span);
            }
            case ObjectExpression value:
            {
                if (expected?.Kind is not (TypeKind.Struct or TypeKind.Class))
                { throw Error(value.Span, "an object literal needs an expected struct type", "annotate the variable or use a constructor call"); }
                if (expected.Root.Constructor is not null)
                { throw Error(value.Span, $"`{Display(expected)}` has a custom constructor, so object literals can't build it", $"call `{Display(expected)}(...)`"); }
                return ConstructType(expected, value.Fields.Select(field => new ArgumentSyntax(field.Name.Text, false, field.Value, field.Name.Span)).ToArray(), value.Span);
            }
            case WithExpression with:
            {
                var value = BindExpression(with.Value, expected);
                CheckNotOptional(value, with.Value.Span);
                if (value.Type.Kind != TypeKind.Struct) { throw Error(with.Span, "`with` copies a struct value", "use `with` on a struct"); }
                var changes = new List<(FieldSymbol Field, BoundExpression Value)>();
                foreach (var (name, change) in with.Changes.Fields)
                {
                    var field = value.Type.Fields.SingleOrDefault(field => field.Name == name.Text) ??
                        throw ErrorAbout(value.Type, name.Span, $"`{Display(value.Type)}` has no field `{name.Text}`", "check the field name");
                    CheckPrivate(field.Private, value.Type, name.Span, field.Name);
                    if (changes.Any(existing => existing.Field == field)) { throw Error(name.Span, $"field `{name.Text}` is changed twice", "change each field once"); }
                    changes.Add((field, Convert(BindExpression(change, field.Type), field.Type, change.Span)));
                }
                return new BoundWith(value, changes, with.Span);
            }
            case IsExpression test:
            {
                var value = BindExpression(test.Value);
                var bindings = new Dictionary<string, VariableSymbol>();
                var pattern = BindPattern(test.Pattern, value.Type, [], bindings);
                foreach (var variable in bindings.Values)
                {
                    variables.Add(variable);
                    if (scope?.Find(variable.Name) is VariableSymbol) { throw Error(variable.Span, $"a local or parameter named `{variable.Name}` is already in scope", "choose a different name", "CHI0030"); }
                    scope!.Locals.Add(variable);
                }
                return new BoundIs(value, pattern, test.Span);
            }
            case MemberExpression member: return BindMember(member, expected);
            case IndexExpression index: return BindIndex(index);
            case CallExpression call: return BindCall(call, expected);
            case LambdaExpression lambda: return BindLambda(lambda, expected);
            case ThrowExpression thrown:
            {
                var errorType = function?.Contract?.Count == 1 ? function.Contract[0] : null;
                var value = BindExpression(thrown.Value, errorType);
                if (!value.Type.IsError) { throw Error(thrown.Span, "a thrown value must implement `Error`", "declare the error type with `impl Error`"); }
                return new BoundThrow(value, thrown.Span);
            }
            case SwitchExpression switched:
            {
                var subject = BindExpression(switched.Subject);
                var arms = BindArms(subject.Type, switched.Arms, true, expected, switched.Span);
                var type = arms.Select(arm => arm.Value!.Type).Aggregate((left, right) => CommonType(left, right, switched.Span));
                if (expected is not null && arms.All(arm => Types.Lossless(arm.Value!.Type, expected))) { type = expected; }
                return new BoundSwitch(subject, arms.Select(arm => arm with { Value = Convert(arm.Value!, type, arm.Span) }).ToArray(), type, switched.Span);
            }
            default: throw new InvalidOperationException("unknown expression");
        }
    }

    // A tuple literal's labels are distinct, and each matches the label the expected type gives its
    // element, if any. Kept out of BindExpressionCore, whose stack frame every nested expression
    // takes.
    private void CheckTupleLabels(TupleExpression tuple, TypeSymbol? expected)
    {
        var labels = tuple.Labels!;
        var named = labels.OfType<string>().ToList();
        if (named.Distinct(StringComparer.Ordinal).Count() != named.Count) { throw Error(tuple.Span, "a tuple's labels must be distinct", "give each element its own label"); }
        for (var index = 0; expected?.Kind == TypeKind.Tuple && index < Math.Min(labels.Count, expected.Labels.Count); index++)
        {
            if (labels[index] is { } label && expected.Labels[index] is { } wanted && label != wanted)
            { throw Error(tuple.Elements[index].Span, $"this element is labeled `{label}`, but `{Display(expected)}` calls it `{wanted}`", $"label it `{wanted}`"); }
        }
    }
    // Whether `as` converts `from` to `to`: numbers, and lists and fixed-size arrays of them,
    // element by element (6.5).
    private static bool Convertible(TypeSymbol from, TypeSymbol to) =>
        from.Numeric && to.Numeric ||
        from.Kind == to.Kind && (to.Kind == TypeKind.List || to.Kind == TypeKind.Array && to.Length == from.Length) && from.Element!.Numeric && to.Element!.Numeric;
    private static bool IsNumericLiteral(Expression expression) => expression switch
    {
        LiteralExpression { Value: IntegerLiteral or FloatLiteral } => true,
        UnaryExpression { Operator: "-" or "+", Operand: var operand } => IsNumericLiteral(operand),
        _ => false
    };
    private BoundExpression BindUnary(UnaryExpression unary, TypeSymbol? expected)
    {
        switch (unary.Operator)
        {
            case "await":
            {
                var task = BindExpression(unary.Operand);
                if (task.Type.Kind != TypeKind.Task) { throw Error(unary.Span, "`await` needs a task", "spawn a call, then await the task it returns"); }
                if (lockDepth > 0) { throw Error(unary.Span, "a task can't await while holding a protected variable's lock", "move the `await` outside the `lock` block", "CHI0019"); }
                return new BoundAwait(task, unary.Span);
            }
            case "spawn":
            {
                if (unary.Operand is not CallExpression) { throw Error(unary.Span, "`spawn` takes a call", "write a local function for several steps, then spawn a call to it"); }
                var call = BindExpression(unary.Operand);
                if (call is not BoundCall bound) { throw Error(unary.Span, "only function calls can be spawned", "call a function or method"); }
                if (bound.Arguments.Any(argument => argument is not null && RootVariable(argument) is not null && bound.Callee.Type.MutableParameters.Count > 0 &&
                    bound.Callee.Type.MutableParameters[bound.Arguments.ToList().IndexOf(argument)]))
                { throw Error(unary.Span, "a spawned call can't take `mut` arguments", "pass a copy and return the result instead", "CHI0017"); }
                foreach (var argument in bound.Arguments.Where(argument => argument is not null)) { RequireSendable(argument!.Type, argument.Span); }
                if (bound.Callee is not BoundFunction) { RequireSendable(bound.Callee.Type, bound.Callee.Span); }
                if (function is not null) { function.Spawns = true; }
                Concurrent = true;
                RequireValueOrVoid(bound.Type, unary.Span);
                return new BoundSpawn(bound, Types.Task(bound.Type.Kind == TypeKind.Never ? Types.Void : bound.Type), unary.Span);
            }
            case "&":
            {
                RequireUnsafe(unary.Span, "taking an address");
                var place = BindPlace(unary.Operand);
                // Whoever gets the address can read the variable through it, and change a `mut var`,
                // so what a null check proved about it no longer holds.
                MarkUsed(place);
                if (RootVariable(place) is { Mutable: true }) { InvalidateNarrowing(place); }
                return new BoundUnary("&", place, Types.Pointer(place.Type), unary.Span);
            }
            case "*":
            {
                RequireUnsafe(unary.Span, "reading through a pointer");
                var pointer = BindExpression(unary.Operand);
                if (NullablePointer(pointer.Type)) { CheckNotOptional(pointer, unary.Operand.Span); }
                if (pointer.Type.Kind != TypeKind.Pointer) { throw Error(unary.Span, "only pointers can be dereferenced", "use a pointer value"); }
                return new BoundUnary("*", pointer, pointer.Type.Element!, unary.Span);
            }
        }
        if (unary.Operator is "-" or "+" && unary.Operand is LiteralExpression { Value: IntegerLiteral integer })
        { return BindLiteral(new IntegerLiteral(unary.Operator == "-" ? -integer.Value : integer.Value), unary.Span, expected); }
        if (unary.Operator is "-" && unary.Operand is LiteralExpression { Value: FloatLiteral floating })
        { return BindLiteral(new FloatLiteral(-floating.Value), unary.Span, expected); }
        var operand = BindExpression(unary.Operand, expected);
        if (unary.Operator == "!") { RequireBool(operand, unary.Span); return new BoundUnary("!", operand, Types.Bool, unary.Span); }
        CheckNotOptional(operand, unary.Span);
        if (!operand.Type.Numeric || unary.Operator == "~" && operand.Type.Kind != TypeKind.Integer)
        { throw Error(unary.Span, $"operator `{unary.Operator}` doesn't accept `{Display(operand.Type)}`", "use a compatible numeric type"); }
        if (unary.Operator == "-" && operand.Type.Unsigned) { throw Error(unary.Span, "an unsigned value can't be negated", "convert it to a signed type first", "CHI0021"); }
        return new BoundUnary(unary.Operator, operand, operand.Type, unary.Span);
    }

    private BoundExpression BindListLiteral(ListExpression list, TypeSymbol? expected)
    {
        if (expected?.Kind == TypeKind.Set)
        {
            var values = list.Elements.Select(item => Convert(BindExpression(item, expected.Element), expected.Element!, item.Span)).ToArray();
            return new BoundAggregate(values, expected, list.Span);
        }
        if (expected?.Kind == TypeKind.Array)
        {
            if (list.Elements.Count != expected.Length) { throw Error(list.Span, $"this array needs exactly {expected.Length} elements", "provide every element"); }
            var values = list.Elements.Select(item => Convert(BindExpression(item, expected.Element), expected.Element!, item.Span)).ToArray();
            return new BoundAggregate(values, expected, list.Span);
        }
        var element = expected?.Kind == TypeKind.List ? expected.Element : null;
        var written = element is not null;
        if (list.Elements.Count == 0 && element is null) { throw Error(list.Span, "an empty list needs a written type", "write a type such as `int[]`"); }
        var bound = new List<BoundExpression>();
        foreach (var item in list.Elements)
        {
            var value = BindExpression(item, element);
            if (element is null) { element = value.Type; }
            else if (!written && !Types.Lossless(value.Type, element) && Types.Lossless(element, value.Type)) { element = value.Type; }
            bound.Add(value);
        }
        RequireValueType(element!, list.Span);
        var converted = bound.Select((value, index) => Convert(value, element!, list.Elements[index].Span)).ToArray();
        return new BoundAggregate(converted, Types.List(element!), list.Span);
    }

    private BoundExpression BindMapLiteral(MapExpression map, TypeSymbol? expected)
    {
        if (expected?.Kind != TypeKind.Map && map.Entries.Count == 0) { throw Error(map.Span, "an empty map needs a written type", "write a type such as `Map<string, int>`"); }
        var key = expected?.Kind == TypeKind.Map ? expected.Elements[0] : null;
        var value = expected?.Kind == TypeKind.Map ? expected.Elements[1] : null;
        var values = new List<BoundExpression>();
        foreach (var (keySyntax, valueSyntax) in map.Entries)
        {
            var boundKey = BindExpression(keySyntax, key);
            key ??= boundKey.Type;
            var boundValue = BindExpression(valueSyntax, value);
            value ??= boundValue.Type;
            values.Add(Convert(boundKey, key, keySyntax.Span));
            values.Add(Convert(boundValue, value, valueSyntax.Span));
        }
        var type = Types.Map(key!, value!);
        RequireHashable(key!, map.Span);
        RequireValueType(value!, map.Span);
        return new BoundAggregate(values, type, map.Span);
    }

    private BoundExpression BindIndex(IndexExpression index)
    {
        var receiver = BindExpression(index.Receiver);
        CheckNotOptional(receiver, index.Receiver.Span);
        if (receiver.Type.Kind == TypeKind.Map)
        {
            var key = Convert(BindExpression(index.Index, receiver.Type.Elements[0]), receiver.Type.Elements[0], index.Index.Span);
            return new BoundBuiltin("map.get", receiver, [key], Maybe(receiver.Type.Elements[1]), index.Span);
        }
        if (receiver.Type.Kind == TypeKind.Pointer)
        {
            RequireUnsafe(index.Span, "indexing a pointer");
            var offset = Convert(BindExpression(index.Index, Types.Int), Types.Int, index.Index.Span);
            return new BoundUnary("*", new BoundBinary(receiver, "+", offset, receiver.Type, index.Span), receiver.Type.Element!, index.Span);
        }
        if (receiver.Type.Kind is not (TypeKind.List or TypeKind.Array))
        { throw Error(index.Span, "only lists, arrays and maps support indexing", receiver.Type == Types.String ? "use `chars()` or `slice()` for text" : "index a list"); }
        var item = BindExpression(index.Index, Types.Int);
        if (item.Type == Types.Range && receiver.Type.Kind == TypeKind.List) { return new BoundBuiltin("list.slice", receiver, [item], receiver.Type, index.Span); }
        return new BoundIndex(receiver, Convert(item, Types.Int, item.Span), index.Span);
    }

    private BoundExpression BindLiteral(Literal literal, SourceSpan span, TypeSymbol? expected)
    {
        if (expected?.Kind == TypeKind.Optional) { expected = expected.Element; }
        switch (literal)
        {
            case TextLiteral text: return new BoundConstant(new(Types.String, text.Value), span);
            case BooleanLiteral boolean: return new BoundConstant(new(Types.Bool, boolean.Value), span);
            case CharacterLiteral character: return new BoundConstant(new(Types.Char, new BigInteger(character.Value)), span);
            case NullLiteral: return new BoundConstant(new(Types.Null, null), span);
            case FloatLiteral floating:
            {
                var type = expected?.Kind == TypeKind.Float ? expected : Types.Float;
                if (type.Bits == 32 && !float.IsFinite((float)floating.Value)) { throw Error(span, "this literal doesn't fit `f32`", "use a smaller value or `f64`"); }
                return new BoundConstant(new(type, type.Bits == 32 ? (double)(float)floating.Value : floating.Value), span);
            }
            case IntegerLiteral integer:
            {
                var type = expected?.Kind is TypeKind.Integer or TypeKind.Float ? expected : Types.Int;
                if (type.Kind == TypeKind.Float)
                {
                    var number = ConstantEvaluator.Nearest(integer.Value, type.Bits);
                    if (!double.IsFinite(number)) { throw Error(span, "this literal is too large for its floating-point type", "use a smaller finite literal"); }
                    return new BoundConstant(new(type, number), span);
                }
                var min = type.Unsigned ? BigInteger.Zero : -(BigInteger.One << (type.Bits - 1));
                var max = type.Unsigned ? (BigInteger.One << type.Bits) - 1 : (BigInteger.One << (type.Bits - 1)) - 1;
                if (integer.Value < min || integer.Value > max) { throw Error(span, $"integer literal doesn't fit `{Display(type)}`", "use a value in the type's range, or a larger sized integer type"); }
                return new BoundConstant(new(type, integer.Value), span);
            }
            default: throw new InvalidOperationException("unknown literal");
        }
    }

    private BoundExpression BindSymbolValue(Symbol symbol, SourceSpan span)
    {
        if (symbol is VariableSymbol variable)
        {
            variable.Used = true;
            if (variable.Global) { EnsureGlobal(variable); }
            if (variable.OwnerType is not null) { CheckPrivate(variable.Private, variable.OwnerType, span, variable.Name); }
            variable = Capture(variable);
            var value = new BoundVariable(variable, span);
            return narrowed.Contains((variable, "")) ? new BoundUnwrap(value, span) : value;
        }
        if (symbol is ThisMemberSymbol member)
        {
            var self = BindSymbolValue(member.Self, span);
            return BindValueMember(self, member.Name, span);
        }
        if (symbol is FunctionSymbol callable)
        {
            if (callable.LocalVariable is not null && callable != function) { return BindSymbolValue(callable.LocalVariable, span); }
            if (callable.HasThis) { throw Error(span, $"method `{callable.Name}` needs a receiver", "call it, or wrap it in a lambda"); }
            if (callable.Kind == FunctionKind.Property || callable.ModuleProperty) { return BindDirectCall(callable, null, [], span, null, null, false); }
            if (callable.Generic && callable.TypeParameters.Count > 0) { throw Error(span, $"generic function `{callable.Name}` needs its type arguments from a call", "call it, or wrap the call in a lambda"); }
            if (callable.OwnerType is not null) { CheckPrivate(callable.Private, callable.OwnerType, span, callable.Name); }
            return new BoundFunction(callable, span);
        }
        throw Error(span, $"`{symbol.Name}` isn't a value", "use a function call, constructor or module member");
    }

    private BoundExpression BindMember(MemberExpression member, TypeSymbol? expected)
    {
        if (member.Receiver is null)
        {
            if (expected?.Kind == TypeKind.Enum && expected.Cases.Any(item => item.Name == member.Name))
            {
                var item = FindCase(expected, member.Name, member.Span);
                if (item.Fields.Count != 0) { throw Error(member.Span, "this enum case needs its associated values", "call the case with its required arguments"); }
                return new BoundEnum(item, [], member.Span);
            }
            if (expected is not null && FindStatic(expected, member.Name) is { } leading) { return BindStaticValue(expected, leading, member.Span); }
            if (expected?.Kind == TypeKind.Enum) { FindCase(expected, member.Name, member.Span); }
            throw Error(member.Span, "a leading-dot member needs an expected type", $"write its full name, such as `Priority.{member.Name}`", "CHI0027");
        }
        var symbol = TryResolveQualified(member);
        if (symbol is not null) { return BindSymbolValue(symbol, member.Span); }
        if (TryResolveTypeValue(member.Receiver) is { } staticType)
        {
            if (staticType.Kind == TypeKind.Enum && staticType.Cases.Any(item => item.Name == member.Name))
            {
                var item = FindCase(staticType, member.Name, member.Span);
                if (item.Fields.Count != 0) { throw Error(member.Span, "this enum case needs its associated values", "call the case with its required arguments"); }
                return new BoundEnum(item, [], member.Span);
            }
            if (FindStatic(staticType, member.Name) is { } found) { return BindStaticValue(staticType, found, member.Span); }
            if (staticType.Kind == TypeKind.Enum) { FindCase(staticType, member.Name, member.Span); }
            throw Error(member.Span, $"`{Display(staticType)}` has no static member `{member.Name}`", "check the member name");
        }
        var receiver = BindExpression(member.Receiver);
        if (member.Optional)
        {
            if (receiver.Type.Kind != TypeKind.Optional) { throw Error(member.Span, "`?.` requires an optional receiver", "use `.` on a non-optional value"); }
            var value = BindValueMember(new BoundUnwrap(receiver, receiver.Span), member.Name, member.Span);
            return new BoundOptionalAccess(receiver, value, value.Type.Kind == TypeKind.Optional ? value.Type : Types.Optional(value.Type), member.Span);
        }
        CheckNotOptional(receiver, member.Span, member.Name);
        return BindValueMember(receiver, member.Name, member.Span);
    }
    private BoundExpression BindStaticValue(TypeSymbol type, Symbol member, SourceSpan span)
    {
        if (member is VariableSymbol variable) { return BindSymbolValue(variable, span); }
        var callable = (FunctionSymbol)member;
        CheckPrivate(callable.Private, type, span, callable.Name);
        if (callable.Kind == FunctionKind.Property) { return BindDirectCall(callable, null, [], span, null, null, false); }
        return new BoundFunction(callable, span);
    }

    private BoundExpression BindValueMember(BoundExpression receiver, string name, SourceSpan span)
    {
        var type = receiver.Type;
        if (type.Kind is TypeKind.Struct or TypeKind.Class)
        {
            var field = type.Fields.SingleOrDefault(field => field.Name == name);
            if (field is not null)
            {
                CheckPrivate(field.Private, type, span, field.Name);
                var value = new BoundField(receiver, field, span);
                return NarrowedPlace(value) is { } place && narrowed.Contains(place) ? new BoundUnwrap(value, span) : value;
            }
        }
        if (type.Kind == TypeKind.Tuple)
        {
            var index = type.Labels.ToList().IndexOf(name);
            if (index >= 0)
            {
                var value = new BoundField(receiver, new(name, type.Elements[index], null, index), span);
                return NarrowedPlace(value) is { } place && narrowed.Contains(place) ? new BoundUnwrap(value, span) : value;
            }
        }
        if (FindMethod(type, name) is { } method)
        {
            if (method.Kind != FunctionKind.Property) { throw Error(span, $"`{name}` is a method", $"call it: `{name}()`"); }
            return BindMethodCall(receiver, null, method, [], span, null);
        }
        if (type.IsError && name == "message") { return new BoundBuiltin("error.message", receiver, [], Types.String, span); }
        // A character's Unicode code point (6.6).
        if (type == Types.Char && name == "code") { return new BoundBuiltin("char.code", receiver, [], Types.Int, span); }
        // Classes of characters (21.2): ASCII digits and letters, and Unicode's spaces and case.
        if (type == Types.Char && name is "isDigit" or "isAsciiLetter" or "isAsciiAlphanumeric" or "isWhitespace" or "isUpper" or "isLower")
        { return new BoundBuiltin("char." + name, receiver, [], Types.Bool, span); }
        if (type == Types.String && name is "length" or "byteLength" or "isEmpty")
        { return new BoundBuiltin("string." + name, receiver, [], name == "isEmpty" ? Types.Bool : Types.Int, span); }
        if (type == Types.String && name == "cString")
        {
            RequireUnsafe(span, "`cString`");
            return new BoundBuiltin("string.cString", receiver, [], Types.Pointer(Types.U8), span);
        }
        if (type.Kind == TypeKind.List && name is "length" or "isEmpty" or "first" or "last")
        {
            return new BoundBuiltin("list." + name, receiver, [], name == "isEmpty" ? Types.Bool : name is "first" or "last" ? Maybe(type.Element!) : Types.Int, span);
        }
        if (type.Kind == TypeKind.List && name == "pointer")
        {
            RequireUnsafe(span, "`pointer`");
            return new BoundBuiltin("list.pointer", receiver, [], Types.Pointer(type.Element!), span);
        }
        if (type.Kind == TypeKind.Array && name is "length") { return new BoundConstant(new(Types.Int, new BigInteger(type.Length)), span); }
        if (type.Kind == TypeKind.Array && name == "pointer")
        {
            RequireUnsafe(span, "`pointer`");
            return new BoundBuiltin("array.pointer", receiver, [], Types.Pointer(type.Element!), span);
        }
        if (type.Kind == TypeKind.Map && name is "length" or "isEmpty" or "keys" or "values")
        {
            return new BoundBuiltin("map." + name, receiver, [], name switch
            { "isEmpty" => Types.Bool, "keys" => Types.List(type.Elements[0]), "values" => Types.List(type.Elements[1]), _ => Types.Int }, span);
        }
        if (type.Kind == TypeKind.Set && name is "length" or "isEmpty")
        { return new BoundBuiltin("set." + name, receiver, [], name == "isEmpty" ? Types.Bool : Types.Int, span); }
        if (type.Kind == TypeKind.Enum && type.RawType is not null && name == "rawValue")
        { return new BoundBuiltin("enum.rawValue", receiver, [], type.RawType, span); }
        throw ErrorAbout(type, span, $"`{Display(type)}` has no property `{name}`", "check the member name, or call a method with parentheses");
    }

    private BoundExpression BindCall(CallExpression call, TypeSymbol? expected)
    {
        if (call.Callee is TypeArgumentsExpression explicitTypes) { return BindExplicitCall(call, explicitTypes, expected); }
        if (call.Callee is NameExpression name && ResolveSymbol(name.Name, name.Span) is var resolved)
        {
            if (resolved is BuiltinSymbol builtin) { return BindBuiltin(builtin.Key, null, call.Arguments, call.Span, expected); }
            if (resolved is FunctionSymbol { LocalVariable: null, HasThis: false } named && named.Kind != FunctionKind.Property)
            { return BindDirectCall(named, null, call.Arguments, call.Span, expected, null, false); }
            // A local function is called through its closure, with its own parameter names and defaults (10.4).
            if (resolved is FunctionSymbol { LocalVariable: not null, HasThis: false } local && local.TypeParameters.Count == 0)
            { return BindLocalCall(local, BindExpression(call.Callee), call); }
            if (resolved is ThisMemberSymbol member)
            {
                var self = BindSymbolValue(member.Self, name.Span);
                return BindReceiverCall(self, new NameExpression("this", name.Span), member.Name, call.Arguments, call.Span, expected);
            }
        }
        if (call.Callee is MemberExpression qualified && TryResolveQualified(qualified) is { } moduleMember)
        {
            if (moduleMember is BuiltinSymbol imported) { return BindBuiltin(imported.Key, null, call.Arguments, call.Span, expected); }
            if (moduleMember is FunctionSymbol { HasThis: false } moduleFunction && moduleFunction.Kind != FunctionKind.Property)
            { return BindDirectCall(moduleFunction, null, call.Arguments, call.Span, expected, null, false); }
        }
        if (TryResolveTypeValue(call.Callee) is { Kind: TypeKind.Struct or TypeKind.Class } structure) { return ConstructType(structure, call.Arguments, call.Span, expected); }
        if (call.Callee is MemberExpression member1)
        {
            var enumType = member1.Receiver is null ? expected : TryResolveTypeValue(member1.Receiver);
            if (enumType?.Kind == TypeKind.Enum && enumType.Cases.Any(item => item.Name == member1.Name))
            {
                if (enumType.Generic && member1.Receiver is not null) { return BindGenericCase(enumType, member1.Name, call.Arguments, call.Span, expected); }
                var item = FindCase(enumType, member1.Name, call.Span);
                var caseValues = BindFieldArguments(item.Fields, call.Arguments, call.Span, out var order, optionalDefaults: false);
                return new BoundEnum(item, caseValues, call.Span) { EvaluationOrder = order };
            }
            var staticType = member1.Receiver is null ? expected : TryResolveTypeValue(member1.Receiver);
            if (staticType is not null && (member1.Receiver is not null || FindStatic(staticType, member1.Name) is not null || staticType.Kind == TypeKind.Array && member1.Name == "filled"))
            { return BindStaticCall(staticType, member1, call, expected); }
            if (member1.Receiver is null) { throw Error(member1.Span, "a leading-dot member needs an expected type", $"write its full name, such as `Priority.{member1.Name}`", "CHI0027"); }
            if (TryResolveQualified(member1) is null)
            {
                var receiver = BindExpression(member1.Receiver);
                if (member1.Optional)
                {
                    if (receiver.Type.Kind != TypeKind.Optional) { throw Error(call.Span, "`?.` requires an optional receiver", "use a non-optional call with `.`"); }
                    var unwrapped = new BoundUnwrap(receiver, receiver.Span);
                    if (IsMutatingCall(receiver.Type.Element!, member1.Name))
                    {
                        receiver = BindPlace(member1.Receiver);
                        RequireMutable(receiver, member1.Receiver.Span, true);
                        unwrapped = new BoundUnwrap(receiver, receiver.Span);
                    }
                    var value = BindReceiverCall(unwrapped, null, member1.Name, call.Arguments, call.Span, expected);
                    return new BoundOptionalAccess(receiver, value, value.Type == Types.Void || value.Type.Kind == TypeKind.Optional ? value.Type : Types.Optional(value.Type), call.Span);
                }
                CheckNotOptional(receiver, member1.Span, member1.Name + "()");
                // A field that holds a function is called like one, as in `renderer.link(target)`.
                if (FindMethod(receiver.Type, member1.Name) is null && receiver.Type.Kind is TypeKind.Struct or TypeKind.Class &&
                    receiver.Type.Fields.SingleOrDefault(field => field.Name == member1.Name) is { Type.Kind: TypeKind.Function })
                { return BindValueCall(BindValueMember(receiver, member1.Name, member1.Span), call); }
                return BindReceiverCall(receiver, member1.Receiver, member1.Name, call.Arguments, call.Span, expected);
            }
        }
        var callee = BindExpression(call.Callee);
        if (callee is BoundFunction { Function: var target }) { return BindDirectCall(target, null, call.Arguments, call.Span, expected, null, false); }
        return BindValueCall(callee, call);
    }
    // A call of a function value: a variable, a parameter, or a field that holds a function.
    private BoundExpression BindValueCall(BoundExpression callee, CallExpression call)
    {
        if (callee.Type.Kind != TypeKind.Function) { throw Error(call.Span, "this value isn't callable", "call a function or constructor"); }
        var names = callee.Type.Elements.Select((_, index) => $"argument{index + 1}").ToArray();
        var indexes = MapArguments(names, call.Arguments, call.Span);
        var values = new BoundExpression?[names.Length];
        var mutablePlaces = new List<PlacePath>();
        for (var argumentIndex = 0; argumentIndex < call.Arguments.Count; argumentIndex++)
        {
            var index = indexes[argumentIndex];
            var argument = call.Arguments[argumentIndex];
            values[index] = BindArgument(argument, callee.Type.Elements[index], callee.Type.MutableParameters[index], names[index], mutablePlaces);
        }
        for (var index = 0; index < values.Length; index++)
        {
            if (values[index] is null) { throw Error(call.Span, $"missing required argument `{names[index]}`", "provide this argument"); }
        }
        return new BoundCall(callee, null, values, indexes, call.Span);
    }
    private bool IsMutatingCall(TypeSymbol type, string name) =>
        type.Kind == TypeKind.List && name is "push" or "append" or "pop" or "insert" or "removeAt" or "clear" ||
        type.Kind == TypeKind.Map && name is "remove" or "clear" or "set" ||
        type.Kind == TypeKind.Set && name is "add" or "remove" or "clear" ||
        FindMethod(type, name)?.Mutating == true;

    private BoundExpression BindArgument(ArgumentSyntax argument, TypeSymbol parameterType, bool mutable, string name, List<PlacePath> mutablePlaces)
    {
        if (mutable != argument.Mutable)
        {
            throw Error(argument.Span, mutable ? $"parameter `{name}` needs `mut` at the call" : "this parameter doesn't take a mutable argument",
                mutable ? "add `mut` before the argument" : "remove `mut`", mutable ? "CHI0022" : "CHI0099");
        }
        if (mutable)
        {
            var place = BindPlace(argument.Value);
            RequireMutable(place, argument.Span, false);
            if (!Types.Same(place.Type, parameterType)) { throw Error(argument.Span, "a mutable argument must have exactly the parameter's type", "use a variable of the declared parameter type", "CHI0021"); }
            // Two `mut` arguments of one call can't share memory, but distinct fields of one variable
            // don't, so `mut point.x, mut point.y` can be passed together (10.2).
            if (PathOf(place) is { } path)
            {
                if (mutablePlaces.FirstOrDefault(earlier => earlier.Overlaps(path)) is { } overlapped)
                {
                    throw overlapped.ChangedBy is { } method
                        ? Error(argument.Span, $"this `mut` argument is part of the value `{method}` changes", "pass a variable that isn't in the value the method is called on", "CHI0022")
                        : Error(argument.Span, "this `mut` argument overlaps an earlier one in the call", "pass distinct variables, or distinct fields of one", "CHI0022");
                }
                mutablePlaces.Add(path);
                InvalidateNarrowing(place);
            }
            return place;
        }
        var value = BindExpression(argument.Value, parameterType);
        if (value.Type.Kind == TypeKind.Function && parameterType.Kind == TypeKind.Function)
        { CheckFunctionShape(value.Type, parameterType, argument.Span); return value; }
        return Convert(value, parameterType, argument.Span);
    }

    // Calls a function or method whose declaration is known: named arguments, defaults and generic inference all apply.
    private BoundExpression BindDirectCall(FunctionSymbol target, BoundExpression? receiver, IReadOnlyList<ArgumentSyntax> arguments, SourceSpan span,
        TypeSymbol? expected, Dictionary<TypeSymbol, TypeSymbol>? map, bool dispatch)
    {
        map ??= new(ReferenceEqualityComparer.Instance);
        if (Poisoned(target)) { throw Silent(); }
        if (target.OwnerType is not null && !target.HasThis) { CheckPrivate(target.Private, target.OwnerType, span, target.Name); }
        if (target.ExternName is not null) { RequireUnsafe(span, "calling a C function"); }
        // Everything in std.c reads or writes memory the compiler can't check.
        else if (target.Module.Syntax.Key == "std.c" && module.Syntax.Key != "std.c") { RequireUnsafe(span, $"calling \u0060c.{target.Name}\u0060"); }
        var offset = target.HasThis ? 1 : 0;
        var parameters = target.Parameters.Skip(offset).ToArray();
        var names = parameters.Select(parameter => parameter.Name).ToArray();
        var indexes = MapArguments(names, arguments, span);
        var values = new BoundExpression?[parameters.Length];
        // A mutating method changes the value it's called on, so its `mut` arguments can't be in it.
        var mutablePlaces = new List<PlacePath>();
        if (target.Mutating && receiver is not null && PathOf(receiver) is { } receiverPath)
        { mutablePlaces.Add(receiverPath with { ChangedBy = target.Name }); }
        var inferred = target.TypeParameters.Where(parameter => !map.ContainsKey(parameter)).ToHashSet<TypeSymbol>(ReferenceEqualityComparer.Instance);
        if (inferred.Count > 0 && target.Parent is not null) { throw Error(span, "local functions can't be generic", "move the function to the top level"); }
        // The type arguments the expected result fixes, such as `T` = `f32` for `var x: f32[] =
        // filled(n, 0.0)`. Numeric literals take their types from them, as literals adapt to the
        // type expected elsewhere; other arguments decide the type arguments themselves.
        var fromResult = new Dictionary<TypeSymbol, TypeSymbol>(map, ReferenceEqualityComparer.Instance);
        if (inferred.Count > 0 && expected is not null) { Unify(target.ReturnType, expected, inferred, fromResult); }
        // Bind arguments that don't need inferred types first, so lambdas see concrete parameter types.
        var pending = Enumerable.Range(0, arguments.Count).ToList();
        for (var round = 0; round < 2; round++)
        {
            foreach (var argumentIndex in pending.ToArray())
            {
                var index = indexes[argumentIndex];
                var argument = arguments[argumentIndex];
                var parameterType = Substitute(parameters[index].Type, map);
                var isLambda = argument.Value is LambdaExpression;
                if (round == 0 && isLambda && ContainsAny(parameterType.Elements.Count > 0 && parameterType.Kind == TypeKind.Function ? Types.Tuple([.. parameterType.Elements, Types.Void]) : parameterType, inferred, map)) { continue; }
                pending.Remove(argumentIndex);
                if (inferred.Count > 0 && !parameters[index].Mutable)
                {
                    var hint = ContainsAny(parameterType, inferred, map) ? HintType(parameterType, inferred, map) : parameterType;
                    if (hint is null && IsNumericLiteral(argument.Value) && Substitute(parameterType, fromResult) is { Numeric: true } literalType) { hint = literalType; }
                    var value = BindExpression(argument.Value, hint);
                    Unify(parameters[index].Type, value.Type, inferred, map);
                    parameterType = Substitute(parameters[index].Type, map);
                    if (ContainsAny(parameterType, inferred, map)) { values[index] = value; continue; }
                    values[index] = value.Type.Kind == TypeKind.Function && parameterType.Kind == TypeKind.Function ? CheckedFunction(value, parameterType, argument.Span) :
                        argument.Mutable ? throw Error(argument.Span, "this parameter doesn't take a mutable argument", "remove `mut`") : Convert(value, parameterType, argument.Span);
                    continue;
                }
                if (parameters[index].Mutable && argument.Mutable && ContainsAny(parameterType, inferred, map))
                {
                    // A mutable argument's own type fixes the type arguments it mentions.
                    Unify(parameters[index].Type, BindPlace(argument.Value).Type, inferred, map);
                    parameterType = Substitute(parameters[index].Type, map);
                }
                values[index] = BindArgument(argument, parameterType, parameters[index].Mutable, names[index], mutablePlaces);
            }
        }
        if (inferred.Count > 0 && expected is not null) { Unify(target.ReturnType, expected, inferred, map); }
        foreach (var parameter in inferred)
        {
            if (!map.ContainsKey(parameter))
            { throw Error(span, $"the type argument `{parameter.Name}` of `{target.Name}` can't be inferred", "pass arguments that determine it, or annotate the variable"); }
            CheckTypeArgument(parameter, map[parameter], map, span);
        }
        for (var index = 0; index < values.Length; index++)
        {
            if (values[index] is { } value && ContainsAny(value.Type, inferred, new(ReferenceEqualityComparer.Instance)) is false && !Types.Same(value.Type, Substitute(parameters[index].Type, map)) && !parameters[index].Mutable)
            {
                var parameterType = Substitute(parameters[index].Type, map);
                values[index] = value.Type.Kind == TypeKind.Function && parameterType.Kind == TypeKind.Function ? CheckedFunction(value, parameterType, arguments[Array.IndexOf(indexes, index)].Span) : Convert(value, parameterType, value.Span);
            }
            if (values[index] is null && target.Defaults.ElementAtOrDefault(index + offset) is null && (target.Declaration?.Parameters.ElementAtOrDefault(index)?.Default is null))
            { throw Error(span, $"missing required argument `{names[index]}`", "provide this argument"); }
        }
        if (target.ExternName is not null)
        {
            for (var index = 0; index < values.Length; index++)
            {
                if (parameters[index].Type.Kind == TypeKind.Function && values[index] is { } value) { RequireCallback(value, Array.IndexOf(indexes, index) is var position and >= 0 ? arguments[position].Span : span); }
            }
        }
        var allArguments = new List<BoundExpression?>();
        var order = new List<int>();
        if (receiver is not null) { allArguments.Add(receiver); order.Add(0); }
        allArguments.AddRange(values);
        order.AddRange(indexes.Select(index => index + offset));
        var typeArguments = AllTypeParameters(target).Select(parameter => map.TryGetValue(parameter, out var argument) ? argument : parameter).ToArray();
        var callee = new BoundFunction(target, span) { TypeArguments = typeArguments };
        var result = Substitute(target.ReturnType, map);
        return new BoundCall(callee, target, allArguments, order, span, result) { TypeArguments = typeArguments, Dispatch = dispatch };
    }
    private BoundExpression CheckedFunction(BoundExpression value, TypeSymbol expected, SourceSpan span)
    {
        CheckFunctionShape(value.Type, expected, span);
        return value;
    }
    internal static IReadOnlyList<TypeSymbol> AllTypeParameters(FunctionSymbol target)
    {
        var result = new List<TypeSymbol>();
        if (target.OwnerType is { } owner) { result.AddRange(owner.TypeParameters); }
        if (target.Extension is { } extension) { result.AddRange(extension.TypeParameters.Where(parameter => !result.Contains(parameter))); }
        result.AddRange(target.TypeParameters);
        return result;
    }
    private void CheckTypeArgument(TypeSymbol parameter, TypeSymbol argument, IReadOnlyDictionary<TypeSymbol, TypeSymbol> map, SourceSpan span)
    {
        RequireValueType(argument, span);
        foreach (var constraint in parameter.Constraints)
        {
            var contract = Substitute(constraint, map);
            if (!ImplementsInterface(argument, contract))
            { throw ErrorAbout(argument, span, $"`{Display(argument)}` doesn't implement `{Display(contract)}`", $"use a type that implements `{Display(contract)}`"); }
        }
    }
    private static bool ContainsAny(TypeSymbol type, HashSet<TypeSymbol> parameters, Dictionary<TypeSymbol, TypeSymbol> map)
    {
        if (type.Kind == TypeKind.TypeParameter) { return parameters.Contains(type) && !map.ContainsKey(type); }
        if (type.Element is not null && ContainsAny(type.Element, parameters, map)) { return true; }
        if (type.Result is not null && ContainsAny(type.Result, parameters, map)) { return true; }
        return type.Elements.Any(element => ContainsAny(element, parameters, map)) || type.Arguments.Any(argument => ContainsAny(argument, parameters, map));
    }
    // An expected type for a lambda whose result is still unknown: the result is inferred from its body.
    private TypeSymbol? HintType(TypeSymbol type, HashSet<TypeSymbol> parameters, Dictionary<TypeSymbol, TypeSymbol> map)
    {
        if (type.Kind != TypeKind.Function) { return null; }
        var elements = type.Elements.Select(element => Substitute(element, map)).ToArray();
        if (elements.Any(element => ContainsAny(element, parameters, map))) { return null; }
        var result = Substitute(type.Result!, map);
        return Types.Function(elements, ContainsAny(result, parameters, map) ? Types.Never : result, type.MutableParameters, type.Errors);
    }
    private static void Unify(TypeSymbol pattern, TypeSymbol actual, HashSet<TypeSymbol> parameters, Dictionary<TypeSymbol, TypeSymbol> map)
    {
        if (actual.Kind == TypeKind.Never || actual == Types.Null) { return; }
        if (pattern.Kind == TypeKind.TypeParameter)
        {
            if (parameters.Contains(pattern) && !map.ContainsKey(pattern)) { map[pattern] = actual; }
            return;
        }
        if (pattern.Kind == TypeKind.Optional)
        {
            Unify(pattern.Element!, actual.Kind == TypeKind.Optional ? actual.Element! : actual, parameters, map);
            return;
        }
        if (pattern.Kind != actual.Kind) { return; }
        if (pattern.Element is not null && actual.Element is not null) { Unify(pattern.Element, actual.Element, parameters, map); }
        for (var index = 0; index < Math.Min(pattern.Elements.Count, actual.Elements.Count); index++) { Unify(pattern.Elements[index], actual.Elements[index], parameters, map); }
        if (pattern.Result is not null && actual.Result is not null) { Unify(pattern.Result, actual.Result, parameters, map); }
        if (pattern.Definition is not null && ReferenceEquals(pattern.Definition, actual.Definition))
        { for (var index = 0; index < pattern.Arguments.Count; index++) { Unify(pattern.Arguments[index], actual.Arguments[index], parameters, map); } }
        else if (pattern.Generic && ReferenceEquals(pattern, actual.Definition))
        { for (var index = 0; index < pattern.TypeParameters.Count; index++) { Unify(pattern.TypeParameters[index], actual.Arguments[index], parameters, map); } }
    }

    private BoundExpression BindReceiverCall(BoundExpression receiver, Expression? receiverSyntax, string name, IReadOnlyList<ArgumentSyntax> arguments, SourceSpan span, TypeSymbol? expected)
    {
        if (FindMethod(receiver.Type, name) is { } method)
        {
            if (method.Kind == FunctionKind.Property) { throw Error(span, $"`{name}` is a property", $"use it without parentheses: `.{name}`"); }
            if (method.Mutating && receiver.Type.Kind == TypeKind.Interface)
            {
                throw Error(span, $"`{name}` changes its value, so it can't be called through the interface `{Display(receiver.Type)}`",
                    "use the concrete type, or a generic type parameter constrained by the interface");
            }
            // A null check doesn't make a variable changeable, so an unwrapped receiver is checked too.
            if (method.Mutating && receiverSyntax is not null)
            {
                receiver = BindPlace(receiverSyntax);
                RequireMutable(receiver, receiverSyntax.Span, true);
                if (receiver.Type.Kind == TypeKind.Optional) { receiver = new BoundUnwrap(receiver, receiver.Span); }
            }
            else if (method.Mutating && receiver is not BoundUnwrap) { throw Error(span, $"`{name}` changes its value, so it needs a mutable receiver", "call it on a `mut var`", "CHI0003"); }
            var call = BindMethodCall(receiver, receiverSyntax, method, arguments, span, expected);
            if (method.Mutating) { InvalidateNarrowing(receiver, inside: true); }
            return call;
        }
        if (receiver.Type.Kind is TypeKind.List or TypeKind.Map or TypeKind.Set && IsMutatingCall(receiver.Type, name) && receiverSyntax is not null)
        {
            var place = BindPlace(receiverSyntax);
            RequireMutable(place, receiverSyntax.Span, true);
            receiver = place.Type.Kind == TypeKind.Optional && receiver.Type.Kind != TypeKind.Optional ? new BoundUnwrap(place, place.Span) : place;
        }
        return BindMethod(receiver, name, arguments, span, expected);
    }
    private BoundExpression BindMethodCall(BoundExpression receiver, Expression? receiverSyntax, FunctionSymbol method, IReadOnlyList<ArgumentSyntax> arguments, SourceSpan span, TypeSymbol? expected)
    {
        CheckPrivate(method.Private, method.OwnerType!, span, method.Name);
        var type = receiver.Type;
        var map = new Dictionary<TypeSymbol, TypeSymbol>(ReferenceEqualityComparer.Instance);
        var owner = method.OwnerType!;
        var dispatch = false;
        if (owner.Kind == TypeKind.Interface)
        {
            var contract = type.Kind == TypeKind.Interface ? type : ContractOf(type, owner);
            if (contract?.Definition is { } definition) { foreach (var (parameter, argument) in definition.TypeParameters.Zip(contract.Arguments)) { map[parameter] = argument; } }
            if (type.Kind is TypeKind.Interface or TypeKind.TypeParameter) { dispatch = true; }
            else if (contract is not null) { receiver = new BoundConversion(receiver, contract, false, receiver.Span); }
            map[owner] = contract ?? owner;
        }
        else if (type.Definition is { } definition)
        {
            foreach (var (parameter, argument) in definition.TypeParameters.Zip(type.Arguments)) { map[parameter] = argument; }
        }
        return BindDirectCall(method, receiver, arguments, span, expected, map, dispatch);
    }
    private TypeSymbol? ContractOf(TypeSymbol type, TypeSymbol definition)
    {
        if (type.Kind == TypeKind.TypeParameter) { return type.Constraints.FirstOrDefault(constraint => ReferenceEquals(constraint.Definition ?? constraint, definition)); }
        var all = type.Interfaces.Concat(extensionInterfaces.GetValueOrDefault(type.Definition ?? type) ?? []);
        return all.FirstOrDefault(item => ReferenceEquals(item.Definition ?? item, definition));
    }

    // Finds a method or property: declared members, interface defaults, constraints, then visible extensions.
    private FunctionSymbol? FindMethod(TypeSymbol type, string name)
    {
        if (type.Kind == TypeKind.TypeParameter)
        {
            foreach (var constraint in type.Constraints)
            {
                if ((constraint.Definition ?? constraint).Methods.TryGetValue(name, out var required)) { return required; }
            }
            return null;
        }
        var root = type.Definition ?? type;
        if (root.Methods.TryGetValue(name, out var method)) { return method; }
        foreach (var extension in VisibleExtensions())
        {
            if (extension.Target is not null && (ReferenceEquals(extension.Target, root) || Types.Same(extension.Target, type)) && extension.Methods.TryGetValue(name, out var extended))
            {
                MarkImportUsed(extension.Module);
                return extended;
            }
        }
        return null;
    }
    private Symbol? FindStatic(TypeSymbol type, string name)
    {
        var root = type.Definition ?? type;
        if (root.Statics.TryGetValue(name, out var member)) { return member; }
        foreach (var extension in VisibleExtensions())
        {
            if (extension.Target is not null && (ReferenceEquals(extension.Target, root) || Types.Same(extension.Target, type)) && extension.Statics.TryGetValue(name, out var extended))
            {
                MarkImportUsed(extension.Module);
                return extended;
            }
        }
        return null;
    }
    // An import is used when it's what makes an extension of `owner` apply here (CHI0301).
    private void MarkImportUsed(ModuleSymbol owner)
    {
        foreach (var import in module.Syntax.Imports.Where(import => (import.ResolvedModule ?? import.Module) == owner.Syntax.Key))
        { module.UsedImports.Add(import.Names.Count == 0 ? import.Alias ?? import.Module.Split('.').Last() : import.Names[0].Text); }
    }
    private IEnumerable<ExtensionSymbol> VisibleExtensions()
    {
        foreach (var extension in module.Extensions) { yield return extension; }
        foreach (var imported in module.Syntax.Imports)
        {
            var target = Modules.FirstOrDefault(candidate => candidate.Syntax.Key == (imported.ResolvedModule ?? imported.Module));
            if (target is null || target == module) { continue; }
            foreach (var extension in target.Extensions.Where(extension => extension.Declaration.Exported)) { yield return extension; }
        }
        foreach (var standard in Modules.Where(candidate => candidate.Syntax.Standard && candidate != module))
        {
            foreach (var extension in standard.Extensions.Where(extension => extension.Declaration.Exported)) { yield return extension; }
        }
    }

    private BoundExpression BindStaticCall(TypeSymbol type, MemberExpression member, CallExpression call, TypeSymbol? expected)
    {
        if (FindStatic(type, member.Name) is { } found)
        {
            if (found is FunctionSymbol callable && callable.Kind != FunctionKind.Property)
            {
                var map = new Dictionary<TypeSymbol, TypeSymbol>(ReferenceEqualityComparer.Instance);
                if (type.Definition is { } definition) { foreach (var (parameter, argument) in definition.TypeParameters.Zip(type.Arguments)) { map[parameter] = argument; } }
                return BindDirectCall(callable, null, call.Arguments, call.Span, expected, map, false);
            }
            var value = BindStaticValue(type, found, member.Span);
            if (value.Type.Kind != TypeKind.Function) { throw Error(call.Span, "this static member isn't callable", "remove the parentheses"); }
            return BindCallOnValue(value, call);
        }
        if (type == Types.Char && member.Name == "fromCode") { return BindBuiltin("char.fromCode", null, call.Arguments, call.Span, expected); }
        if (type == Types.String && member.Name is "fromUtf8" or "fromUtf8Lossy")
        { return BindBuiltin("string." + member.Name, null, call.Arguments, call.Span, expected); }
        if (type.Numeric && member.Name == "parse")
        {
            if (type != Types.Int && type != Types.Float)
            { throw Error(call.Span, "parse is provided on int and float", "parse the value, then use a checked numeric conversion"); }
            return BindBuiltin(type.Kind == TypeKind.Integer ? "int.parse" : "float.parse", null, call.Arguments, call.Span, Types.Optional(type));
        }
        if (type.Kind == TypeKind.Enum && type.RawType is not null && member.Name == "fromRaw")
        {
            var args = BuiltinArguments(["value"], [type.RawType], call.Arguments, call.Span);
            return new BoundBuiltin("enum.fromRaw", null, args, Types.Optional(type), call.Span) { TypeArgument = type };
        }
        if (type.Kind is TypeKind.Struct or TypeKind.Enum && member.Name == "fromJson")
        {
            var args = BuiltinArguments(["text"], [Types.String], call.Arguments, call.Span);
            RequireJson(type, call.Span);
            PrepareJsonDefaults(type, []);
            return new BoundBuiltin("json.decode", null, args, type, call.Span) { TypeArgument = type };
        }
        if (type.Kind == TypeKind.Array && member.Name == "filled")
        {
            var args = BuiltinArguments(["value"], [type.Element], call.Arguments, call.Span);
            return new BoundBuiltin("array.filled", null, args, type, call.Span);
        }
        throw Error(call.Span, $"`{Display(type)}` has no static function `{member.Name}`", "check the function name");
    }
    // `f<int>(x)` and `Stack<int>()`: the written type arguments replace inference for those parameters.
    private BoundExpression BindExplicitCall(CallExpression call, TypeArgumentsExpression explicitTypes, TypeSymbol? expected)
    {
        var types = explicitTypes.Arguments.Select(ResolveType).ToArray();
        string Count(int count) => count == 1 ? "1 type argument" : $"{count} type arguments";
        if (TryResolveTypeValue(explicitTypes.Target) is { } type && type.Kind is TypeKind.Struct or TypeKind.Class)
        {
            var definition = type.Root;
            if (definition.TypeParameters.Count != types.Length)
            { throw Error(call.Span, $"\u0060{definition.Name}\u0060 takes {Count(definition.TypeParameters.Count)}, not {types.Length}", "write one type for each type parameter", "CHI0033"); }
            var instance = Instantiate(definition, types);
            return ConstructType(definition, call.Arguments, call.Span, instance);
        }
        Symbol? symbol = explicitTypes.Target switch
        {
            NameExpression name => ResolveSymbol(name.Name, name.Span),
            MemberExpression member => TryResolveQualified(member),
            _ => null
        };
        if (symbol is FunctionSymbol { HasThis: false, LocalVariable: null } function && function.Kind != FunctionKind.Property && function.TypeParameters.Count > 0)
        {
            if (function.TypeParameters.Count != types.Length)
            { throw Error(call.Span, $"\u0060{function.Name}\u0060 takes {Count(function.TypeParameters.Count)}, not {types.Length}", "write one type for each type parameter", "CHI0033"); }
            var map = new Dictionary<TypeSymbol, TypeSymbol>(ReferenceEqualityComparer.Instance);
            for (var index = 0; index < types.Length; index++) { map[function.TypeParameters[index]] = types[index]; }
            for (var index = 0; index < types.Length; index++) { CheckTypeArgument(function.TypeParameters[index], types[index], map, call.Span); }
            return BindDirectCall(function, null, call.Arguments, call.Span, expected, map, false);
        }
        throw Error(call.Span, "only generic functions and generic types take type arguments", "remove the type arguments", "CHI0033");
    }

    private BoundExpression BindLocalCall(FunctionSymbol local, BoundExpression callee, CallExpression call)
    {
        var names = local.Parameters.Select(parameter => parameter.Name).ToArray();
        var indexes = MapArguments(names, call.Arguments, call.Span);
        var values = new BoundExpression?[names.Length];
        var places = new List<PlacePath>();
        for (var index = 0; index < call.Arguments.Count; index++)
        { values[indexes[index]] = BindArgument(call.Arguments[index], callee.Type.Elements[indexes[index]], callee.Type.MutableParameters[indexes[index]], names[indexes[index]], places); }
        // A parameter left out takes its default, which the function evaluates itself.
        for (var index = 0; index < values.Length; index++)
        {
            if (values[index] is null && (index >= local.Defaults.Count || local.Defaults[index] is null))
            { throw Error(call.Span, $"missing required argument \u0060{names[index]}\u0060", "provide this argument"); }
        }
        return new BoundCall(callee, null, values, indexes, call.Span);
    }

    private BoundExpression BindCallOnValue(BoundExpression callee, CallExpression call)
    {
        var names = callee.Type.Elements.Select((_, index) => $"argument{index + 1}").ToArray();
        var indexes = MapArguments(names, call.Arguments, call.Span);
        var values = new BoundExpression?[names.Length];
        var places = new List<PlacePath>();
        for (var index = 0; index < call.Arguments.Count; index++)
        { values[indexes[index]] = BindArgument(call.Arguments[index], callee.Type.Elements[indexes[index]], callee.Type.MutableParameters[indexes[index]], names[indexes[index]], places); }
        if (values.Any(value => value is null)) { throw Error(call.Span, "a stored function value needs every argument", "pass each argument"); }
        return new BoundCall(callee, null, values, indexes, call.Span);
    }

    private BoundExpression BindGenericCase(TypeSymbol definition, string name, IReadOnlyList<ArgumentSyntax> arguments, SourceSpan span, TypeSymbol? expected)
    {
        var map = new Dictionary<TypeSymbol, TypeSymbol>(ReferenceEqualityComparer.Instance);
        var parameters = definition.TypeParameters.ToHashSet<TypeSymbol>(ReferenceEqualityComparer.Instance);
        if (expected?.Definition == definition) { foreach (var (parameter, argument) in definition.TypeParameters.Zip(expected.Arguments)) { map[parameter] = argument; } }
        var item = FindCase(definition, name, span);
        var indexes = MapArguments(item.Fields.Select(field => field.Name).ToArray(), arguments, span);
        var bound = new BoundExpression[arguments.Count];
        for (var index = 0; index < arguments.Count; index++)
        {
            var fieldType = item.Fields[indexes[index]].Type;
            bound[index] = BindExpression(arguments[index].Value, ContainsAny(fieldType, parameters, map) ? null : Substitute(fieldType, map));
            Unify(fieldType, bound[index].Type, parameters, map);
        }
        foreach (var parameter in definition.TypeParameters)
        {
            if (!map.ContainsKey(parameter)) { throw Error(span, $"the type argument `{parameter.Name}` of `{Display(definition)}` can't be inferred", "annotate the variable with the full type"); }
            CheckTypeArgument(parameter, map[parameter], map, span);
        }
        var instance = Instantiate(definition, definition.TypeParameters.Select(parameter => map[parameter]).ToArray());
        var instanceCase = FindCase(instance, name, span);
        if (indexes.Distinct().Count() != instanceCase.Fields.Count) { throw Error(span, "this enum case needs all of its associated values", "pass every value"); }
        var values = new BoundExpression[instanceCase.Fields.Count];
        for (var index = 0; index < arguments.Count; index++) { values[indexes[index]] = Convert(bound[index], instanceCase.Fields[indexes[index]].Type, arguments[index].Span); }
        return new BoundEnum(instanceCase, values, span) { EvaluationOrder = indexes };
    }

    private BoundExpression ConstructType(TypeSymbol type, IReadOnlyList<ArgumentSyntax> arguments, SourceSpan span, TypeSymbol? expected = null)
    {
        if (type.Generic && type.Definition is null)
        {
            if (expected?.Definition == type) { type = expected; }
            else
            {
                var map = new Dictionary<TypeSymbol, TypeSymbol>(ReferenceEqualityComparer.Instance);
                var parameters = type.TypeParameters.ToHashSet<TypeSymbol>(ReferenceEqualityComparer.Instance);
                var inputs = type.Constructor is { } constructor ? constructor.Parameters.Select(parameter => (parameter.Name, parameter.Type)).ToArray() : type.Fields.Select(field => (field.Name, field.Type)).ToArray();
                var indexes = MapArguments(inputs.Select(input => input.Name).ToArray(), arguments, span);
                for (var index = 0; index < arguments.Count; index++)
                {
                    var probe = BindExpression(arguments[index].Value, ContainsAny(inputs[indexes[index]].Type, parameters, map) ? null : Substitute(inputs[indexes[index]].Type, map));
                    Unify(inputs[indexes[index]].Type, probe.Type, parameters, map);
                }
                foreach (var parameter in type.TypeParameters)
                {
                    if (!map.ContainsKey(parameter)) { throw Error(span, $"the type argument `{parameter.Name}` of `{Display(type)}` can't be inferred", "annotate the variable with the full type"); }
                    CheckTypeArgument(parameter, map[parameter], map, span);
                }
                type = Instantiate(type, type.TypeParameters.Select(parameter => map[parameter]).ToArray());
            }
        }
        if (type.Root.Constructor is { } custom)
        {
            var map = new Dictionary<TypeSymbol, TypeSymbol>(ReferenceEqualityComparer.Instance);
            if (type.Definition is { } definition) { foreach (var (parameter, argument) in definition.TypeParameters.Zip(type.Arguments)) { map[parameter] = argument; } }
            return BindDirectCall(custom, null, arguments, span, null, map, false);
        }
        var values = BindFieldArguments(type.Fields, arguments, span, out var order, owner: type);
        return type.Kind == TypeKind.Class ? new BoundNew(type, values, span) { EvaluationOrder = order } : new BoundAggregate(values, type, span) { EvaluationOrder = order };
    }
    // Fields missing from JSON take their declared defaults when those can't fail (11.9).
    private void PrepareJsonDefaults(TypeSymbol type, HashSet<TypeSymbol> visited)
    {
        if (!visited.Add(type)) { return; }
        switch (type.Kind)
        {
            case TypeKind.Optional or TypeKind.List or TypeKind.Set or TypeKind.Array: PrepareJsonDefaults(type.Element!, visited); return;
            case TypeKind.Map or TypeKind.Tuple: foreach (var element in type.Elements) { PrepareJsonDefaults(element, visited); } return;
            case TypeKind.Enum: foreach (var field in type.Cases.SelectMany(item => item.Fields)) { PrepareJsonDefaults(field.Type, visited); } return;
            case TypeKind.Struct: break;
            default: return;
        }
        foreach (var field in type.Fields)
        {
            PrepareJsonDefaults(field.Type, visited);
            if (field.Default is not null || field.Syntax?.Default is not { } syntax) { continue; }
            var previous = (scope, module, function, narrowed);
            scope = null;
            module = type.Module!;
            function = null;
            narrowed = [];
            using (TypeScope(type.Root.TypeParameters))
            {
                var map = type.Definition is { } definition ? Substitution(definition.TypeParameters, type.Arguments) : new();
                var value = Convert(BindExpression(syntax, Substitute(field.Type, map)), field.Type, syntax.Span);
                var errors = new HashSet<TypeSymbol>();
                CollectErrors(value, errors, []);
                if (errors.Count == 0 && !Nodes(value).Any(node => node is BoundCall or BoundSpawn or BoundAwait)) { field.Default = value; }
            }
            (scope, module, function, narrowed) = previous;
        }
    }
    private IReadOnlyList<BoundExpression> BindFieldArguments(IReadOnlyList<FieldSymbol> fields, IReadOnlyList<ArgumentSyntax> arguments, SourceSpan span, out IReadOnlyList<int> order, bool optionalDefaults = true, TypeSymbol? owner = null)
    {
        var indexes = MapArguments(fields.Select(field => field.Name).ToArray(), arguments, span);
        var values = new BoundExpression?[fields.Count];
        for (var index = 0; index < arguments.Count; index++)
        {
            if (arguments[index].Mutable) { throw Error(arguments[index].Span, "constructors take copied values", "remove `mut`"); }
            var field = fields[indexes[index]];
            if (owner is not null) { CheckPrivate(field.Private, owner, arguments[index].Span, field.Name); }
            values[indexes[index]] = Convert(BindExpression(arguments[index].Value, field.Type), field.Type, arguments[index].Span);
        }
        var evaluation = indexes.ToList();
        for (var index = 0; index < fields.Count; index++)
        {
            if (values[index] is not null) { continue; }
            var field = fields[index];
            if (field.Syntax?.Default is { } value)
            {
                var previous = (scope, module, function, narrowed);
                scope = null;
                module = owner?.Module ?? DeclaredTypes.First(type => type.Fields.Contains(field)).Module!;
                function = null;
                narrowed = [];
                using (TypeScope(owner?.Root.TypeParameters ?? []))
                {
                    var map = owner?.Definition is { } definition ? Substitution(definition.TypeParameters, owner.Arguments) : new();
                    var bound = BindExpression(value, Substitute(field.Type, map));
                    values[index] = Convert(bound, field.Type, value.Span);
                }
                (scope, module, function, narrowed) = previous;
                KeepSpawned(values[index]!);
            }
            else if (optionalDefaults && field.Type.Kind == TypeKind.Optional) { values[index] = DefaultOptional(field.Type, span); }
            else { throw Error(span, $"this value is missing required field `{field.Name}`", $"supply `{field.Name}: value`", "CHI0024"); }
            evaluation.Add(index);
        }
        order = evaluation;
        return values.Select(value => value!).ToArray();
    }

    private int[] MapArguments(IReadOnlyList<string> names, IReadOnlyList<ArgumentSyntax> arguments, SourceSpan span)
    {
        var result = new int[arguments.Count];
        var used = new HashSet<int>();
        var named = false;
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            named |= argument.Name is not null;
            if (argument.Name is null && named) { throw Error(argument.Span, "positional arguments must come before named arguments", "put positional arguments first"); }
            var parameter = argument.Name is null ? index : names.ToList().IndexOf(argument.Name);
            if (parameter < 0 || parameter >= names.Count) { throw Error(argument.Span, "this argument has no matching parameter", "check the parameter name and number of arguments"); }
            if (!used.Add(parameter)) { throw Error(argument.Span, $"parameter `{names[parameter]}` is supplied more than once", "pass each parameter once"); }
            result[index] = parameter;
        }
        return result;
    }
}
