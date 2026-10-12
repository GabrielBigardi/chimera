using System.Numerics;

namespace Chimera.Compiler;

public sealed partial class Binder
{
    private sealed class Scope(Scope? parent)
    {
        public Scope? Parent { get; } = parent;
        public Dictionary<string, Symbol> Names { get; } = new(StringComparer.Ordinal);
        public List<VariableSymbol> Locals { get; } = [];
        public Symbol? Find(string name) => Names.GetValueOrDefault(name) ?? Parent?.Find(name);
    }
    private Scope? scope;
    private ModuleSymbol module = null!;
    private FunctionSymbol? function;
    private readonly HashSet<VariableSymbol> initializing = [];
    private HashSet<(VariableSymbol Root, string Path)> narrowed = [];
    private readonly List<string?> loops = [];
    private readonly List<(BoundExpression Value, TypeSymbol Expected, SourceSpan Span, SourceText Source, bool Written)> functionConversions = [];
    public IReadOnlyList<ModuleSymbol> Modules { get; }
    public List<FunctionSymbol> Functions { get; } = [];
    public List<VariableSymbol> Globals { get; } = [];
    public List<TypeSymbol> DeclaredTypes { get; } = [];
    public List<DiagnosticWithSource> Diagnostics { get; } = [];
    public FunctionSymbol? Main { get; private set; }
    private readonly HashSet<VariableSymbol> variables = [];
    private static readonly HashSet<string> CoreBuiltins = ["print", "printError", "panic", "assert", "assertEqual", "assertThrows"];
    private static readonly HashSet<string> Reserved = ("as await break catch class constructor continue destructor do else enum export extension false finally for from function if impl import in interface is lock mut null or private return shared spawn static struct switch this throw true try unsafe var void weak when while with").Split(' ').ToHashSet();

    public Binder(IReadOnlyList<ModuleSyntax> modules)
    {
        Modules = modules.Select(syntax => new ModuleSymbol(syntax)).ToArray();
    }

    public void Bind(bool requireMain, bool includeTests)
    {
        foreach (var item in Modules)
        {
            module = item;
            foreach (var declaration in item.Syntax.Declarations)
            {
                if (item.Members.ContainsKey(declaration.Name))
                {
                    var isMain = declaration.Name == "main" && declaration is FunctionDeclaration;
                    throw Error(declaration.Span, $"the name \u0060{declaration.Name}\u0060 is declared more than once",
                        isMain ? "keep exactly one \u0060main\u0060 function" : "rename it; Chimera doesn't overload functions", isMain ? "CHI0008" : "CHI0032");
                }
                ValidateName(declaration.Name, declaration.Span);
                Symbol symbol = declaration switch
                {
                    StructDeclaration structure => DeclareType(structure, TypeKind.Struct, structure.IsError),
                    EnumDeclaration enumeration => DeclareType(enumeration, TypeKind.Enum, enumeration.IsError),
                    FunctionDeclaration callable => DeclareFunction(callable, item),
                    VariableDeclaration variable => DeclareGlobal(variable, item),
                    _ => throw new InvalidOperationException("unknown declaration")
                };
                item.Members.Add(declaration.Name, symbol);
            }
        }
        BindImports();
        foreach (var type in DeclaredTypes) { module = type.Module!; BindTypeFields(type); }
        foreach (var type in DeclaredTypes.Where(type => type.Kind == TypeKind.Struct)) { CheckRecursiveStruct(type, []); }
        foreach (var callable in Functions.ToArray()) { BindSignature(callable); }
        foreach (var variable in Globals) { EnsureGlobal(variable); }
        foreach (var callable in Functions.ToArray()) { BindFunction(callable, null); }
        foreach (var item in Modules)
        {
            module = item;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var test in includeTests ? item.Syntax.Tests : [])
            {
                if (!names.Add(test.Name)) { throw Error(test.Span, $"test \u0060{test.Name}\u0060 is declared twice", "give each test a distinct name", "CHI0032"); }
                var callable = new FunctionSymbol($"test.{Functions.Count}", item) { Test = test, LinkName = $"chi.{item.Name}.test.{Functions.Count}" };
                Functions.Add(callable);
                BindFunction(callable, null);
            }
        }
        InferErrors();
        var mains = Functions.Where(callable => callable.Declaration?.Name == "main" && callable.Parent is null && callable.Module.Syntax.EntryPackage).ToArray();
        if (mains.Length > 1) { module = mains[1].Module; throw Error(mains[1].Span, "an executable can't have two \u0060main\u0060 functions", "keep exactly one \u0060main\u0060 function", "CHI0008"); }
        Main = mains.SingleOrDefault();
        if (requireMain && Main is null)
        {
            module = Modules[0];
            throw Error(new(0, 0), "an executable needs one \u0060main\u0060 function", "add \u0060function main()\u0060 with a body", "CHI0008");
        }
        if (Main is not null && (Main.ReturnType != Types.Void && !Types.Same(Main.ReturnType, Types.Int) ||
            Main.Parameters.Count > 1 || Main.Parameters.Count == 1 && (Main.Parameters[0].Mutable || !Types.Same(Main.Parameters[0].Type, Types.List(Types.String)))))
        {
            module = Main.Module;
            throw Error(Main.Span, "\u0060main\u0060 must return \u0060void\u0060 or \u0060int\u0060 and accept either no parameters or \u0060args: string[]\u0060", "use a main signature from section 4.6");
        }
        ReportWarnings(includeTests);
    }

    private TypeNameSymbol DeclareType(Declaration declaration, TypeKind kind, bool error)
    {
        var type = new TypeSymbol(module.Name + "." + declaration.Name, kind)
        { Module = module, Declaration = declaration, IsError = error, Id = DeclaredTypes.Count + 1 };
        DeclaredTypes.Add(type);
        return new(type);
    }
    private FunctionSymbol DeclareFunction(FunctionDeclaration declaration, ModuleSymbol owner)
    {
        var callable = new FunctionSymbol(declaration.Name, owner)
        { Declaration = declaration, LinkName = $"chi.{owner.Syntax.Key}.{declaration.Name}" };
        Functions.Add(callable);
        return callable;
    }
    private VariableSymbol DeclareGlobal(VariableDeclaration declaration, ModuleSymbol owner)
    {
        var variable = new VariableSymbol(declaration.Name, Types.Void, declaration.Mutable, declaration.Span)
        { Global = true, Module = owner, Declaration = declaration, Exported = declaration.Exported };
        Globals.Add(variable);
        variables.Add(variable);
        return variable;
    }
    private void BindImports()
    {
        foreach (var item in Modules)
        {
            module = item;
            foreach (var import in item.Syntax.Imports)
            {
                var imported = Modules.SingleOrDefault(candidate => candidate.Syntax.Key == (import.ResolvedModule ?? import.Module)) ??
                    throw Error(import.Span, $"module \u0060{import.Module}\u0060 was not found", "check the module path and package dependencies");
                if (import.Names.Count == 0)
                {
                    AddImport(import.Alias ?? import.Module.Split('.').Last(), new ModuleAliasSymbol(import.Alias ?? imported.Name, imported), import.Span);
                }
                else
                {
                    foreach (var name in import.Names)
                    {
                        var symbol = imported.Members.GetValueOrDefault(name.Text) ?? throw Error(name.Span, $"module \u0060{import.Module}\u0060 has no declaration \u0060{name.Text}\u0060", "check the exported name");
                        CheckVisible(symbol, imported, name.Span);
                        AddImport(name.Text, symbol, name.Span);
                    }
                }
            }
        }
    }
    private void AddImport(string name, Symbol symbol, SourceSpan span)
    {
        ValidateName(name, span);
        if (module.Imports.ContainsKey(name) || module.Members.ContainsKey(name) || Types.Names.ContainsKey(name))
        { throw Error(span, $"the imported name \u0060{name}\u0060 is already declared", "use a different module alias", "CHI0032"); }
        module.Imports.Add(name, symbol);
    }
    private void CheckVisible(Symbol symbol, ModuleSymbol owner, SourceSpan span)
    {
        if (owner == module) { return; }
        var exported = symbol switch
        { VariableSymbol variable => variable.Exported, FunctionSymbol callable => callable.Exported, TypeNameSymbol type => type.Type.Declaration!.Exported, BuiltinSymbol => true, _ => false };
        if (!exported) { throw Error(span, $"\u0060{symbol.Name}\u0060 is private to module \u0060{owner.Name}\u0060", "mark its declaration with \u0060export\u0060"); }
    }
    private void BindTypeFields(TypeSymbol type)
    {
        if (type.Declaration is StructDeclaration structure)
        {
            foreach (var field in structure.Fields) { type.Fields.Add(BindField(field, type.Fields.Count)); }
        }
        else if (type.Declaration is EnumDeclaration enumeration)
        {
            foreach (var item in enumeration.Cases)
            {
                if (type.Cases.Any(existing => existing.Name == item.Name)) { throw Error(item.Span, $"enum case \u0060{item.Name}\u0060 is declared twice", "rename the case", "CHI0032"); }
                var fields = item.Fields.Select((field, index) => BindField(field, index)).ToArray();
                if (fields.Select(field => field.Name).Distinct().Count() != fields.Length) { throw Error(item.Span, "an enum case has duplicate field names", "give each field a distinct name", "CHI0032"); }
                type.Cases.Add(new(item.Name, type, fields, type.Cases.Count));
            }
            if (type.Cases.Count == 0) { throw Error(type.Declaration.Span, "an enum needs at least one case", "add an enum case"); }
        }
        if (type.Fields.Select(field => field.Name).Distinct().Count() != type.Fields.Count) { throw Error(type.Declaration!.Span, "a struct has duplicate field names", "give each field a distinct name", "CHI0032"); }
    }
    private FieldSymbol BindField(FieldSyntax syntax, int index)
    {
        var type = ResolveType(syntax.Type);
        RequireValueType(type, syntax.Span);
        return new(syntax.Name, type, syntax, index);
    }
    private void CheckRecursiveStruct(TypeSymbol type, HashSet<TypeSymbol> visiting)
    {
        if (!visiting.Add(type)) { module = type.Module!; throw Error(type.Declaration!.Span, $"struct \u0060{type.Declaration.Name}\u0060 contains itself", "use a list, an enum or a class reference", "CHI0036"); }
        foreach (var field in type.Fields)
        {
            var nested = field.Type.Kind == TypeKind.Optional ? field.Type.Element! : field.Type;
            if (nested.Kind == TypeKind.Struct) { CheckRecursiveStruct(nested, visiting); }
        }
        visiting.Remove(type);
    }

    private void BindSignature(FunctionSymbol callable)
    {
        module = callable.Module;
        var syntax = callable.Declaration!;
        callable.ReturnType = syntax.ReturnType is null ? Types.Void : ResolveType(syntax.ReturnType);
        callable.Contract = syntax.Errors.Count == 0 ? null : syntax.Errors.Select(ResolveErrorType).ToArray();
        foreach (var parameter in syntax.Parameters)
        {
            if (callable.Parameters.Any(existing => existing.Name == parameter.Name))
            { throw Error(parameter.Span, $"parameter \u0060{parameter.Name}\u0060 is declared twice", "choose a different name", "CHI0030"); }
            ValidateName(parameter.Name, parameter.Span);
            var type = ResolveType(parameter.Type!);
            RequireValueType(type, parameter.Span);
            if (parameter.Mutable && parameter.Default is not null)
            { throw Error(parameter.Span, "a mutable parameter needs a caller's variable and can't have a default", "remove the default, or make the parameter immutable"); }
            callable.Parameters.Add(new(parameter.Name, type, parameter.Mutable, parameter.Span)
            { Parameter = true, Owner = callable, Module = module });
        }
    }

    private void BindFunction(FunctionSymbol callable, Scope? parent)
    {
        var previous = (scope, module, function, narrowed, LoopLabels: loops.ToArray());
        scope = new(parent);
        module = callable.Module;
        function = callable;
        narrowed = [];
        loops.Clear();
        var parameters = callable.Declaration?.Parameters ?? callable.Lambda?.Parameters ?? [];
        for (var index = 0; index < callable.Parameters.Count; index++)
        {
            var parameter = callable.Parameters[index];
            variables.Add(parameter);
            if (scope.Find(parameter.Name) is not null)
            { throw Error(parameter.Span, $"a local or parameter named \u0060{parameter.Name}\u0060 is already in scope", "choose a different name", "CHI0030"); }
            var defaultValue = parameters[index].Default is { } value ? Convert(BindExpression(value, parameter.Type), parameter.Type, value.Span) : null;
            callable.Defaults.Add(defaultValue);
            scope.Names.Add(parameter.Name, parameter);
        }
        var body = callable.Declaration?.Body ?? callable.Lambda?.Body ?? callable.Test?.Body;
        var expression = callable.Declaration?.ExpressionBody ?? callable.Lambda?.ExpressionBody;
        if (body is not null) { callable.Body = BindBlock(body); }
        else if (expression is not null)
        {
            var value = BindExpression(expression, callable.ReturnType == Types.Never ? null : callable.ReturnType);
            if (callable.ReturnType == Types.Never) { callable.ReturnType = value.Type; }
            var statement = callable.ReturnType == Types.Void ?
                (BoundStatement)new BoundExpressionStatement(Convert(value, Types.Void, expression.Span), expression.Span) :
                new BoundReturn(Convert(value, callable.ReturnType, expression.Span), expression.Span);
            callable.Body = new([statement], [], expression.Span);
        }
        if (callable.ReturnType == Types.Never) { callable.ReturnType = Types.Void; }
        if (callable.ReturnType != Types.Void && !Terminates(callable.Body!))
        {
            throw Error(callable.Span, $"\u0060{callable.Name}\u0060 can end without returning a \u0060{Display(callable.ReturnType)}\u0060",
                "add a return on every path", "CHI0023");
        }
        (scope, module, function, narrowed) = (previous.scope, previous.module, previous.function, previous.narrowed);
        loops.Clear();
        loops.AddRange(previous.LoopLabels);
    }

    private void EnsureGlobal(VariableSymbol variable)
    {
        if (variable.Constant is not null) { return; }
        var previous = (module, scope, function);
        module = variable.Module!;
        scope = null;
        function = null;
        if (!initializing.Add(variable))
        { throw Error(variable.Span, $"initializer for \u0060{variable.Name}\u0060 is part of a cycle", "remove the cycle between top-level initializers", "CHI0007"); }
        var declaration = variable.Declaration!;
        var expected = declaration.Type is null ? null : ResolveType(declaration.Type);
        var value = declaration.Initializer is { } expression ? BindExpression(expression, expected) :
            DefaultOptional(expected, declaration.Span);
        variable.Type = expected ?? value.Type;
        RequireValueType(variable.Type, declaration.Span);
        variable.Initializer = Convert(value, variable.Type, declaration.Span);
        variable.Constant = ConstantEvaluator.Evaluate(variable.Initializer,
            (span, message) => Error(span, message, "assign runtime values inside a function; top-level values must be constant", "CHI0007"));
        initializing.Remove(variable);
        (module, scope, function) = previous;
    }

    private BoundBlock BindBlock(BlockStatement syntax, IEnumerable<VariableSymbol>? initial = null)
    {
        var parent = scope;
        scope = new(parent);
        if (initial is not null) { foreach (var variable in initial) { AddLocal(variable); } }
        var statements = new List<BoundStatement>();
        foreach (var statement in syntax.Statements) { statements.Add(BindStatement(statement)); }
        var result = new BoundBlock(statements, scope.Locals.ToArray(), syntax.Span);
        scope = parent;
        return result;
    }

    private BoundStatement BindStatement(Statement statement)
    {
        switch (statement)
        {
            case BlockStatement block: return BindBlock(block);
            case DestructureStatement destructure:
            {
                var value = BindExpression(destructure.Initializer);
                if (value.Type.Kind != TypeKind.Tuple || value.Type.Elements.Count != destructure.Names.Count)
                { throw Error(destructure.Span, "tuple destructuring must name every element of a matching tuple", "use one name or underscore per tuple element"); }
                var variables = new VariableSymbol?[destructure.Names.Count];
                for (var index = 0; index < variables.Length; index++)
                {
                    var name = destructure.Names[index];
                    if (name.Text == "_") { continue; }
                    var variable = new VariableSymbol(name.Text, value.Type.Elements[index], destructure.Mutable, name.Span) { Owner = function, Module = module };
                    AddLocal(variable);
                    variables[index] = variable;
                }
                return new BoundDestructure(variables, value, destructure.Span);
            }
            case VariableStatement variableStatement:
            {
                var declaration = variableStatement.Declaration;
                var expected = declaration.Type is null ? null : ResolveType(declaration.Type);
                var value = declaration.Initializer is { } expression ? BindExpression(expression, expected) : DefaultOptional(expected, declaration.Span);
                var type = expected ?? value.Type;
                RequireValueType(type, declaration.Span);
                var variable = new VariableSymbol(declaration.Name, type, declaration.Mutable, declaration.Span)
                { Owner = function, Module = module, Declaration = declaration };
                AddLocal(variable);
                var initializer = Convert(value, type, declaration.Span);
                if (value.Type.Kind == TypeKind.Function)
                { functionConversions.Add((value, type, declaration.Span, module.Syntax.Source, declaration.Type is not null)); }
                variable.Initializer = initializer;
                return new BoundVariableStatement(variable, initializer, statement.Span);
            }
            case FunctionStatement localFunction:
            {
                var declaration = localFunction.Declaration;
                var callable = new FunctionSymbol(declaration.Name, module)
                { Parent = function, Declaration = declaration, LinkName = $"chi.{module.Name}.{function!.Name}.local.{Functions.Count}.{declaration.Name}" };
                BindSignature(callable);
                var variable = new VariableSymbol(declaration.Name, callable.Type, false, declaration.Span) { Owner = function, Module = module };
                AddLocal(variable);
                scope!.Names[declaration.Name] = callable;
                callable.LocalVariable = variable;
                Functions.Add(callable);
                BindFunction(callable, scope);
                return new BoundFunctionStatement(variable, callable, statement.Span);
            }
            case ExpressionStatement expression:
            {
                if (expression.Expression is not (CallExpression or ThrowExpression))
                { throw Error(expression.Span, "this expression's value isn't used", "assign it to a variable, or remove it", "CHI0025"); }
                return new BoundExpressionStatement(BindExpression(expression.Expression), expression.Span);
            }
            case AssignmentStatement assignment:
            {
                var place = BindPlace(assignment.Target);
                RequireMutable(place, assignment.Target.Span, false);
                var type = place.Type;
                var valueType = assignment.Operator == "??=" && type.Kind == TypeKind.Optional ? type.Element! : type;
                var value = Convert(BindExpression(assignment.Value, valueType), valueType, assignment.Value.Span);
                if (assignment.Operator == "??=" && type.Kind != TypeKind.Optional)
                { throw Error(assignment.Span, "\u0060??=\u0060 requires an optional variable", "use \u0060=\u0060 for a non-optional variable"); }
                if (assignment.Operator != "=" && assignment.Operator != "??=") { CheckBinary(place, assignment.Operator[..^1], value, assignment.Span); }
                if (RootVariable(place) is { } root) { InvalidateNarrowing(root); }
                return new BoundAssignment(place, assignment.Operator, value, assignment.Span);
            }
            case ReturnStatement returned:
            {
                var value = returned.Value is null ? null : BindExpression(returned.Value, function!.ReturnType == Types.Never ? null : function.ReturnType);
                if (function!.ReturnType == Types.Never) { function.ReturnType = value?.Type ?? Types.Void; }
                if (function.ReturnType == Types.Void && value is not null || function.ReturnType != Types.Void && value is null)
                { throw Error(returned.Span, "this return doesn't match the function's return type", function.ReturnType == Types.Void ? "write plain \u0060return\u0060" : "return a value of the declared type"); }
                return new BoundReturn(value is null ? null : Convert(value, function.ReturnType, returned.Span), returned.Span);
            }
            case IfStatement conditional:
            {
                var condition = RequireBool(BindExpression(conditional.Condition), conditional.Condition.Span);
                var before = new HashSet<(VariableSymbol Root, string Path)>(narrowed);
                ApplyNarrowing(condition, true);
                var then = BindBlock(conditional.Then);
                var afterThen = new HashSet<(VariableSymbol Root, string Path)>(narrowed);
                narrowed = new(before);
                ApplyNarrowing(condition, false);
                var otherwise = conditional.Else is null ? null : BindStatement(conditional.Else);
                if (Terminates(then)) { /* keep facts from the path that continues */ }
                else if (otherwise is not null && Terminates(otherwise)) { narrowed = afterThen; }
                else { narrowed.IntersectWith(afterThen); }
                return new BoundIf(condition, then, otherwise, conditional.Span);
            }
            case WhileStatement loop:
            {
                narrowed.RemoveWhere(place => place.Root.Mutable);
                var condition = RequireBool(BindExpression(loop.Condition), loop.Condition.Span);
                loops.Add(loop.Label);
                ApplyNarrowing(condition, true);
                var body = BindBlock(loop.Body);
                loops.RemoveAt(loops.Count - 1);
                narrowed.RemoveWhere(place => place.Root.Mutable);
                return new BoundWhile(condition, body, loop.IsDoWhile, loop.Label, loop.Span);
            }
            case ForStatement loop:
            {
                var collection = BindExpression(loop.Collection);
                var element = collection.Type.Kind switch { TypeKind.List => collection.Type.Element!, TypeKind.Range => Types.Int, _ => throw Error(loop.Collection.Span, "this value can't be iterated", "use a list or a range") };
                var variable = new VariableSymbol(loop.Name, element, false, loop.Span) { Owner = function, Module = module };
                var index = loop.IndexName is null ? null : new VariableSymbol(loop.IndexName, Types.Int, false, loop.Span) { Owner = function, Module = module };
                loops.Add(loop.Label);
                var body = BindBlock(loop.Body, index is null ? [variable] : [variable, index]);
                loops.RemoveAt(loops.Count - 1);
                narrowed.RemoveWhere(place => place.Root.Mutable);
                return new BoundFor(variable, index, collection, body, loop.Label, loop.Span);
            }
            case JumpStatement jump:
                if (loops.Count == 0 || jump.Label is not null && !loops.Contains(jump.Label))
                { throw Error(jump.Span, "this jump has no matching enclosing loop", "put it inside a loop, or check its label"); }
                return new BoundJump(jump.IsBreak, jump.Label, jump.Span);
            case TryStatement guarded:
                return BindTry(guarded);
            case SwitchStatement switched:
            {
                var subject = BindExpression(switched.Subject);
                return new BoundSwitchStatement(subject, BindArms(subject.Type, switched.Arms, false, null), switched.Span);
            }
            default: throw new InvalidOperationException("unknown statement");
        }
    }
}
