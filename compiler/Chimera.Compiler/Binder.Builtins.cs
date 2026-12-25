namespace Chimera.Compiler;

public sealed partial class Binder
{
    private BoundExpression BindBuiltin(string name, BoundExpression? receiver, IReadOnlyList<ArgumentSyntax> arguments, SourceSpan span, TypeSymbol? expected)
    {
        if (name is "print" or "printError")
        {
            var args = BuiltinArguments(["value"], [null], arguments, span);
            RequirePrintable(args[0].Type, args[0].Span);
            return new BoundBuiltin(name, null, args, Types.Void, span);
        }
        if (name == "panic")
        {
            var args = BuiltinArguments(["message"], [Types.String], arguments, span);
            return new BoundBuiltin(name, null, args, Types.Never, span);
        }
        if (name == "assert")
        {
            var args = BuiltinArguments(["condition", "message"], [Types.Bool, Types.String], arguments, span,
                [null, new BoundConstant(new(Types.String, "assertion failed"), span)]);
            return new BoundBuiltin(name, null, args, Types.Void, span) { EvaluationOrder = BuiltinOrder(["condition", "message"], arguments) };
        }
        if (name == "assertEqual")
        {
            if (arguments.Count != 2) { throw Error(span, "\u0060assertEqual\u0060 needs two values", "pass actual and expected values"); }
            var indexes = MapArguments(["actual", "expected"], arguments, span);
            var first = BindExpression(arguments[0].Value);
            var second = BindExpression(arguments[1].Value, first.Type);
            var type = CommonType(first.Type, second.Type, span);
            RequireEquality(type, span);
            var values = new BoundExpression[2];
            values[indexes[0]] = Convert(first, type, first.Span);
            values[indexes[1]] = Convert(second, type, second.Span);
            return new BoundBuiltin(name, null, values, Types.Void, span) { EvaluationOrder = indexes };
        }
        if (name == "assertThrows")
        {
            if (arguments.Count != 2) { throw Error(span, "\u0060assertThrows\u0060 needs an expected error and an action", "pass an error value and a zero-argument function"); }
            var indexes = MapArguments(["expected", "action"], arguments, span);
            var values = new BoundExpression[2];
            foreach (var index in Enumerable.Range(0, arguments.Count))
            {
                var parameter = indexes[index];
                values[parameter] = BindExpression(arguments[index].Value, parameter == 1 ? Types.Function([], Types.Never) : null);
            }
            if (!values[0].Type.IsError) { throw Error(span, "the expected value must implement \u0060Error\u0060", "pass the error that the action should throw"); }
            if (values[1].Type.Kind != TypeKind.Function || values[1].Type.Elements.Count != 0) { throw Error(span, "the action must be a zero-argument function", "wrap the call in \u0060() => call()\u0060"); }
            return new BoundBuiltin(name, null, values, Types.Void, span) { EvaluationOrder = indexes };
        }
        if (name is "sizeOf" or "alignOf")
        {
            if (arguments.Count != 1 || arguments[0].Name is not null || arguments[0].Mutable) { throw Error(span, $"\u0060{name}\u0060 takes one type", $"write \u0060{name}(TypeName)\u0060"); }
            var type = ResolveType(TypeFromExpression(arguments[0].Value));
            RequireValueType(type, arguments[0].Span);
            if (type.Kind is TypeKind.TypeParameter or TypeKind.Interface) { throw Error(arguments[0].Span, $"\u0060{name}\u0060 needs a concrete type", "use a concrete type"); }
            return new BoundBuiltin(name, null, [], Types.Int, span) { TypeArgument = type };
        }
        if (name == "capture")
        {
            if (arguments.Count != 1 || arguments[0].Mutable) { throw Error(span, "\u0060capture\u0060 takes one function", "write \u0060capture(() => call())\u0060"); }
            var action = BindExpression(arguments[0].Value, Types.Function([], Types.Never));
            if (action.Type.Kind != TypeKind.Function || action.Type.Elements.Count != 0) { throw Error(span, "the action must be a zero-argument function", "wrap the call in \u0060() => call()\u0060"); }
            var result = action.Type.Result!;
            if (result.Kind is TypeKind.Void or TypeKind.Never) { throw Error(span, "\u0060capture\u0060 needs an action that produces a value", "return a value from the action"); }
            var outcome = OutcomeType ?? throw Error(span, "the standard library's \u0060Outcome\u0060 type is unavailable", "rebuild the compiler with its standard library");
            var error = CaptureErrorType(action);
            return new BoundBuiltin("capture", null, [action], Instantiate(outcome, [result, error]), span);
        }
        if (name == "char.fromCode")
        {
            var code = BuiltinArguments(["code"], [Types.Int], arguments, span);
            return new BoundBuiltin(name, null, code, Types.Optional(Types.Char), span);
        }
        if (name is "string.fromUtf8" or "string.fromUtf8Lossy")
        {
            var bytes = BuiltinArguments(["bytes"], [Types.List(Types.Names["u8"])], arguments, span);
            return new BoundBuiltin(name, null, bytes, name == "string.fromUtf8" ? Types.Optional(Types.String) : Types.String, span);
        }
        if (name is "int.parse" or "float.parse")
        {
            var args = BuiltinArguments(["text"], [Types.String], arguments, span);
            return new BoundBuiltin(name, null, args, expected ?? Types.Optional(name == "int.parse" ? Types.Int : Types.Float), span);
        }
        throw Error(span, $"built-in function \u0060{name}\u0060 isn't available", "check the imported module and function name");
    }

    private BoundExpression BindMethod(BoundExpression receiver, string name, IReadOnlyList<ArgumentSyntax> arguments, SourceSpan span, TypeSymbol? expected)
    {
        if (name == "toString")
        {
            RequirePrintable(receiver.Type, span);
            if (arguments.Count != 0) { throw Error(span, "\u0060toString\u0060 takes no arguments", "remove the arguments"); }
            return new BoundBuiltin("toString", receiver, [], Types.String, span);
        }
        if (name == "toJson")
        {
            RequireJson(receiver.Type, span);
            if (arguments.Count != 0) { throw Error(span, "\u0060toJson\u0060 takes no arguments", "remove the arguments"); }
            return new BoundBuiltin("json.encode", receiver, [], Types.String, span);
        }
        if (receiver.Type.Kind == TypeKind.Map)
        {
            var key = receiver.Type.Elements[0];
            var value = receiver.Type.Elements[1];
            string[] names;
            TypeSymbol?[] types;
            TypeSymbol result;
            switch (name)
            {
                case "get": names = ["key"]; types = [key]; result = Maybe(value); break;
                case "containsKey": names = ["key"]; types = [key]; result = Types.Bool; break;
                case "remove": names = ["key"]; types = [key]; result = Maybe(value); break;
                case "clear": names = []; types = []; result = Types.Void; break;
                default: throw Error(span, $"map has no method \u0060{name}\u0060", "use a map method listed in section 21.2");
            }
            return new BoundBuiltin("map." + name, receiver, BuiltinArguments(names, types, arguments, span), result, span) { EvaluationOrder = BuiltinOrder(names, arguments) };
        }
        if (receiver.Type.Kind == TypeKind.Set)
        {
            var element = receiver.Type.Element!;
            string[] names;
            TypeSymbol?[] types;
            TypeSymbol result;
            switch (name)
            {
                case "contains": names = ["value"]; types = [element]; result = Types.Bool; break;
                case "add": names = ["value"]; types = [element]; result = Types.Void; break;
                case "remove": names = ["value"]; types = [element]; result = Types.Bool; break;
                case "clear": names = []; types = []; result = Types.Void; break;
                case "union": case "intersection": case "difference": names = ["other"]; types = [receiver.Type]; result = receiver.Type; break;
                default: throw Error(span, $"set has no method \u0060{name}\u0060", "use a set method listed in section 21.2");
            }
            return new BoundBuiltin("set." + name, receiver, BuiltinArguments(names, types, arguments, span), result, span) { EvaluationOrder = BuiltinOrder(names, arguments) };
        }
        if (receiver.Type == Types.String)
        {
            string[] names;
            TypeSymbol?[] types;
            TypeSymbol result;
            BoundExpression?[]? defaults = null;
            switch (name)
            {
                case "trim": case "trimStart": case "trimEnd": case "toLower": case "toUpper":
                    names = []; types = []; result = Types.String; break;
                case "contains": case "startsWith": case "endsWith":
                    names = ["text"]; types = [Types.String]; result = Types.Bool; break;
                case "indexOf":
                    names = ["text"]; types = [Types.String]; result = Types.Optional(Types.Int); break;
                case "slice":
                    names = ["from", "to"]; types = [Types.Int, Types.Optional(Types.Int)]; result = Types.String;
                    defaults = [null, new BoundConstant(new(Types.Optional(Types.Int), null), span)]; break;
                case "split":
                    names = ["separator"]; types = [Types.String]; result = Types.List(Types.String); break;
                case "replace":
                    names = ["old", "new"]; types = [Types.String, Types.String]; result = Types.String; break;
                case "repeat":
                    names = ["count"]; types = [Types.Int]; result = Types.String; break;
                case "padStart": case "padEnd":
                    names = ["width", "fill"]; types = [Types.Int, Types.String]; result = Types.String;
                    defaults = [null, new BoundConstant(new(Types.String, " "), span)]; break;
                case "chars":
                    names = []; types = []; result = Types.List(Types.Char); break;
                case "bytes":
                    names = []; types = []; result = Types.List(Types.Names["u8"]); break;
                default: throw Error(span, $"string has no method \u0060{name}\u0060", "use a string method listed in section 21.2");
            }
            return new BoundBuiltin("string." + name, receiver, BuiltinArguments(names, types, arguments, span, defaults), result, span)
            { EvaluationOrder = BuiltinOrder(names, arguments) };
        }
        if (receiver.Type == Types.Char && name is "toUpper" or "toLower")
        { return new BoundBuiltin("char." + name, receiver, BuiltinArguments([], [], arguments, span), Types.Char, span); }
        // A range's list methods work on the list of its integers (21.2).
        if (receiver.Type == Types.Range)
        {
            var integers = new BoundBuiltin("range.toList", receiver, [], Types.List(Types.Int), span);
            if (name == "toList") { BuiltinArguments([], [], arguments, span); return integers; }
            if (RangeMembers.Contains(name)) { return BindMethod(integers, name, arguments, span, expected); }
        }
        if (receiver.Type.Numeric)
        {
            if (name == "abs") { return new BoundBuiltin("number.abs", receiver, BuiltinArguments([], [], arguments, span), receiver.Type, span); }
            if (name is "min" or "max")
            { return new BoundBuiltin("number." + name, receiver, BuiltinArguments(["other"], [receiver.Type], arguments, span), receiver.Type, span); }
            if (name == "format" && receiver.Type.Kind == TypeKind.Float)
            { return new BoundBuiltin("float.format", receiver, BuiltinArguments(["decimals"], [Types.Int], arguments, span), Types.String, span); }
            if (name == "format" && receiver.Type.Kind == TypeKind.Integer)
            { return new BoundBuiltin("int.format", receiver, BuiltinArguments(["radix"], [Types.Int], arguments, span), Types.String, span); }
        }
        if (receiver.Type.Kind == TypeKind.List)
        {
            var element = receiver.Type.Element!;
            string[] names;
            TypeSymbol?[] types;
            TypeSymbol result;
            BoundExpression?[]? defaults = null;
            switch (name)
            {
                case "push": names = ["value"]; types = [element]; result = Types.Void; break;
                case "append": names = ["items"]; types = [receiver.Type]; result = Types.Void; break;
                case "pop": names = []; types = []; result = Maybe(element); break;
                case "clear": names = []; types = []; result = Types.Void; break;
                case "insert": names = ["at", "value"]; types = [Types.Int, element]; result = Types.Void; break;
                case "removeAt": names = ["index"]; types = [Types.Int]; result = element; break;
                case "get": names = ["index"]; types = [Types.Int]; result = Maybe(element); break;
                case "slice":
                {
                    // Like `string.slice`; `list[a..<b]` is the same with a range.
                    var parts = BuiltinArguments(["from", "to"], [Types.Int, Types.Optional(Types.Int)], arguments, span,
                        [null, new BoundConstant(new(Types.Optional(Types.Int), null), span)]);
                    return new BoundBuiltin("list.part", receiver, parts, receiver.Type, span) { EvaluationOrder = BuiltinOrder(["from", "to"], arguments) };
                }
                case "contains": RequireEquality(element, span); names = ["value"]; types = [element]; result = Types.Bool; break;
                case "indexOf": RequireEquality(element, span); names = ["value"]; types = [element]; result = Types.Optional(Types.Int); break;
                case "filter": case "find": case "findIndex": case "any": case "all": case "count":
                    names = ["test"]; types = [Types.Function([element], Types.Bool)];
                    result = name == "filter" ? receiver.Type : name == "find" ? Maybe(element) : name == "findIndex" ? Types.Optional(Types.Int) :
                        name == "count" ? Types.Int : Types.Bool; break;
                case "flatten":
                    if (element.Kind != TypeKind.List) { throw Error(span, "\u0060flatten\u0060 needs a list of lists", "use it on a value such as \u0060string[][]\u0060"); }
                    names = []; types = []; result = element; break;
                case "map":
                    names = ["transform"]; types = [Types.Function([element], Types.Never)]; result = Types.Never; break;
                case "reduce":
                {
                    if (arguments.Count != 2) { throw Error(span, "\u0060reduce\u0060 needs an initial value and a combining function", "pass both arguments"); }
                    var indexes = MapArguments(["initial", "combine"], arguments, span);
                    var initialIndex = Array.IndexOf(indexes, 0);
                    var initial = BindExpression(arguments[initialIndex].Value);
                    var combine = BindExpression(arguments[1 - initialIndex].Value, Types.Function([initial.Type, element], initial.Type));
                    CheckFunctionShape(combine.Type, Types.Function([initial.Type, element], initial.Type), span);
                    return new BoundBuiltin("list.reduce", receiver, [initial, combine], initial.Type, span) { EvaluationOrder = indexes };
                }
                case "reversed": case "sorted":
                    names = []; types = []; result = receiver.Type;
                    if (name == "sorted") { RequireComparable(element, span); }
                    break;
                case "sortBy":
                    names = ["key", "descending"]; types = [Types.Function([element], Types.Never), Types.Bool]; result = receiver.Type;
                    defaults = [null, new BoundConstant(new(Types.Bool, false), span)]; break;
                case "join":
                    if (element != Types.String) { throw Error(span, "\u0060join\u0060 requires a list of strings", "map the values to strings first"); }
                    names = ["separator"]; types = [Types.String]; result = Types.String; break;
                case "sum":
                    if (!element.Numeric) { throw Error(span, "\u0060sum\u0060 requires numeric elements", "use a list of numbers"); }
                    names = []; types = []; result = element; break;
                case "min": case "max":
                    RequireComparable(element, span);
                    names = []; types = []; result = Types.Optional(element); break;
                default: throw Error(span, $"list has no method \u0060{name}\u0060", "use a list method listed in section 21.2");
            }
            var values = BuiltinArguments(names, types, arguments, span, defaults);
            if (name == "map") { RequireValueType(values[0].Type.Result!, span); result = Types.List(values[0].Type.Result!); }
            if (name == "sortBy") { RequireComparable(values[0].Type.Result!, span); }
            return new BoundBuiltin("list." + name, receiver, values, result, span) { EvaluationOrder = BuiltinOrder(names, arguments) };
        }
        throw ErrorAbout(receiver.Type, span, $"\u0060{Display(receiver.Type)}\u0060 has no method \u0060{name}\u0060", "check the method name");
    }
    // `capture` names the single error type its action can throw when every call in it declares its
    // errors (16.10); otherwise the failure holds any `Error`. Inferred error sets aren't known yet.
    private TypeSymbol CaptureErrorType(BoundExpression action)
    {
        IEnumerable<BoundExpression> nodes = action is BoundFunction { Function.Body: { } body } ? StatementNodes(body) : Nodes(action);
        var errors = new HashSet<TypeSymbol>();
        foreach (var node in nodes)
        {
            switch (node)
            {
                case BoundThrow thrown: errors.Add(thrown.Value.Type); break;
                case BoundCall { Direct: { } target }:
                    if (target.Contract is null && (target.Body is not null || target.Declaration?.Body is not null || target.Declaration?.ExpressionBody is not null || target.Lambda is not null)) { return Types.Error; }
                    errors.UnionWith(target.Contract ?? []);
                    break;
                case BoundCall call: errors.UnionWith(call.Callee.Type.Errors); break;
                case BoundBuiltin { Name: "json.decode" } when JsonErrorType is { } json: errors.Add(json); break;
                case BoundSpawn or BoundAwait: return Types.Error;
            }
        }
        return errors.Count == 1 && errors.First() != Types.Error ? errors.First() : Types.Error;
    }
    private TypeSyntax TypeFromExpression(Expression expression) => expression switch
    {
        NameExpression name => new NamedTypeSyntax(name.Name, [], name.Span),
        MemberExpression { Receiver: { } receiver } member when TypeFromExpression(receiver) is NamedTypeSyntax inner => new NamedTypeSyntax(inner.Name + "." + member.Name, [], member.Span),
        IndexExpression { Index: LiteralExpression { Value: IntegerLiteral length } } index => new ArrayTypeSyntax(TypeFromExpression(index.Receiver), (int)length.Value, index.Span),
        _ => throw Error(expression.Span, "this argument must be a type", "write a type name")
    };

    private IReadOnlyList<BoundExpression> BuiltinArguments(string[] names, TypeSymbol?[] types, IReadOnlyList<ArgumentSyntax> arguments,
        SourceSpan span, IReadOnlyList<BoundExpression?>? defaults = null)
    {
        var indexes = MapArguments(names, arguments, span);
        var result = new BoundExpression?[names.Length];
        for (var index = 0; index < arguments.Count; index++)
        {
            if (arguments[index].Mutable) { throw Error(arguments[index].Span, "this function takes a copied value", "remove \u0060mut\u0060"); }
            var parameter = indexes[index];
            var value = BindExpression(arguments[index].Value, types[parameter]);
            if (types[parameter]?.Kind == TypeKind.Function)
            { CheckFunctionShape(value.Type, types[parameter]!, value.Span); }
            else if (types[parameter] is { } type) { value = Convert(value, type, value.Span); }
            result[parameter] = value;
        }
        for (var index = 0; index < result.Length; index++)
        {
            result[index] ??= defaults?[index] ?? throw Error(span, $"missing required argument \u0060{names[index]}\u0060", "provide the argument");
        }
        return result.Select(value => value!).ToArray();
    }
    private static IReadOnlyList<int> BuiltinOrder(string[] names, IReadOnlyList<ArgumentSyntax> arguments)
    {
        var order = arguments.Select((argument, index) => argument.Name is null ? index : Array.IndexOf(names, argument.Name)).ToList();
        order.AddRange(Enumerable.Range(0, names.Length).Except(order));
        return order;
    }
}
