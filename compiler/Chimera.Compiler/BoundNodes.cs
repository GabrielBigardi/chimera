namespace Chimera.Compiler;

public sealed record ConstantValue(TypeSymbol Type, object? Value);
public sealed record EnumConstant(EnumCaseSymbol Case, IReadOnlyList<ConstantValue> Fields);
public abstract record BoundExpression(TypeSymbol Type, SourceSpan Span);
public sealed record BoundConstant(ConstantValue Constant, SourceSpan Span) : BoundExpression(Constant.Type, Span);
public sealed record BoundVariable(VariableSymbol Variable, SourceSpan Span) : BoundExpression(Variable.Type, Span);
public sealed record BoundFunction(FunctionSymbol Function, SourceSpan Span) : BoundExpression(Function.Type, Span)
{ public IReadOnlyList<TypeSymbol> TypeArguments { get; init; } = []; }
public sealed record BoundConversion(BoundExpression Value, TypeSymbol Target, bool Checked, SourceSpan Span) : BoundExpression(Target, Span);
public sealed record BoundUnary(string Operator, BoundExpression Operand, TypeSymbol ResultType, SourceSpan Span) : BoundExpression(ResultType, Span);
public sealed record BoundBinary(BoundExpression Left, string Operator, BoundExpression Right, TypeSymbol ResultType, SourceSpan Span) : BoundExpression(ResultType, Span);
public sealed record BoundConditional(BoundExpression Condition, BoundExpression Then, BoundExpression Else, TypeSymbol ResultType, SourceSpan Span) : BoundExpression(ResultType, Span);
public sealed record BoundField(BoundExpression Receiver, FieldSymbol Field, SourceSpan Span) : BoundExpression(Field.Type, Span);
public sealed record BoundIndex(BoundExpression Receiver, BoundExpression Index, SourceSpan Span) : BoundExpression(Receiver.Type.Element!, Span);
public sealed record BoundMapEntry(BoundExpression Receiver, BoundExpression Key, SourceSpan Span) : BoundExpression(Receiver.Type.Elements[1], Span);
public sealed record BoundUnwrap(BoundExpression Value, SourceSpan Span) : BoundExpression(Value.Type.Element!, Span);
public sealed record BoundOptionalAccess(BoundExpression Receiver, BoundExpression Access, TypeSymbol ResultType, SourceSpan Span) : BoundExpression(ResultType, Span);
public sealed record BoundCall(BoundExpression Callee, FunctionSymbol? Direct, IReadOnlyList<BoundExpression?> Arguments,
    IReadOnlyList<int> EvaluationOrder, SourceSpan Span, TypeSymbol? ResultType = null) : BoundExpression(ResultType ?? Direct?.ReturnType ?? Callee.Type.Result!, Span)
{
    public IReadOnlyList<TypeSymbol> TypeArguments { get; init; } = [];
    // A call through an interface member chooses the implementation from the receiver's type.
    public bool Dispatch { get; init; }
}
public sealed record BoundBuiltin(string Name, BoundExpression? Receiver, IReadOnlyList<BoundExpression> Arguments,
    TypeSymbol ResultType, SourceSpan Span) : BoundExpression(ResultType, Span)
{
    public IReadOnlyList<int>? EvaluationOrder { get; init; }
    public TypeSymbol? TypeArgument { get; init; }
    public FunctionSymbol? Intrinsic { get; init; }
}
public sealed record BoundInterpolation(IReadOnlyList<BoundExpression> Parts, SourceSpan Span) : BoundExpression(Types.String, Span);
public sealed record BoundAggregate(IReadOnlyList<BoundExpression> Values, TypeSymbol ResultType, SourceSpan Span) : BoundExpression(ResultType, Span)
{ public IReadOnlyList<int>? EvaluationOrder { get; init; } }
public sealed record BoundEnum(EnumCaseSymbol Case, IReadOnlyList<BoundExpression> Values, SourceSpan Span) : BoundExpression(Case.Type, Span)
{ public IReadOnlyList<int>? EvaluationOrder { get; init; } }
public sealed record BoundThrow(BoundExpression Value, SourceSpan Span) : BoundExpression(Types.Never, Span);
public sealed record BoundSwitch(BoundExpression Subject, IReadOnlyList<BoundArm> Arms, TypeSymbol ResultType, SourceSpan Span) : BoundExpression(ResultType, Span);
public sealed record BoundDefault(TypeSymbol DefaultType, SourceSpan Span) : BoundExpression(DefaultType, Span);
public sealed record BoundNew(TypeSymbol ClassType, IReadOnlyList<BoundExpression> Values, SourceSpan Span) : BoundExpression(ClassType, Span)
{ public IReadOnlyList<int>? EvaluationOrder { get; init; } }
public sealed record BoundIs(BoundExpression Value, BoundPattern Pattern, SourceSpan Span) : BoundExpression(Types.Bool, Span);
public sealed record BoundWith(BoundExpression Value, IReadOnlyList<(FieldSymbol Field, BoundExpression Value)> Changes, SourceSpan Span) : BoundExpression(Value.Type, Span);
// `Call` is a BoundCall, except in copies of generic functions, where a constraint's member can be built in: `compareTo` of an `int` is.
public sealed record BoundSpawn(BoundExpression Call, TypeSymbol TaskType, SourceSpan Span) : BoundExpression(TaskType, Span);
public sealed record BoundAwait(BoundExpression Task, SourceSpan Span) : BoundExpression(Task.Type.Element!, Span);

public abstract record BoundStatement(SourceSpan Span);
public sealed record BoundBlock(IReadOnlyList<BoundStatement> Statements, IReadOnlyList<VariableSymbol> Locals, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundVariableStatement(VariableSymbol Variable, BoundExpression Initializer, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundDestructure(IReadOnlyList<VariableSymbol?> Variables, BoundExpression Initializer, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundFunctionStatement(VariableSymbol Variable, FunctionSymbol Function, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundExpressionStatement(BoundExpression Expression, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundAssignment(BoundExpression Place, string Operator, BoundExpression Value, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundReturn(BoundExpression? Value, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundIf(BoundExpression Condition, BoundBlock Then, BoundStatement? Else, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundWhile(BoundExpression Condition, BoundBlock Body, bool IsDoWhile, string? Label, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundFor(VariableSymbol Variable, VariableSymbol? Index, BoundExpression Collection,
    BoundBlock Body, string? Label, SourceSpan Span) : BoundStatement(Span)
{ public IReadOnlyList<VariableSymbol?>? Destructure { get; init; } }
public sealed record BoundLock(BoundBlock Body, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundUnlock(SourceSpan Span) : BoundStatement(Span);
public sealed record BoundJump(bool IsBreak, string? Label, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundCatch(VariableSymbol? Variable, TypeSymbol Type, BoundBlock Body, SourceSpan Span);
public sealed record BoundTry(BoundBlock Body, IReadOnlyList<BoundCatch> Catches, BoundBlock? Finally, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundSwitchStatement(BoundExpression Subject, IReadOnlyList<BoundArm> Arms, SourceSpan Span) : BoundStatement(Span);
public sealed record BoundArm(IReadOnlyList<BoundPattern> Patterns, BoundExpression? Guard, BoundExpression? Value,
    BoundStatement? Body, IReadOnlyList<VariableSymbol> Variables, SourceSpan Span);
public abstract record BoundPattern(TypeSymbol Type, SourceSpan Span);
public sealed record BoundBindingPattern(VariableSymbol? Variable, TypeSymbol SubjectType, SourceSpan Span) : BoundPattern(SubjectType, Span);
public sealed record BoundLiteralPattern(ConstantValue Value, SourceSpan Span) : BoundPattern(Value.Type, Span);
public sealed record BoundRangePattern(ConstantValue Start, ConstantValue End, bool Inclusive, SourceSpan Span) : BoundPattern(Start.Type, Span);
public sealed record BoundCasePattern(EnumCaseSymbol Case, IReadOnlyList<BoundPattern> Fields, SourceSpan Span) : BoundPattern(Case.Type, Span);
public sealed record BoundTuplePattern(IReadOnlyList<BoundPattern> Elements, TypeSymbol TupleType, SourceSpan Span) : BoundPattern(TupleType, Span);

public sealed class CompilationUnit
{
    public IReadOnlyList<ModuleSymbol> Modules { get; }
    public IReadOnlyList<FunctionSymbol> Functions { get; }
    // The generic functions that `Functions` has copies of, and interfaces' members.
    internal IReadOnlyList<FunctionSymbol> Templates { get; }
    public IReadOnlyList<VariableSymbol> Globals { get; }
    public IReadOnlyList<TypeSymbol> DeclaredTypes { get; }
    public IReadOnlyList<DiagnosticWithSource> Diagnostics { get; }
    public FunctionSymbol? Main { get; }
    public bool Concurrent { get; }
    internal Binder Binder { get; }
    public IReadOnlyList<FunctionSymbol> Tests => Functions.Where(function => function.Test is not null).ToArray();
    public CompilationUnit(IReadOnlyList<ModuleSyntax> modules, bool requireMain = true, bool includeTests = false, TargetPlatform? target = null)
    {
        var syntaxErrors = modules.SelectMany(module => module.Errors.Select(error => new DiagnosticWithSource(error, module.Source))).ToArray();
        if (syntaxErrors.Length > 0) { throw new CompilationException(syntaxErrors[0].Diagnostic, syntaxErrors[0].Source) { Errors = syntaxErrors }; }
        var binder = new Binder(StandardLibrary.With(modules), target);
        Binder = binder;
        binder.Bind(requireMain, includeTests);
        Modules = binder.Modules;
        Functions = binder.Functions;
        Templates = binder.RemovedGeneric;
        Globals = binder.Globals;
        DeclaredTypes = binder.DeclaredTypes;
        Diagnostics = binder.Diagnostics;
        Main = binder.Main;
        Concurrent = binder.Concurrent;
    }
}
public sealed record DiagnosticWithSource(Diagnostic Diagnostic, SourceText Source);
