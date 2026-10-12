namespace Chimera.Compiler;

public sealed partial class Binder
{
    private readonly List<(BoundTry Statement, SourceText Source)> tries = [];

    private BoundTry BindTry(TryStatement syntax)
    {
        var before = new HashSet<(VariableSymbol Root, string Path)>(narrowed);
        var body = BindBlock(syntax.Body);
        var catches = new List<BoundCatch>();
        var seen = new HashSet<TypeSymbol>();
        foreach (var handler in syntax.Catches)
        {
            var type = handler.Type is null ? Types.Error : ResolveErrorType(handler.Type);
            if (seen.Contains(Types.Error) || !seen.Add(type))
            { throw Error(handler.Span, "this catch clause can never run", "remove it, or move it before the catch-all clause", "CHI0012"); }
            narrowed = new(before);
            var variable = handler.Name is null ? null : new VariableSymbol(handler.Name, type, false, handler.Span) { Owner = function, Module = module };
            catches.Add(new(variable, type, BindBlock(handler.Body, variable is null ? [] : [variable]), handler.Span));
        }
        narrowed = new(before);
        var finallyBlock = syntax.Finally is null ? null : BindBlock(syntax.Finally);
        narrowed.RemoveWhere(place => place.Root.Mutable);
        var result = new BoundTry(body, catches, finallyBlock, syntax.Span);
        tries.Add((result, module.Syntax.Source));
        return result;
    }

    private void InferErrors()
    {
        bool changed;
        do
        {
            changed = false;
            foreach (var callable in Functions)
            {
                var errors = new HashSet<TypeSymbol>();
                var parameters = new HashSet<VariableSymbol>();
                CollectErrors(callable.Body!, errors, parameters);
                foreach (var value in callable.Defaults) { if (value is not null) { CollectErrors(value, errors, parameters); } }
                foreach (var type in errors) { changed |= callable.Errors.Add(type); }
                foreach (var parameter in parameters) { changed |= callable.ErrorParameters.Add(parameter); }
            }
        } while (changed);
        foreach (var callable in Functions)
        {
            if (callable.Contract is not null && !callable.Contract.Contains(Types.Error) &&
                callable.Errors.Any(type => !callable.Contract.Contains(type)))
            {
                module = callable.Module;
                throw Error(callable.Span, $"function \u0060{callable.Name}\u0060 can throw an error outside its contract",
                    "add the error type to the \u0060or\u0060 contract, or catch it", "CHI0013");
            }
        }
        foreach (var (guarded, source) in tries)
        {
            var remaining = new HashSet<TypeSymbol>();
            CollectErrors(guarded.Body, remaining, []);
            foreach (var handler in guarded.Catches)
            {
                if (handler.Type != Types.Error && !remaining.Contains(handler.Type) && !remaining.Contains(Types.Error))
                {
                    throw new CompilationException(new("CHI0011", handler.Span,
                        $"nothing in this \u0060try\u0060 block can throw \u0060{Display(handler.Type)}\u0060",
                        "remove this \u0060catch\u0060; the code in the \u0060try\u0060 block can't fail"), source);
                }
                if (handler.Type == Types.Error) { remaining.Clear(); } else { remaining.Remove(handler.Type); }
            }
        }
        foreach (var conversion in functionConversions)
        {
            var errors = FunctionErrors(conversion.Value);
            if (errors.Count != 0 && (!conversion.Written || !conversion.Expected.Errors.Contains(Types.Error) &&
                errors.Any(type => !conversion.Expected.Errors.Contains(type))))
            {
                throw new CompilationException(new("CHI0026", conversion.Span,
                    "a stored function value must declare the errors it can produce",
                    "write a function type with \u0060or ErrorType\u0060"), conversion.Source);
            }
        }
    }

    private static HashSet<TypeSymbol> FunctionErrors(BoundExpression expression) => expression switch
    {
        BoundFunction callable => (callable.Function.Contract ?? callable.Function.Errors.ToArray()).ToHashSet(),
        BoundConversion conversion => FunctionErrors(conversion.Value),
        _ => expression.Type.Errors.ToHashSet()
    };
    private static VariableSymbol ParameterOrigin(VariableSymbol variable)
    {
        while (variable.Captured)
        {
            variable = variable.Owner!.Captures.Single(capture => capture.Copy == variable).Original;
        }
        return variable;
    }
    private void CollectErrors(BoundStatement statement, HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        switch (statement)
        {
            case BoundBlock block: foreach (var child in block.Statements) { CollectErrors(child, errors, parameters); } break;
            case BoundVariableStatement variable: CollectErrors(variable.Initializer, errors, parameters); break;
            case BoundDestructure destructure: CollectErrors(destructure.Initializer, errors, parameters); break;
            case BoundExpressionStatement expression: CollectErrors(expression.Expression, errors, parameters); break;
            case BoundAssignment assignment: CollectErrors(assignment.Place, errors, parameters); CollectErrors(assignment.Value, errors, parameters); break;
            case BoundReturn returned when returned.Value is not null: CollectErrors(returned.Value, errors, parameters); break;
            case BoundIf conditional: CollectErrors(conditional.Condition, errors, parameters); CollectErrors(conditional.Then, errors, parameters); if (conditional.Else is not null) { CollectErrors(conditional.Else, errors, parameters); } break;
            case BoundWhile loop: CollectErrors(loop.Condition, errors, parameters); CollectErrors(loop.Body, errors, parameters); break;
            case BoundFor loop: CollectErrors(loop.Collection, errors, parameters); CollectErrors(loop.Body, errors, parameters); break;
            case BoundSwitchStatement switched: CollectErrors(switched.Subject, errors, parameters); CollectArmErrors(switched.Arms, errors, parameters); break;
            case BoundTry guarded:
            {
                var inner = new HashSet<TypeSymbol>();
                CollectErrors(guarded.Body, inner, parameters);
                foreach (var handler in guarded.Catches)
                {
                    if (handler.Type == Types.Error) { inner.Clear(); } else { inner.Remove(handler.Type); }
                    CollectErrors(handler.Body, errors, parameters);
                }
                errors.UnionWith(inner);
                if (guarded.Finally is not null) { CollectErrors(guarded.Finally, errors, parameters); }
                break;
            }
        }
    }
    private void CollectErrors(BoundExpression expression, HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        switch (expression)
        {
            case BoundThrow thrown: errors.Add(thrown.Value.Type); CollectErrors(thrown.Value, errors, parameters); break;
            case BoundCall call:
            {
                CollectErrors(call.Callee, errors, parameters);
                foreach (var argument in call.Arguments) { if (argument is not null) { CollectErrors(argument, errors, parameters); } }
                if (call.Direct is { } direct)
                {
                    errors.UnionWith(direct.Contract ?? direct.Errors.ToArray());
                    foreach (var effect in direct.ErrorParameters)
                    {
                        var index = direct.Parameters.IndexOf(effect);
                        if (index < 0) { parameters.Add(effect); }
                        else if (call.Arguments[index] is { } argument) { CollectCallbackErrors(argument, errors, parameters); }
                    }
                }
                else
                {
                    errors.UnionWith(call.Callee.Type.Errors);
                    if (call.Callee is BoundVariable variable && ParameterOrigin(variable.Variable) is { Parameter: true } parameter)
                    { parameters.Add(parameter); }
                }
                break;
            }
            case BoundBuiltin builtin:
                if (builtin.Receiver is not null) { CollectErrors(builtin.Receiver, errors, parameters); }
                foreach (var argument in builtin.Arguments) { CollectErrors(argument, errors, parameters); }
                if (builtin.Name.StartsWith("list.", StringComparison.Ordinal))
                { foreach (var callback in builtin.Arguments.Where(argument => argument.Type.Kind == TypeKind.Function)) { CollectCallbackErrors(callback, errors, parameters); } }
                break;
            case BoundConversion conversion: CollectErrors(conversion.Value, errors, parameters); break;
            case BoundUnary unary: CollectErrors(unary.Operand, errors, parameters); break;
            case BoundBinary binary: CollectErrors(binary.Left, errors, parameters); CollectErrors(binary.Right, errors, parameters); break;
            case BoundConditional conditional: CollectErrors(conditional.Condition, errors, parameters); CollectErrors(conditional.Then, errors, parameters); CollectErrors(conditional.Else, errors, parameters); break;
            case BoundField field: CollectErrors(field.Receiver, errors, parameters); break;
            case BoundIndex index: CollectErrors(index.Receiver, errors, parameters); CollectErrors(index.Index, errors, parameters); break;
            case BoundUnwrap unwrap: CollectErrors(unwrap.Value, errors, parameters); break;
            case BoundOptionalAccess access: CollectErrors(access.Receiver, errors, parameters); CollectErrors(access.Access, errors, parameters); break;
            case BoundInterpolation interpolation: foreach (var part in interpolation.Parts) { CollectErrors(part, errors, parameters); } break;
            case BoundAggregate aggregate: foreach (var value in aggregate.Values) { CollectErrors(value, errors, parameters); } break;
            case BoundEnum enumeration: foreach (var value in enumeration.Values) { CollectErrors(value, errors, parameters); } break;
            case BoundSwitch switched: CollectErrors(switched.Subject, errors, parameters); CollectArmErrors(switched.Arms, errors, parameters); break;
        }
    }
    private void CollectCallbackErrors(BoundExpression value, HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        errors.UnionWith(FunctionErrors(value));
        if (value is BoundFunction callable) { parameters.UnionWith(callable.Function.ErrorParameters); }
        if (value is BoundVariable variable && ParameterOrigin(variable.Variable) is { Parameter: true } parameter) { parameters.Add(parameter); }
    }
    private void CollectArmErrors(IReadOnlyList<BoundArm> arms, HashSet<TypeSymbol> errors, HashSet<VariableSymbol> parameters)
    {
        foreach (var arm in arms)
        {
            if (arm.Guard is not null) { CollectErrors(arm.Guard, errors, parameters); }
            if (arm.Value is not null) { CollectErrors(arm.Value, errors, parameters); }
            if (arm.Body is not null) { CollectErrors(arm.Body, errors, parameters); }
        }
    }
}
