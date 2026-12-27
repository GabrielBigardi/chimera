using System.Globalization;
using System.Numerics;
using System.Text;

namespace Chimera.Compiler;

public sealed class Parser
{
    private readonly SourceText source;
    private readonly List<Token> tokens;
    private int position;
    private int expressionNesting;
    private int recursion;
    private int switchArmDepth;
    private Token Current => tokens[Math.Min(position, tokens.Count - 1)];
    private Token Previous => tokens[Math.Max(0, position - 1)];
    private static readonly HashSet<string> AssignmentOperators = ["=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<=", ">>=", "??="];
    private static readonly Dictionary<string, int> Precedence = new()
    {
        ["??"] = 1, ["||"] = 2, ["&&"] = 3,
        ["=="] = 4, ["!="] = 4, ["==="] = 4, ["!=="] = 4,
        ["<"] = 5, [">"] = 5, ["<="] = 5, [">="] = 5,
        ["..<"] = 6, ["..="] = 6, ["|"] = 7, ["^"] = 8, ["&"] = 9,
        ["<<"] = 10, [">>"] = 10, ["+"] = 11, ["-"] = 11, ["&+"] = 11, ["&-"] = 11,
        ["*"] = 12, ["/"] = 12, ["%"] = 12, ["&*"] = 12, ["as"] = 13
    };
    private static readonly HashSet<string> LineContinuations =
        ["&&", "||", "??", "*", "/", "%", "==", "!=", "===", "!==", "<", ">", "<=", ">=", "|", "^", "?", ":", "as", "is"];
    // Inside `unsafe`, a line starting with `*` reads or writes through a pointer, as in
    // `*result = value`, so it starts a statement instead of continuing a multiplication (3.2).
    private static readonly string[] UnsafeLineContinuations = LineContinuations.Where(token => token != "*").ToArray();
    private int unsafeDepth;

    // Syntax errors are recorded and parsing goes on, so one run reports all of them (23.5).
    private readonly List<Diagnostic> errors = [];

    public Parser(SourceText source)
    {
        this.source = source;
        var lexer = new Lexer(source);
        tokens = lexer.Lex(recover: true).ToList();
        errors.AddRange(lexer.Errors);
    }
    private Parser(SourceText source, IReadOnlyList<Token> tokens) { this.source = source; this.tokens = tokens.ToList(); }

    public CompilationUnit Parse(bool requireMain = true, bool includeTests = false) => new([ParseModule("main")], requireMain, includeTests);

    public ModuleSyntax ParseModule(string name)
    {
        var imports = new List<ImportSyntax>();
        var declarations = new List<Declaration>();
        var tests = new List<TestDeclaration>();
        // A file with lexical errors reports only those: its tokens can't be trusted.
        if (errors.Count > 0) { return new(source, name, imports, declarations, tests) { Errors = errors.ToArray() }; }
        SkipLines();
        while (Current.Kind != TokenKind.End)
        {
            Recovering(() => ParseTopLevel(imports, declarations, tests), SkipToDeclaration, always: true);
        }
        return new(source, name, imports, declarations, tests) { Errors = Distinct(errors) };
    }

    // One import, test or declaration.
    private void ParseTopLevel(List<ImportSyntax> imports, List<Declaration> declarations, List<TestDeclaration> tests)
    {
        {
            RejectForeignKeyword();
            var attributes = ParseAttributes();
            if (At("import"))
            {
                if (declarations.Count != 0 || tests.Count != 0) { throw Error(Current.Span, "imports must come before declarations", "move this import to the start of the file"); }
                if (attributes.Count != 0) { throw Error(attributes[0].Span, "attributes can't be applied to imports", "remove the attribute"); }
                imports.Add(ParseImport());
            }
            else if (At("test") && Peek(1).Kind == TokenKind.String)
            {
                if (attributes.Count != 0) { throw Error(attributes[0].Span, "attributes can't be applied to tests", "remove the attribute"); }
                var start = Take();
                var testName = Take();
                if (testName.Pieces is not null) { throw Error(testName.Span, "a test name must be constant text", "use a string without interpolation"); }
                tests.Add(new(testName.Value!, ParseBlock(), start.Span));
            }
            else
            {
                var exported = Match("export");
                Declaration declaration;
                if (At("function")) { declaration = ParseFunction(exported); }
                else if (At("var") || At("mut")) { declaration = ParseVariable(exported); }
                else if (At("struct") || At("class") || At("shared")) { declaration = ParseStruct(exported); }
                else if (At("enum")) { declaration = ParseEnum(exported); }
                else if (At("interface")) { declaration = ParseInterface(exported); }
                else if (At("extension")) { declaration = ParseExtension(exported); }
                else
                {
                    var start = Current.Span.Start;
                    var end = source.Text.IndexOf('\n', start);
                    throw Error(new(start, (end < 0 ? source.Text.Length : end) - start),
                        "code can't run outside a function", "move this line into \u0060main\u0060; nothing runs before \u0060main\u0060 starts", "CHI0006");
                }
                declarations.Add(declaration with { Attributes = attributes });
            }
            EndStatement();
        }
    }

    private static Diagnostic[] Distinct(List<Diagnostic> found) =>
        found.DistinctBy(diagnostic => (diagnostic.Span, diagnostic.Message)).OrderBy(diagnostic => diagnostic.Span.Start).ToArray();

    // Runs `parse`; on a syntax error, records it, restores the parser's nesting counters and
    // skips ahead with `skip` from where `parse` started. Errors at the end of the source go to the
    // enclosing construct unless `always`.
    private void Recovering(Action parse, Action<int> skip, bool always = false)
    {
        var saved = (recursion, expressionNesting, switchArmDepth);
        var start = position;
        try { parse(); }
        catch (CompilationException error) when (always || Current.Kind != TokenKind.End)
        {
            errors.Add(error.Diagnostic);
            (recursion, expressionNesting, switchArmDepth) = saved;
            skip(start);
        }
    }

    private int Column(Token token) => token.Span.Start - (token.Span.Start == 0 ? 0 : source.Text.LastIndexOf('\n', token.Span.Start - 1) + 1);

    // After a broken statement or member: the rest of it, brackets included, up to a line that
    // isn't indented further than where it started, or the `}` that closes the enclosing block.
    private void SkipStatement(int start)
    {
        var column = Column(tokens[start]);
        position = start;
        var depth = 0;
        while (Current.Kind != TokenKind.End)
        {
            var token = Current;
            if (token.Kind is TokenKind.Newline or TokenKind.Semicolon && position > start)
            {
                var next = position;
                while (tokens[next].Kind is TokenKind.Newline or TokenKind.Semicolon) { next++; }
                var following = tokens[next];
                if (depth == 0 || following.Kind == TokenKind.End || Column(following) <= column && following.Text is not ("}" or ")" or "]"))
                {
                    position = next;
                    return;
                }
            }
            else if (token.Text is "{" or "(" or "[") { depth++; }
            else if (token.Text is "}" or ")" or "]")
            {
                if (depth == 0 && token.Text == "}") { return; }
                depth = Math.Max(0, depth - 1);
            }
            position++;
        }
    }

    // After a broken top-level declaration: the next unindented line that starts one.
    private void SkipToDeclaration(int start)
    {
        position = start + 1;
        while (Current.Kind != TokenKind.End)
        {
            var lineStart = tokens[position - 1].Kind is TokenKind.Newline or TokenKind.Semicolon;
            var declaration = Current.Text is "function" or "export" or "struct" or "class" or "shared" or "enum" or "interface" or "extension" or "var" or "mut" or "import" or "@" ||
                Current.Text == "test" && Peek(1).Kind == TokenKind.String;
            if (lineStart && Column(Current) == 0 && declaration) { return; }
            position++;
        }
    }

    private IReadOnlyList<AttributeSyntax> ParseAttributes()
    {
        var attributes = new List<AttributeSyntax>();
        while (At("@"))
        {
            var start = Take();
            var name = Identifier();
            var arguments = new List<Literal>();
            if (Match("("))
            {
                if (!At(")"))
                {
                    do
                    {
                        var negative = Match("-");
                        var literal = ReadLiteral(Take());
                        if (negative && literal is IntegerLiteral integer) { literal = new IntegerLiteral(-integer.Value); }
                        arguments.Add(literal);
                    } while (Match(","));
                }
                Expect(")");
            }
            attributes.Add(new(name.Text, arguments, new(start.Span.Start, name.Span.Start + name.Span.Length - start.Span.Start)));
            if (Current.Kind is not (TokenKind.Newline or TokenKind.Semicolon)) { throw Error(Current.Span, "an attribute goes on its own line", "put the declaration on the next line"); }
            SkipLines();
        }
        return attributes;
    }

    private ImportSyntax ParseImport()
    {
        var start = Expect("import");
        var names = new List<Token>();
        if (Match("{"))
        {
            SkipLines();
            do { names.Add(Identifier()); SkipLines(); } while (MoreItems("}"));
            Expect("}");
            Expect("from");
        }
        var module = ReadPath();
        var alias = Match("as") ? Identifier().Text : null;
        if (names.Count != 0 && alias is not null) { throw Error(start.Span, "a selective import can't have a module alias", "alias a whole module instead"); }
        return new(module, alias, names, start.Span);
    }

    private VariableDeclaration ParseVariable(bool exported = false)
    {
        var mutable = Match("mut");
        Expect("var");
        var name = Identifier();
        TypeSyntax? type = null;
        Expression? value = null;
        if (Match(":=")) { SkipLines(); value = ParseExpression(); }
        else if (Match(":"))
        {
            type = ParseType();
            if (Match("=")) { SkipLines(); value = ParseExpression(); }
        }
        else
        {
            var initializer = At("=") ? RestOfStatement(Current.Span.Start + 1) : "value";
            throw Error(Current.Span, "a \u0060var\u0060 needs either a type or \u0060:=\u0060",
                $"write \u0060var {name.Text} := {initializer}\u0060 to let the compiler infer the type, or \u0060var {name.Text}: int = {initializer}\u0060", "CHI0001");
        }
        return new(name.Text, mutable, type, value, exported, name.Span);
    }

    private FunctionDeclaration ParseFunction(bool exported = false)
    {
        Expect("function");
        var name = Identifier();
        var typeParameters = ParseTypeParameters();
        var parameters = ParseParameters();
        TypeSyntax? returnType = null;
        var errors = new List<TypeSyntax>();
        if (Match(":")) { returnType = ParseType(functionReturn: true); while (Match("or")) { errors.Add(ParseType()); } }
        if (At("throws")) { RejectForeignKeyword(); }
        var (body, expression) = ParseBody();
        return new(name.Text, parameters, returnType, errors, body, expression, exported, name.Span) { TypeParameters = typeParameters };
    }

    // Whether a `{` starts an object literal rather than a block: `{ name: value` or `{ name, other`, on one
    // line or several, and with `alone` also `{ name }`, which could be a lambda's block. `name: for` is a loop.
    private bool AtObject(bool alone)
    {
        int Next(int index) { while (Peek(index).Kind == TokenKind.Newline) { index++; } return index; }
        if (!At("{")) { return false; }
        var name = Next(1);
        if (Peek(name).Kind != TokenKind.Identifier) { return false; }
        return Peek(name + 1).Text == "," || alone && Peek(Next(name + 1)).Text == "}" || Peek(name + 1).Text == ":" && Peek(name + 2).Text is not ("for" or "while" or "do");
    }

    private (BlockStatement? Body, Expression? Expression) ParseBody()
    {
        if (At("=>") || Current.Kind == TokenKind.Newline && NextAfterLines("=>"))
        {
            SkipLines();
            Take();
            SkipLines();
            if (AtObject(alone: true))
            {
                throw Error(Current.Span, "an object literal right after \u0060=>\u0060 needs parentheses", "wrap it in parentheses: \u0060=> ({ field: value })\u0060", "CHI0028");
            }
            return (null, ParseExpression());
        }
        if (At("{") || Current.Kind == TokenKind.Newline && NextAfterLines("{")) { return (ParseBlock(), null); }
        return (null, null);
    }

    private IReadOnlyList<TypeParameterSyntax> ParseTypeParameters()
    {
        var result = new List<TypeParameterSyntax>();
        if (!Match("<")) { return result; }
        do
        {
            var name = Identifier();
            var constraints = new List<TypeSyntax>();
            if (Match("impl")) { do { constraints.Add(ParseType()); } while (Match("&")); }
            result.Add(new(name.Text, constraints, name.Span));
        } while (Match(","));
        ExpectGreater();
        return result;
    }

    private void ExpectGreater()
    {
        if (Match(">")) { return; }
        if (Current.Text is ">>" or ">=" or ">>=")
        {
            var token = Current;
            tokens[position] = token with { Text = token.Text[1..], Span = new(token.Span.Start + 1, token.Span.Length - 1) };
            return;
        }
        Expect(">");
    }

    private IReadOnlyList<ParameterSyntax> ParseParameters(bool lambda = false)
    {
        Expect("(");
        expressionNesting++;
        SkipLines();
        var parameters = new List<ParameterSyntax>();
        if (!At(")"))
        {
            do
            {
                SkipLines();
                var mutable = Match("mut");
                var name = Identifier();
                TypeSyntax? type = null;
                if (Match(":")) { type = ParseType(); }
                else if (!lambda) { throw Error(Current.Span, "a function parameter needs a written type", $"write \u0060{name.Text}: int\u0060 or another type"); }
                var value = Match("=") ? ParseExpression() : null;
                parameters.Add(new(name.Text, type, mutable, value, name.Span));
                SkipLines();
            } while (MoreItems(")"));
        }
        Expect(")");
        expressionNesting--;
        return parameters;
    }

    private StructDeclaration ParseStruct(bool exported)
    {
        var start = Current;
        var shared = Match("shared");
        var isClass = Match("class");
        if (shared && !isClass) { throw Error(start.Span, "only classes can be shared", "write \u0060shared class\u0060"); }
        if (!isClass) { Expect("struct"); }
        var name = Identifier();
        var typeParameters = ParseTypeParameters();
        var implements = ParseImplements();
        SkipLines();
        Expect("{");
        var fields = new List<FieldSyntax>();
        var members = new List<FunctionDeclaration>();
        var statics = new List<VariableDeclaration>();
        SkipLines();
        while (!At("}"))
        {
            if (Current.Kind == TokenKind.End) { throw Error(Current.Span, "type body isn't closed", "add \u0060}\u0060"); }
            Recovering(() =>
            {
                ParseMember(fields, members, statics, isClass, abstractMethods: false);
                EndStatement();
            }, SkipStatement);
        }
        Expect("}");
        return new(name.Text, fields, implements.Any(IsErrorInterface), exported, name.Span)
        { TypeParameters = typeParameters, Implements = implements, Members = members, Statics = statics, IsClass = isClass, IsShared = shared };
    }

    private void ParseMember(List<FieldSyntax>? fields, List<FunctionDeclaration> members, List<VariableDeclaration> statics, bool isClass, bool abstractMethods)
    {
        RejectForeignKeyword();
        var attributes = ParseAttributes();
        var isPrivate = Match("private");
        var isStatic = Match("static");
        if (At("var") || At("mut") && Peek(1).Text == "var")
        {
            if (!isStatic) { throw Error(Current.Span, "fields don't use \u0060var\u0060", "write \u0060name: Type\u0060 for a field, or \u0060static var\u0060 for a type-level variable"); }
            statics.Add(ParseVariable() with { Private = isPrivate, Attributes = attributes });
            return;
        }
        if (At("constructor") || At("destructor"))
        {
            var token = Take();
            if (isStatic) { throw Error(token.Span, $"a {token.Text} can't be static", "remove \u0060static\u0060"); }
            var parameters = ParseParameters();
            if (token.Text == "destructor" && parameters.Count != 0) { throw Error(token.Span, "a destructor takes no parameters", "write \u0060destructor()\u0060"); }
            var body = ParseBlock();
            members.Add(new FunctionDeclaration(token.Text, parameters, null, [], body, null, false, token.Span)
            { Kind = token.Text == "constructor" ? FunctionKind.Constructor : FunctionKind.Destructor, Private = isPrivate, Attributes = attributes });
            return;
        }
        var weak = Match("weak");
        var mutable = Match("mut");
        var name = Identifier();
        if (At("(") || At("<"))
        {
            if (weak) { throw Error(name.Span, "only fields can be weak", "remove \u0060weak\u0060"); }
            var typeParameters = ParseTypeParameters();
            var parameters = ParseParameters();
            TypeSyntax? returnType = null;
            var errors = new List<TypeSyntax>();
            if (Match(":")) { returnType = ParseType(functionReturn: true); while (Match("or")) { errors.Add(ParseType()); } }
            var (body, expression) = ParseBody();
            if (body is null && expression is null && !abstractMethods) { throw Error(name.Span, "this method needs a body", "add a block or \u0060=> expression\u0060"); }
            members.Add(new FunctionDeclaration(name.Text, parameters, returnType, errors, body, expression, false, name.Span)
            { Kind = FunctionKind.Method, Mutating = mutable, Static = isStatic, Private = isPrivate, TypeParameters = typeParameters, Attributes = attributes });
            return;
        }
        Expect(":");
        var type = ParseType();
        // `name: Type` followed by a block is a computed property with statements (11.5).
        if (At("{") || Current.Kind == TokenKind.Newline && NextAfterLines("{"))
        {
            if (weak || mutable) { throw Error(name.Span, "a computed property can't be weak or mutable", "remove the modifier"); }
            var block = ParseBlock();
            members.Add(new FunctionDeclaration(name.Text, [], type, [], block, null, false, name.Span)
            { Kind = FunctionKind.Property, Private = isPrivate, Static = isStatic, Attributes = attributes });
            return;
        }
        if (Match("=>"))
        {
            if (weak || mutable) { throw Error(name.Span, "a computed property can't be weak or mutable", "remove the modifier"); }
            SkipLines();
            var value = ParseExpression();
            members.Add(new FunctionDeclaration(name.Text, [], type, [], null, value, false, name.Span)
            { Kind = FunctionKind.Property, Private = isPrivate, Static = isStatic, Attributes = attributes });
            return;
        }
        if (isStatic) { throw Error(name.Span, "type-level variables are declared with \u0060static var\u0060", "write \u0060static var name: Type = value\u0060"); }
        if (fields is null)
        {
            if (abstractMethods) { members.Add(new FunctionDeclaration(name.Text, [], type, [], null, null, false, name.Span) { Kind = FunctionKind.Property }); return; }
            throw Error(name.Span, "this declaration can't add stored fields", "use a computed property, \u0060name: Type => expression\u0060");
        }
        if (mutable && !isClass) { throw Error(name.Span, "struct fields don't use \u0060mut\u0060", "a struct field can change when the struct value can; use \u0060mut\u0060 fields in classes"); }
        if (weak && !isClass) { throw Error(name.Span, "only class fields can be weak", "use a class, or remove \u0060weak\u0060"); }
        Expression? defaultValue = null;
        if (Match("=")) { SkipLines(); defaultValue = ParseExpression(); }
        fields.Add(new(name.Text, type, defaultValue, name.Span) { Private = isPrivate, Mutable = mutable, Weak = weak });
    }

    private EnumDeclaration ParseEnum(bool exported)
    {
        Expect("enum");
        var name = Identifier();
        var typeParameters = ParseTypeParameters();
        TypeSyntax? rawType = Match(":") ? ParseType() : null;
        var implements = ParseImplements();
        SkipLines();
        Expect("{");
        SkipLines();
        var cases = new List<EnumCaseSyntax>();
        while (!At("}") && !IsEnumMember())
        {
            if (Current.Kind == TokenKind.End) { throw Error(Current.Span, "enum body isn't closed", "add \u0060}\u0060"); }
            var item = Identifier();
            var fields = new List<FieldSyntax>();
            if (Match("("))
            {
                expressionNesting++;
                SkipLines();
                if (!At(")"))
                {
                    do
                    {
                        SkipLines();
                        var field = Identifier();
                        Expect(":");
                        fields.Add(new(field.Text, ParseType(), null, field.Span));
                        SkipLines();
                    } while (MoreItems(")"));
                }
                Expect(")");
                expressionNesting--;
            }
            Expression? raw = null;
            if (Match("=")) { SkipLines(); raw = ParseExpression(); }
            cases.Add(new(item.Text, fields, item.Span) { RawValue = raw });
            Match(",");
            EndStatement();
        }
        var members = new List<FunctionDeclaration>();
        var statics = new List<VariableDeclaration>();
        while (!At("}"))
        {
            if (Current.Kind == TokenKind.End) { throw Error(Current.Span, "enum body isn't closed", "add \u0060}\u0060"); }
            Recovering(() =>
            {
                ParseMember(null, members, statics, false, abstractMethods: false);
                EndStatement();
            }, SkipStatement);
        }
        Expect("}");
        return new(name.Text, cases, implements.Any(IsErrorInterface), exported, name.Span)
        { TypeParameters = typeParameters, Implements = implements, RawType = rawType, Members = members, Statics = statics };
    }

    // A member has a return type, `=>` or a block after its name; a case has none of these (12.4).
    private bool IsEnumMember()
    {
        if (Current.Text is "@" or "private" or "static" or "mut" or "constructor" or "destructor") { return true; }
        if (Current.Kind != TokenKind.Identifier) { return false; }
        if (Peek(1).Text is ":" or "<" or "=>") { return true; }
        if (Peek(1).Text != "(") { return false; }
        var index = position + 1;
        var depth = 0;
        for (; index < tokens.Count; index++)
        {
            if (tokens[index].Text == "(") { depth++; }
            if (tokens[index].Text == ")" && --depth == 0) { break; }
        }
        index++;
        if (index < tokens.Count && tokens[index].Text is ":" or "=>") { return true; }
        while (index < tokens.Count && tokens[index].Kind == TokenKind.Newline) { index++; }
        return index < tokens.Count && tokens[index].Text == "{";
    }

    private InterfaceDeclaration ParseInterface(bool exported)
    {
        Expect("interface");
        var name = Identifier();
        var typeParameters = ParseTypeParameters();
        SkipLines();
        Expect("{");
        SkipLines();
        var members = new List<FunctionDeclaration>();
        var statics = new List<VariableDeclaration>();
        while (!At("}"))
        {
            if (Current.Kind == TokenKind.End) { throw Error(Current.Span, "interface body isn't closed", "add \u0060}\u0060"); }
            Recovering(() =>
            {
                ParseMember(null, members, statics, false, abstractMethods: true);
                EndStatement();
            }, SkipStatement);
        }
        Expect("}");
        if (statics.Count != 0) { throw Error(statics[0].Span, "interfaces can't declare variables", "move the variable into an implementing type"); }
        var properties = members.Where(member => member.Kind == FunctionKind.Property && member.ExpressionBody is null && member.Body is null)
            .Select(member => new FieldSyntax(member.Name, member.ReturnType!, null, member.Span)).ToArray();
        return new(name.Text, typeParameters, members.Where(member => member.Kind != FunctionKind.Property || member.ExpressionBody is not null || member.Body is not null).ToArray(),
            properties, exported, name.Span);
    }

    private ExtensionDeclaration ParseExtension(bool exported)
    {
        var start = Expect("extension");
        var target = ParseType();
        var implements = ParseImplements();
        SkipLines();
        Expect("{");
        SkipLines();
        var members = new List<FunctionDeclaration>();
        var statics = new List<VariableDeclaration>();
        while (!At("}"))
        {
            if (Current.Kind == TokenKind.End) { throw Error(Current.Span, "extension body isn't closed", "add \u0060}\u0060"); }
            Recovering(() =>
            {
                ParseMember(null, members, statics, false, abstractMethods: false);
                EndStatement();
            }, SkipStatement);
        }
        Expect("}");
        return new(target, implements, members, statics, exported, start.Span);
    }

    private IReadOnlyList<TypeSyntax> ParseImplements()
    {
        var result = new List<TypeSyntax>();
        if (!Match("impl")) { return result; }
        do { result.Add(ParseType()); } while (Match(","));
        return result;
    }
    private static bool IsErrorInterface(TypeSyntax type) => type is NamedTypeSyntax { Name: "Error", Arguments.Count: 0 };

    private int typeDepth;
    private TypeSyntax ParseType(bool functionReturn = false)
    {
        if (++typeDepth > 256) { throw Error(Current.Span, "type is too deeply nested", "use a simpler type"); }
        try { return ParseTypeCore(functionReturn); }
        finally { typeDepth--; }
    }
    private TypeSyntax ParseTypeCore(bool functionReturn)
    {
        TypeSyntax type;
        if (Match("("))
        {
            var start = Previous.Span;
            var elements = new List<(string? Name, TypeSyntax Type)>();
            SkipLines();
            if (!At(")"))
            {
                do
                {
                    SkipLines();
                    string? label = null;
                    if (Current.Kind == TokenKind.Identifier && Peek(1).Text == ":") { label = Take().Text; Take(); }
                    elements.Add((label, ParseType()));
                    SkipLines();
                } while (MoreItems(")"));
            }
            Expect(")");
            var arrow = position;
            TypeSyntax? result = null;
            var errors = new List<TypeSyntax>();
            if (Match("=>"))
            {
                try
                {
                    result = ParseType();
                    while (Match("or")) { errors.Add(ParseType()); }
                    if (functionReturn && elements.Count >= 2)
                    {
                        var next = position;
                        while (tokens[next].Kind == TokenKind.Newline) { next++; }
                        if (tokens[next].Text is not ("=>" or "{" or "or")) { result = null; position = arrow; }
                    }
                }
                catch (CompilationException) when (functionReturn && elements.Count >= 2)
                { result = null; position = arrow; }
            }
            if (result is not null)
            {
                if (elements.Any(element => element.Name is not null)) { throw Error(start, "function type parameters have no labels", "write parameter types without labels"); }
                type = new FunctionTypeSyntax(elements.Select(element => element.Type).ToArray(), result, errors, start);
            }
            else
            {
                if (elements.Count == 1 && elements[0].Name is null && elements[0].Type is FunctionTypeSyntax)
                { type = elements[0].Type; }
                else
                {
                    if (elements.Count < 2) { throw Error(start, "a tuple type needs at least two elements", "write the element type directly, or add another element"); }
                    type = new TupleTypeSyntax(elements, start);
                }
            }
        }
        else
        {
            var start = Current.Span;
            var name = ReadPath();
            var arguments = new List<TypeSyntax>();
            if (Match("<"))
            {
                do { arguments.Add(ParseType()); } while (Match(","));
                ExpectGreater();
            }
            type = new NamedTypeSyntax(name, arguments, start);
        }
        for (var suffixes = 0; ; suffixes++)
        {
            if (suffixes > 256) { throw Error(Current.Span, "type is too deeply nested", "use a simpler type"); }
            if (Match("?")) { type = new OptionalTypeSyntax(type, type.Span); }
            else if (At("*") && Previous.Span.Start + Previous.Span.Length == Current.Span.Start) { Take(); type = new PointerTypeSyntax(type, type.Span); }
            else if (At("[") && (Peek(1).Text == "]" || Peek(1).Kind == TokenKind.Integer && Peek(2).Text == "]"))
            {
                Take();
                if (Match("]")) { type = new ListTypeSyntax(type, type.Span); continue; }
                var count = Take();
                Expect("]");
                if (ReadLiteral(count) is not IntegerLiteral { Value: var length } || length < 0 || length > int.MaxValue)
                { throw Error(count.Span, "a fixed-size array needs a non-negative length", "write a length such as \u0060u8[64]\u0060"); }
                type = new ArrayTypeSyntax(type, (int)length, type.Span);
            }
            else { return type; }
        }
    }

    private BlockStatement ParseBlock()
    {
        SkipLines();
        var start = Expect("{");
        var savedNesting = expressionNesting;
        expressionNesting = 0;
        if (++recursion > 256) { throw Error(start.Span, "block nesting is too deep", "split the code into functions"); }
        var statements = new List<Statement>();
        SkipLines();
        while (!At("}"))
        {
            if (Current.Kind == TokenKind.End) { throw Error(Current.Span, "block isn't closed", "add \u0060}\u0060"); }
            Recovering(() =>
            {
                statements.Add(ParseStatement());
                EndStatement();
            }, SkipStatement);
        }
        Expect("}");
        recursion--;
        expressionNesting = savedNesting;
        return new(statements, start.Span);
    }

    private Statement ParseStatement(string? label = null)
    {
        RejectForeignKeyword();
        var start = Current;
        if (At("{")) { return ParseBlock(); }
        if (At("var") || At("mut"))
        {
            if (At("var") && Peek(1).Text == "(" || At("mut") && Peek(1).Text == "var" && Peek(2).Text == "(")
            {
                var mutable = Match("mut");
                Expect("var"); Expect("(");
                var names = new List<Token>();
                do { SkipLines(); names.Add(Identifier()); SkipLines(); } while (MoreItems(")"));
                Expect(")"); Expect(":="); SkipLines();
                if (names.Count < 2) { throw Error(start.Span, "tuple destructuring needs at least two names", "declare one variable directly"); }
                return new DestructureStatement(names, mutable, ParseExpression(), start.Span);
            }
            return new VariableStatement(ParseVariable());
        }
        if (At("function")) { return new FunctionStatement(ParseFunction()); }
        if (Match("return"))
        {
            var value = Current.Kind is TokenKind.Newline or TokenKind.Semicolon or TokenKind.RightBrace or TokenKind.End ? null : ParseExpression();
            return new ReturnStatement(value, start.Span);
        }
        if (At("if")) { return ParseIf(); }
        if (Match("while")) { var condition = Parenthesized(); return new WhileStatement(condition, ParseBlock(), false, label, start.Span); }
        if (Match("do"))
        {
            var body = ParseBlock();
            SkipLines();
            Expect("while");
            return new WhileStatement(Parenthesized(), body, true, label, start.Span);
        }
        if (Match("for"))
        {
            Expect("(");
            List<Token>? names = null;
            Token name;
            if (Match("("))
            {
                names = [];
                do { SkipLines(); names.Add(Identifier()); SkipLines(); } while (MoreItems(")"));
                Expect(")");
                if (names.Count < 2) { throw Error(start.Span, "tuple destructuring needs at least two names", "use one loop variable"); }
                name = names[0];
            }
            else { name = Identifier(); }
            var index = Match(",") ? Identifier().Text : null;
            Expect("in");
            expressionNesting++;
            var collection = ParseExpression();
            SkipLines();
            Expect(")");
            expressionNesting--;
            return new ForStatement(names is null ? name.Text : "(tuple)", index, collection, ParseBlock(), label, start.Span) { Names = names };
        }
        if (Match("lock"))
        {
            Expect("(");
            var names = new List<Token>();
            do { SkipLines(); names.Add(Identifier()); SkipLines(); } while (Match(","));
            Expect(")");
            return new LockStatement(names, ParseBlock(), start.Span);
        }
        if (Match("unsafe"))
        {
            unsafeDepth++;
            try { return new UnsafeStatement(ParseBlock(), start.Span); }
            finally { unsafeDepth--; }
        }
        if (Match("defer"))
        {
            var body = NextAfterLines("{") ? ParseBlock() : ParseStatement();
            if (body is VariableStatement or DestructureStatement or FunctionStatement)
            { throw Error(body.Span, "`defer` runs its statement when the block ends, so a declaration there would be gone at once", "declare it before `defer`, and defer what uses it"); }
            return new DeferStatement(body, start.Span);
        }
        if (Match("break") || Match("continue"))
        {
            var isBreak = Previous.Text == "break";
            var target = Current.Kind == TokenKind.Identifier ? Take().Text : null;
            return new JumpStatement(isBreak, target, start.Span);
        }
        if (Match("try")) { return ParseTry(start); }
        if (Match("switch"))
        {
            var subject = Parenthesized();
            return new SwitchStatement(subject, ParseSwitchArms(false), start.Span);
        }
        if (Current.Kind == TokenKind.Identifier && Peek(1).Text == ":" && Peek(2).Text is "while" or "for" or "do")
        {
            var loopLabel = Take().Text;
            Take();
            return ParseStatement(loopLabel);
        }
        var expression = ParseExpression();
        if (AssignmentOperators.Contains(Current.Text))
        {
            var op = Take().Text;
            SkipLines();
            return new AssignmentStatement(expression, op, ParseExpression(), expression.Span);
        }
        return new ExpressionStatement(expression, expression.Span);
    }

    // `before` is how many `if`s came before this one, each in the `else` of the last.
    private IfStatement ParseIf(int before = 0)
    {
        var start = Expect("if");
        if (before > 256) { throw Error(start.Span, "too many `else if`s in a row", "use a `switch`, or split the code into functions"); }
        var condition = Parenthesized();
        var then = ParseBlock();
        Statement? otherwise = null;
        if (NextAfterLines("else"))
        {
            SkipLines();
            Take();
            otherwise = At("if") ? ParseIf(before + 1) : ParseBlock();
        }
        return new(condition, then, otherwise, start.Span);
    }

    private TryStatement ParseTry(Token start)
    {
        var body = ParseBlock();
        var catches = new List<CatchSyntax>();
        while (NextAfterLines("catch"))
        {
            SkipLines();
            var catchToken = Take();
            string? name = null;
            TypeSyntax? type = null;
            if (Match("(")) { name = Identifier().Text; Expect(":"); type = ParseType(); Expect(")"); }
            catches.Add(new(name, type, ParseBlock(), catchToken.Span));
        }
        BlockStatement? finallyBlock = null;
        if (NextAfterLines("finally")) { SkipLines(); Take(); finallyBlock = ParseBlock(); }
        if (catches.Count == 0 && finallyBlock is null) { throw Error(start.Span, "a \u0060try\u0060 needs a \u0060catch\u0060 or \u0060finally\u0060", "add a handler or a \u0060finally\u0060 block", "CHI0034"); }
        return new(body, catches, finallyBlock, start.Span);
    }

    private Expression Parenthesized()
    {
        Expect("(");
        expressionNesting++;
        var expression = ParseExpression();
        SkipLines();
        if (AssignmentOperators.Contains(Current.Text)) { throw Error(Current.Span, "assignment is a statement and can't be used as an expression", "use \u0060==\u0060 for comparison, or a separate assignment statement", "CHI0029"); }
        Expect(")");
        expressionNesting--;
        return expression;
    }

    // A `guard` ends at its switch arm's `=>`, so it isn't a lambda even where it looks like one, as
    // in `x when ready => ...`.
    private Expression ParseExpression(int minimum = 0, bool guard = false)
    {
        if (++recursion > 256) { throw Error(Current.Span, "expression nesting is too deep", "split it into smaller expressions"); }
        if (expressionNesting > 0) { SkipLines(); }
        Expression left;
        if (minimum == 0 && !guard && IsLambda()) { left = ParseLambda(); }
        else if (Current.Text is "-" or "!" or "~" or "+" or "await" or "spawn" or "&" or "*")
        {
            var op = Take();
            SkipLines();
            left = new UnaryExpression(op.Text, ParseExpression(14), op.Span);
        }
        else if (Match("throw")) { var start = Previous; SkipLines(); left = new ThrowExpression(ParseExpression(), start.Span); }
        else { left = ParsePrimary(); }
        left = ParsePostfix(left);
        while (true)
        {
            ContinueExpressionLine();
            if (At("is") && minimum <= 5)
            {
                var test = Take();
                SkipLines();
                left = new IsExpression(left, ParsePattern(), test.Span);
                continue;
            }
            if (!Precedence.TryGetValue(Current.Text, out var precedence) || precedence < minimum) { break; }
            var op = Take();
            SkipLines();
            if (op.Text == "as") { left = new CastExpression(left, ParseType(), op.Span); continue; }
            var right = ParseExpression(op.Text == "??" ? precedence : precedence + 1);
            left = new BinaryExpression(left, op.Text, right, left.Span);
            if (precedence is 4 or 5 or 6 && Precedence.TryGetValue(Current.Text, out var next) && next == precedence)
            {
                throw Error(Current.Span, "comparisons and ranges can't be chained", "combine separate comparisons with \u0060&&\u0060");
            }
        }
        if (minimum == 0 && Match("?"))
        {
            SkipLines();
            var then = ParseExpression();
            Expect(":");
            SkipLines();
            left = new ConditionalExpression(left, then, ParseExpression(guard: guard), left.Span);
        }
        recursion--;
        return left;
    }

    private bool LooksLikeTypeArguments()
    {
        var depth = 0;
        for (var index = position; index < tokens.Count; index++)
        {
            var text = tokens[index].Text;
            if (text == "<") { depth++; continue; }
            if (text is ">" or ">>")
            {
                depth -= text.Length;
                if (depth <= 0) { return depth == 0 && index + 1 < tokens.Count && tokens[index + 1].Text == "("; }
                continue;
            }
            if (tokens[index].Kind != TokenKind.Identifier && text is not ("," or "." or "?" or "[" or "]" or "*")) { return false; }
        }
        return false;
    }

    private Expression ParsePrimary()
    {
        RejectForeignKeyword();
        var token = Current;
        if (token.Kind is TokenKind.String or TokenKind.Integer or TokenKind.Float or TokenKind.Character || token.Text is "true" or "false" or "null")
        {
            Take();
            if (token.Pieces is not null)
            {
                return new InterpolationExpression(token.Pieces.Select(piece =>
                {
                    if (piece.Tokens is null) { return (Expression)new LiteralExpression(new TextLiteral(piece.Text!), piece.Span); }
                    var parser = new Parser(source, piece.Tokens) { expressionNesting = 1 };
                    var expression = parser.ParseExpression();
                    parser.SkipLines();
                    if (parser.Current.Kind != TokenKind.End) { throw Error(parser.Current.Span, "expected the end of the interpolation expression", "put a single expression inside the braces"); }
                    return expression;
                }).ToArray(), token.Span);
            }
            return new LiteralExpression(ReadLiteral(token), token.Span);
        }
        if (Match("("))
        {
            expressionNesting++;
            // A tuple's elements can be labeled, as in `(min: 1, max: 9)`; no expression starts with
            // a name and a colon, and a lambda's parameters were told apart before.
            var labels = new List<string?>();
            string? Label()
            {
                SkipLines();
                if (Current.Kind != TokenKind.Identifier || Peek(1).Text != ":") { return null; }
                var name = Take().Text;
                Take();
                return name;
            }
            labels.Add(Label());
            var first = ParseExpression();
            var elements = new List<Expression> { first };
            if (Match(","))
            {
                while (!At(")"))
                {
                    labels.Add(Label());
                    elements.Add(ParseExpression());
                    SkipLines();
                    if (!Match(",")) { break; }
                }
            }
            SkipLines();
            Expect(")");
            expressionNesting--;
            if (elements.Count == 1 && labels[0] is not null)
            { throw Error(token.Span, "a tuple has at least two elements", "remove the label, or add an element"); }
            return elements.Count == 1 ? first : new TupleExpression(elements, token.Span) { Labels = labels.Any(label => label is not null) ? labels : null };
        }
        if (Match("["))
        {
            expressionNesting++;
            SkipLines();
            if (Match(":"))
            {
                SkipLines();
                Expect("]");
                expressionNesting--;
                return new MapExpression([], token.Span);
            }
            var elements = new List<Expression>();
            var entries = new List<(Expression Key, Expression Value)>();
            if (!At("]"))
            {
                do
                {
                    SkipLines();
                    var item = ParseExpression();
                    SkipLines();
                    if (entries.Count > 0 || elements.Count == 0 && At(":"))
                    {
                        Expect(":");
                        SkipLines();
                        entries.Add((item, ParseExpression()));
                    }
                    else { elements.Add(item); }
                    SkipLines();
                } while (MoreItems("]"));
            }
            Expect("]");
            expressionNesting--;
            return entries.Count > 0 ? new MapExpression(entries, token.Span) : new ListExpression(elements, token.Span);
        }
        if (Match("{")) { return ParseObjectLiteral(token); }
        if (Match(".")) { var name = Identifier(); return new MemberExpression(null, name.Text, false, token.Span); }
        if (Match("switch")) { return new SwitchExpression(Parenthesized(), ParseSwitchArms(true), token.Span); }
        if (token.Kind == TokenKind.Identifier) { Take(); return new NameExpression(token.Text, token.Span); }
        throw Error(token.Span, $"expected an expression, found \u0060{token.Text}\u0060", "check the expression syntax in chimera-spec.md");
    }

    private ObjectExpression ParseObjectLiteral(Token token)
    {
        expressionNesting++;
        var fields = new List<(Token Name, Expression Value)>();
        SkipLines();
        if (!At("}"))
        {
            do
            {
                SkipLines();
                var name = Identifier();
                var value = Match(":") ? ParseExpression() : new NameExpression(name.Text, name.Span);
                fields.Add((name, value));
                SkipLines();
            } while (MoreItems("}"));
        }
        Expect("}");
        expressionNesting--;
        return new ObjectExpression(fields, token.Span);
    }

    private Expression ParsePostfix(Expression expression)
    {
        while (true)
        {
            if (expressionNesting > 0) { SkipLines(); }
            else if (Current.Kind == TokenKind.Newline && NextAfterLines(".", "?.") && !LooksLikeSwitchArm()) { SkipLines(); }
            // `<` after a name is a type argument list only when its `>` is followed by `(`; otherwise it's "less than".
            if (At("<") && expression is NameExpression or MemberExpression && LooksLikeTypeArguments())
            {
                Take();
                var types = new List<TypeSyntax>();
                do { types.Add(ParseType()); } while (Match(","));
                ExpectGreater();
                expression = new TypeArgumentsExpression(expression, types, expression.Span);
                continue;
            }
            if (Match("("))
            {
                expressionNesting++;
                var args = new List<ArgumentSyntax>();
                SkipLines();
                if (!At(")"))
                {
                    do
                    {
                        SkipLines();
                        var start = Current.Span;
                        var mutable = Match("mut");
                        string? name = null;
                        if (Current.Kind == TokenKind.Identifier && Peek(1).Text == ":") { name = Take().Text; Take(); }
                        args.Add(new(name, mutable, ParseExpression(), start));
                        SkipLines();
                    } while (MoreItems(")"));
                }
                Expect(")");
                expressionNesting--;
                expression = new CallExpression(expression, args, expression.Span);
            }
            else if (Match(".") || Match("?."))
            {
                var optional = Previous.Text == "?.";
                var name = Identifier();
                expression = new MemberExpression(expression, name.Text, optional, expression.Span);
            }
            else if (At("with") && Peek(1).Text == "{")
            {
                var with = Take();
                Take();
                expression = new WithExpression(expression, ParseObjectLiteral(Previous), with.Span);
            }
            else if (Match("["))
            {
                expressionNesting++;
                var index = ParseExpression();
                SkipLines();
                Expect("]");
                expressionNesting--;
                expression = new IndexExpression(expression, index, expression.Span);
            }
            else { return expression; }
        }
    }

    private bool IsLambda()
    {
        if (Current.Kind == TokenKind.Identifier && Peek(1).Text == "=>") { return true; }
        if (!At("(")) { return false; }
        var depth = 0;
        var index = position;
        for (; index < tokens.Count; index++)
        {
            if (tokens[index].Text == "(") { depth++; }
            if (tokens[index].Text == ")" && --depth == 0) { break; }
        }
        if (index + 1 >= tokens.Count) { return false; }
        if (tokens[index + 1].Text == "=>") { return true; }
        if (tokens[index + 1].Text != ":") { return false; }
        for (index += 2; index < tokens.Count && tokens[index].Kind is not (TokenKind.Newline or TokenKind.End); index++)
        {
            if (tokens[index].Text == "=>") { return true; }
        }
        return false;
    }

    private LambdaExpression ParseLambda()
    {
        var start = Current.Span;
        IReadOnlyList<ParameterSyntax> parameters;
        if (At("(")) { parameters = ParseParameters(true); }
        else { var name = Identifier(); parameters = [new(name.Text, null, false, null, name.Span)]; }
        var result = Match(":") ? ParseType(functionReturn: true) : null;
        Expect("=>");
        SkipLines();
        if (AtObject(alone: false))
        {
            throw Error(Current.Span, "an object literal right after \u0060=>\u0060 needs parentheses", "wrap it in parentheses: \u0060value => ({ field: value })\u0060", "CHI0028");
        }
        return At("{") ? new(parameters, result, ParseBlock(), null, start) : new(parameters, result, null, ParseExpression(), start);
    }

    private IReadOnlyList<SwitchArmSyntax> ParseSwitchArms(bool expression)
    {
        SkipLines();
        Expect("{");
        var nesting = expressionNesting;
        expressionNesting = 0;
        switchArmDepth++;
        SkipLines();
        var arms = new List<SwitchArmSyntax>();
        while (!At("}"))
        {
            var start = Current.Span;
            var patterns = new List<PatternSyntax> { ParsePattern() };
            while (Match("or")) { patterns.Add(ParsePattern()); }
            var guard = Match("when") ? ParseExpression(guard: true) : null;
            Expect("=>");
            SkipLines();
            Expression? value = null;
            Statement? body = null;
            if (expression) { value = ParseExpression(); }
            else { body = ParseStatement(); }
            arms.Add(new(patterns, guard, value, body, start));
            Match(",");
            EndStatement();
        }
        Expect("}");
        switchArmDepth--;
        expressionNesting = nesting;
        return arms;
    }

    private PatternSyntax ParsePattern()
    {
        var start = Current;
        if (Match(".")) { return ParseCasePattern(null, start.Span); }
        if (Match("("))
        {
            var elements = new List<PatternSyntax>();
            do { SkipLines(); elements.Add(ParsePattern()); SkipLines(); } while (MoreItems(")"));
            Expect(")");
            if (elements.Count < 2) { throw Error(start.Span, "a tuple pattern needs at least two elements", "match the value directly"); }
            return new TuplePattern(elements, start.Span);
        }
        if (Current.Kind == TokenKind.Identifier && Current.Text is not ("true" or "false" or "null"))
        {
            var name = Take();
            if (Match(".")) { return ParseCasePattern(name.Text, name.Span); }
            return new BindingPattern(name.Text, name.Span);
        }
        var negative = Match("-");
        var literalToken = Take();
        var literal = ReadLiteral(literalToken);
        if (negative && literal is IntegerLiteral integer) { literal = new IntegerLiteral(-integer.Value); }
        if (Match("..<") || Match("..="))
        {
            var inclusive = Previous.Text == "..=";
            var endNegative = Match("-");
            var end = ReadLiteral(Take());
            if (endNegative && end is IntegerLiteral endInteger) { end = new IntegerLiteral(-endInteger.Value); }
            return new RangePattern(literal, end, inclusive, start.Span);
        }
        return new LiteralPattern(literal, start.Span);
    }

    private CasePattern ParseCasePattern(string? type, SourceSpan span)
    {
        var name = Identifier();
        var fields = new List<(string? Name, PatternSyntax Pattern)>();
        var rest = false;
        if (Match("("))
        {
            if (!At(")"))
            {
                do
                {
                    if (Match("..")) { rest = true; break; }
                    string? label = null;
                    if (Current.Kind == TokenKind.Identifier && Peek(1).Text == ":") { label = Take().Text; Take(); }
                    fields.Add((label, ParsePattern()));
                } while (Match(","));
            }
            if (rest && !At(")")) { throw Error(Current.Span, "`..` matches the remaining fields, so it comes last", "move `..` to the end of the pattern"); }
            Expect(")");
        }
        return new(type, name.Text, fields, span, rest);
    }

    private Literal ReadLiteral(Token token)
    {
        if (token.Kind == TokenKind.String) { return new TextLiteral(token.Value!); }
        if (token.Kind == TokenKind.Character) { return new CharacterLiteral(Rune.GetRuneAt(token.Value!, 0).Value); }
        if (token.Text is "true" or "false") { return new BooleanLiteral(token.Text == "true"); }
        if (token.Text == "null") { return new NullLiteral(); }
        if (token.Kind == TokenKind.Float)
        {
            if (!ValidSeparators(token.Text) || !double.TryParse(token.Text.Replace("_", "", StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            {
                throw Error(token.Span, "invalid floating-point literal", "write digits around the decimal point and a valid exponent");
            }
            return new FloatLiteral(number);
        }
        if (token.Kind == TokenKind.Integer)
        {
            var digits = token.Text;
            var radix = 10;
            if (digits.StartsWith("0x", StringComparison.Ordinal)) { radix = 16; digits = digits[2..]; }
            else if (digits.StartsWith("0b", StringComparison.Ordinal)) { radix = 2; digits = digits[2..]; }
            else if (digits.StartsWith("0o", StringComparison.Ordinal)) { radix = 8; digits = digits[2..]; }
            if (digits.Length == 0 || digits[0] == '_' || digits[^1] == '_' || digits.Contains("__", StringComparison.Ordinal))
            {
                throw Error(token.Span, "integer literal is invalid or doesn't fit its type", "use valid digits with separators between them");
            }
            BigInteger value = 0;
            foreach (var digit in digits.Where(character => character != '_'))
            {
                var decoded = digit is >= '0' and <= '9' ? digit - '0' : digit is >= 'a' and <= 'f' ? digit - 'a' + 10 : digit is >= 'A' and <= 'F' ? digit - 'A' + 10 : -1;
                if (decoded < 0 || decoded >= radix) { throw Error(token.Span, "invalid integer literal", "use valid digits for this number base"); }
                value = value * radix + decoded;
            }
            return new IntegerLiteral(value);
        }
        throw Error(token.Span, "expected a literal pattern", "use a literal, binding, range or enum case");
    }

    private static bool ValidSeparators(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '_' && (i == 0 || i == text.Length - 1 || !char.IsAsciiDigit(text[i - 1]) || !char.IsAsciiDigit(text[i + 1]))) { return false; }
        }
        return true;
    }

    private void ContinueExpressionLine()
    {
        if (expressionNesting > 0) { SkipLines(); }
        else if (Current.Kind == TokenKind.Newline && NextAfterLines(unsafeDepth > 0 ? UnsafeLineContinuations : LineContinuations.ToArray())) { SkipLines(); }
    }

    private bool LooksLikeSwitchArm()
    {
        if (switchArmDepth == 0) { return false; }
        var index = position;
        while (tokens[index].Kind == TokenKind.Newline) { index++; }
        var depth = 0;
        for (; index < tokens.Count && tokens[index].Kind is not (TokenKind.Newline or TokenKind.End); index++)
        {
            if (tokens[index].Text is "(" or "[") { depth++; }
            if (tokens[index].Text is ")" or "]") { depth--; }
            if (depth == 0 && tokens[index].Text is "=>" or "when") { return true; }
        }
        return false;
    }

    private void EndStatement()
    {
        if (Current.Kind is not (TokenKind.Newline or TokenKind.Semicolon or TokenKind.RightBrace or TokenKind.End))
        {
            throw Error(Current.Span, "expected the end of a statement", "put the next statement on a new line, or separate it with \u0060;\u0060");
        }
        SkipLines();
    }

    // What's written from `start`, in the current token, to where the statement ends, or its line; not a comment after it.
    private string RestOfStatement(int start)
    {
        var end = start;
        var depth = 0;
        for (var index = position; index < tokens.Count; index++)
        {
            var kind = tokens[index].Kind;
            if (kind is TokenKind.Newline or TokenKind.Semicolon or TokenKind.End || kind == TokenKind.RightBrace && depth == 0) { break; }
            depth += kind == TokenKind.LeftBrace ? 1 : kind == TokenKind.RightBrace ? -1 : 0;
            end = Math.Max(end, tokens[index].Span.Start + tokens[index].Span.Length);
        }
        return source.Text[start..end].Trim();
    }

    private void RejectForeignKeyword()
    {
        var token = Current;
        if (token.Text is "let" or "const")
        {
            var remaining = RestOfStatement(token.Span.Start + token.Text.Length);
            var name = remaining.Split(' ', '=')[0];
            var value = remaining.Contains('=') ? remaining[(remaining.IndexOf('=') + 1)..].Trim() : "value";
            throw Error(token.Span, $"Chimera doesn't use \u0060{token.Text}\u0060",
                $"use \u0060var {name} := {value}\u0060 for a value that doesn't change, or \u0060mut var {name} := {value}\u0060 for one that does", "CHI0004");
        }
        if (token.Text is "fn" or "func" or "def") { throw Error(token.Span, "Chimera uses \u0060function\u0060", "replace this keyword with \u0060function\u0060", "CHI0005"); }
        if (token.Text == "new") { throw Error(token.Span, "Chimera doesn't use \u0060new\u0060", "use a constructor call or an object literal", "CHI0039"); }
        if (token.Text == "throws" || (token.Text == "try" && Peek(1).Text != "{" && Peek(1).Kind != TokenKind.Newline))
        {
            throw Error(token.Span, "errors are inferred and \u0060try\u0060 is only a block", "use \u0060or ErrorType\u0060 for a contract and a \u0060try\u0060 block to handle errors", "CHI0040");
        }
    }

    private string ReadPath()
    {
        var name = Identifier().Text;
        while (Match(".")) { name += "." + Identifier().Text; }
        return name;
    }
    private Token Identifier()
    {
        if (Current.Kind != TokenKind.Identifier) { throw Error(Current.Span, "expected a name", "use an ASCII identifier"); }
        return Take();
    }
    private Token Peek(int offset) => tokens[Math.Min(position + offset, tokens.Count - 1)];
    private bool At(string text) => Current.Text == text;
    private bool Match(string text) { if (!At(text)) { return false; } position++; return true; }
    private Token Take() { var token = Current; if (token.Kind == TokenKind.End) { throw Error(token.Span, "unexpected end of source", "finish the declaration or expression"); } position++; return token; }
    private Token Expect(string text)
    {
        if (!At(text)) { throw Error(Current.Span, $"expected \u0060{text}\u0060, found \u0060{Current.Text}\u0060", "check the syntax in chimera-spec.md"); }
        return Take();
    }
    // A comma may be followed by a line break, and a trailing comma may end a list (7.9).
    private bool MoreItems(string close)
    {
        if (!Match(",")) { return false; }
        SkipLines();
        return !At(close);
    }
    private void SkipLines() { while (Current.Kind is TokenKind.Newline or TokenKind.Semicolon) { position++; } }
    private bool NextAfterLines(params string[] texts)
    {
        var index = position;
        while (tokens[index].Kind == TokenKind.Newline) { index++; }
        return texts.Contains(tokens[index].Text);
    }
    private CompilationException Unsupported(Token token, string feature) =>
        Error(token.Span, $"{feature} aren't implemented yet", "see the supported features in README.md", "CHI0098");
    private CompilationException Error(SourceSpan span, string message, string help, string code = "CHI0099") =>
        new(new(code, span, message, help), source);
}
