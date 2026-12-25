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

// What every name in a compiled package's own modules refers to, by its place in the source, with
// the queries the language server needs. Built from a compilation that succeeded.
internal sealed class SemanticModel
{
    // LSP completion item kinds.
    public const int MethodItem = 2, FunctionItem = 3, FieldItem = 5, VariableItem = 6, ClassItem = 7, InterfaceItem = 8, ModuleItem = 9,
        PropertyItem = 10, EnumItem = 13, KeywordItem = 14, EnumMemberItem = 20, StructItem = 22;

    private static readonly Dictionary<Type, PropertyInfo[]> Children = [];
    private readonly Dictionary<string, Listing> listings = new(StringComparer.Ordinal);
    // The functions as they're written: generic ones, and no copies of them.
    private readonly FunctionSymbol[] written;

    public CompilationUnit Unit { get; }
    public IReadOnlyDictionary<string, string> Texts { get; }

    // What a name refers to, and the type of the value it gives: for a function that's called, its result's.
    private sealed record Mention(SemanticTarget Target, TypeSymbol? Type);

    // A source as tokens, and the names in it. A string's expressions are lists of their own after the
    // one the string is in, and every list ends with an `End`. Places are indexes of tokens, or -1.
    private sealed class Listing
    {
        public SourceText Source { get; }
        public List<Token> Tokens { get; } = [];
        public Dictionary<int, Mention> Mentions { get; } = [];
        // `{ name }` for `{ name: name }`: the field, where the variable is mentioned.
        public Dictionary<int, SemanticTarget> Shorthands { get; } = [];
        // The names of the modules it imports.
        public HashSet<string> Aliases { get; } = new(StringComparer.Ordinal);
        // The blocks, loops and `catch`es, whose variables are visible inside them.
        public List<object> Scopes { get; } = [];
        private readonly Dictionary<int, int> places = [];

        public Listing(SourceText source)
        {
            Source = source;
            Add(new Lexer(source).Lex());
        }

        private void Add(IReadOnlyList<Token> tokens)
        {
            foreach (var token in tokens)
            {
                places.TryAdd(token.Span.Start, Tokens.Count);
                Tokens.Add(token);
            }
            if (tokens is not [.., { Kind: TokenKind.End }]) { Tokens.Add(new(TokenKind.End, "", default)); }
            foreach (var piece in tokens.SelectMany(token => token.Pieces ?? [])) { if (piece.Tokens is { } inner) { Add(inner); } }
        }

        public int At(int start) => places.GetValueOrDefault(start, -1);
        public string Text(int index) => index < 0 ? "" : Tokens[index].Text;
        private int Next(int index)
        {
            do { index++; } while (Tokens[index].Kind == TokenKind.Newline);
            return index;
        }

        // The bracket that closes the one at `open`, or the list's end.
        public int Close(int open)
        {
            var depth = 0;
            for (var index = open; ; index++)
            {
                if (Tokens[index].Kind == TokenKind.End) { return index; }
                if (Text(index) is "(" or "[" or "{") { depth++; }
                else if (Text(index) is ")" or "]" or "}" && --depth == 0) { return index; }
            }
        }

        // Where the block that opens at `start` ends. One without braces, as after `=>`, ends with its line.
        public int BlockEnd(int start)
        {
            if (Text(At(start)) == "{") { var close = Tokens[Close(At(start))].Span; return close.Start + close.Length; }
            var line = Source.Text.IndexOf('\n', start);
            return line < 0 ? Source.Text.Length : line;
        }

        // The `>` that closes the type arguments at `open`, or -1 if it's a comparison.
        private int CloseTypes(int open)
        {
            var depth = 0;
            for (var index = open; ; index++)
            {
                var token = Tokens[index];
                if (token.Text == "<") { depth++; }
                else if (token.Text.Length > 0 && token.Text.All(character => character == '>')) { if ((depth -= token.Text.Length) <= 0) { return index; } }
                else if (token.Kind is not (TokenKind.Identifier or TokenKind.Integer or TokenKind.Newline) && token.Text is not ("," or "." or "?" or "*" or "[" or "]" or "(" or ")" or ":" or "=>")) { return -1; }
            }
        }

        // The name after the next `.`, past the arguments, indexes and closing brackets before it.
        private int NextMember(int index)
        {
            while (index >= 0)
            {
                index = Next(index);
                switch (Text(index))
                {
                    case "(" or "[" or "{": index = Close(index); if (Tokens[index].Kind == TokenKind.End) { return -1; } break;
                    case ")" or "]" or "}" or "?" or "!": break;
                    case "<": index = CloseTypes(index); break;
                    case "." or "?.": index = Next(index); return Tokens[index].Kind == TokenKind.Identifier ? index : -1;
                    default: return -1;
                }
            }
            return -1;
        }

        // The place that's called `name`: `index`, or one of the members that follow it, as in `module.Type.name`.
        public int Along(int index, string name)
        {
            if (Text(index) == "." || index >= 0 && Text(index) == name && Aliases.Contains(name) && Text(Next(index)) == ".") { index = Text(index) == "." ? Next(index) : NextMember(index); }
            while (index >= 0 && Text(index) != name) { index = NextMember(index); }
            return index;
        }
        public int Member(int receiver, string name) => receiver < 0 ? -1 : Along(NextMember(receiver), name);

        // The first place called `name` at or after a declaration's start, such as `for (name in list)`.
        public int Declared(int start, string name)
        {
            var index = At(start);
            while (index >= 0 && Text(index) != name) { index = Tokens[index].Kind == TokenKind.End ? -1 : index + 1; }
            return index;
        }

        // The names with a `:` in the brackets at or right after `index`: `(name: value)` or `{ name: value }`,
        // and those without one in `{ name }`.
        public IEnumerable<int> Labels(int index)
        {
            if (index < 0) { yield break; }
            if (Text(index) is not ("(" or "{")) { index = Next(index); }
            if (Text(index) == "<" && (index = CloseTypes(index)) >= 0) { index = Next(index); }
            if (index < 0 || Text(index) is not ("(" or "{")) { yield break; }
            var close = Close(index);
            index = Next(index);
            while (index < close)
            {
                if (Tokens[index].Kind == TokenKind.Identifier && (Text(Next(index)) == ":" || Text(close) == "}" && Text(Next(index)) is "," or "}")) { yield return index; }
                while (index < close && Text(index) != ",") { index = (Text(index) is "(" or "[" or "{" ? Close(index) : index) + 1; }
                if (index < close) { index = Next(index); }
            }
        }

        public bool IsShorthand(int label) => Text(Next(label)) != ":";

        // Notes what the name at `index` refers to, and returns its place, or `otherwise` if it isn't written.
        public int Refer(int index, SemanticTarget target, TypeSymbol? type, int otherwise = -1)
        {
            if (index < 0) { return otherwise; }
            Mentions.TryAdd(Tokens[index].Span.Start, new(target, type));
            return index;
        }
    }

    public SemanticModel(CompilationUnit unit, IReadOnlyDictionary<string, string> texts)
    {
        Unit = unit;
        Texts = texts;
        // The lambdas and local functions in a copy are copies too.
        static bool Copy(FunctionSymbol function) => function.Definition is not null || function.Parent is { } parent && Copy(parent);
        written = unit.Functions.Where(function => !Copy(function)).Concat(unit.Templates).ToArray();
        ListDeclarations();
        foreach (var function in written.Where(function => !function.Module.Syntax.Standard))
        {
            var file = List(function.Module.Syntax.Source);
            if (function.Declaration is { } declaration) { file.Refer(file.Declared(declaration.Span.Start, declaration.Name), new FunctionTarget(function), function.ReturnType); }
            foreach (var parameter in function.Parameters) { Declare(file, parameter); }
            foreach (var value in function.Defaults) { Walk(file, value); }
            Walk(file, function.Body);
        }
        foreach (var global in unit.Globals.Where(global => global.Module is { Syntax.Standard: false }))
        {
            var file = List(global.Module!.Syntax.Source);
            Declare(file, global);
            Walk(file, global.Initializer);
        }
    }

    private Listing List(SourceText source)
    {
        if (!listings.TryGetValue(source.Path, out var listing)) { listings[source.Path] = listing = new(source); }
        return listing;
    }

    // The names of types, fields and cases where they're declared, and of what's imported by name.
    private void ListDeclarations()
    {
        foreach (var type in Unit.DeclaredTypes.Where(type => type.Module is { Syntax.Standard: false } && type.Declaration is not null))
        {
            var file = List(type.Module!.Syntax.Source);
            void Fields(IEnumerable<FieldSymbol> fields)
            {
                foreach (var field in fields.Where(field => field.Syntax is not null))
                { file.Refer(file.Declared(field.Syntax!.Span.Start, field.Name), new FieldTarget(field, type), field.Type); }
            }
            file.Refer(file.Declared(type.Declaration!.Span.Start, type.Declaration.Name), new TypeTarget(type), null);
            Fields(type.Fields);
            foreach (var item in type.Cases)
            {
                if (CaseSyntax(item) is { } syntax) { file.Refer(file.Declared(syntax.Span.Start, item.Name), new CaseTarget(item), null); }
                Fields(item.Fields);
            }
        }
        foreach (var module in Unit.Modules.Where(module => !module.Syntax.Standard))
        {
            var file = List(module.Syntax.Source);
            file.Aliases.UnionWith(module.Imports.Where(pair => pair.Value is ModuleAliasSymbol).Select(pair => pair.Key));
            // `lock (name, other)` isn't in the bound tree with its names.
            for (var index = 0; index + 1 < file.Tokens.Count; index++)
            {
                if (file.Text(index) != "lock" || file.Text(index + 1) != "(") { continue; }
                for (index += 2; file.Tokens[index].Kind == TokenKind.Identifier || file.Text(index) == ","; index++)
                { if (module.Members.GetValueOrDefault(file.Text(index)) is VariableSymbol variable) { file.Refer(index, new VariableTarget(variable, module.Syntax.Source), variable.Type); } }
            }
            foreach (var name in module.Syntax.Imports.SelectMany(import => import.Names))
            {
                SemanticTarget? target = module.Imports.GetValueOrDefault(name.Text) switch
                {
                    FunctionSymbol function => new FunctionTarget(function),
                    VariableSymbol variable => new VariableTarget(variable, module.Syntax.Source),
                    TypeNameSymbol type => new TypeTarget(type.Type.Root),
                    _ => null
                };
                if (target is not null) { file.Refer(file.At(name.Span.Start), target, null); }
            }
        }
    }

    // Variables the binder adds, such as a loop's `(tuple)`, have names that can't be written.
    private static bool Hidden(VariableSymbol variable) => variable.IsThis || !(char.IsAsciiLetter(variable.Name[0]) || variable.Name[0] == '_');

    private static void Declare(Listing file, VariableSymbol? variable)
    {
        if (variable is null || Hidden(variable)) { return; }
        file.Refer(file.Declared(variable.Span.Start, variable.Name), new VariableTarget(variable, file.Source), variable.Type);
    }

    private void Walk(Listing file, object? value)
    {
        switch (value)
        {
            case null or string: return;
            case BoundExpression expression: Place(file, expression); return;
            case ITuple tuple:
                for (var index = 0; index < tuple.Length; index++) { Walk(file, tuple[index]); }
                return;
            case IEnumerable items:
                foreach (var item in items) { Walk(file, item); }
                return;
            case BoundBlock: file.Scopes.Add(value); break;
            case BoundVariableStatement statement: Declare(file, statement.Variable); break;
            case BoundFunctionStatement local: file.Refer(file.Declared(local.Span.Start, local.Variable.Name), new FunctionTarget(local.Function), local.Function.ReturnType); break;
            case BoundDestructure destructure: foreach (var variable in destructure.Variables) { Declare(file, variable); } break;
            case BoundFor loop:
                file.Scopes.Add(loop);
                Declare(file, loop.Variable);
                Declare(file, loop.Index);
                foreach (var variable in loop.Destructure ?? []) { Declare(file, variable); }
                break;
            case BoundCatch handler:
                file.Scopes.Add(handler);
                Declare(file, handler.Variable);
                break;
            case BoundBindingPattern { Variable: { } variable } binding:
                file.Refer(file.Declared(binding.Span.Start, variable.Name), new VariableTarget(variable, file.Source), variable.Type);
                break;
            case BoundCasePattern pattern:
                Labels(file, file.Refer(file.Along(file.At(pattern.Span.Start), pattern.Case.Name), new CaseTarget(pattern.Case), null), pattern.Case.Fields, pattern.Case.Type);
                break;
            case BoundStatement or BoundPattern or BoundArm: break;
            default: return;
        }
        foreach (var property in ChildProperties(value.GetType())) { Walk(file, property.GetValue(value)); }
    }

    // Notes the names in an expression, and returns the place it ends with, before its arguments or
    // index: a member's name comes after that of its receiver.
    private int Place(Listing file, BoundExpression expression)
    {
        var start = file.At(expression.Span.Start);
        switch (expression)
        {
            case BoundConstant: return file.Text(start) == "-" ? start + 1 : start;
            case BoundVariable { Variable: var variable }:
                return file.Refer(variable.Global ? file.Along(start, variable.Name) : file.Text(start) == variable.Name ? start : -1, new VariableTarget(variable, file.Source), variable.Type, start);
            case BoundFunction { Function: var function }:
                return function.Declaration is null ? start : file.Refer(file.Along(start, function.Declaration.Name), new FunctionTarget(function), function.Type, start);
            case BoundField field:
                return Member(file, field.Receiver, start, field.Field.Name, new FieldTarget(field.Field, Unwrapped(field.Receiver.Type)), field.Type);
            case BoundBuiltin builtin:
            {
                var name = builtin.Name[(builtin.Name.LastIndexOf('.') + 1)..];
                var target = new BuiltinTarget(name, builtin.Type);
                var place = builtin.Receiver is { } receiver ? Member(file, receiver, start, name, target, builtin.Type) : file.Refer(file.Along(start, name), target, builtin.Type, start);
                Walk(file, builtin.Arguments);
                return place;
            }
            case BoundCall call: return Call(file, call, start);
            case BoundEnum choice:
            {
                var place = file.Refer(file.Along(start, choice.Case.Name), new CaseTarget(choice.Case), choice.Type, start);
                Labels(file, place, choice.Case.Fields, choice.Case.Type);
                Walk(file, choice.Values);
                return place;
            }
            case BoundNew or BoundAggregate { Type.Kind: TypeKind.Struct }:
            {
                var place = start;
                if (file.Text(start) != "{") { place = file.Refer(file.Along(start, ShortName(expression.Type)), new TypeTarget(expression.Type.Root), expression.Type, start); }
                Labels(file, place, expression.Type.Fields, expression.Type);
                Walk(file, expression is BoundNew created ? created.Values : ((BoundAggregate)expression).Values);
                return file.Text(place) == "{" ? file.Close(place) : place;
            }
            case BoundAggregate or BoundInterpolation:
                foreach (var property in ChildProperties(expression.GetType())) { Walk(file, property.GetValue(expression)); }
                return file.Text(start) is "(" or "[" or "{" ? file.Close(start) : start;
            case BoundWith with:
            {
                var place = file.Declared(file.Tokens[Math.Max(0, Place(file, with.Value))].Span.Start, "with");
                Labels(file, place, Unwrapped(with.Value.Type).Fields, Unwrapped(with.Value.Type));
                foreach (var (_, value) in with.Changes) { Walk(file, value); }
                return place;
            }
            case BoundIndex index: Walk(file, index.Index); return Place(file, index.Receiver);
            case BoundMapEntry entry: Walk(file, entry.Key); return Place(file, entry.Receiver);
            // The access has the receiver in it.
            case BoundOptionalAccess optional: return Place(file, optional.Access);
            case BoundSwitch choice:
                Walk(file, choice.Subject);
                Walk(file, choice.Arms);
                return start;
            default:
            {
                var place = start;
                foreach (var property in ChildProperties(expression.GetType()))
                {
                    if (property.GetValue(expression) is BoundExpression part) { place = Math.Max(place, Place(file, part)); }
                    else { Walk(file, property.GetValue(expression)); }
                }
                return place;
            }
        }
    }

    private int Member(Listing file, BoundExpression receiver, int start, string name, SemanticTarget target, TypeSymbol type)
    {
        var self = receiver;
        while (self is BoundConversion or BoundUnwrap) { self = self is BoundConversion conversion ? conversion.Value : ((BoundUnwrap)self).Value; }
        // Without `this.`, the name is where the expression starts.
        if (self is BoundVariable { Variable.IsThis: true } && file.Text(start) == name) { return file.Refer(start, target, type); }
        var place = Place(file, receiver);
        return file.Refer(file.Member(place, name), target, type, place);
    }

    private int Call(Listing file, BoundCall call, int start)
    {
        var function = call.Direct?.Definition ?? call.Direct;
        if (function?.Declaration is not { } declaration)
        {
            var callee = Place(file, call.Callee);
            var local = call.Callee switch { BoundVariable { Variable: var closure } => LocalFunction(closure), BoundFunction { Function: var own } => own, _ => null };
            if (local is not null) { Labels(file, callee, local.Definition ?? local); }
            Walk(file, call.Arguments);
            return callee;
        }
        int place;
        IEnumerable<BoundExpression?> arguments = call.Arguments;
        if (function is { Kind: FunctionKind.Constructor, OwnerType: { } built })
        { place = file.Refer(file.Along(start, ShortName(built)), new TypeTarget(built.Root), call.Type, start); }
        else if (function.HasThis && call.Arguments is [{ } receiver, ..])
        {
            place = Member(file, receiver, start, declaration.Name, new FunctionTarget(function), call.Type);
            arguments = arguments.Skip(1);
        }
        else { place = file.Refer(file.Along(start, declaration.Name), new FunctionTarget(function), call.Type, start); }
        Labels(file, place, function);
        Walk(file, arguments);
        return place;
    }

    // `name:` in a call names a parameter.
    private static void Labels(Listing file, int place, FunctionSymbol function)
    {
        foreach (var label in file.Labels(place))
        {
            if (function.Parameters.FirstOrDefault(parameter => !parameter.IsThis && parameter.Name == file.Text(label)) is { } parameter)
            { file.Refer(label, new VariableTarget(parameter, function.Module.Syntax.Source), parameter.Type); }
        }
    }

    // `name:` where a struct, class or enum case is built or matched names one of its fields.
    private static void Labels(Listing file, int place, IReadOnlyList<FieldSymbol> fields, TypeSymbol owner)
    {
        foreach (var label in file.Labels(place))
        {
            if (fields.FirstOrDefault(field => field.Name == file.Text(label)) is not { } field) { continue; }
            if (file.IsShorthand(label)) { file.Shorthands[file.Tokens[label].Span.Start] = new FieldTarget(field, owner); }
            else { file.Refer(label, new FieldTarget(field, owner), field.Type); }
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
        static bool Part(char character) => char.IsAsciiLetterOrDigit(character) || character == '_';
        var start = Math.Clamp(offset, 0, text.Length);
        if ((start == text.Length || !Part(text[start])) && start > 0 && Part(text[start - 1])) { start--; }
        if (start >= text.Length || !Part(text[start])) { return null; }
        var end = start;
        while (start > 0 && Part(text[start - 1])) { start--; }
        while (end < text.Length && Part(text[end])) { end++; }
        return char.IsDigit(text[start]) ? null : new SourceSpan(start, end - start);
    }

    // A type's name as its declaration writes it: a type from another module is known as `module.Name`.
    private static string ShortName(TypeSymbol type) => type.Root.Declaration?.Name ?? type.Root.Name[(type.Root.Name.LastIndexOf('.') + 1)..];

    // What the identifier at `offset` refers to.
    public (SemanticTarget? Target, SourceSpan Word, TypeSymbol? Type) Resolve(string path, int offset)
    {
        if (Module(path) is not { } module || WordAt(module.Syntax.Source.Text, offset) is not { } word) { return (null, default, null); }
        var file = List(module.Syntax.Source);
        var mention = file.Mentions.GetValueOrDefault(word.Start);
        return (mention?.Target ?? Declared(file, module, word.Start, file.Source.Text.Substring(word.Start, word.Length)), word, mention?.Type);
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

    private Dictionary<(string, SourceSpan, string), FunctionSymbol>? closures;

    // The local function whose closure `variable` holds, if it holds one.
    private FunctionSymbol? LocalFunction(VariableSymbol variable)
    {
        static (string, SourceSpan, string) Key(VariableSymbol variable) => (variable.Module?.Syntax.Source.Path ?? "", variable.Span, variable.Name);
        if (closures is null)
        {
            closures = [];
            foreach (var function in written) { if (function.LocalVariable is { } held) { closures.TryAdd(Key(held), function); } }
        }
        return closures.GetValueOrDefault(Key(variable));
    }

    // Every place in the package's own source that names `target`: its declaration, its uses, and
    // labels for it, including names inside string interpolations. Two names are of the same thing if
    // it's declared in one place, whatever generic copy or closure they go through. `Written` is what
    // to write for a new name, `$`: in `{ name }`, which is a field and a variable, only one changes.
    public List<(SourceText Source, SourceSpan Span, string Written)> References(SemanticTarget target)
    {
        var found = new List<(SourceText, SourceSpan, string)>();
        if (Location(target) is not var (declared, place)) { return found; }
        var name = target is ModuleTarget { Module: var named } ? named.Syntax.Name.Split('.')[^1] : declared.Text.Substring(place.Start, place.Length);
        foreach (var module in Unit.Modules.Where(module => !module.Syntax.Standard))
        {
            var file = List(module.Syntax.Source);
            foreach (var token in file.Tokens.Where(token => token.Kind == TokenKind.Identifier && token.Text == name).OrderBy(token => token.Span.Start))
            {
                bool Same(SemanticTarget? other) =>
                    other is not null && other is ModuleTarget == target is ModuleTarget && Location(other) is var (source, span) && source.Path == declared.Path && span == place;
                var field = file.Shorthands.GetValueOrDefault(token.Span.Start);
                if (Same(file.Mentions.GetValueOrDefault(token.Span.Start)?.Target ?? Declared(file, module, token.Span.Start, name))) { found.Add((file.Source, token.Span, field is null ? "$" : name + ": $")); }
                else if (Same(field)) { found.Add((file.Source, token.Span, "$: " + name)); }
            }
        }
        return found;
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

    // Names the bound tree doesn't record: types in annotations, and modules.
    private SemanticTarget? Declared(Listing file, ModuleSymbol module, int start, string name)
    {
        var index = file.At(start);
        if (index > 0 && file.Text(index - 1) == ".")
        {
            return index > 1 && module.Imports.GetValueOrDefault(file.Text(index - 2)) is ModuleAliasSymbol owner && owner.Module.Members.GetValueOrDefault(name) is TypeNameSymbol type
                ? new TypeTarget(type.Type.Root) : null;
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
        var type = List(source).Mentions.GetValueOrDefault(word.Start)?.Type;
        if (type is null || !element) { return type; }
        type = Unwrapped(type);
        return type.Kind switch { TypeKind.List or TypeKind.Array => type.Element, TypeKind.Map => type.Elements[1], TypeKind.String => Types.Char, _ => null };
    }

    // Locals and parameters visible at `offset`.
    public IEnumerable<VariableSymbol> VisibleVariables(string path, int offset)
    {
        var source = Source(path);
        if (source is null) { yield break; }
        var file = List(source);
        bool Inside(BoundBlock block) => offset > block.Span.Start && offset < file.BlockEnd(block.Span.Start);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in file.Scopes)
        {
            var declared = node switch
            {
                BoundBlock block when Inside(block) => block.Locals.Where(local => local.Span.Start < offset),
                BoundFor loop when Inside(loop.Body) => new[] { loop.Variable, loop.Index }.OfType<VariableSymbol>(),
                BoundCatch { Variable: { } variable } handler when Inside(handler.Body) => [variable],
                _ => []
            };
            foreach (var variable in declared.Where(variable => !Hidden(variable) && seen.Add(variable.Name))) { yield return variable; }
        }
        foreach (var function in written.Where(function => !function.Module.Syntax.Standard &&
            function.Module.Syntax.Source.Path == path && function.Body is { } body && Inside(body)))
        {
            foreach (var parameter in function.Parameters.Where(parameter => !parameter.IsThis && seen.Add(parameter.Name))) { yield return parameter; }
        }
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
        foreach (var item in root.Cases) { yield return new(item.Name, EnumMemberItem, $"{ShortName(root)}.{item.Name}" + (item.Fields.Count == 0 ? "" : $"({string.Join(", ", item.Fields.Select(field => $"{field.Name}: {Types.Display(field.Type)}"))})")); }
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
            VariableTarget { Variable: var variable } when LocalFunction(variable) is { } local => WithComment(Signature(local), Comment(local)),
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
        CaseSyntax(item) is { } syntax && item.Type.Root.Module is { } module ? Documentation.Comment(module.Syntax.Source, syntax.Span) : "";
    private static EnumCaseSyntax? CaseSyntax(EnumCaseSymbol item) => (item.Type.Root.Declaration as EnumDeclaration)?.Cases.FirstOrDefault(syntax => syntax.Name == item.Name);

    // Where a target is declared: the source and the span of its name.
    public (SourceText Source, SourceSpan Name)? Location(SemanticTarget target)
    {
        (SourceText, SourceSpan)? Named(SourceText? source, SourceSpan? span, string name)
        {
            if (source is null || span is not { } found) { return null; }
            var file = List(source);
            var place = file.Declared(found.Start, name);
            return place < 0 ? null : (source, file.Tokens[place].Span);
        }
        return target switch
        {
            VariableTarget { Variable: { IsThis: false } variable, Source: var source } => Named(variable.Module?.Syntax.Source ?? source, variable.Span, variable.Name),
            FunctionTarget { Function: var function } => Named(function.Module.Syntax.Source, function.Declaration?.Span, function.Declaration?.Name ?? ""),
            FieldTarget { Field: var field, Owner: var owner } => Named(owner.Root.Module?.Syntax.Source, field.Syntax?.Span, field.Name),
            CaseTarget { Case: var item } => Named(item.Type.Root.Module?.Syntax.Source, CaseSyntax(item)?.Span, item.Name),
            TypeTarget { Type: var type } => Named(type.Module?.Syntax.Source, type.Declaration?.Span, ShortName(type)),
            ModuleTarget { Module: var module } => (module.Syntax.Source, new SourceSpan(0, 0)),
            _ => null
        };
    }
}
