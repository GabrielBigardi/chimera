using System.Globalization;
using System.Numerics;
using System.Text;

namespace Chimera.Compiler;

public sealed class Parser
{
    private readonly SourceText source;
    private readonly IReadOnlyList<Token> tokens;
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

    public Parser(SourceText source) : this(source, new Lexer(source).Lex()) { }
    private Parser(SourceText source, IReadOnlyList<Token> tokens) { this.source = source; this.tokens = tokens; }

    public CompilationUnit Parse(bool requireMain = true, bool includeTests = false) => new([ParseModule("main")], requireMain, includeTests);

    public ModuleSyntax ParseModule(string name)
    {
        var imports = new List<ImportSyntax>();
        var declarations = new List<Declaration>();
        var tests = new List<TestDeclaration>();
        SkipLines();
        while (Current.Kind != TokenKind.End)
        {
            RejectForeignKeyword();
            if (At("import"))
            {
                if (declarations.Count != 0 || tests.Count != 0) { throw Error(Current.Span, "imports must come before declarations", "move this import to the start of the file"); }
                imports.Add(ParseImport());
            }
            else if (At("test") && Peek(1).Kind == TokenKind.String)
            {
                var start = Take();
                var testName = Take();
                if (testName.Pieces is not null) { throw Error(testName.Span, "a test name must be constant text", "use a string without interpolation"); }
                tests.Add(new(testName.Value!, ParseBlock(), start.Span));
            }
            else
            {
                var exported = Match("export");
                if (At("function")) { declarations.Add(ParseFunction(exported)); }
                else if (At("var") || At("mut")) { declarations.Add(ParseVariable(exported)); }
                else if (At("struct")) { declarations.Add(ParseStruct(exported)); }
                else if (At("enum")) { declarations.Add(ParseEnum(exported)); }
                else if (At("class") || At("interface") || At("extension") || At("shared") || At("@"))
                {
                    throw Unsupported(Current, "this declaration");
                }
                else
                {
                    var start = Current.Span.Start;
                    var end = source.Text.IndexOf('\n', start);
                    throw Error(new(start, (end < 0 ? source.Text.Length : end) - start),
                        "code can't run outside a function", "move this line into \u0060main\u0060; nothing runs before \u0060main\u0060 starts", "CHI0006");
                }
            }
            EndStatement();
        }
        return new(source, name, imports, declarations, tests);
    }

    private ImportSyntax ParseImport()
    {
        var start = Expect("import");
        var names = new List<Token>();
        if (Match("{"))
        {
            SkipLines();
            do { names.Add(Identifier()); SkipLines(); } while (Match(",") && !At("}"));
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
            var line = source.GetLine(name.Span).Text.Trim();
            var initializer = At("=") ? source.Text[(Current.Span.Start + 1)..].Split('\n')[0].Trim() : "value";
            throw Error(Current.Span, "a \u0060var\u0060 needs either a type or \u0060:=\u0060",
                $"write \u0060var {name.Text} := {initializer}\u0060 to let the compiler infer the type, or \u0060var {name.Text}: int = {initializer}\u0060", "CHI0001");
        }
        return new(name.Text, mutable, type, value, exported, name.Span);
    }

    private FunctionDeclaration ParseFunction(bool exported = false)
    {
        Expect("function");
        var name = Identifier();
        if (At("<")) { throw Unsupported(Current, "generic function declarations"); }
        var parameters = ParseParameters();
        TypeSyntax? returnType = null;
        var errors = new List<TypeSyntax>();
        if (Match(":")) { returnType = ParseType(functionReturn: true); while (Match("or")) { errors.Add(ParseType()); } }
        if (At("throws")) { RejectForeignKeyword(); }
        SkipLines();
        if (Match("=>"))
        {
            SkipLines();
            return new(name.Text, parameters, returnType, errors, null, ParseExpression(), exported, name.Span);
        }
        return new(name.Text, parameters, returnType, errors, ParseBlock(), null, exported, name.Span);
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
            } while (Match(",") && !At(")"));
        }
        Expect(")");
        expressionNesting--;
        return parameters;
    }

    private StructDeclaration ParseStruct(bool exported)
    {
        Expect("struct");
        var name = Identifier();
        var isError = ParseImplements();
        SkipLines();
        Expect("{");
        var fields = new List<FieldSyntax>();
        SkipLines();
        while (!At("}"))
        {
            var field = Identifier();
            if (At("(")) { throw Unsupported(field, "user-defined methods"); }
            Expect(":");
            var type = ParseType();
            if (At("=>")) { throw Unsupported(field, "computed properties"); }
            var value = Match("=") ? ParseExpression() : null;
            fields.Add(new(field.Text, type, value, field.Span));
            EndStatement();
        }
        Expect("}");
        return new(name.Text, fields, isError, exported, name.Span);
    }

    private EnumDeclaration ParseEnum(bool exported)
    {
        Expect("enum");
        var name = Identifier();
        var isError = ParseImplements();
        SkipLines();
        Expect("{");
        SkipLines();
        var cases = new List<EnumCaseSyntax>();
        while (!At("}"))
        {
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
                    } while (Match(",") && !At(")"));
                }
                Expect(")");
                expressionNesting--;
            }
            cases.Add(new(item.Text, fields, item.Span));
            Match(",");
            EndStatement();
        }
        Expect("}");
        return new(name.Text, cases, isError, exported, name.Span);
    }

    private bool ParseImplements()
    {
        if (!Match("impl")) { return false; }
        if (!Match("Error")) { throw Unsupported(Current, "user-defined interfaces"); }
        return true;
    }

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
                } while (Match(",") && !At(")"));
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
                Expect(">");
            }
            type = new NamedTypeSyntax(name, arguments, start);
        }
        while (true)
        {
            if (Match("?")) { type = new OptionalTypeSyntax(type, type.Span); }
            else if (Match("["))
            {
                if (!Match("]")) { throw Unsupported(Current, "fixed-size array types"); }
                type = new ListTypeSyntax(type, type.Span);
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
            statements.Add(ParseStatement());
            EndStatement();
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
                do { SkipLines(); names.Add(Identifier()); SkipLines(); } while (Match(",") && !At(")"));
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
            var name = Identifier();
            var index = Match(",") ? Identifier().Text : null;
            Expect("in");
            expressionNesting++;
            var collection = ParseExpression();
            SkipLines();
            Expect(")");
            expressionNesting--;
            return new ForStatement(name.Text, index, collection, ParseBlock(), label, start.Span);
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

    private IfStatement ParseIf()
    {
        var start = Expect("if");
        var condition = Parenthesized();
        var then = ParseBlock();
        Statement? otherwise = null;
        if (NextAfterLines("else"))
        {
            SkipLines();
            Take();
            otherwise = At("if") ? ParseIf() : ParseBlock();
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

    private Expression ParseExpression(int minimum = 0)
    {
        if (++recursion > 256) { throw Error(Current.Span, "expression nesting is too deep", "split it into smaller expressions"); }
        if (expressionNesting > 0) { SkipLines(); }
        Expression left;
        if (minimum == 0 && IsLambda()) { left = ParseLambda(); }
        else if (Current.Text is "-" or "!" or "~" or "+")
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
            left = new ConditionalExpression(left, then, ParseExpression(), left.Span);
        }
        recursion--;
        return left;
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
            var first = ParseExpression();
            var elements = new List<Expression> { first };
            if (Match(",")) { while (!At(")")) { elements.Add(ParseExpression()); SkipLines(); if (!Match(",")) { break; } } }
            SkipLines();
            Expect(")");
            expressionNesting--;
            return elements.Count == 1 ? first : new TupleExpression(elements, token.Span);
        }
        if (Match("["))
        {
            expressionNesting++;
            SkipLines();
            var elements = new List<Expression>();
            if (!At("]")) { do { elements.Add(ParseExpression()); SkipLines(); } while (Match(",") && !At("]")); }
            Expect("]");
            expressionNesting--;
            return new ListExpression(elements, token.Span);
        }
        if (Match("{"))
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
                } while (Match(",") && !At("}"));
            }
            Expect("}");
            expressionNesting--;
            return new ObjectExpression(fields, token.Span);
        }
        if (Match(".")) { var name = Identifier(); return new MemberExpression(null, name.Text, false, token.Span); }
        if (Match("switch")) { return new SwitchExpression(Parenthesized(), ParseSwitchArms(true), token.Span); }
        if (token.Kind == TokenKind.Identifier) { Take(); return new NameExpression(token.Text, token.Span); }
        throw Error(token.Span, $"expected an expression, found \u0060{token.Text}\u0060", "check the expression syntax in chimera-spec.md");
    }

    private Expression ParsePostfix(Expression expression)
    {
        while (true)
        {
            if (expressionNesting > 0) { SkipLines(); }
            else if (Current.Kind == TokenKind.Newline && NextAfterLines(".", "?.") && !LooksLikeSwitchArm()) { SkipLines(); }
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
                    } while (Match(",") && !At(")"));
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
            var guard = Match("when") ? ParseExpression() : null;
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
        if (Match("("))
        {
            if (!At(")"))
            {
                do
                {
                    string? label = null;
                    if (Current.Kind == TokenKind.Identifier && Peek(1).Text == ":") { label = Take().Text; Take(); }
                    fields.Add((label, ParsePattern()));
                } while (Match(","));
            }
            Expect(")");
        }
        return new(type, name.Text, fields, span);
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
        else if (Current.Kind == TokenKind.Newline && NextAfterLines(LineContinuations.ToArray())) { SkipLines(); }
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

    private void RejectForeignKeyword()
    {
        var token = Current;
        if (token.Text is "let" or "const")
        {
            var remaining = source.GetLine(token.Span).Text[(source.GetLine(token.Span).Column - 1 + token.Text.Length)..].Trim();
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
