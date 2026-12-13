using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Chimera.Compiler;

// What a name in the source refers to, for hover, go to definition and completion (22.3).
internal abstract record SemanticTarget;
internal sealed record VariableTarget(VariableSymbol Variable, SourceText Source) : SemanticTarget;
internal sealed record FunctionTarget(FunctionSymbol Function) : SemanticTarget;
internal sealed record FieldTarget(FieldSymbol Field, TypeSymbol Owner) : SemanticTarget;
internal sealed record CaseTarget(EnumCaseSymbol Case) : SemanticTarget;
internal sealed record TypeTarget(TypeSymbol Type) : SemanticTarget;
internal sealed record ModuleTarget(ModuleSymbol Module) : SemanticTarget;
internal sealed record BuiltinTarget(string Name, TypeSymbol Type) : SemanticTarget;

internal sealed record CompletionEntry(string Label, int Kind, string Detail, string Documentation = "");

// Every bound node of a compiled package's own modules, by source file, with the queries the
// language server needs. Built from a compilation that succeeded.
internal sealed class SemanticModel
{
    // LSP completion item kinds.
    public const int MethodItem = 2, FunctionItem = 3, FieldItem = 5, VariableItem = 6, ClassItem = 7, InterfaceItem = 8, ModuleItem = 9,
        PropertyItem = 10, EnumItem = 13, KeywordItem = 14, EnumMemberItem = 20, StructItem = 22;

    private static readonly Dictionary<Type, PropertyInfo[]> Children = [];
    private readonly Dictionary<string, List<(SourceSpan Span, object Node)>> nodes = new(StringComparer.Ordinal);

    public CompilationUnit Unit { get; }
    public IReadOnlyDictionary<string, string> Texts { get; }

    public SemanticModel(CompilationUnit unit, IReadOnlyDictionary<string, string> texts)
    {
        Unit = unit;
        Texts = texts;
        foreach (var function in unit.Functions.Where(function => !function.Module.Syntax.Standard && function.Definition is null))
        {
            var path = function.Module.Syntax.Source.Path;
            foreach (var parameter in function.Parameters.Where(parameter => !parameter.IsThis)) { Add(path, parameter.Span, new BoundVariable(parameter, parameter.Span)); }
            if (function.Body is not null) { Walk(path, function.Body); }
        }
        foreach (var global in unit.Globals.Where(global => global.Module is { Syntax.Standard: false } && global.Initializer is not null))
        { Walk(global.Module!.Syntax.Source.Path, global.Initializer); }
        foreach (var list in nodes.Values) { list.Sort((left, right) => left.Span.Length.CompareTo(right.Span.Length)); }
    }

    private void Add(string path, SourceSpan span, object node)
    {
        if (!nodes.TryGetValue(path, out var list)) { nodes[path] = list = []; }
        list.Add((span, node));
    }

    private void Walk(string path, object? value)
    {
        switch (value)
        {
            case null or string: return;
            case BoundExpression or BoundStatement or BoundPattern or BoundArm or BoundCatch:
                var span = (SourceSpan)value.GetType().GetProperty("Span")!.GetValue(value)!;
                Add(path, span, value);
                foreach (var property in ChildProperties(value.GetType())) { Walk(path, property.GetValue(value)); }
                return;
            case ITuple tuple:
                for (var index = 0; index < tuple.Length; index++) { Walk(path, tuple[index]); }
                return;
            case IEnumerable items:
                foreach (var item in items) { Walk(path, item); }
                return;
        }
    }

    private static PropertyInfo[] ChildProperties(Type type)
    {
        lock (Children)
        {
            if (Children.TryGetValue(type, out var known)) { return known; }
            static bool Holds(Type candidate) => candidate != typeof(string) && (typeof(BoundExpression).IsAssignableFrom(candidate) || typeof(BoundStatement).IsAssignableFrom(candidate) ||
                typeof(BoundPattern).IsAssignableFrom(candidate) || candidate == typeof(BoundArm) || candidate == typeof(BoundCatch) ||
                typeof(IEnumerable).IsAssignableFrom(candidate) || typeof(ITuple).IsAssignableFrom(candidate));
            return Children[type] = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.GetIndexParameters().Length == 0 && property.Name != "EqualityContract" && Holds(property.PropertyType)).ToArray();
        }
    }

    public SourceText? Source(string path) => Unit.Modules.FirstOrDefault(module => !module.Syntax.Standard && module.Syntax.Source.Path == path)?.Syntax.Source;
    public ModuleSymbol? Module(string path) => Unit.Modules.FirstOrDefault(module => !module.Syntax.Standard && module.Syntax.Source.Path == path);

    // The identifier at or just before `offset`.
    public static SourceSpan? WordAt(string text, int offset)
    {
        static bool Part(char character) => char.IsLetterOrDigit(character) || character == '_';
        var start = Math.Clamp(offset, 0, text.Length);
        if ((start == text.Length || !Part(text[start])) && start > 0 && Part(text[start - 1])) { start--; }
        if (start >= text.Length || !Part(text[start])) { return null; }
        var end = start;
        while (start > 0 && Part(text[start - 1])) { start--; }
        while (end < text.Length && Part(text[end])) { end++; }
        return char.IsDigit(text[start]) ? null : new SourceSpan(start, end - start);
    }

    // The symbol name a node refers to. Spans in the bound tree are anchors: a call or a field
    // access starts at its receiver, a block at its `{`, a declaration at its name.
    private static IEnumerable<string> Names(object node) => node switch
    {
        BoundVariable variable => [variable.Variable.Name],
        BoundVariableStatement statement => [statement.Variable.Name],
        BoundFunctionStatement local => [local.Variable.Name],
        BoundFunction function when function.Function.Declaration is { } declaration => [declaration.Name],
        BoundCall { Direct: { } direct } when (direct.Definition ?? direct).Declaration is { } declaration => [declaration.Name],
        BoundField field => [field.Field.Name],
        BoundEnum value => [value.Case.Name],
        BoundCasePattern pattern => [pattern.Case.Name],
        BoundBindingPattern { Variable: { } variable } => [variable.Name],
        BoundAggregate aggregate when aggregate.Type.Kind is TypeKind.Struct => [ShortName(aggregate.Type)],
        BoundNew created => [ShortName(created.Type)],
        BoundBuiltin builtin => [builtin.Name[(builtin.Name.LastIndexOf('.') + 1)..]],
        BoundFor loop => new[] { loop.Variable.Name, loop.Index?.Name }.OfType<string>(),
        BoundCatch { Variable: { } variable } => [variable.Name],
        BoundDestructure destructure => destructure.Variables.OfType<VariableSymbol>().Select(variable => variable.Name),
        BoundWith with => with.Changes.Select(change => change.Field.Name),
        _ => []
    };

    // A type's name as its declaration writes it: a type from another module is known as `module.Name`.
    private static string ShortName(TypeSymbol type) => type.Root.Declaration?.Name ?? type.Root.Name[(type.Root.Name.LastIndexOf('.') + 1)..];

    // Whether only a member chain, such as `a.b(x)[i]?.`, lies between a node's anchor and a name.
    private static bool Chain(string text, int anchor, int name)
    {
        if (anchor == name) { return true; }
        var depth = 0;
        for (var index = anchor; index < name; index++)
        {
            var character = text[index];
            if (character is '(' or '[') { depth++; }
            else if (character is ')' or ']') { if (--depth < 0) { return false; } }
            else if (character == '"' && depth > 0) { index = SkipString(text, index) - 1; }
            else if (depth == 0 && !(char.IsLetterOrDigit(character) || character is '_' or '.' or '?' or '!' || char.IsWhiteSpace(character))) { return false; }
        }
        return depth == 0 && text[anchor..name].TrimEnd().EndsWith('.');
    }

    // The node that refers to the name at `word`, nearest anchor first.
    private object? NodeFor(string path, string text, SourceSpan word)
    {
        var name = text.Substring(word.Start, word.Length);
        object? best = null;
        var bestAnchor = -1;
        foreach (var (span, node) in nodes.GetValueOrDefault(path) ?? [])
        {
            if (span.Start > word.Start || span.Start < bestAnchor || !Names(node).Contains(name) || !Chain(text, span.Start, word.Start)) { continue; }
            if (span.Start == bestAnchor && best is BoundExpression && node is not BoundExpression) { continue; }
            best = node;
            bestAnchor = span.Start;
        }
        return best;
    }

    // What the identifier at `offset` refers to.
    public (SemanticTarget? Target, SourceSpan Word, TypeSymbol? Type) Resolve(string path, int offset)
    {
        var source = Source(path);
        if (source is null || WordAt(source.Text, offset) is not { } word) { return (null, default, null); }
        var name = source.Text.Substring(word.Start, word.Length);
        var node = NodeFor(path, source.Text, word);
        SemanticTarget? target = node switch
        {
            BoundVariable variable => new VariableTarget(variable.Variable, source),
            BoundVariableStatement statement => new VariableTarget(statement.Variable, source),
            BoundDestructure destructure => new VariableTarget(destructure.Variables.First(variable => variable?.Name == name)!, source),
            BoundFor loop => new VariableTarget(loop.Variable.Name == name ? loop.Variable : loop.Index!, source),
            BoundCatch handler => new VariableTarget(handler.Variable!, source),
            BoundBindingPattern binding => new VariableTarget(binding.Variable!, source),
            BoundFunctionStatement local => new FunctionTarget(local.Function),
            BoundFunction function => new FunctionTarget(function.Function),
            BoundCall call => new FunctionTarget(call.Direct!.Definition ?? call.Direct),
            BoundField field => new FieldTarget(field.Field, Unwrapped(field.Receiver.Type)),
            BoundWith with => new FieldTarget(with.Changes.First(change => change.Field.Name == name).Field, Unwrapped(with.Value.Type)),
            BoundEnum value => new CaseTarget(value.Case),
            BoundCasePattern pattern => new CaseTarget(pattern.Case),
            BoundAggregate aggregate => new TypeTarget(aggregate.Type.Root),
            BoundNew created => new TypeTarget(created.Type.Root),
            BoundBuiltin builtin => new BuiltinTarget(name, builtin.Type),
            _ => null
        };
        var type = node switch { BoundExpression expression => expression.Type, BoundVariableStatement statement => statement.Variable.Type, _ => null };
        return (target ?? Declared(path, name, word.Start) ?? Label(path, source.Text, word, name), word, type);
    }

    // `name:` in an argument list names a parameter of the function called, or a field of the
    // struct or class built, so hover, references and rename treat it as that.
    private SemanticTarget? Label(string path, string text, SourceSpan word, string name)
    {
        var after = word.Start + word.Length;
        while (after < text.Length && text[after] == ' ') { after++; }
        if (after >= text.Length || text[after] != ':' || after + 1 < text.Length && text[after + 1] is ':' or '=') { return null; }
        if (EnclosingCall(text, word.Start) is not { } call || WordAt(text, call.Open) is not { } callee) { return null; }
        return Resolve(path, callee.Start).Target switch
        {
            FunctionTarget { Function: var function } => Parameter(function, name),
            VariableTarget { Variable: var variable } when LocalFunction(variable) is { } local => Parameter(local, name),
            TypeTarget { Type: var type } when type.Fields.FirstOrDefault(field => field.Name == name) is { } field => new FieldTarget(field, type),
            CaseTarget { Case: var item } when item.Fields.FirstOrDefault(field => field.Name == name) is { } field => new FieldTarget(field, item.Type),
            _ => null
        };
        SemanticTarget? Parameter(FunctionSymbol function, string parameter) =>
            (function.Definition ?? function).Parameters.FirstOrDefault(item => !item.IsThis && item.Name == parameter) is { } found
                ? new VariableTarget(found, Source(path)!) : null;
    }

    // The `(` of the call whose argument list holds `offset`, and how many of its commas come before it.
    public static (int Open, int Commas)? EnclosingCall(string text, int offset)
    {
        var depth = 0;
        var commas = 0;
        for (var index = Math.Min(offset, text.Length) - 1; index >= 0; index--)
        {
            var character = text[index];
            if (character == '"')
            {
                // Skip back over a string literal.
                index--;
                while (index >= 0 && !(text[index] == '"' && (index == 0 || text[index - 1] != '\\'))) { index--; }
                continue;
            }
            if (character is ')' or ']' or '}') { depth++; }
            else if (character is '(' or '[' or '{')
            {
                if (depth == 0) { return character == '(' ? (index, commas) : null; }
                depth--;
            }
            else if (character == ',' && depth == 0) { commas++; }
            else if (character == ';') { return null; }
        }
        return null;
    }

    private Dictionary<VariableSymbol, FunctionSymbol>? closures;

    // The local function whose closure `variable` holds, if it holds one.
    private FunctionSymbol? LocalFunction(VariableSymbol variable)
    {
        if (closures is null)
        {
            closures = new Dictionary<VariableSymbol, FunctionSymbol>(ReferenceEqualityComparer.Instance);
            foreach (var function in Unit.Functions) { if (function.LocalVariable is { } held) { closures.TryAdd(held, function); } }
        }
        return closures.GetValueOrDefault(variable);
    }

    // What makes two targets the same symbol, whatever generic instance or closure names it.
    private object? Identity(SemanticTarget target) => target switch
    {
        VariableTarget { Variable: var variable } => LocalFunction(variable) is { } local ? local.Definition ?? local : variable,
        FunctionTarget { Function: var function } => function.Definition ?? function,
        FieldTarget { Field: var field, Owner: var owner } => (object?)field.Syntax ?? (owner.Root, field.Name),
        CaseTarget { Case: var item } => (item.Type.Root, item.Name),
        TypeTarget { Type: var type } => type.Root,
        ModuleTarget { Module: var module } => module,
        _ => null
    };

    // Every place in the package's own source that names `target`: its declaration, its uses,
    // and argument labels for it, including names inside string interpolations.
    public List<(SourceText Source, SourceSpan Span)> References(SemanticTarget target)
    {
        var found = new List<(SourceText, SourceSpan)>();
        if (Identity(target) is not { } identity) { return found; }
        var name = target switch
        {
            VariableTarget { Variable: var variable } => variable.Name,
            FunctionTarget { Function: var function } => function.Declaration?.Name ?? function.Name,
            FieldTarget { Field: var field } => field.Name,
            CaseTarget { Case: var item } => item.Name,
            TypeTarget { Type: var type } => ShortName(type),
            ModuleTarget { Module: var module } => module.Syntax.Name.Split('.')[^1],
            _ => ""
        };
        foreach (var module in Unit.Modules.Where(module => !module.Syntax.Standard))
        {
            var source = module.Syntax.Source;
            IReadOnlyList<Token> tokens;
            try { tokens = new Lexer(source).Lex(); }
            catch (CompilationException) { continue; }
            foreach (var token in Identifiers(tokens).Where(token => token.Text == name))
            {
                if (Resolve(source.Path, token.Span.Start).Target is { } other && Equals(Identity(other), identity)) { found.Add((source, token.Span)); }
            }
        }
        return found;
    }

    private static IEnumerable<Token> Identifiers(IEnumerable<Token> tokens)
    {
        foreach (var token in tokens)
        {
            if (token.Kind == TokenKind.Identifier) { yield return token; }
            foreach (var piece in token.Pieces ?? [])
            {
                foreach (var inner in Identifiers(piece.Tokens ?? [])) { yield return inner; }
            }
        }
    }

    // A call's signature for parameter hints: the label, and each parameter's place in it.
    public (string Label, List<(int Start, int End, string Name)> Parameters, string Documentation)? CallSignature(SemanticTarget? callee)
    {
        (string, List<(int, int, string)>, string) Build(string name, IEnumerable<(string Name, string Text)> parameters, string result, string documentation)
        {
            var label = new System.Text.StringBuilder(name).Append('(');
            var places = new List<(int, int, string)>();
            foreach (var (parameter, text) in parameters)
            {
                if (places.Count > 0) { label.Append(", "); }
                places.Add((label.Length, label.Length + text.Length, parameter));
                label.Append(text);
            }
            label.Append(')').Append(result);
            return (label.ToString(), places, documentation);
        }
        IEnumerable<(string, string)> Parameters(FunctionSymbol function) => function.Parameters.Where(parameter => !parameter.IsThis).Select((parameter, index) =>
            (parameter.Name, $"{(parameter.Mutable ? "mut " : "")}{parameter.Name}: {Types.Display(parameter.Type)}" +
                (function.Defaults.Count > function.Parameters.IndexOf(parameter) && function.Defaults[function.Parameters.IndexOf(parameter)] is not null ? " = …" : "")));
        string Result(FunctionSymbol function) => function.ReturnType == Types.Void ? "" : ": " + Types.Display(function.ReturnType);
        return callee switch
        {
            FunctionTarget { Function: var function } => Build(function.Declaration?.Name ?? function.Name, Parameters(function), Result(function), Comment(function)),
            VariableTarget { Variable: var variable } when LocalFunction(variable) is { } local => Build(local.Name, Parameters(local), Result(local), Comment(local)),
            TypeTarget { Type: var type } when type.Kind is TypeKind.Struct or TypeKind.Class =>
                Build(ShortName(type), type.Fields.Select(field => (field.Name, $"{field.Name}: {Types.Display(field.Type)}" + (field.Default is not null || field.Syntax?.Default is not null ? " = …" : ""))), "",
                    type.Declaration is not null && type.Module is not null ? Documentation.Comment(type.Module.Syntax.Source, type.Declaration.Span) : ""),
            CaseTarget { Case: var item } when item.Fields.Count > 0 =>
                Build($"{ShortName(item.Type)}.{item.Name}", item.Fields.Select(field => (field.Name, $"{field.Name}: {Types.Display(field.Type)}")), "", CaseComment(item)),
            _ => null
        };
    }

    // Names the bound tree doesn't record: declarations themselves, type annotations and modules.
    private SemanticTarget? Declared(string path, string name, int offset)
    {
        var module = Module(path);
        if (module is null) { return null; }
        bool At(SourceSpan span) => offset >= span.Start && offset <= span.Start + span.Length;
        foreach (var declaration in module.Syntax.Declarations)
        {
            var type = Unit.DeclaredTypes.FirstOrDefault(candidate => ReferenceEquals(candidate.Declaration, declaration));
            IEnumerable<FunctionDeclaration> members = declaration switch
            {
                StructDeclaration owner => owner.Members, EnumDeclaration enumeration => enumeration.Members, InterfaceDeclaration contract => contract.Members,
                ExtensionDeclaration extension => extension.Members, _ => []
            };
            if (members.FirstOrDefault(member => At(member.Span) && member.Name == name) is { } method &&
                Unit.Functions.FirstOrDefault(function => ReferenceEquals(function.Declaration, method)) is { } methodSymbol)
            { return new FunctionTarget(methodSymbol); }
            if (declaration is StructDeclaration structure && type is not null &&
                structure.Fields.FirstOrDefault(field => At(field.Span) && field.Name == name) is { } fieldSyntax &&
                type.Fields.FirstOrDefault(field => ReferenceEquals(field.Syntax, fieldSyntax)) is { } fieldSymbol)
            { return new FieldTarget(fieldSymbol, type); }
            if (declaration is EnumDeclaration enumDeclaration && type is not null && enumDeclaration.Cases.Any(item => At(item.Span) && item.Name == name))
            { return new CaseTarget(type.Cases.First(item => item.Name == name)); }
            if (declaration.Name == name && At(declaration.Span))
            {
                if (type is not null) { return new TypeTarget(type); }
                if (Unit.Functions.FirstOrDefault(function => ReferenceEquals(function.Declaration, declaration)) is { } function) { return new FunctionTarget(function); }
                if (Unit.Globals.FirstOrDefault(global => ReferenceEquals(global.Declaration, declaration)) is { } global) { return new VariableTarget(global, module.Syntax.Source); }
            }
        }
        if (module.Imports.GetValueOrDefault(name) is ModuleAliasSymbol alias) { return new ModuleTarget(alias.Module); }
        return TypeNamed(module, name) is { } named ? new TypeTarget(named) : null;
    }

    // The type a name refers to in `module`, if it names one.
    public TypeSymbol? TypeNamed(ModuleSymbol module, string name) => Lookup(module, name) is TypeNameSymbol named ? named.Type.Root : null;

    // A top-level name as code in `module` sees it.
    private Symbol? Lookup(ModuleSymbol module, string name) =>
        module.Members.GetValueOrDefault(name) ?? module.Imports.GetValueOrDefault(name) ??
        Unit.Modules.FirstOrDefault(item => item.Syntax.Key == "std.prelude")?.Members.GetValueOrDefault(name) ??
        (Types.Names.TryGetValue(name, out var builtin) ? new TypeNameSymbol(builtin) : null);

    private static TypeSymbol Unwrapped(TypeSymbol type) => type.Kind == TypeKind.Optional ? type.Element! : type;

    // The type of the expression right before the `.` at `dot`: a name, a call `f(...)` or an
    // element `a[i]`, possibly followed by `?` or `!`.
    public TypeSymbol? ReceiverType(string path, int dot)
    {
        var source = Source(path);
        if (source is null) { return null; }
        var text = source.Text;
        var end = dot;
        while (end > 0 && text[end - 1] is '?' or '!') { end--; }
        if (end == 0) { return null; }
        var close = text[end - 1];
        var element = false;
        if (close is ')' or ']')
        {
            var depth = 0;
            var open = end - 1;
            for (; open >= 0; open--)
            {
                if (text[open] is ')' or ']') { depth++; }
                else if (text[open] is '(' or '[' && --depth == 0) { break; }
            }
            if (open <= 0) { return null; }
            element = close == ']';
            end = open;
        }
        if (WordAt(text, end - 1) is not { } word || word.Start + word.Length != end) { return null; }
        var type = NodeFor(path, text, word) switch
        {
            BoundExpression expression => expression.Type,
            BoundVariableStatement statement => statement.Variable.Type,
            BoundFor loop => text.Substring(word.Start, word.Length) == loop.Variable.Name ? loop.Variable.Type : loop.Index?.Type,
            BoundCatch handler => handler.Variable?.Type,
            BoundBindingPattern binding => binding.Variable?.Type,
            _ => null
        };
        if (type is null || !element) { return type; }
        type = Unwrapped(type);
        return type.Kind switch { TypeKind.List or TypeKind.Array => type.Element, TypeKind.Map => type.Elements[1], TypeKind.String => Types.Char, _ => null };
    }

    // Locals and parameters visible at `offset`.
    public IEnumerable<VariableSymbol> VisibleVariables(string path, int offset)
    {
        var source = Source(path);
        if (source is null) { yield break; }
        var text = source.Text;
        bool Inside(BoundBlock block) => offset > block.Span.Start && offset < BlockEnd(text, block.Span.Start);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, node) in nodes.GetValueOrDefault(path) ?? [])
        {
            var declared = node switch
            {
                BoundBlock block when Inside(block) => block.Locals.Where(local => local.Span.Start < offset),
                BoundFor loop when Inside(loop.Body) => new[] { loop.Variable, loop.Index }.OfType<VariableSymbol>(),
                BoundCatch { Variable: { } variable } handler when Inside(handler.Body) => [variable],
                _ => []
            };
            foreach (var variable in declared.Where(variable => !variable.IsThis && seen.Add(variable.Name))) { yield return variable; }
        }
        foreach (var function in Unit.Functions.Where(function => !function.Module.Syntax.Standard && function.Definition is null &&
            function.Module.Syntax.Source.Path == path && function.Body is { } body && Inside(body)))
        {
            foreach (var parameter in function.Parameters.Where(parameter => !parameter.IsThis && seen.Add(parameter.Name))) { yield return parameter; }
        }
    }

    // Where a block that starts with `{` at `start` ends: after its matching `}`.
    private static int BlockEnd(string text, int start)
    {
        if (start >= text.Length || text[start] != '{') { var line = text.IndexOf('\n', start); return line < 0 ? text.Length : line; }
        var depth = 0;
        for (var index = start; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '"') { index = SkipString(text, index) - 1; }
            else if (character == '\'' && index + 2 < text.Length) { var quote = text.IndexOf('\'', index + 2); index = quote >= 0 ? quote : text.Length; }
            else if (character == '/' && index + 1 < text.Length && text[index + 1] == '/') { var line = text.IndexOf('\n', index); index = line >= 0 ? line : text.Length; }
            else if (character == '{') { depth++; }
            else if (character == '}' && --depth == 0) { return index + 1; }
        }
        return text.Length;
    }

    // The index after a string literal starting at `start`, through any `{...}` interpolations.
    private static int SkipString(string text, int start)
    {
        if (string.CompareOrdinal(text, start, "\"\"\"", 0, 3) == 0)
        {
            var close = text.IndexOf("\"\"\"", start + 3, StringComparison.Ordinal);
            return close < 0 ? text.Length : close + 3;
        }
        for (var index = start + 1; index < text.Length; index++)
        {
            switch (text[index])
            {
                case '\\': index++; break;
                case '"': return index + 1;
                case '\n': return index;
                case '{':
                    var depth = 1;
                    for (index++; index < text.Length && depth > 0; index++)
                    {
                        if (text[index] == '"') { index = SkipString(text, index) - 1; }
                        else if (text[index] == '{') { depth++; }
                        else if (text[index] == '}') { depth--; }
                    }
                    index--;
                    break;
            }
        }
        return text.Length;
    }

    // Members reachable with `.` on a value of `type`.
    public IEnumerable<CompletionEntry> Members(TypeSymbol type)
    {
        type = Unwrapped(type);
        var root = type.Root;
        foreach (var field in type.Fields.Where(field => !field.Private)) { yield return new(field.Name, FieldItem, $"{field.Name}: {Types.Display(field.Type)}", Doc(root, field.Syntax?.Span)); }
        foreach (var (name, function) in root.Methods.Where(pair => !pair.Value.Private && !pair.Value.Static).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        { yield return new(name, function.Kind == Chimera.Compiler.FunctionKind.Property ? PropertyItem : MethodItem, Signature(function), Comment(function)); }
        IEnumerable<string> builtins = type.Kind switch
        {
            TypeKind.String => Binder.StringMembers,
            TypeKind.List => Binder.ListMembers,
            TypeKind.Integer or TypeKind.Float => Binder.NumberMembers,
            TypeKind.Character => Binder.CharMembers,
            TypeKind.Range => Binder.RangeMembers,
            TypeKind.Map => ["length", "isEmpty", "keys", "values", "get", "containsKey", "remove", "clear"],
            TypeKind.Set => ["length", "isEmpty", "contains", "union", "intersection", "difference", "add", "remove", "clear"],
            _ => []
        };
        foreach (var name in builtins.Where(name => !root.Methods.ContainsKey(name)).Order(StringComparer.Ordinal))
        { yield return new(name, MethodItem, $"{Types.Display(type)}.{name}"); }
        if (type.Kind is not (TypeKind.Struct or TypeKind.Enum or TypeKind.Class or TypeKind.Interface or TypeKind.TypeParameter)) { yield break; }
        if (type.Nominal) { yield return new("toString", MethodItem, "toString(): string"); }
    }

    // What `TypeName.` can reach: enum cases and static members.
    public IEnumerable<CompletionEntry> StaticMembers(TypeSymbol type)
    {
        var root = type.Root;
        foreach (var item in root.Cases) { yield return new(item.Name, EnumMemberItem, $"{root.Name}.{item.Name}" + (item.Fields.Count == 0 ? "" : $"({string.Join(", ", item.Fields.Select(field => $"{field.Name}: {Types.Display(field.Type)}"))})")); }
        foreach (var (name, symbol) in root.Statics.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            yield return symbol switch
            {
                FunctionSymbol function => new(name, MethodItem, Signature(function), Comment(function)),
                VariableSymbol variable => new(name, FieldItem, $"{name}: {Types.Display(variable.Type)}"),
                _ => new(name, FieldItem, name)
            };
        }
        foreach (var (name, function) in root.Methods.Where(pair => pair.Value.Static && !pair.Value.Private && !root.Statics.ContainsKey(pair.Key)))
        { yield return new(name, MethodItem, Signature(function), Comment(function)); }
    }

    // The exported declarations of a module, as `alias.` completes them.
    public static IEnumerable<CompletionEntry> ModuleMembers(ModuleSymbol module)
    {
        foreach (var declaration in module.Syntax.Declarations.Where(declaration => declaration.Exported && declaration is not ExtensionDeclaration).OrderBy(declaration => declaration.Name, StringComparer.Ordinal))
        {
            var kind = declaration switch
            {
                FunctionDeclaration => FunctionItem, StructDeclaration { IsClass: true } => ClassItem, StructDeclaration => StructItem,
                EnumDeclaration => EnumItem, InterfaceDeclaration => InterfaceItem, _ => VariableItem
            };
            yield return new(declaration.Name, kind, Documentation.Signature(module.Syntax.Source, declaration.Span), Documentation.Comment(module.Syntax.Source, declaration.Span));
        }
    }

    // The names visible without a `.`: locals, this module's declarations, imports, the prelude and built-ins.
    public IEnumerable<CompletionEntry> Names(string path, int offset)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variable in VisibleVariables(path, offset).Where(variable => seen.Add(variable.Name)))
        { yield return new(variable.Name, VariableItem, $"{(variable.Mutable ? "mut var" : "var")} {variable.Name}: {Types.Display(variable.Type)}"); }
        if (Module(path) is not { } module) { yield break; }
        var prelude = Unit.Modules.FirstOrDefault(item => item.Syntax.Key == "std.prelude");
        foreach (var source in new[] { module }.Concat(prelude is null ? [] : [prelude]))
        {
            foreach (var declaration in source.Syntax.Declarations.Where(declaration => declaration is not ExtensionDeclaration && (source == module || declaration.Exported) && seen.Add(declaration.Name)))
            {
                var kind = declaration switch
                {
                    FunctionDeclaration => FunctionItem, StructDeclaration { IsClass: true } => ClassItem, StructDeclaration => StructItem,
                    EnumDeclaration => EnumItem, InterfaceDeclaration => InterfaceItem, _ => VariableItem
                };
                yield return new(declaration.Name, kind, Documentation.Signature(source.Syntax.Source, declaration.Span), Documentation.Comment(source.Syntax.Source, declaration.Span));
            }
        }
        foreach (var (alias, symbol) in module.Imports.Where(pair => seen.Add(pair.Key)))
        { yield return new(alias, symbol is ModuleAliasSymbol ? ModuleItem : VariableItem, symbol is ModuleAliasSymbol imported ? "module " + imported.Module.Syntax.Name : alias); }
    }

    public static IEnumerable<CompletionEntry> Keywords() =>
        Binder.Reserved.Order(StringComparer.Ordinal).Select(keyword => new CompletionEntry(keyword, KeywordItem, "keyword"))
            .Concat(Binder.CoreBuiltins.Order(StringComparer.Ordinal).Select(name => new CompletionEntry(name, FunctionItem, "built-in function")))
            .Concat(Types.Names.Keys.Order(StringComparer.Ordinal).Select(name => new CompletionEntry(name, StructItem, "built-in type")));

    // Markdown for a hover.
    public string Describe(SemanticTarget? target, TypeSymbol? type)
    {
        string Code(string text) => $"```chimera\n{text}\n```";
        string WithComment(string code, string comment) => comment.Length == 0 ? Code(code) : Code(code) + "\n\n" + comment;
        return target switch
        {
            VariableTarget { Variable: var variable } => WithComment(
                variable.Parameter ? $"{(variable.Mutable ? "mut " : "")}{variable.Name}: {Types.Display(variable.Type)}" :
                    $"{(variable.Global ? (variable.Mutable ? "mut var " : "var ") : variable.Mutable ? "mut var " : "var ")}{variable.Name}: {Types.Display(variable.Type)}",
                variable.Declaration is not null && variable.Module is not null ? Documentation.Comment(variable.Module.Syntax.Source, variable.Declaration.Span) : ""),
            FunctionTarget { Function: var function } => WithComment(Signature(function), Comment(function)),
            FieldTarget { Field: var field, Owner: var owner } => WithComment($"{Types.Display(owner.Root)}.{field.Name}: {Types.Display(field.Type)}", Doc(owner.Root, field.Syntax?.Span)),
            CaseTarget { Case: var item } => WithComment($"{Types.Display(item.Type.Root)}.{item.Name}" + (item.Fields.Count == 0 ? "" :
                $"({string.Join(", ", item.Fields.Select(field => $"{field.Name}: {Types.Display(field.Type)}"))})"), CaseComment(item)),
            TypeTarget { Type: var declared } => declared.Declaration is not null && declared.Module is not null
                ? WithComment(Documentation.Signature(declared.Module.Syntax.Source, declared.Declaration.Span), Documentation.Comment(declared.Module.Syntax.Source, declared.Declaration.Span))
                : Code(Types.Display(declared)),
            ModuleTarget { Module: var module } => WithComment("module " + module.Syntax.Name, Documentation.ModuleSummary(module.Syntax.Source)),
            BuiltinTarget { Name: var name } => Code($"{name}: {Types.Display(type ?? Types.Void)}"),
            _ => type is null ? "" : Code(Types.Display(type))
        };
    }

    private static string Signature(FunctionSymbol function) => function.Declaration is not null
        ? Documentation.Signature(function.Module.Syntax.Source, function.Declaration.Span)
        : $"{function.DisplayName}({string.Join(", ", function.Parameters.Select(parameter => $"{parameter.Name}: {Types.Display(parameter.Type)}"))}): {Types.Display(function.ReturnType)}";
    private static string Comment(FunctionSymbol function) => function.Declaration is null ? "" : Documentation.Comment(function.Module.Syntax.Source, function.Declaration.Span);
    private static string Doc(TypeSymbol owner, SourceSpan? span) => span is { } found && owner.Module is not null ? Documentation.Comment(owner.Module.Syntax.Source, found) : "";
    private static string CaseComment(EnumCaseSymbol item) =>
        item.Type.Root.Declaration is EnumDeclaration declaration && item.Type.Root.Module is not null && declaration.Cases.FirstOrDefault(syntax => syntax.Name == item.Name) is { } syntax
            ? Documentation.Comment(item.Type.Root.Module.Syntax.Source, syntax.Span) : "";

    // Where a target is declared: the source and the span of its name.
    public static (SourceText Source, SourceSpan Name)? Location(SemanticTarget target, ModuleSymbol? current)
    {
        (SourceText, SourceSpan)? Named(SourceText? source, SourceSpan? span, string name)
        {
            if (source is null || span is not { } found) { return null; }
            var text = source.Text;
            for (var index = text.IndexOf(name, found.Start, StringComparison.Ordinal); index >= 0 && index < found.Start + found.Length;
                index = text.IndexOf(name, index + 1, StringComparison.Ordinal))
            {
                var before = index == 0 || !(char.IsLetterOrDigit(text[index - 1]) || text[index - 1] == '_');
                var after = index + name.Length >= text.Length || !(char.IsLetterOrDigit(text[index + name.Length]) || text[index + name.Length] == '_');
                if (before && after) { return (source, new SourceSpan(index, name.Length)); }
            }
            return (source, new SourceSpan(found.Start, 0));
        }
        return target switch
        {
            VariableTarget { Variable: var variable, Source: var source } => Named(variable.Module?.Syntax.Source ?? source, variable.Span, variable.Name),
            FunctionTarget { Function: var function } => Named(function.Module.Syntax.Source, function.Declaration?.Span ?? function.Span, function.Declaration?.Name ?? function.Name),
            FieldTarget { Field: var field, Owner: var owner } => Named(owner.Root.Module?.Syntax.Source, field.Syntax?.Span, field.Name),
            CaseTarget { Case: var item } when item.Type.Root.Declaration is EnumDeclaration declaration =>
                Named(item.Type.Root.Module?.Syntax.Source, declaration.Cases.FirstOrDefault(syntax => syntax.Name == item.Name)?.Span, item.Name),
            TypeTarget { Type: var type } => Named(type.Module?.Syntax.Source, type.Declaration?.Span, type.Name),
            ModuleTarget { Module: var module } => (module.Syntax.Source, new SourceSpan(0, 0)),
            _ => null
        };
    }
}
