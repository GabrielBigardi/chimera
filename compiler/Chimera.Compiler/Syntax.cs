using System.Numerics;

namespace Chimera.Compiler;

public enum TokenKind
{
    Identifier, Integer, Float, Character, String, LeftParen, RightParen, LeftBrace, RightBrace,
    Colon, Minus, Symbol, Newline, Semicolon, End
}

public sealed record StringPiece(string? Text, IReadOnlyList<Token>? Tokens, SourceSpan Span);
public sealed record Token(TokenKind Kind, string Text, SourceSpan Span, string? Value = null,
    IReadOnlyList<StringPiece>? Pieces = null);
public abstract record Literal;
public sealed record TextLiteral(string Value) : Literal;
public sealed record IntegerLiteral(BigInteger Value) : Literal;
public sealed record FloatLiteral(double Value) : Literal;
public sealed record CharacterLiteral(int Value) : Literal;
public sealed record BooleanLiteral(bool Value) : Literal;
public sealed record NullLiteral : Literal;

public abstract record SyntaxNode(SourceSpan Span);
public abstract record TypeSyntax(SourceSpan Span) : SyntaxNode(Span);
public sealed record NamedTypeSyntax(string Name, IReadOnlyList<TypeSyntax> Arguments, SourceSpan Span) : TypeSyntax(Span);
public sealed record OptionalTypeSyntax(TypeSyntax Element, SourceSpan Span) : TypeSyntax(Span);
public sealed record ListTypeSyntax(TypeSyntax Element, SourceSpan Span) : TypeSyntax(Span);
public sealed record TupleTypeSyntax(IReadOnlyList<(string? Name, TypeSyntax Type)> Elements, SourceSpan Span) : TypeSyntax(Span);
public sealed record FunctionTypeSyntax(IReadOnlyList<TypeSyntax> Parameters, TypeSyntax Result,
    IReadOnlyList<TypeSyntax> Errors, SourceSpan Span) : TypeSyntax(Span);

public sealed record ModuleSyntax(SourceText Source, string Name, IReadOnlyList<ImportSyntax> Imports,
    IReadOnlyList<Declaration> Declarations, IReadOnlyList<TestDeclaration> Tests)
{
    public string Key { get; init; } = Name;
    public bool EntryPackage { get; init; } = true;
}
public sealed record ImportSyntax(string Module, string? Alias, IReadOnlyList<Token> Names, SourceSpan Span) : SyntaxNode(Span)
{
    public string? ResolvedModule { get; init; }
}
public abstract record Declaration(string Name, bool Exported, SourceSpan Span) : SyntaxNode(Span);
public sealed record VariableDeclaration(string Name, bool Mutable, TypeSyntax? Type, Expression? Initializer,
    bool Exported, SourceSpan Span) : Declaration(Name, Exported, Span);
public sealed record ParameterSyntax(string Name, TypeSyntax? Type, bool Mutable, Expression? Default, SourceSpan Span) : SyntaxNode(Span);
public sealed record FunctionDeclaration(string Name, IReadOnlyList<ParameterSyntax> Parameters,
    TypeSyntax? ReturnType, IReadOnlyList<TypeSyntax> Errors, BlockStatement? Body, Expression? ExpressionBody,
    bool Exported, SourceSpan Span) : Declaration(Name, Exported, Span);
public sealed record FieldSyntax(string Name, TypeSyntax Type, Expression? Default, SourceSpan Span) : SyntaxNode(Span);
public sealed record StructDeclaration(string Name, IReadOnlyList<FieldSyntax> Fields, bool IsError,
    bool Exported, SourceSpan Span) : Declaration(Name, Exported, Span);
public sealed record EnumCaseSyntax(string Name, IReadOnlyList<FieldSyntax> Fields, SourceSpan Span) : SyntaxNode(Span);
public sealed record EnumDeclaration(string Name, IReadOnlyList<EnumCaseSyntax> Cases, bool IsError,
    bool Exported, SourceSpan Span) : Declaration(Name, Exported, Span);
public sealed record TestDeclaration(string Name, BlockStatement Body, SourceSpan Span) : SyntaxNode(Span);

public abstract record Statement(SourceSpan Span) : SyntaxNode(Span);
public sealed record BlockStatement(IReadOnlyList<Statement> Statements, SourceSpan Span) : Statement(Span);
public sealed record VariableStatement(VariableDeclaration Declaration) : Statement(Declaration.Span);
public sealed record DestructureStatement(IReadOnlyList<Token> Names, bool Mutable, Expression Initializer, SourceSpan Span) : Statement(Span);
public sealed record FunctionStatement(FunctionDeclaration Declaration) : Statement(Declaration.Span);
public sealed record ExpressionStatement(Expression Expression, SourceSpan Span) : Statement(Span);
public sealed record AssignmentStatement(Expression Target, string Operator, Expression Value, SourceSpan Span) : Statement(Span);
public sealed record ReturnStatement(Expression? Value, SourceSpan Span) : Statement(Span);
public sealed record IfStatement(Expression Condition, BlockStatement Then, Statement? Else, SourceSpan Span) : Statement(Span);
public sealed record WhileStatement(Expression Condition, BlockStatement Body, bool IsDoWhile,
    string? Label, SourceSpan Span) : Statement(Span);
public sealed record ForStatement(string Name, string? IndexName, Expression Collection, BlockStatement Body,
    string? Label, SourceSpan Span) : Statement(Span);
public sealed record JumpStatement(bool IsBreak, string? Label, SourceSpan Span) : Statement(Span);
public sealed record CatchSyntax(string? Name, TypeSyntax? Type, BlockStatement Body, SourceSpan Span) : SyntaxNode(Span);
public sealed record TryStatement(BlockStatement Body, IReadOnlyList<CatchSyntax> Catches,
    BlockStatement? Finally, SourceSpan Span) : Statement(Span);
public sealed record SwitchStatement(Expression Subject, IReadOnlyList<SwitchArmSyntax> Arms, SourceSpan Span) : Statement(Span);

public abstract record Expression(SourceSpan Span) : SyntaxNode(Span);
public sealed record LiteralExpression(Literal Value, SourceSpan Span) : Expression(Span);
public sealed record NameExpression(string Name, SourceSpan Span) : Expression(Span);
public sealed record UnaryExpression(string Operator, Expression Operand, SourceSpan Span) : Expression(Span);
public sealed record BinaryExpression(Expression Left, string Operator, Expression Right, SourceSpan Span) : Expression(Span);
public sealed record ConditionalExpression(Expression Condition, Expression Then, Expression Else, SourceSpan Span) : Expression(Span);
public sealed record CastExpression(Expression Value, TypeSyntax Type, SourceSpan Span) : Expression(Span);
public sealed record MemberExpression(Expression? Receiver, string Name, bool Optional, SourceSpan Span) : Expression(Span);
public sealed record IndexExpression(Expression Receiver, Expression Index, SourceSpan Span) : Expression(Span);
public sealed record ArgumentSyntax(string? Name, bool Mutable, Expression Value, SourceSpan Span) : SyntaxNode(Span);
public sealed record CallExpression(Expression Callee, IReadOnlyList<ArgumentSyntax> Arguments, SourceSpan Span) : Expression(Span);
public sealed record LambdaExpression(IReadOnlyList<ParameterSyntax> Parameters, TypeSyntax? ReturnType,
    BlockStatement? Body, Expression? ExpressionBody, SourceSpan Span) : Expression(Span);
public sealed record InterpolationExpression(IReadOnlyList<Expression> Parts, SourceSpan Span) : Expression(Span);
public sealed record ListExpression(IReadOnlyList<Expression> Elements, SourceSpan Span) : Expression(Span);
public sealed record TupleExpression(IReadOnlyList<Expression> Elements, SourceSpan Span) : Expression(Span);
public sealed record ObjectExpression(IReadOnlyList<(Token Name, Expression Value)> Fields, SourceSpan Span) : Expression(Span);
public sealed record ThrowExpression(Expression Value, SourceSpan Span) : Expression(Span);
public sealed record SwitchExpression(Expression Subject, IReadOnlyList<SwitchArmSyntax> Arms, SourceSpan Span) : Expression(Span);
public sealed record SwitchArmSyntax(IReadOnlyList<PatternSyntax> Patterns, Expression? Guard,
    Expression? Value, Statement? Body, SourceSpan Span) : SyntaxNode(Span);
public abstract record PatternSyntax(SourceSpan Span) : SyntaxNode(Span);
public sealed record BindingPattern(string Name, SourceSpan Span) : PatternSyntax(Span);
public sealed record LiteralPattern(Literal Value, SourceSpan Span) : PatternSyntax(Span);
public sealed record RangePattern(Literal Start, Literal End, bool Inclusive, SourceSpan Span) : PatternSyntax(Span);
public sealed record CasePattern(string? TypeName, string Name, IReadOnlyList<(string? Name, PatternSyntax Pattern)> Fields,
    SourceSpan Span) : PatternSyntax(Span);
