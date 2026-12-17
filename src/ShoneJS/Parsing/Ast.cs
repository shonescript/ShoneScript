// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using Sdcb.Arithmetic;

namespace ShoneJs.Parsing;

public abstract record Stmt
{
    public SourceSpan Span { get; init; }
}

public sealed record BlockStmt(List<Stmt> Body) : Stmt
{
    public bool IsStrict { get; init; }
}

internal sealed record AwaitExpr(Expr Operand) : Expr;
internal sealed record ImportMetaExpr : Expr;
internal sealed record DynamicImportExpr(Expr Specifier, Expr? Options) : Expr;

public abstract record BindingPattern
{
    internal IEnumerable<string> BoundNames(Action? charge = null)
    {
        charge?.Invoke();
        if (this is IdentifierBindingPattern identifier)
        {
            yield return identifier.Name;
            yield break;
        }
        IEnumerable<BindingPattern?> children = this switch
        {
            DefaultBindingPattern fallback => [fallback.Target],
            ArrayBindingPattern array => array.Elements.Append(array.Rest),
            ObjectBindingPattern obj => obj.Properties.Select(property => property.Value).Append(obj.Rest),
            _ => []
        };
        foreach (var child in children)
        {
            if (child is null) { charge?.Invoke(); continue; }
            foreach (var name in child.BoundNames(charge)) yield return name;
        }
    }
}
internal sealed record AssignmentTargetPattern(Expr Target) : BindingPattern;
public sealed record IdentifierBindingPattern(string Name) : BindingPattern;
public sealed record ArrayBindingPattern(IReadOnlyList<BindingPattern?> Elements, BindingPattern? Rest = null) : BindingPattern;
public sealed record ObjectBindingProperty(Expr Key, BindingPattern Value, bool Computed = false);
public sealed record ObjectBindingPattern(IReadOnlyList<ObjectBindingProperty> Properties, BindingPattern? Rest = null) : BindingPattern;
public sealed record DefaultBindingPattern(BindingPattern Target, Expr Default) : BindingPattern;

public sealed record VarStmt(TokenKind Kind, string Name, Expr? Init) : Stmt
{
    public TypeNode? TypeAnnotation { get; init; }
    public BindingPattern? Pattern { get; init; }
    internal IEnumerable<string> BoundNames(Action? charge = null) =>
        Pattern is null or IdentifierBindingPattern ? [Name] : Pattern.BoundNames(charge);
}
public sealed record VarListStmt(List<VarStmt> Declarations) : Stmt;
public sealed record SyntaxOnlyStmt(string Kind, string? Name = null) : Stmt;
public sealed record ClassStmt(string Name, ClassExpr Definition) : Stmt;
public sealed record FunctionStmt(string Name, List<string> Parameters, BlockStmt Body) : Stmt
{
    internal ReadOnlyMemory<char> SourceText { get; init; }
    public bool IsAsync { get; init; }
    public bool IsGenerator { get; init; }
    public int? RestParameterIndex { get; init; }
    public int? FirstDefaultParameterIndex { get; init; }
    public IReadOnlyList<Expr?> ParameterDefaults { get; init; } = [];
    public IReadOnlyList<BindingPattern?> ParameterPatterns { get; init; } = [];
    public IReadOnlyList<TypeNode?> ParameterTypes { get; init; } = [];
    public IReadOnlyList<TypeParameter> TypeParameters { get; init; } = [];
    public TypeNode? ReturnType { get; init; }
}
public sealed record ExprStmt(Expr Expression) : Stmt;
public sealed record IfStmt(Expr Test, Stmt Then, Stmt? Else) : Stmt;
public sealed record WithStmt(Expr Object, Stmt Body) : Stmt;
public sealed record WhileStmt(Expr Test, Stmt Body) : Stmt;
public sealed record DoWhileStmt(Expr Test, Stmt Body) : Stmt;
public sealed record ForStmt(Stmt? Init, Expr? Test, Expr? Update, Stmt Body) : Stmt;
public sealed record ForOfStmt(Stmt Init, Expr Iterable, Stmt Body) : Stmt;
public sealed record ForInStmt(Stmt Init, Expr Source, Stmt Body) : Stmt;
public sealed record SwitchStmt(Expr Discriminant, List<SwitchCase> Cases) : Stmt;
public sealed record LabelledStmt(string Label, Stmt Body) : Stmt;
public sealed record SwitchCase(Expr? Test, List<Stmt> Body)
{
    public SourceSpan Span { get; init; }
}
public sealed record BreakStmt(string? Label = null) : Stmt;
public sealed record ContinueStmt(string? Label = null) : Stmt;
public sealed record ReturnStmt(Expr? Value) : Stmt;
public sealed record ThrowStmt(Expr Value) : Stmt;
public sealed record YieldExpr(Expr? Value, bool IsDelegating = false) : Expr;
public sealed record TryStmt(BlockStmt Body, string? CatchName, BlockStmt? CatchBody, BlockStmt? FinallyBody) : Stmt
{
    public BindingPattern? CatchPattern { get; init; }
}

// Expressions retain source spans and parenthesization because both diagnostics and a few
// JavaScript grammar restrictions (notably '**' and nullish/logical mixing) depend on them.
public abstract record Expr
{
    public SourceSpan Span { get; init; }
    internal bool IsParenthesized { get; init; }
}

public sealed record LiteralExpr(object? Value) : Expr;
public sealed record BigIntExpr(BigInt Value) : Expr;
public sealed record RegExpLiteralExpr(string Pattern, string Flags) : Expr
{
    internal Runtime.Builtins.RegExpBuiltins.Definition? Definition { get; init; }
}
public sealed record TemplateElement(string Raw, string Cooked, SourceSpan Span);
public sealed record TemplateExpr(IReadOnlyList<TemplateElement> Quasis, IReadOnlyList<Expr> Expressions) : Expr
{
    public TemplateExpr(string text) : this([new TemplateElement(text, text, default)], []) { }
    public string Text => string.Concat(Quasis.Select(quasi => quasi.Cooked));
}
public sealed record IdentifierExpr(string Name) : Expr;
public sealed record ThisExpr : Expr;
public sealed record NewTargetExpr : Expr;
public sealed record PrivateNameExpr(string Name) : Expr;
public sealed record SuperExpr : Expr;
public sealed record SuperCallExpr(IReadOnlyList<Expr> Arguments) : Expr;
public sealed record SuperMemberExpr(Expr Key) : Expr;
public sealed record UnaryExpr(TokenKind Op, Expr Value) : Expr;
public sealed record BinaryExpr(Expr Left, TokenKind Op, Expr Right) : Expr;
public sealed record AssignExpr(Expr Target, Expr Value) : Expr;
public sealed record DestructuringAssignExpr(Expr Pattern, Expr Value) : Expr;
public sealed record CompoundAssignExpr(Expr Target, TokenKind Op, Expr Value) : Expr;
public sealed record UpdateExpr(Expr Target, TokenKind Op, bool Prefix) : Expr;
public sealed record MemberExpr(Expr Target, Expr Key) : Expr;
public sealed record CallExpr(Expr Target, List<Expr> Arguments) : Expr
{
    public IReadOnlyList<TypeNode>? TypeArguments { get; init; }
}
// Optional chaining is represented as segments so each '.', '[]', and call can retain
// whether that individual hop was optional.
public sealed record OptionalChainExpr(Expr Target, IReadOnlyList<OptionalChainSegment> Segments) : Expr;
public abstract record OptionalChainSegment(bool Optional);
public sealed record ChainMember(Expr Key, bool Optional) : OptionalChainSegment(Optional);
public sealed record ChainCall(List<Expr> Arguments, bool Optional) : OptionalChainSegment(Optional);
public sealed record NewExpr(Expr Target, List<Expr> Arguments) : Expr;
public sealed record ArrowParameter(string Name, TypeNode? Type = null, Expr? Default = null)
{
    public BindingPattern? Pattern { get; init; }
}
public sealed record ArrowFunctionExpr(IReadOnlyList<ArrowParameter> Parameters, Expr? ExpressionBody, BlockStmt? BlockBody) : Expr
{
    internal ReadOnlyMemory<char> SourceText { get; init; }
    public bool IsAsync { get; init; }
    public int? RestParameterIndex { get; init; }
    public int? FirstDefaultParameterIndex { get; init; }
    public IReadOnlyList<TypeParameter> TypeParameters { get; init; } = [];
    public TypeNode? ReturnType { get; init; }
}
public sealed record ClassExpr(string? Name, Expr? SuperClass, IReadOnlyList<ClassElement> Elements) : Expr
{
    internal ReadOnlyMemory<char> SourceText { get; init; }
}
public sealed record ClassElement(Expr Key, FunctionExpr? Method, Expr? Initializer, bool IsStatic, bool IsConstructor,
    ObjectPropertyKind AccessorKind = ObjectPropertyKind.Data, bool IsPrivate = false, BlockStmt? StaticBlockBody = null);
public sealed record FunctionExpr(List<string> Parameters, BlockStmt Body) : Expr
{
    internal ReadOnlyMemory<char> SourceText { get; init; }
    public bool IsAsync { get; init; }
    public bool IsGenerator { get; init; }
    public int? RestParameterIndex { get; init; }
    public int? FirstDefaultParameterIndex { get; init; }
    public IReadOnlyList<Expr?> ParameterDefaults { get; init; } = [];
    public IReadOnlyList<BindingPattern?> ParameterPatterns { get; init; } = [];
    public string? Name { get; init; }
    public bool IsMethod { get; init; }
    public IReadOnlyList<TypeNode?> ParameterTypes { get; init; } = [];
    public IReadOnlyList<TypeParameter> TypeParameters { get; init; } = [];
    public TypeNode? ReturnType { get; init; }
}
public sealed record ArrayExpr(List<Expr> Items) : Expr
{
    internal bool TrailingComma { get; init; }
    internal BindingPattern? AssignmentPattern { get; init; }
}
public sealed record ArrayHoleExpr : Expr;
public sealed record SyntaxOnlyExpr(string Kind) : Expr;
public sealed record TaggedTemplateExpr(Expr Tag, TemplateExpr Template) : Expr;
public sealed record SpreadExpr(Expr Value) : Expr;
public enum ObjectPropertyKind { Data, Getter, Setter, Prototype, Spread }
public sealed record ObjectProperty(Expr Key, Expr Value, ObjectPropertyKind Kind = ObjectPropertyKind.Data);
public sealed record ObjectExpr(List<ObjectProperty> Properties) : Expr
{
    internal bool TrailingComma { get; init; }
    internal BindingPattern? AssignmentPattern { get; init; }
}
// An entry without a key is appended to the node's generated children array.
public sealed record DocumentEntry(string? Key, Expr Value);
public sealed record DocumentExpr(string Type, string? Name, List<DocumentEntry> Entries) : Expr;
public sealed record ConditionalExpr(Expr Test, Expr Then, Expr Else) : Expr;
public sealed record SequenceExpr(List<Expr> Expressions) : Expr;
