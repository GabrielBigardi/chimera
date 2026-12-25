using System.Globalization;
using System.Numerics;
using System.Text;

namespace Chimera.Compiler;

internal static class ConstantEvaluator
{
    public static ConstantValue Evaluate(BoundExpression expression, Binder binder, Func<SourceSpan, string, CompilationException> error)
    {
        try { return EvaluateCore(expression, binder, error); }
        catch (Exception failure) when (failure is OverflowException or DivideByZeroException or InvalidCastException)
        { throw error(expression.Span, "this constant expression would trap"); }
    }
    private static ConstantValue EvaluateCore(BoundExpression expression, Binder binder, Func<SourceSpan, string, CompilationException> error)
    {
        ConstantValue Eval(BoundExpression value) => Evaluate(value, binder, error);
        switch (expression)
        {
            case BoundConstant constant: return constant.Constant;
            case BoundVariable variable when variable.Variable.Global && !variable.Variable.Mutable:
                return variable.Variable.Constant ?? throw error(expression.Span, "constant initializer contains a cycle");
            case BoundConversion conversion:
                return Convert(Eval(conversion.Value), conversion.Target);
            case BoundUnary unary:
            {
                var operand = Eval(unary.Operand);
                object value = unary.Operator switch
                {
                    "!" => !(bool)operand.Value!,
                    "-" when operand.Type.Kind == TypeKind.Float => -(double)operand.Value!,
                    "-" => Check(-(BigInteger)operand.Value!, operand.Type),
                    "~" => Wrap(~(BigInteger)operand.Value!, operand.Type),
                    "+" => operand.Value!,
                    _ => throw error(unary.Span, "this unary expression isn't a constant")
                };
                return new(unary.Type, value);
            }
            case BoundBinary binary:
            {
                var left = Eval(binary.Left);
                if (binary.Operator == "&&" && !(bool)left.Value!) { return new(Types.Bool, false); }
                if (binary.Operator == "||" && (bool)left.Value!) { return new(Types.Bool, true); }
                if (binary.Operator == "??") { return left.Value is ConstantValue present ? Convert(present, binary.Type) : Eval(binary.Right); }
                var right = Eval(binary.Right);
                // No object is a constant, so references are constants only when they're null.
                if (binary.Operator is "===" or "!==") { return new(Types.Bool, left.Value is null && right.Value is null == (binary.Operator == "===")); }
                if (binary.Operator is "==" or "!=") { var equal = Equal(left, right); return new(Types.Bool, binary.Operator == "==" ? equal : !equal); }
                if (binary.Operator is "&&" or "||") { return new(Types.Bool, (bool)right.Value!); }
                if (binary.Operator == "+" && left.Type == Types.String) { return new(Types.String, (string)left.Value! + (string)right.Value!); }
                if (binary.Operator is "<" or ">" or "<=" or ">=")
                {
                    if (binder.OrderMember(left.Type) is not null)
                    { throw error(binary.Span, $"`{binary.Operator}` calls the `compareTo` of `{Types.Display(left.Type)}`, so this isn't a constant"); }
                    if (left.Value is double firstValue && double.IsNaN(firstValue) || right.Value is double secondValue && double.IsNaN(secondValue))
                    { return new(Types.Bool, false); }
                    var compare = Compare(left, right);
                    return new(Types.Bool, binary.Operator switch { "<" => compare < 0, ">" => compare > 0, "<=" => compare <= 0, _ => compare >= 0 });
                }
                if (binary.Type.Kind == TypeKind.Float)
                {
                    var first = (double)left.Value!;
                    var second = (double)right.Value!;
                    var value = binary.Operator switch { "+" => first + second, "-" => first - second, "*" => first * second, "/" => first / second, "%" => first % second, _ => throw error(binary.Span, "invalid floating-point operation") };
                    return new(binary.Type, binary.Type.Bits == 32 ? (double)(float)value : value);
                }
                var a = (BigInteger)left.Value!;
                var b = (BigInteger)right.Value!;
                if (binary.Operator is "/" or "%" && !left.Type.Unsigned && a == -(BigInteger.One << (left.Type.Bits - 1)) && b == -1) { throw new OverflowException(); }
                if (binary.Operator is "<<" or ">>" && (b < 0 || b >= left.Type.Bits)) { throw new OverflowException(); }
                var integer = binary.Operator switch
                {
                    "+" or "&+" => a + b, "-" or "&-" => a - b, "*" or "&*" => a * b,
                    "/" => a / b, "%" => a % b, "&" => a & b, "|" => a | b, "^" => a ^ b,
                    "<<" => a << (int)b, ">>" => a >> (int)b,
                    _ => throw error(binary.Span, "this expression isn't a supported compile-time constant")
                };
                return new(binary.Type, binary.Operator.StartsWith('&') || binary.Operator is "<<" or ">>" or "|" or "^" ? Wrap(integer, binary.Type) : Check(integer, binary.Type));
            }
            case BoundConditional conditional: return Eval((bool)Eval(conditional.Condition).Value! ? conditional.Then : conditional.Else);
            case BoundInterpolation interpolation: return new(Types.String, string.Concat(interpolation.Parts.Select(part => Format(Eval(part)))));
            case BoundAggregate aggregate: return new(aggregate.Type, aggregate.Values.Select(Eval).ToArray());
            case BoundEnum enumeration: return new(enumeration.Type, new EnumConstant(enumeration.Case, enumeration.Values.Select(Eval).ToArray()));
            default: throw error(expression.Span, "a top-level initializer must be a compile-time constant; calls and mutable variables aren't allowed");
        }
    }
    public static ConstantValue Convert(ConstantValue value, TypeSymbol target)
    {
        if (Types.Same(value.Type, target)) { return value; }
        if (target.Kind == TypeKind.Optional)
        {
            if (value.Value is null) { return new(target, null); }
            var inner = value.Type.Kind == TypeKind.Optional ? (ConstantValue)value.Value : value;
            return new(target, Convert(inner, target.Element!));
        }
        if (target.Kind == TypeKind.Float)
        {
            if (value.Value is BigInteger integer) { return new(target, Nearest(integer, target.Bits)); }
            var number = (double)value.Value!;
            var converted = target.Bits == 32 ? (double)(float)number : number;
            if (double.IsFinite(number) && double.IsInfinity(converted)) { throw new OverflowException(); }
            return new(target, converted);
        }
        if (target.Kind == TypeKind.Integer)
        {
            BigInteger whole;
            if (value.Value is double floating)
            {
                if (!double.IsFinite(floating)) { throw new OverflowException(); }
                whole = new BigInteger(floating);
            }
            else { whole = (BigInteger)value.Value!; }
            return new(target, Check(whole, target));
        }
        if (value.Type.Kind == TypeKind.Never) { return new(target, null); }
        throw new InvalidCastException();
    }
    // The floating-point number nearest to an integer, as running code gives. .NET's own conversion of a
    // BigInteger cuts off what doesn't fit instead.
    public static double Nearest(BigInteger value, int bits)
    {
        var digits = value.ToString(CultureInfo.InvariantCulture);
        return bits == 32 ? float.Parse(digits, CultureInfo.InvariantCulture) : double.Parse(digits, CultureInfo.InvariantCulture);
    }
    private static BigInteger Check(BigInteger value, TypeSymbol type)
    {
        var min = type.Unsigned ? BigInteger.Zero : -(BigInteger.One << (type.Bits - 1));
        var max = type.Unsigned ? (BigInteger.One << type.Bits) - 1 : (BigInteger.One << (type.Bits - 1)) - 1;
        if (value < min || value > max) { throw new OverflowException(); }
        return value;
    }
    private static BigInteger Wrap(BigInteger value, TypeSymbol type)
    {
        var modulus = BigInteger.One << type.Bits;
        value = (value % modulus + modulus) % modulus;
        if (!type.Unsigned && value >= (BigInteger.One << (type.Bits - 1))) { value -= modulus; }
        return value;
    }
    private static bool Equal(ConstantValue left, ConstantValue right)
    {
        if (left.Value is ConstantValue optional && right.Value is ConstantValue other) { return Equal(optional, other); }
        if (left.Value is ConstantValue[] values && right.Value is ConstantValue[] peers) { return values.Length == peers.Length && values.Zip(peers).All(pair => Equal(pair.First, pair.Second)); }
        if (left.Value is EnumConstant item && right.Value is EnumConstant peer) { return item.Case == peer.Case && item.Fields.Zip(peer.Fields).All(pair => Equal(pair.First, pair.Second)); }
        if (left.Value is double first && right.Value is double second) { return first == second; }
        return Equals(left.Value, right.Value);
    }
    private static int Compare(ConstantValue left, ConstantValue right)
    {
        if (left.Value is BigInteger integer) { return integer.CompareTo((BigInteger)right.Value!); }
        if (left.Value is double floating) { return floating.CompareTo((double)right.Value!); }
        if (left.Value is string text)
        {
            var first = text.EnumerateRunes().Select(rune => rune.Value).ToArray();
            var second = ((string)right.Value!).EnumerateRunes().Select(rune => rune.Value).ToArray();
            for (var index = 0; index < Math.Min(first.Length, second.Length); index++)
            { if (first[index] != second[index]) { return first[index].CompareTo(second[index]); } }
            return first.Length.CompareTo(second.Length);
        }
        return ((EnumConstant)left.Value!).Case.Tag.CompareTo(((EnumConstant)right.Value!).Case.Tag);
    }
    public static string Format(ConstantValue value, bool nested = false)
    {
        if (value.Value is null) { return "null"; }
        if (value.Value is ConstantValue optional) { return Format(optional, nested); }
        if (value.Value is string text) { return nested ? Quote(text) : text; }
        if (value.Value is bool boolean) { return boolean ? "true" : "false"; }
        if (value.Type == Types.Char) { return new Rune((int)(BigInteger)value.Value).ToString(); }
        if (value.Value is BigInteger integer) { return integer.ToString(CultureInfo.InvariantCulture); }
        if (value.Value is double floating) { return FloatText(floating, value.Type.Bits); }
        if (value.Value is EnumConstant item) { return item.Case.Name + (item.Fields.Count == 0 ? "" : "(" + string.Join(", ", item.Fields.Select((field, index) => item.Case.Fields[index].Name + ": " + Format(field, true))) + ")"); }
        var values = (ConstantValue[])value.Value;
        return value.Type.Kind switch
        {
            TypeKind.List or TypeKind.Array => "[" + string.Join(", ", values.Select(item => Format(item, true))) + "]",
            TypeKind.Set => "[" + string.Join(", ", values.Select(item => Format(item, true)).Distinct()) + "]",
            TypeKind.Map when values.Length == 0 => "[:]",
            TypeKind.Map => "[" + string.Join(", ", values.Chunk(2).GroupBy(pair => Format(pair[0], true)).Select(group => group.Key + ": " + Format(group.Last()[1], true))) + "]",
            TypeKind.Tuple => "(" + string.Join(", ", values.Select(item => Format(item, true))) + ")",
            TypeKind.Struct => value.Type.Declaration!.Name + "(" + string.Join(", ", values.Select((item, index) => value.Type.Fields[index].Name + ": " + Format(item, true))) + ")",
            _ => throw new InvalidOperationException("constant can't be printed")
        };
    }
    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal).Replace("\0", "\\0", StringComparison.Ordinal) + "\"";
    public static string FloatText(double value, int bits)
    {
        if (double.IsNaN(value)) { return "NaN"; }
        if (double.IsPositiveInfinity(value)) { return "Infinity"; }
        if (double.IsNegativeInfinity(value)) { return "-Infinity"; }
        var text = bits == 32 ? ((float)value).ToString("R", CultureInfo.InvariantCulture) : value.ToString("R", CultureInfo.InvariantCulture);
        var separator = text.IndexOfAny(['E', 'e']);
        if (separator >= 0)
        {
            var exponent = int.Parse(text[(separator + 1)..], CultureInfo.InvariantCulture);
            var coefficient = text[..separator];
            if (Math.Abs(value) >= 1e-6 && Math.Abs(value) < 1e21)
            {
                var sign = coefficient.StartsWith('-') ? "-" : "";
                coefficient = coefficient.TrimStart('-');
                var point = coefficient.IndexOf('.');
                if (point < 0) { point = coefficient.Length; }
                var digits = coefficient.Replace(".", "", StringComparison.Ordinal);
                var shifted = point + exponent;
                text = sign + (shifted <= 0 ? "0." + new string('0', -shifted) + digits : shifted >= digits.Length ? digits + new string('0', shifted - digits.Length) : digits.Insert(shifted, "."));
            }
            else { text = coefficient + "e" + (exponent >= 0 ? "+" : "-") + Math.Abs(exponent).ToString(CultureInfo.InvariantCulture); }
        }
        if (!text.Contains('.') && !text.Contains('e')) { text += ".0"; }
        return text;
    }
}
