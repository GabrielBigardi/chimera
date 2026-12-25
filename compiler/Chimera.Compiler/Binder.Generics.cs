namespace Chimera.Compiler;

// The function or the field behind an interface's member. Values that are compared without a function of their
// own, such as numbers, have neither for `compareTo` (13.6).
public sealed record VTableEntry(FunctionSymbol? Method, FieldSymbol? Field);
public sealed record VTable(TypeSymbol Type, TypeSymbol Interface, IReadOnlyList<VTableEntry> Entries);

// Generic code is checked once against its constraints, then specialized for each combination of
// type arguments it is used with (15.3, 15.4). Calls through constraints become direct calls.
public sealed partial class Binder
{
    private readonly Dictionary<string, FunctionSymbol> specializations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VTable> vtables = new(StringComparer.Ordinal);
    private readonly List<FunctionSymbol> removedGeneric = [];
    internal IReadOnlyList<FunctionSymbol> RemovedGeneric => removedGeneric;
    internal IReadOnlyDictionary<string, VTable> VTables => vtables;
    internal TypeSymbol? JsonErrorType => Modules.FirstOrDefault(item => item.Syntax.Key == "std.json")?.Members.GetValueOrDefault("JsonError") is TypeNameSymbol error ? error.Type : null;
    private TypeSymbol? OutcomeType => Modules.FirstOrDefault(item => item.Syntax.Key == "std.prelude")?.Members.GetValueOrDefault("Outcome") is TypeNameSymbol outcome ? outcome.Type : null;

    private void Monomorphize()
    {
        var roots = Functions.Where(callable => !callable.Generic && !callable.Abstract && callable.Body is not null).ToArray();
        var generic = Functions.Where(callable => callable.Generic || callable.Abstract || callable.Body is null && callable.ExternName is null && callable.Intrinsic is null).ToHashSet();
        removedGeneric.AddRange(generic);
        Functions.RemoveAll(generic.Contains);
        foreach (var callable in roots)
        {
            var specializer = new Specializer(this, new(ReferenceEqualityComparer.Instance));
            callable.Body = (BoundBlock)specializer.Statement(callable.Body!);
            for (var index = 0; index < callable.Defaults.Count; index++)
            { if (callable.Defaults[index] is { } value) { callable.Defaults[index] = specializer.Expression(value); } }
        }
        CheckTasksInCopies();
        CheckSent();
    }

    // A concrete copy of a generic function for these type arguments, created once.
    public FunctionSymbol Specialize(FunctionSymbol definition, IReadOnlyList<TypeSymbol> arguments)
    {
        var parameters = AllTypeParameters(definition);
        if (parameters.Count == 0) { return definition; }
        var key = definition.LinkName + "#" + string.Join(",", arguments.Select(TypeIdentity));
        if (specializations.TryGetValue(key, out var existing)) { return existing; }
        // A function that calls itself with ever larger types would need infinitely many copies.
        if (specializations.Count > 5000 || arguments.Sum(Parts) > 200) { throw new CompilationException(new("CHI0099", definition.Span, "generic instantiation doesn't terminate", "avoid generic recursion that creates ever larger types"), definition.Module.Syntax.Source); }
        var map = Substitution(parameters, arguments);
        var owner = definition.OwnerType is null ? null : Substitute(definition.OwnerType, map);
        var display = string.Join(",", arguments.Select(Display));
        var instance = new FunctionSymbol(definition.Name, definition.Module)
        {
            Declaration = definition.Declaration, Test = definition.Test, Lambda = definition.Lambda, Extension = definition.Extension, Kind = definition.Kind,
            Static = definition.Static, Mutating = definition.Mutating, Private = definition.Private, Definition = definition, TypeArguments = arguments,
            LinkName = definition.LinkName + "<" + display + ">", OwnerType = owner
        };
        specializations.Add(key, instance);
        var specializer = new Specializer(this, map);
        specializer.CloneSignature(definition, instance);
        Functions.Add(instance);
        unspecialized.Enqueue(() =>
        {
            specializer.CloneDefaults(definition, instance);
            specializer.CloneNested(definition, instance);
            if (definition.Body is not null) { instance.Body = (BoundBlock)specializer.Statement(definition.Body); }
        });
        FinishSpecializing();
        return instance;
    }

    // The copies whose bodies are still to be made. Making one can need others, which wait here instead of
    // being made within it, so that a long chain of them doesn't use up the stack.
    private readonly Queue<Action> unspecialized = new();
    private bool specializing;
    private void FinishSpecializing()
    {
        if (specializing) { return; }
        specializing = true;
        while (unspecialized.TryDequeue(out var finish)) { finish(); }
        specializing = false;
    }

    // The function that implements `name` for a concrete type, specialized when the type is generic.
    public FunctionSymbol? MemberFor(TypeSymbol type, string name)
    {
        var root = type.Definition ?? type;
        FunctionSymbol? found = null;
        if (root.Methods.TryGetValue(name, out var method)) { found = method; }
        else
        {
            foreach (var extension in Modules.SelectMany(item => item.Extensions))
            {
                if (extension.Target is not null && Types.Same(extension.Target, root) && extension.Methods.TryGetValue(name, out var extended)) { found = extended; break; }
            }
        }
        if (found is null || found.Abstract) { return null; }
        if (found.OwnerType?.Kind == TypeKind.Interface && type.Kind != TypeKind.Interface) { return found.Generic ? null : found; }
        if (!found.Generic) { return found; }
        if (found.TypeParameters.Count > 0) { return null; }
        return Specialize(found, type.Arguments);
    }

    // The member `compareTo` that decides how a type's values are ordered, everywhere that they're compared (13.6):
    // one declared for the type itself, not by default, that takes another of its values and returns `int`. Without
    // one, enums are ordered by their cases. Numbers, characters and strings always have their built-in order.
    public FunctionSymbol? OrderMember(TypeSymbol type)
    {
        if (type.Kind is not (TypeKind.Struct or TypeKind.Enum or TypeKind.Class) ||
            FindImplementation(type, "compareTo", null) is not { Kind: FunctionKind.Method, Static: false, Mutating: false, TypeParameters.Count: 0, Parameters: [_, { Mutable: false } other] } member)
        { return null; }
        return Types.Same(Substitute(other.Type, Substitution(AllTypeParameters(member), type.Arguments)), type) && member.ReturnType == Types.Int ? member : null;
    }
    // The same as a function to call, specialized when the type is generic.
    public FunctionSymbol? OrderOf(TypeSymbol type) =>
        OrderMember(type) is { } member ? member.Generic ? Specialize(member, type.Arguments) : member : null;

    // The function that a type has for a member of an interface with these type arguments.
    private FunctionSymbol? Implementation(TypeSymbol type, FunctionSymbol requirement, IReadOnlyList<TypeSymbol> arguments) =>
        requirement.OwnerType == comparable && Types.Same(arguments[0], type) ? OrderOf(type) : MemberFor(type, requirement.Name);

    // Function table for a concrete type stored as an interface value (13.4).
    public VTable VTableFor(TypeSymbol type, TypeSymbol contract)
    {
        var key = TypeIdentity(type) + "|" + TypeIdentity(contract);
        if (vtables.TryGetValue(key, out var existing)) { return existing; }
        var definition = contract.Definition ?? contract;
        var entries = new List<VTableEntry>();
        foreach (var requirement in definition.Methods.Values)
        {
            var implementation = Implementation(type, requirement, contract.Arguments);
            if (implementation is null)
            {
                var field = type.Fields.FirstOrDefault(field => field.Name == requirement.Name);
                if (field is null && !requirement.Abstract) { implementation = requirement; }
                entries.Add(new(implementation, field));
                continue;
            }
            entries.Add(new(implementation, null));
        }
        var table = new VTable(type, contract, entries);
        vtables.Add(key, table);
        return table;
    }

    // The type that an interface member's parameter has for a value stored as `contract`.
    public TypeSymbol ParameterType(VariableSymbol parameter, TypeSymbol contract) =>
        contract.Definition is { } definition ? Substitute(parameter.Type, Substitution(definition.TypeParameters, contract.Arguments)) : parameter.Type;

    private sealed class Specializer(Binder binder, Dictionary<TypeSymbol, TypeSymbol> map)
    {
        private readonly Dictionary<VariableSymbol, VariableSymbol> variables = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<FunctionSymbol, FunctionSymbol> functions = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<BoundExpression, BoundExpression> rewritten = new(ReferenceEqualityComparer.Instance);
        private bool Identity => map.Count == 0;

        private TypeSymbol T(TypeSymbol type) => Identity ? type : binder.Substitute(type, map);
        private VariableSymbol V(VariableSymbol variable)
        {
            if (Identity || variable.Global) { return variable; }
            if (variables.TryGetValue(variable, out var copy)) { return copy; }
            copy = new VariableSymbol(variable.Name, T(variable.Type), variable.Mutable, variable.Span)
            {
                Parameter = variable.Parameter, Captured = variable.Captured, IsThis = variable.IsThis, Module = variable.Module,
                Owner = variable.Owner is { } owner && functions.TryGetValue(owner, out var clone) ? clone : variable.Owner, Declaration = variable.Declaration, Used = true
            };
            variables.Add(variable, copy);
            return copy;
        }
        public void CloneSignature(FunctionSymbol definition, FunctionSymbol instance)
        {
            functions[definition] = instance;
            foreach (var parameter in definition.Parameters) { instance.Parameters.Add(V(parameter)); }
            if (definition.This is not null) { instance.This = V(definition.This); }
            instance.ReturnType = T(definition.ReturnType);
            instance.Contract = definition.Contract?.Select(T).ToArray();
            foreach (var error in definition.Errors) { instance.Errors.Add(T(error)); }
            foreach (var parameter in definition.ErrorParameters) { instance.ErrorParameters.Add(V(parameter)); }
            instance.Spawns = definition.Spawns;
        }
        public void CloneDefaults(FunctionSymbol definition, FunctionSymbol instance)
        { foreach (var value in definition.Defaults) { instance.Defaults.Add(value is null ? null : Expression(value)); } }
        // Lambdas and local functions inside a generic function are specialized with it.
        public void CloneNested(FunctionSymbol definition, FunctionSymbol instance)
        {
            var nested = binder.Functions.Concat(binder.removedGeneric).Where(callable => callable.Parent == definition).ToArray();
            foreach (var child in nested)
            {
                var clone = new FunctionSymbol(child.Name, child.Module)
                {
                    Parent = instance, Declaration = child.Declaration, Lambda = child.Lambda, Kind = child.Kind,
                    LinkName = child.LinkName + "<" + string.Join(",", instance.TypeArguments.Select(Display)) + ">"
                };
                functions[child] = clone;
                if (child.LocalVariable is not null) { clone.LocalVariable = V(child.LocalVariable); }
            }
            foreach (var child in nested)
            {
                var clone = functions[child];
                foreach (var (original, copy) in child.Captures) { clone.Captures.Add((V(original), V(copy))); }
                CloneSignature(child, clone);
                CloneDefaults(child, clone);
                binder.Functions.Add(clone);
                CloneNested(child, clone);
                clone.Body = (BoundBlock)Statement(child.Body!);
            }
        }
        private FunctionSymbol F(FunctionSymbol callable, IReadOnlyList<TypeSymbol> typeArguments)
        {
            // A copy calls itself only for the same type arguments; for others it needs another copy.
            if (functions.TryGetValue(callable, out var clone) && (typeArguments.Count == 0 || clone.Definition is null)) { return clone; }
            if (!callable.Generic || typeArguments.Count == 0) { return callable; }
            var arguments = typeArguments.Select(T).ToArray();
            if (arguments.Any(ContainsParameter)) { return callable; }
            return binder.Specialize(callable, arguments);
        }
        private static bool ContainsParameter(TypeSymbol type) =>
            type.Kind == TypeKind.TypeParameter || type.Element is { } element && ContainsParameter(element) || type.Result is { } result && ContainsParameter(result) ||
            type.Elements.Any(ContainsParameter) || type.Arguments.Any(ContainsParameter);

        public BoundExpression Expression(BoundExpression expression)
        {
            if (rewritten.TryGetValue(expression, out var done)) { return done; }
            var result = ExpressionCore(expression);
            rewritten[expression] = result;
            return result;
        }
        private BoundExpression? Optional(BoundExpression? expression) => expression is null ? null : Expression(expression);
        private ConstantValue Constant(ConstantValue constant) => Identity ? constant :
            new(T(constant.Type), constant.Value is ConstantValue inner ? Constant(inner) : constant.Value);
        private FieldSymbol Field(BoundExpression receiver, FieldSymbol field)
        {
            if (Identity) { return field; }
            if (receiver.Type.Kind == TypeKind.Tuple) { return new(field.Name, receiver.Type.Elements[field.Index], null, field.Index); }
            return receiver.Type.Fields[field.Index];
        }
        private EnumCaseSymbol Case(TypeSymbol type, EnumCaseSymbol item) => Identity ? item : type.Cases[item.Tag];
        private BoundExpression ExpressionCore(BoundExpression expression)
        {
            switch (expression)
            {
                case BoundConstant constant: return Identity ? constant : new BoundConstant(Constant(constant.Constant), constant.Span);
                case BoundVariable variable: return Identity ? variable : new BoundVariable(V(variable.Variable), variable.Span);
                case BoundFunction callable:
                {
                    var target = F(callable.Function, callable.TypeArguments);
                    return ReferenceEquals(target, callable.Function) && Identity ? callable : new BoundFunction(target, callable.Span);
                }
                case BoundConversion conversion:
                {
                    var value = Expression(conversion.Value);
                    var target = T(conversion.Target);
                    if (Types.Same(value.Type, target)) { return value; }
                    if (target.Kind == TypeKind.Interface && value.Type.Kind != TypeKind.Interface) { binder.VTableFor(value.Type, target); }
                    return new BoundConversion(value, target, conversion.Checked, conversion.Span);
                }
                case BoundUnary unary: return new BoundUnary(unary.Operator, Expression(unary.Operand), T(unary.Type), unary.Span);
                case BoundBinary binary: return new BoundBinary(Expression(binary.Left), binary.Operator, Expression(binary.Right), T(binary.Type), binary.Span);
                case BoundConditional conditional:
                    return new BoundConditional(Expression(conditional.Condition), Expression(conditional.Then), Expression(conditional.Else), T(conditional.Type), conditional.Span);
                case BoundField field:
                {
                    var receiver = Expression(field.Receiver);
                    return new BoundField(receiver, Field(receiver, field.Field), field.Span);
                }
                case BoundIndex index: return new BoundIndex(Expression(index.Receiver), Expression(index.Index), index.Span);
                case BoundMapEntry entry: return new BoundMapEntry(Expression(entry.Receiver), Expression(entry.Key), entry.Span);
                case BoundUnwrap unwrap: return new BoundUnwrap(Expression(unwrap.Value), unwrap.Span);
                case BoundOptionalAccess access:
                {
                    var receiver = Expression(access.Receiver);
                    return new BoundOptionalAccess(receiver, Expression(access.Access), T(access.Type), access.Span);
                }
                case BoundCall call: return Call(call);
                case BoundBuiltin builtin:
                {
                    var receiver = Optional(builtin.Receiver);
                    var arguments = builtin.Arguments.Select(Expression).ToArray();
                    var typeArgument = builtin.TypeArgument is null ? null : T(builtin.TypeArgument);
                    if (builtin.Name == "capture")
                    {
                        var outcome = T(builtin.Type);
                        return new BoundBuiltin(builtin.Name, receiver, arguments, outcome, builtin.Span) { EvaluationOrder = builtin.EvaluationOrder, TypeArgument = typeArgument };
                    }
                    return new BoundBuiltin(builtin.Name, receiver, arguments, T(builtin.Type), builtin.Span) { EvaluationOrder = builtin.EvaluationOrder, TypeArgument = typeArgument, Intrinsic = builtin.Intrinsic };
                }
                case BoundInterpolation interpolation: return new BoundInterpolation(interpolation.Parts.Select(Expression).ToArray(), interpolation.Span);
                case BoundAggregate aggregate: return new BoundAggregate(aggregate.Values.Select(Expression).ToArray(), T(aggregate.Type), aggregate.Span) { EvaluationOrder = aggregate.EvaluationOrder };
                case BoundEnum enumeration:
                {
                    var type = T(enumeration.Type);
                    return new BoundEnum(Case(type, enumeration.Case), enumeration.Values.Select(Expression).ToArray(), enumeration.Span) { EvaluationOrder = enumeration.EvaluationOrder };
                }
                case BoundThrow thrown: return new BoundThrow(Expression(thrown.Value), thrown.Span);
                case BoundSwitch switched:
                    return new BoundSwitch(Expression(switched.Subject), switched.Arms.Select(Arm).ToArray(), T(switched.Type), switched.Span);
                case BoundDefault value: return new BoundDefault(T(value.Type), value.Span);
                case BoundNew created:
                {
                    var type = T(created.Type);
                    EnsureDestructor(type);
                    return new BoundNew(type, created.Values.Select(Expression).ToArray(), created.Span) { EvaluationOrder = created.EvaluationOrder };
                }
                case BoundIs test: return new BoundIs(Expression(test.Value), Pattern(test.Pattern), test.Span);
                case BoundWith with:
                {
                    var value = Expression(with.Value);
                    return new BoundWith(value, with.Changes.Select(change => (Identity ? change.Field : value.Type.Fields[change.Field.Index], Expression(change.Value))).ToArray(), with.Span);
                }
                case BoundSpawn spawned: return new BoundSpawn(Expression(spawned.Call), T(spawned.Type), spawned.Span);
                case BoundAwait awaited: return new BoundAwait(Expression(awaited.Task), awaited.Span);
                default: throw new InvalidOperationException("unsupported expression in specialization: " + expression.GetType().Name);
            }
        }
        private void EnsureDestructor(TypeSymbol type)
        {
            if (type.Kind != TypeKind.Class || type.Definition?.Destructor is not { } destructor || type.Destructor is not null) { return; }
            type.Destructor = binder.Specialize(destructor, type.Arguments);
        }
        private BoundExpression Call(BoundCall call)
        {
            var arguments = call.Arguments.Select(Optional).ToArray();
            var direct = call.Direct;
            if (call.Dispatch && direct is not null && arguments[0] is { } receiver && receiver.Type.Kind is not (TypeKind.Interface or TypeKind.TypeParameter))
            {
                // A constraint call on a concrete type calls that type's implementation directly.
                var implementation = binder.Implementation(receiver.Type, direct, call.TypeArguments.Select(T).ToArray());
                if (implementation is null)
                {
                    var field = receiver.Type.Fields.FirstOrDefault(field => field.Name == direct.Name);
                    if (field is not null) { return new BoundField(receiver, field, call.Span); }
                    if (direct.Name == "compareTo" && direct.OwnerType == binder.comparable)
                    { return new BoundBuiltin("compare", receiver, [arguments[1]!], Types.Int, call.Span); }
                    implementation = direct;
                }
                if (implementation.OwnerType?.Kind == TypeKind.Interface)
                {
                    var contract = implementation.OwnerType;
                    binder.VTableFor(receiver.Type, contract);
                    arguments[0] = new BoundConversion(receiver, contract, false, receiver.Span);
                    return new BoundCall(new BoundFunction(implementation, call.Callee.Span), implementation, arguments, call.EvaluationOrder, call.Span, T(call.Type));
                }
                return new BoundCall(new BoundFunction(implementation, call.Callee.Span), implementation, arguments, call.EvaluationOrder, call.Span, T(call.Type));
            }
            if (direct is not null && !call.Dispatch)
            {
                var target = F(direct, call.TypeArguments);
                var callee = call.Callee is BoundFunction ? new BoundFunction(target, call.Callee.Span) : Expression(call.Callee);
                return new BoundCall(callee, target, arguments, call.EvaluationOrder, call.Span, T(call.Type)) { Dispatch = false };
            }
            // An interface value's table has the function to call, so the interface's own member, which has no code, isn't copied.
            var called = call.Dispatch ? new BoundFunction(direct!, call.Callee.Span) : Expression(call.Callee);
            return new BoundCall(called, direct, arguments, call.EvaluationOrder, call.Span, T(call.Type)) { Dispatch = call.Dispatch };
        }
        private BoundArm Arm(BoundArm arm) =>
            new(arm.Patterns.Select(Pattern).ToArray(), Optional(arm.Guard), Optional(arm.Value), arm.Body is null ? null : Statement(arm.Body), arm.Variables.Select(V).ToArray(), arm.Span);
        private BoundPattern Pattern(BoundPattern pattern) => pattern switch
        {
            BoundBindingPattern binding => new BoundBindingPattern(binding.Variable is null ? null : V(binding.Variable), T(binding.SubjectType), binding.Span),
            BoundLiteralPattern literal => new BoundLiteralPattern(Constant(literal.Value), literal.Span),
            BoundRangePattern range => new BoundRangePattern(Constant(range.Start), Constant(range.End), range.Inclusive, range.Span),
            BoundCasePattern item => new BoundCasePattern(Case(T(item.Type), item.Case), item.Fields.Select(Pattern).ToArray(), item.Span),
            BoundTuplePattern tuple => new BoundTuplePattern(tuple.Elements.Select(Pattern).ToArray(), T(tuple.Type), tuple.Span),
            _ => throw new InvalidOperationException("unsupported pattern in specialization")
        };
        public BoundStatement Statement(BoundStatement statement)
        {
            switch (statement)
            {
                case BoundBlock block: return new BoundBlock(block.Statements.Select(Statement).ToArray(), block.Locals.Select(V).ToArray(), block.Span);
                case BoundVariableStatement variable: return new BoundVariableStatement(V(variable.Variable), Expression(variable.Initializer), variable.Span);
                case BoundDestructure destructure: return new BoundDestructure(destructure.Variables.Select(item => item is null ? null : V(item)).ToArray(), Expression(destructure.Initializer), destructure.Span);
                case BoundFunctionStatement local: return new BoundFunctionStatement(V(local.Variable), functions.GetValueOrDefault(local.Function) ?? local.Function, local.Span);
                case BoundExpressionStatement expression: return new BoundExpressionStatement(Expression(expression.Expression), expression.Span);
                case BoundAssignment assignment: return new BoundAssignment(Expression(assignment.Place), assignment.Operator, Expression(assignment.Value), assignment.Span);
                case BoundReturn returned: return new BoundReturn(Optional(returned.Value), returned.Span);
                case BoundIf conditional: return new BoundIf(Expression(conditional.Condition), (BoundBlock)Statement(conditional.Then), conditional.Else is null ? null : Statement(conditional.Else), conditional.Span);
                case BoundWhile loop: return new BoundWhile(Expression(loop.Condition), (BoundBlock)Statement(loop.Body), loop.IsDoWhile, loop.Label, loop.Span);
                case BoundFor loop:
                    return new BoundFor(V(loop.Variable), loop.Index is null ? null : V(loop.Index), Expression(loop.Collection), (BoundBlock)Statement(loop.Body), loop.Label, loop.Span)
                    { Destructure = loop.Destructure?.Select(item => item is null ? null : V(item)).ToArray() };
                case BoundJump jump: return jump;
                case BoundTry guarded:
                    return new BoundTry((BoundBlock)Statement(guarded.Body),
                        guarded.Catches.Select(handler => new BoundCatch(handler.Variable is null ? null : V(handler.Variable), T(handler.Type), (BoundBlock)Statement(handler.Body), handler.Span)).ToArray(),
                        guarded.Finally is null ? null : (BoundBlock)Statement(guarded.Finally), guarded.Span);
                case BoundSwitchStatement switched: return new BoundSwitchStatement(Expression(switched.Subject), switched.Arms.Select(Arm).ToArray(), switched.Span);
                case BoundLock locked: return new BoundLock((BoundBlock)Statement(locked.Body), locked.Span);
                default: throw new InvalidOperationException("unsupported statement in specialization");
            }
        }
    }
}
