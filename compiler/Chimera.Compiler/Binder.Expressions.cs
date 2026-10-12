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
            case UnaryExpression unary:
            {
                if (unary.Operator is "-" or "+" && unary.Operand is LiteralExpression { Value: IntegerLiteral integer })
                { return BindLiteral(new IntegerLiteral(unary.Operator == "-" ? -integer.Value : integer.Value), unary.Span, expected); }
                var operand = BindExpression(unary.Operand, expected);
                if (unary.Operator == "!") { RequireBool(operand, unary.Span); return new BoundUnary("!", operand, Types.Bool, unary.Span); }
                if (!operand.Type.Numeric || unary.Operator == "~" && operand.Type.Kind != TypeKind.Integer)
                { throw Error(unary.Span, $"operator \u0060{unary.Operator}\u0060 doesn't accept \u0060{Display(operand.Type)}\u0060", "use a compatible numeric type"); }
                if (unary.Operator == "-" && operand.Type.Unsigned) { throw Error(unary.Span, "an unsigned value can't be negated", "convert it to a signed type first", "CHI0021"); }
                return new BoundUnary(unary.Operator, operand, operand.Type, unary.Span);
            }
            case BinaryExpression binary:
            {
                var left = BindExpression(binary.Left);
                if (binary.Operator is "&&" or "||")
                {
                    RequireBool(left, binary.Left.Span);
                    var before = new HashSet<(VariableSymbol Root, string Path)>(narrowed);
                    ApplyNarrowing(left, binary.Operator == "&&");
                    var right = RequireBool(BindExpression(binary.Right), binary.Right.Span);
                    narrowed = before;
                    return new BoundBinary(left, binary.Operator, right, Types.Bool, binary.Span);
                }
                if (binary.Operator == "??")
                {
                    if (left.Type.Kind != TypeKind.Optional) { throw Error(binary.Left.Span, "\u0060??\u0060 needs an optional value on its left", "use an optional type, or remove \u0060??\u0060"); }
                    var right = BindExpression(binary.Right, left.Type.Element);
                    var result = right.Type.Kind == TypeKind.Optional ? left.Type : left.Type.Element!;
                    return new BoundBinary(left, "??", Convert(right, result, binary.Right.Span), result, binary.Span);
                }
                var rightExpected = left.Type == Types.Null ? null : left.Type;
                var other = BindExpression(binary.Right, rightExpected?.Kind == TypeKind.Optional ? rightExpected.Element : rightExpected);
                return CheckBinary(left, binary.Operator, other, binary.Span);
            }
            case ConditionalExpression conditional:
            {
                var condition = RequireBool(BindExpression(conditional.Condition), conditional.Condition.Span);
                var before = new HashSet<(VariableSymbol Root, string Path)>(narrowed);
                ApplyNarrowing(condition, true);
                var then = BindExpression(conditional.Then, expected);
                narrowed = new(before);
                ApplyNarrowing(condition, false);
                var otherwise = BindExpression(conditional.Else, expected ?? (then.Type == Types.Never ? null : then.Type));
                narrowed = before;
                var type = CommonType(then.Type, otherwise.Type, conditional.Span);
                return new BoundConditional(condition, Convert(then, type, then.Span), Convert(otherwise, type, otherwise.Span), type, conditional.Span);
            }
            case CastExpression cast:
            {
                var type = ResolveType(cast.Type);
                var value = BindExpression(cast.Value);
                if (!value.Type.Numeric || !type.Numeric) { throw Error(cast.Span, "\u0060as\u0060 converts numeric values", "use a compatible numeric type"); }
                return new BoundConversion(value, type, true, cast.Span);
            }
            case InterpolationExpression interpolation:
            {
                var parts = interpolation.Parts.Select(part => BindExpression(part)).ToArray();
                foreach (var part in parts) { RequirePrintable(part.Type, part.Span); }
                return new BoundInterpolation(parts, interpolation.Span);
            }
            case ListExpression list:
            {
                var element = expected?.Kind == TypeKind.List ? expected.Element : null;
                var written = element is not null;
                if (list.Elements.Count == 0 && element is null) { throw Error(list.Span, "an empty list needs a written type", "write a type such as \u0060int[]\u0060"); }
                var values = new List<BoundExpression>();
                foreach (var item in list.Elements)
                {
                    var value = BindExpression(item, element);
                    element ??= value.Type;
                    values.Add(Convert(value, element, item.Span));
                    RecordFunctionStorage(value, element, written);
                }
                RequireValueType(element!, list.Span);
                return new BoundAggregate(values, Types.List(element!), list.Span);
            }
            case TupleExpression tuple:
            {
                var values = tuple.Elements.Select((item, index) => BindExpression(item,
                    expected?.Kind == TypeKind.Tuple && index < expected.Elements.Count ? expected.Elements[index] : null)).ToArray();
                var type = expected?.Kind == TypeKind.Tuple ? expected : Types.Tuple(values.Select(value => value.Type).ToArray());
                if (values.Length != type.Elements.Count) { throw Error(tuple.Span, "tuple element count doesn't match its type", "provide every tuple element"); }
                for (var index = 0; index < values.Length; index++) { RecordFunctionStorage(values[index], type.Elements[index], expected?.Kind == TypeKind.Tuple); }
                return new BoundAggregate(values.Select((value, index) => Convert(value, type.Elements[index], value.Span)).ToArray(), type, tuple.Span);
            }
            case ObjectExpression value:
            {
                if (expected?.Kind != TypeKind.Struct) { throw Error(value.Span, "an object literal needs an expected struct type", "annotate the variable or use a constructor call"); }
                return ConstructStruct(expected, value.Fields.Select(field => new ArgumentSyntax(field.Name.Text, false, field.Value, field.Name.Span)).ToArray(), value.Span);
            }
            case MemberExpression member: return BindMember(member, expected);
            case IndexExpression index:
            {
                var receiver = BindExpression(index.Receiver);
                if (receiver.Type.Kind != TypeKind.List) { throw Error(index.Span, "only lists support indexing here", receiver.Type == Types.String ? "use \u0060chars()\u0060 or \u0060slice()\u0060 for text" : "index a list"); }
                var item = BindExpression(index.Index, Types.Int);
                if (item.Type == Types.Range) { return new BoundBuiltin("list.slice", receiver, [item], receiver.Type, index.Span); }
                return new BoundIndex(receiver, Convert(item, Types.Int, item.Span), index.Span);
            }
            case CallExpression call: return BindCall(call, expected);
            case LambdaExpression lambda: return BindLambda(lambda, expected);
            case ThrowExpression thrown:
            {
                var errorType = function?.Contract?.Count == 1 ? function.Contract[0] : null;
                var value = BindExpression(thrown.Value, errorType);
                if (!value.Type.IsError) { throw Error(thrown.Span, "a thrown value must implement \u0060Error\u0060", "declare the error type with \u0060impl Error\u0060"); }
                return new BoundThrow(value, thrown.Span);
            }
            case SwitchExpression switched:
            {
                var subject = BindExpression(switched.Subject);
                var arms = BindArms(subject.Type, switched.Arms, true, expected);
                var type = arms.Select(arm => arm.Value!.Type).Aggregate((left, right) => CommonType(left, right, switched.Span));
                return new BoundSwitch(subject, arms.Select(arm => arm with { Value = Convert(arm.Value!, type, arm.Span) }).ToArray(), type, switched.Span);
            }
            default: throw new InvalidOperationException("unknown expression");
        }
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
                if (type.Bits == 32 && !float.IsFinite((float)floating.Value)) { throw Error(span, "this literal doesn't fit \u0060f32\u0060", "use a smaller value or \u0060f64\u0060"); }
                return new BoundConstant(new(type, type.Bits == 32 ? (double)(float)floating.Value : floating.Value), span);
            }
            case IntegerLiteral integer:
            {
                var type = expected?.Kind is TypeKind.Integer or TypeKind.Float ? expected : Types.Int;
                if (type.Kind == TypeKind.Float)
                {
                    var number = type.Bits == 32 ? (double)(float)integer.Value : (double)integer.Value;
                    if (!double.IsFinite(number)) { throw Error(span, "this literal is too large for its floating-point type", "use a smaller finite literal"); }
                    return new BoundConstant(new(type, number), span);
                }
                var min = type.Unsigned ? BigInteger.Zero : -(BigInteger.One << (type.Bits - 1));
                var max = type.Unsigned ? (BigInteger.One << type.Bits) - 1 : (BigInteger.One << (type.Bits - 1)) - 1;
                if (integer.Value < min || integer.Value > max) { throw Error(span, $"integer literal doesn't fit \u0060{Display(type)}\u0060", "use a value in the type's range, or a larger sized integer type"); }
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
            variable = Capture(variable);
            var value = new BoundVariable(variable, span);
            return narrowed.Contains((variable, "")) ? new BoundUnwrap(value, span) : value;
        }
        if (symbol is FunctionSymbol callable)
        {
            if (callable.LocalVariable is not null && callable != function) { return BindSymbolValue(callable.LocalVariable, span); }
            return new BoundFunction(callable, span);
        }
        throw Error(span, $"\u0060{symbol.Name}\u0060 isn't a value", "use a function call, constructor or module member");
    }

    private BoundExpression BindMember(MemberExpression member, TypeSymbol? expected)
    {
        if (member.Receiver is null)
        {
            if (expected?.Kind != TypeKind.Enum) { throw Error(member.Span, "a leading-dot member needs an expected enum type", "write its full name, such as \u0060Priority.High\u0060", "CHI0027"); }
            var item = FindCase(expected, member.Name, member.Span);
            if (item.Fields.Count != 0) { throw Error(member.Span, "this enum case needs its associated values", "call the case with its required arguments"); }
            return new BoundEnum(item, [], member.Span);
        }
        var symbol = TryResolveQualified(member);
        if (symbol is not null) { return BindSymbolValue(symbol, member.Span); }
        if (TryResolveTypeValue(member.Receiver) is { Kind: TypeKind.Enum } enumeration)
        {
            var item = FindCase(enumeration, member.Name, member.Span);
            if (item.Fields.Count != 0) { throw Error(member.Span, "this enum case needs its associated values", "call the case with its required arguments"); }
            return new BoundEnum(item, [], member.Span);
        }
        var receiver = BindExpression(member.Receiver);
        if (member.Optional)
        {
            if (receiver.Type.Kind != TypeKind.Optional) { throw Error(member.Span, "\u0060?.\u0060 requires an optional receiver", "use \u0060.\u0060 on a non-optional value"); }
            var value = BindValueMember(new BoundUnwrap(receiver, receiver.Span), member.Name, member.Span);
            return new BoundOptionalAccess(receiver, value, value.Type.Kind == TypeKind.Optional ? value.Type : Types.Optional(value.Type), member.Span);
        }
        CheckNotOptional(receiver, member.Span);
        return BindValueMember(receiver, member.Name, member.Span);
    }

    private BoundExpression BindValueMember(BoundExpression receiver, string name, SourceSpan span)
    {
        if (receiver.Type.Kind == TypeKind.Struct)
        {
            var field = receiver.Type.Fields.SingleOrDefault(field => field.Name == name);
            if (field is not null)
            {
                var value = new BoundField(receiver, field, span);
                return NarrowedPlace(value) is { } place && narrowed.Contains(place) ? new BoundUnwrap(value, span) : value;
            }
        }
        if (receiver.Type.Kind == TypeKind.Tuple)
        {
            var index = receiver.Type.Labels.ToList().IndexOf(name);
            if (index >= 0) { return new BoundField(receiver, new(name, receiver.Type.Elements[index], null, index), span); }
        }
        if (receiver.Type.IsError && name == "message") { return new BoundBuiltin("error.message", receiver, [], Types.String, span); }
        if (receiver.Type == Types.String && name is "length" or "byteLength" or "isEmpty")
        { return new BoundBuiltin("string." + name, receiver, [], name == "isEmpty" ? Types.Bool : Types.Int, span); }
        if (receiver.Type.Kind == TypeKind.List && name is "length" or "isEmpty" or "first" or "last")
        {
            return new BoundBuiltin("list." + name, receiver, [], name == "isEmpty" ? Types.Bool : name is "first" or "last" ? Types.Optional(receiver.Type.Element!) : Types.Int, span);
        }
        throw Error(span, $"\u0060{Display(receiver.Type)}\u0060 has no property \u0060{name}\u0060", "check the member name, or call a method with parentheses");
    }

    private BoundExpression BindCall(CallExpression call, TypeSymbol? expected)
    {
        if (call.Callee is NameExpression name && ResolveSymbol(name.Name, name.Span) is BuiltinSymbol builtin)
        { return BindBuiltin(builtin.Key, null, call.Arguments, call.Span, expected); }
        if (call.Callee is MemberExpression qualified && TryResolveQualified(qualified) is BuiltinSymbol imported)
        { return BindBuiltin(imported.Key, null, call.Arguments, call.Span, expected); }
        if (TryResolveTypeValue(call.Callee) is { Kind: TypeKind.Struct } structure)
        { return ConstructStruct(structure, call.Arguments, call.Span); }
        if (call.Callee is MemberExpression member)
        {
            var enumType = member.Receiver is null ? expected : TryResolveTypeValue(member.Receiver);
            if (enumType?.Kind == TypeKind.Enum)
            {
                var item = FindCase(enumType, member.Name, call.Span);
                var caseValues = BindFieldArguments(item.Fields, call.Arguments, call.Span, out var order, optionalDefaults: false);
                return new BoundEnum(item, caseValues, call.Span) { EvaluationOrder = order };
            }
            if (member.Receiver is not null && TryResolveTypeValue(member.Receiver) is { } staticType)
            {
                if (staticType.Numeric && member.Name == "parse")
                {
                    if (staticType != Types.Int && staticType != Types.Float)
                    { throw Error(call.Span, "parse is provided on int and float", "parse the value, then use a checked numeric conversion"); }
                    return BindBuiltin(staticType.Kind == TypeKind.Integer ? "int.parse" : "float.parse", null, call.Arguments, call.Span, Types.Optional(staticType));
                }
                throw Error(call.Span, "this type has no matching static function", "check the function name");
            }
            if (member.Receiver is not null && TryResolveQualified(member) is null)
            {
                var receiver = BindExpression(member.Receiver);
                if (member.Optional)
                {
                    if (receiver.Type.Kind != TypeKind.Optional) { throw Error(call.Span, "\u0060?.\u0060 requires an optional receiver", "use a non-optional call with \u0060.\u0060"); }
                    if (member.Name is "push" or "pop" or "insert" or "removeAt" or "clear")
                    {
                        receiver = BindPlace(member.Receiver);
                        RequireMutable(receiver, member.Receiver.Span, true);
                    }
                    var value = BindMethod(new BoundUnwrap(receiver, receiver.Span), member.Name, call.Arguments, call.Span, expected);
                    return new BoundOptionalAccess(receiver, value, value.Type == Types.Void || value.Type.Kind == TypeKind.Optional ? value.Type : Types.Optional(value.Type), call.Span);
                }
                CheckNotOptional(receiver, member.Span);
                if (member.Name is "push" or "pop" or "insert" or "removeAt" or "clear")
                {
                    var place = BindPlace(member.Receiver);
                    RequireMutable(place, member.Receiver.Span, true);
                    receiver = place.Type.Kind == TypeKind.Optional && receiver.Type.Kind != TypeKind.Optional ? new BoundUnwrap(place, place.Span) : place;
                }
                return BindMethod(receiver, member.Name, call.Arguments, call.Span, expected);
            }
        }
        var callee = BindExpression(call.Callee);
        if (callee.Type.Kind != TypeKind.Function) { throw Error(call.Span, "this value isn't callable", "call a function or constructor"); }
        var direct = callee is BoundFunction known ? known.Function : null;
        var names = direct?.Parameters.Select(parameter => parameter.Name).ToArray() ?? callee.Type.Elements.Select((_, index) => $"argument{index + 1}").ToArray();
        var indexes = MapArguments(names, call.Arguments, call.Span);
        var values = new BoundExpression?[names.Length];
        var mutableRoots = new HashSet<VariableSymbol>();
        for (var argumentIndex = 0; argumentIndex < call.Arguments.Count; argumentIndex++)
        {
            var index = indexes[argumentIndex];
            var argument = call.Arguments[argumentIndex];
            var mutable = callee.Type.MutableParameters[index];
            if (mutable != argument.Mutable)
            { throw Error(argument.Span, mutable ? $"parameter \u0060{names[index]}\u0060 needs \u0060mut\u0060 at the call" : "this parameter doesn't take a mutable argument", mutable ? "add \u0060mut\u0060 before the argument" : "remove \u0060mut\u0060", mutable ? "CHI0022" : "CHI0099"); }
            var value = mutable ? BindPlace(argument.Value) : BindExpression(argument.Value, callee.Type.Elements[index]);
            if (mutable)
            {
                RequireMutable(value, argument.Span, false);
                if (!Types.Same(value.Type, callee.Type.Elements[index])) { throw Error(argument.Span, "a mutable argument must have exactly the parameter's type", "use a variable of the declared parameter type", "CHI0021"); }
                if (!mutableRoots.Add(RootVariable(value)!)) { throw Error(argument.Span, "the same variable can't be passed as \u0060mut\u0060 twice in one call", "pass distinct variables", "CHI0022"); }
                InvalidateNarrowing(RootVariable(value)!);
            }
            if (value.Type.Kind == TypeKind.Function && callee.Type.Elements[index].Kind == TypeKind.Function)
            { CheckFunctionShape(value.Type, callee.Type.Elements[index], argument.Span); values[index] = value; }
            else { values[index] = mutable ? value : Convert(value, callee.Type.Elements[index], argument.Span); }
        }
        for (var index = 0; index < values.Length; index++)
        {
            if (values[index] is null && (direct?.Declaration?.Parameters[index].Default is null))
            { throw Error(call.Span, $"missing required argument \u0060{names[index]}\u0060", "provide this argument"); }
        }
        return new BoundCall(callee, direct, values, indexes, call.Span);
    }

    private BoundExpression ConstructStruct(TypeSymbol type, IReadOnlyList<ArgumentSyntax> arguments, SourceSpan span)
    {
        var values = BindFieldArguments(type.Fields, arguments, span, out var order);
        return new BoundAggregate(values, type, span) { EvaluationOrder = order };
    }
    private void RecordFunctionStorage(BoundExpression value, TypeSymbol type, bool written)
    {
        if (type.Kind == TypeKind.Function) { functionConversions.Add((value, type, value.Span, module.Syntax.Source, written)); }
    }

    private IReadOnlyList<BoundExpression> BindFieldArguments(IReadOnlyList<FieldSymbol> fields, IReadOnlyList<ArgumentSyntax> arguments, SourceSpan span, out IReadOnlyList<int> order, bool optionalDefaults = true)
    {
        var indexes = MapArguments(fields.Select(field => field.Name).ToArray(), arguments, span);
        var values = new BoundExpression?[fields.Count];
        for (var index = 0; index < arguments.Count; index++)
        {
            if (arguments[index].Mutable) { throw Error(arguments[index].Span, "constructors take copied values", "remove \u0060mut\u0060"); }
            values[indexes[index]] = Convert(BindExpression(arguments[index].Value, fields[indexes[index]].Type), fields[indexes[index]].Type, arguments[index].Span);
            RecordFunctionStorage(values[indexes[index]]!, fields[indexes[index]].Type, true);
        }
        var evaluation = indexes.ToList();
        for (var index = 0; index < fields.Count; index++)
        {
            if (values[index] is not null) { continue; }
            var field = fields[index];
            if (field.Syntax?.Default is { } value)
            {
                var previous = (scope, module, function);
                scope = null;
                module = DeclaredTypes.First(type => type.Fields.Contains(field)).Module!;
                function = null;
                values[index] = Convert(BindExpression(value, field.Type), field.Type, value.Span);
                (scope, module, function) = previous;
            }
            else if (optionalDefaults && field.Type.Kind == TypeKind.Optional) { values[index] = DefaultOptional(field.Type, span); }
            else { throw Error(span, $"this value is missing required field \u0060{field.Name}\u0060", $"supply \u0060{field.Name}: value\u0060", "CHI0024"); }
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
            if (!used.Add(parameter)) { throw Error(argument.Span, $"parameter \u0060{names[parameter]}\u0060 is supplied more than once", "pass each parameter once"); }
            result[index] = parameter;
        }
        return result;
    }
}
