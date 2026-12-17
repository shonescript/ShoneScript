// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;
using Sdcb.Arithmetic;

namespace ShoneJs.Parsing;

public enum ParseGoal { Script, Module }

public sealed partial class Parser(IReadOnlyList<Token> tokens, ParseGoal goal = ParseGoal.Script, bool forceStrict = false,
    bool typeScript = false, CancellationToken cancellationToken = default)
{
    private readonly Lexer? _lexer;

    public Parser(Lexer lexer, ParseGoal goal = ParseGoal.Script, bool forceStrict = false,
        bool typeScript = false, CancellationToken cancellationToken = default)
        : this(Array.Empty<Token>(), goal, forceStrict, typeScript, cancellationToken) => _lexer = lexer;

    private int _index;
    private int _rewindStart = -1;
    private int _functionDepth, _loopDepth, _switchDepth, _parseDepth;
    private readonly List<(string Name, bool IsIterationTarget)> _labels = [];
    private bool _asyncFunction;
    private bool _generatorFunction;
    private bool _allowIn = true;
    private bool AllowAwait => _asyncFunction || goal == ParseGoal.Module && _functionDepth == 0;
    private int _pendingTypeClosers;
    private List<TypeNode?> _lastParameterTypes = [];
    private int? _lastRestParameterIndex;
    private int? _lastFirstDefaultParameterIndex;
    private List<Expr?> _lastParameterDefaults = [];
    private List<BindingPattern?> _lastParameterPatterns = [];
    private bool _strict = forceStrict || goal == ParseGoal.Module;
    private PrivateNameScope? _privateNameScope;
    private readonly List<PrivateNameScope> _privateNameScopes = [];

    private sealed class PrivateNameScope(PrivateNameScope? parent)
    {
        internal PrivateNameScope? Parent { get; } = parent;
        internal HashSet<string> Declared { get; } = new(StringComparer.Ordinal);
        internal List<(string Name, Token Token)> References { get; } = [];
    }

    public bool IsStrict => _strict;
    public ParseGoal Goal => goal;

    private Token TokenAt(int index) => _lexer?.TokenAt(index) ?? tokens[Math.Min(index, tokens.Count - 1)];
    private Token Current => TokenAt(_index);
    private Token Previous => TokenAt(_index - 1);
    private bool LineBreak => Current.HasLineTerminatorBefore || _index > 0 && Previous.End.Line < Current.Line;
    private Token Take()
    {
        cancellationToken.ThrowIfCancellationRequested();
        var token = TokenAt(_index++);
        DiscardConsumedTokens();
        return token;
    }

    private void DiscardConsumedTokens() =>
        _lexer?.DiscardBefore((_rewindStart >= 0 ? _rewindStart : _index) - 1);

    private int BeginSpeculation()
    {
        var previous = _rewindStart;
        if (previous < 0) _rewindStart = _index;
        return previous;
    }

    private void EndSpeculation(int previous)
    {
        _rewindStart = previous;
        DiscardConsumedTokens();
    }

    private void EnterParse()
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_parseDepth >= 256) throw Error("Syntax nesting limit exceeded", Current);
        _parseDepth++;
    }

    private bool Match(TokenKind kind)
    {
        if (Current.Kind != kind) return false;
        Take();
        return true;
    }

    private Token Need(TokenKind kind) => Current.Kind == kind ? Take() : throw Error($"Expected {kind}", Current);

    // Parse a complete JavaScript script/module. Module goal is strict by definition.
    public List<Stmt> Parse()
    {
        cancellationToken.ThrowIfCancellationRequested();
        var statements = goal == ParseGoal.Module ? ParseModule().Statements : ScriptBody();
        ValidatePrivateNameReferences();
        return statements;
    }

    // A standalone braced object is an expression. An explicit field-level ';' ends
    // the object grammar, so the normal statement parser handles the block instead.
    private List<Stmt> ScriptBody()
    {
        if (IsRootDocumentFieldStart())
        {
            var rewind = BeginSpeculation();
            var committed = false;
            try
            {
                var document = RootDocument();
                if (Current.Kind == TokenKind.End)
                {
                    committed = true;
                    return [new ExprStmt(document) { Span = document.Span }];
                }
            }
            catch (JsSyntaxException)
            {
                // If this is not a complete field list, use the script grammar below.
            }
            finally
            {
                if (!committed)
                {
                    _index = 0;
                    _pendingTypeClosers = 0;
                    _strict = forceStrict || goal == ParseGoal.Module;
                }
                EndSpeculation(rewind);
            }
            _privateNameScopes.Clear();
        }

        if (Current.Kind == TokenKind.LeftBrace)
        {
            var rewind = BeginSpeculation();
            var committed = false;
            var savedStrict = _strict;
            try
            {
                var root = Primary();
                if (Current.Kind == TokenKind.End)
                {
                    committed = true;
                    return [new ExprStmt(root) { Span = root.Span }];
                }
            }
            catch (JsSyntaxException)
            {
                // A block can also start with an assignment, label or declaration.
            }
            finally
            {
                // Rewind while the original tokens are still pinned in the lexer.
                if (!committed)
                {
                    _index = 0;
                    _pendingTypeClosers = 0;
                    _strict = savedStrict;
                }
                EndSpeculation(rewind);
            }

            _privateNameScopes.Clear();
        }
        return StatementList(TokenKind.End, directives: true);
    }

    private bool IsRootDocumentFieldStart() => Current.Kind is TokenKind.Identifier or TokenKind.String or TokenKind.Number &&
        PeekToken(1).Kind is TokenKind.Equal or TokenKind.Colon;

    private ObjectExpr RootDocument()
    {
        var start = Current.Start;
        var properties = new List<ObjectProperty>();
        while (Current.Kind != TokenKind.End && Current.Kind != TokenKind.Semicolon)
        {
            var key = Take();
            Expr propertyKey = key.Kind switch
            {
                TokenKind.String => StringLiteral(key) with { Span = key.Span },
                TokenKind.Number => new LiteralExpr(Number(key)) { Span = key.Span },
                TokenKind.Identifier => new LiteralExpr(key.Text) { Span = key.Span },
                _ => throw Error("Expected root document field name", key)
            };
            var delimiter = Take();
            if (delimiter.Kind is not (TokenKind.Equal or TokenKind.Colon))
                throw Error("Expected '=' or ':' after root document field name", delimiter);
            var value = Expression(1);
            properties.Add(new ObjectProperty(propertyKey, value, IsShoneInitializer: delimiter.Kind == TokenKind.Equal));
            if (Current.Kind == TokenKind.Comma) Take();
            else if (Current.Kind == TokenKind.End) break;
            else if (Current.Kind == TokenKind.Semicolon) break;
            else if (!IsRootDocumentFieldStart()) throw Error("Expected another root document field", Current);
        }
        var end = Previous.End;
        return new ObjectExpr(properties) { Span = new(start, end) };
    }

    public List<Stmt> ParseTypeScript()
    {
        if (!typeScript) throw new InvalidOperationException("Parser was not created in TypeScript mode");
        var statements = ScriptBody();
        if (_pendingTypeClosers != 0) throw Error("Unmatched generic type closer", Current);
        ValidatePrivateNameReferences();
        return statements;
    }

    // Parse exactly one expression; unlike statement parsing, trailing tokens are an error.
    public Expr ParseExpression()
    {
        var expression = Expression();
        if (Current.Kind != TokenKind.End) throw Error("Unexpected token after expression", Current);
        ValidatePrivateNameReferences();
        return expression;
    }

    // Directive prologues must be handled before ordinary statements so "use strict"
    // can affect validation of the rest of the containing scope.
    private List<Stmt> StatementList(TokenKind end, bool directives = false, bool rejectStrictDirective = false, bool rootBlock = false)
    {
        var statements = new List<Stmt>();
        var functionsAreLexical = end == TokenKind.End ? goal == ParseGoal.Module : !directives;
        List<Token> directiveTokens = [];
        while (Current.Kind != end && Current.Kind != TokenKind.End)
        {
            var start = Current;
            if (rootBlock && start.Kind == TokenKind.String && PeekToken(1).Kind == TokenKind.Colon)
            {
                ValidateString(Take());
                Take(); // A quoted field in a root block contributes its expression's completion value.
                var value = Expression();
                if (IsAssignmentStatement(value)) Need(TokenKind.Semicolon);
                else Semicolon();
                statements.Add(new ExprStmt(value) { Span = SpanFrom(start.Start) });
                continue;
            }
            var statement = typeScript ? TypeScriptStatement() ?? Statement() : Statement();
            statements.Add(statement);
            if (!directives) continue;
            if (start.Kind != TokenKind.String || statement is not ExprStmt { Expression: LiteralExpr literal } ||
                literal.Span.End != start.End)
            {
                directives = false;
                continue;
            }
            directiveTokens.Add(start);
            if (start.Raw is "'use strict'" or "\"use strict\"")
            {
                if (rejectStrictDirective) throw Error("use strict directive is forbidden with rest parameters", start);
                _strict = true;
                foreach (var token in directiveTokens) ValidateString(token);
                directiveTokens.Clear();
            }
        }
        ValidateDeclarations(statements, functionsAreLexical);
        return statements;
    }

    // Implements automatic semicolon insertion at EOF, before '}', or after a line break.
    private void Semicolon()
    {
        if (Match(TokenKind.Semicolon) || Current.Kind is TokenKind.End or TokenKind.RightBrace || LineBreak) return;
        throw Error("Expected semicolon", Current);
    }

    private Stmt Statement(bool allowDeclaration = true)
    {
        EnterParse();
        try { return StatementCore(allowDeclaration); }
        finally { _parseDepth--; }
    }

    private bool AsyncFunctionAhead => Current.Kind == TokenKind.Identifier && Current.Text == "async" &&
        PeekToken(1).Kind == TokenKind.Function && !PeekToken(1).HasLineTerminatorBefore;

    private Stmt StatementCore(bool allowDeclaration)
    {
        var start = Current;
        Stmt statement;
        switch (start.Kind)
        {
            case TokenKind.Semicolon:
                Take();
                statement = new ExprStmt(new LiteralExpr(null) { Span = start.Span });
                break;
            case TokenKind.LeftBrace:
                return Block();
            case TokenKind.Let:
            case TokenKind.Const:
            case TokenKind.Var:
                if (!allowDeclaration && start.Kind != TokenKind.Var)
                    throw Error("Unexpected lexical declaration", start);
                statement = VariableDeclaration();
                Semicolon();
                break;
            case TokenKind.Function:
            case TokenKind.Identifier when AsyncFunctionAhead:
                if (!allowDeclaration && _strict) throw Error("Unexpected function declaration", start);
                statement = FunctionDeclaration();
                break;
            case TokenKind.Class:
                statement = ClassDeclaration();
                break;
            case TokenKind.Identifier when start.Text == "debugger":
                Take();
                Semicolon();
                statement = new SyntaxOnlyStmt("debugger");
                break;
            case TokenKind.Identifier when (start.Text is "using" or "await") && PeekToken(1).Kind == TokenKind.Identifier && PeekToken(2).Kind == TokenKind.Equal:
                statement = UsingDeclaration();
                break;
            case TokenKind.Return:
                if (_functionDepth == 0) throw Error("Return outside a function", start);
                Take();
                var value = LineBreak || Current.Kind is TokenKind.Semicolon or TokenKind.RightBrace or TokenKind.End
                    ? null : Expression();
                Semicolon();
                statement = new ReturnStmt(value);
                break;
            case TokenKind.Throw:
                Take();
                if (LineBreak) throw Error("Line terminator after throw", Current);
                statement = new ThrowStmt(Expression());
                Semicolon();
                break;
            case TokenKind.If:
                Take();
                var test = ParenthesizedExpression();
                var then = Statement(allowDeclaration: false);
                statement = new IfStmt(test, then, Match(TokenKind.Else) ? Statement(allowDeclaration: false) : null);
                break;
            case TokenKind.With:
                if (_strict) throw Error("with is not allowed in strict mode", start);
                Take();
                var withObject = ParenthesizedExpression();
                statement = new WithStmt(withObject, Statement(allowDeclaration: false));
                break;
            case TokenKind.While:
                Take();
                var condition = ParenthesizedExpression();
                statement = new WhileStmt(condition, LoopBody());
                break;
            case TokenKind.Do:
                Take();
                var loopBody = LoopBody();
                Need(TokenKind.While);
                statement = new DoWhileStmt(ParenthesizedExpression(), loopBody);
                Match(TokenKind.Semicolon);
                break;
            case TokenKind.For:
                Take();
                statement = ForStatement();
                break;
            case TokenKind.Switch:
                Take();
                statement = SwitchStatement();
                break;
            case TokenKind.Break:
                Take();
                var breakLabel = !LineBreak && Current.Kind == TokenKind.Identifier ? Take().Text : null;
                if (breakLabel is null && _loopDepth == 0 && _switchDepth == 0)
                    throw Error("Break outside a loop or switch", start);
                if (breakLabel is not null && !_labels.Any(label => label.Name == breakLabel))
                    throw Error($"Undefined label '{breakLabel}'", start);
                Semicolon();
                statement = new BreakStmt(breakLabel);
                break;
            case TokenKind.Continue:
                Take();
                var continueLabel = !LineBreak && Current.Kind == TokenKind.Identifier ? Take().Text : null;
                if (continueLabel is null && _loopDepth == 0)
                    throw Error("Continue outside a loop", start);
                if (continueLabel is not null && !_labels.Any(label => label.Name == continueLabel))
                    throw Error($"Undefined label '{continueLabel}'", start);
                if (continueLabel is not null && !_labels.Last(label => label.Name == continueLabel).IsIterationTarget)
                    throw Error($"Continue target '{continueLabel}' is not an iteration statement", start);
                Semicolon();
                statement = new ContinueStmt(continueLabel);
                break;
            case TokenKind.Try:
                Take();
                statement = TryStatement();
                break;
            case TokenKind.Identifier when PeekToken(1).Kind == TokenKind.Colon:
                statement = LabelledStatement();
                break;
            default:
                var expression = Expression();
                statement = new ExprStmt(expression);
                if (IsAssignmentStatement(expression)) Need(TokenKind.Semicolon);
                else Semicolon();
                break;
        }
        return statement with { Span = SpanFrom(start.Start) };
    }

    private static bool IsAssignmentStatement(Expr expression) => expression switch
    {
        AssignExpr or CompoundAssignExpr or DestructuringAssignExpr => true,
        SequenceExpr sequence => sequence.Expressions.Any(IsAssignmentStatement),
        TypeAssertionExpr assertion => IsAssignmentStatement(assertion.Expression),
        SatisfiesExpr satisfies => IsAssignmentStatement(satisfies.Expression),
        NonNullExpr nonNull => IsAssignmentStatement(nonNull.Expression),
        _ => false
    };

    private BlockStmt Block(bool directives = false, bool rejectStrictDirective = false)
    {
        var rootBlock = _index == 0 && goal == ParseGoal.Script;
        var start = Need(TokenKind.LeftBrace);
        var body = StatementList(TokenKind.RightBrace, directives, rejectStrictDirective, rootBlock);
        Need(TokenKind.RightBrace);
        return new BlockStmt(body) { Span = SpanFrom(start.Start), IsStrict = _strict };
    }

    private Stmt VariableDeclaration(bool allowMissingConstInitializer = false)
    {
        var start = Take();
        var declarations = new List<VarStmt>();
        HashSet<string> names = new(StringComparer.Ordinal);
        do
        {
            var bindingStart = Current;
            BindingPattern? pattern = null;
            string name;
            if (Current.Kind is TokenKind.LeftBracket or TokenKind.LeftBrace)
            {
                pattern = BindingPatternSyntax();
                name = PatternNames(pattern).FirstOrDefault() ?? "";
            }
            else
            {
                var token = Need(TokenKind.Identifier);
                ValidateBinding(token);
                name = token.Text;
                pattern = new IdentifierBindingPattern(name);
            }
            foreach (var boundName in PatternNames(pattern))
            {
                if (start.Kind != TokenKind.Var && !names.Add(boundName))
                    throw Error("Duplicate lexical declaration", bindingStart);
            }
            var annotation = typeScript && Match(TokenKind.Colon) ? ParseType() : null;
            var init = Match(TokenKind.Equal) ? Expression(1) : null;
            if (start.Kind == TokenKind.Const && init is null && !allowMissingConstInitializer)
                throw Error("const declaration requires an initializer", Current);
            if (pattern is not IdentifierBindingPattern && init is null && !allowMissingConstInitializer)
                throw Error("Destructuring declaration requires an initializer", Current);
            declarations.Add(new VarStmt(start.Kind, name, init)
            {
                TypeAnnotation = annotation,
                Pattern = pattern,
                Span = SpanFrom(declarations.Count == 0 ? start.Start : bindingStart.Start)
            });
        } while (Match(TokenKind.Comma));
        return declarations.Count == 1 ? declarations[0] : new VarListStmt(declarations) { Span = SpanFrom(start.Start) };
    }

    private BindingPattern BindingPatternSyntax()
    {
        EnterParse();
        try { return BindingPatternCore(); }
        finally { _parseDepth--; }
    }

    private BindingPattern BindingPatternCore()
    {
        if (Match(TokenKind.LeftBracket))
        {
            List<BindingPattern?> elements = [];
            BindingPattern? rest = null;
            while (Current.Kind != TokenKind.RightBracket)
            {
                if (Match(TokenKind.Comma)) { elements.Add(null); continue; }
                if (Match(TokenKind.Ellipsis))
                {
                    rest = BindingTarget();
                    if (Current.Kind != TokenKind.RightBracket)
                        throw Error("Rest element must be last", Current);
                    break;
                }
                elements.Add(BindingElementSyntax());
                if (!Match(TokenKind.Comma)) break;
            }
            Need(TokenKind.RightBracket);
            return new ArrayBindingPattern(elements, rest);
        }
        Need(TokenKind.LeftBrace);
        List<ObjectBindingProperty> properties = [];
        BindingPattern? objectRest = null;
        while (Current.Kind != TokenKind.RightBrace)
        {
            if (Match(TokenKind.Ellipsis))
            {
                objectRest = BindingIdentifier();
                if (Current.Kind != TokenKind.RightBrace) throw Error("Rest property must be last", Current);
                break;
            }
            Expr key;
            var property = Current;
            bool computed = Match(TokenKind.LeftBracket);
            if (computed) { key = ExpressionWithIn(1); Need(TokenKind.RightBracket); }
            else if (Current.Kind == TokenKind.String) key = StringLiteral(Take());
            else if (Current.Kind == TokenKind.Number) key = new LiteralExpr(Number(Take()));
            else if (IsIdentifierName(Current)) key = new IdentifierExpr(Take().Text);
            else throw Error("Expected object binding property", Current);
            BindingPattern value;
            if (Match(TokenKind.Colon)) value = BindingElementSyntax();
            else if (!computed && property.Kind == TokenKind.Identifier && key is IdentifierExpr identifier)
            {
                ValidateBinding(property);
                var shorthand = new IdentifierBindingPattern(identifier.Name);
                value = Match(TokenKind.Equal) ? new DefaultBindingPattern(shorthand, ExpressionWithIn(1)) : shorthand;
            }
            else throw Error("Binding property requires a target", Current);
            properties.Add(new ObjectBindingProperty(key, value, computed));
            if (!Match(TokenKind.Comma)) break;
        }
        Need(TokenKind.RightBrace);
        return new ObjectBindingPattern(properties, objectRest);
    }

    private IdentifierBindingPattern BindingIdentifier()
    {
        var token = Need(TokenKind.Identifier);
        ValidateBinding(token);
        return new IdentifierBindingPattern(token.Text);
    }

    private BindingPattern BindingTarget() => Current.Kind is TokenKind.LeftBracket or TokenKind.LeftBrace
        ? BindingPatternSyntax() : BindingIdentifier();

    private BindingPattern BindingElementSyntax()
    {
        var pattern = BindingTarget();
        return Match(TokenKind.Equal) ? new DefaultBindingPattern(pattern, ExpressionWithIn(1)) : pattern;
    }

    private static IEnumerable<string> PatternNames(BindingPattern? pattern) => pattern?.BoundNames() ?? [];

    private List<Token> Parameters()
    {
        Need(TokenKind.LeftParen);
        var parameters = new List<Token>();
        List<TypeNode?> parameterTypes = [];
        List<Expr?> parameterDefaults = [];
        List<BindingPattern?> parameterPatterns = [];
        int? restParameterIndex = null;
        int? firstDefaultParameterIndex = null;
        while (Current.Kind != TokenKind.RightParen)
        {
            bool isRest = Match(TokenKind.Ellipsis);
            if (isRest) restParameterIndex = parameters.Count;
            var patternStart = Current;
            BindingPattern pattern;
            if (Current.Kind is TokenKind.LeftBracket or TokenKind.LeftBrace) pattern = BindingPatternSyntax();
            else pattern = new IdentifierBindingPattern(Need(TokenKind.Identifier).Text);
            foreach (var boundName in PatternNames(pattern)) ValidateBinding(new Token(TokenKind.Identifier, boundName, patternStart.Offset, patternStart.Line, patternStart.Column));
            var parameterName = pattern is IdentifierBindingPattern parameterIdentifier
                ? parameterIdentifier.Name : "__parameter" + parameters.Count;
            parameters.Add(new Token(TokenKind.Identifier, parameterName, patternStart.Offset, patternStart.Line, patternStart.Column));
            parameterPatterns.Add(pattern);
            if (typeScript && !isRest) Match(TokenKind.Question);
            parameterTypes.Add(typeScript && Match(TokenKind.Colon) ? ParseType() : null);
            Expr? defaultValue = null;
            if (!isRest && Match(TokenKind.Equal))
            {
                firstDefaultParameterIndex ??= parameters.Count - 1;
                defaultValue = ExpressionWithIn(1);
            }
            parameterDefaults.Add(defaultValue);
            if (isRest && Current.Kind != TokenKind.RightParen)
                throw Error("Rest parameter must be last and cannot have an initializer or trailing comma", Current);
            if (!Match(TokenKind.Comma)) break;
        }
        Need(TokenKind.RightParen);
        var boundParameterNames = parameterPatterns.SelectMany(PatternNames).ToArray();
        if ((restParameterIndex.HasValue || parameterDefaults.Any(value => value is not null) ||
             parameterPatterns.Any(pattern => pattern is not IdentifierBindingPattern)) &&
            boundParameterNames.Distinct(StringComparer.Ordinal).Count() != boundParameterNames.Length)
            throw Error("Duplicate parameter in non-simple parameter list", parameters.Count > 0 ? parameters[0] : Current);
        _lastParameterTypes = parameterTypes;
        _lastRestParameterIndex = restParameterIndex;
        _lastFirstDefaultParameterIndex = firstDefaultParameterIndex;
        _lastParameterDefaults = parameterDefaults;
        _lastParameterPatterns = parameterPatterns;
        return parameters;
    }

    private SyntaxOnlyStmt UsingDeclaration()
    {
        var start = Current;
        if (start.Text == "await") Take();
        if (Current.Text == "using") Take();
        Need(TokenKind.Identifier);
        if (Match(TokenKind.Equal)) _ = Expression(1);
        Semicolon();
        return new SyntaxOnlyStmt("using") { Span = SpanFrom(start.Start) };
    }

    private Expr ClassExpression(Token start)
    {
        var outerStrict = _strict;
        _strict = true;
        try
        {
            string? name = null;
            if (Current.Kind == TokenKind.Identifier && Current.Text != "extends")
            {
                var binding = Take();
                ValidateBinding(binding);
                name = binding.Text;
            }
            return ParseClass(name, start);
        }
        finally { _strict = outerStrict; }
    }

    private ClassStmt ClassDeclaration()
    {
        var start = Need(TokenKind.Class);
        var outerStrict = _strict;
        _strict = true;
        try
        {
            var binding = Need(TokenKind.Identifier);
            ValidateBinding(binding);
            var definition = ParseClass(binding.Text, start);
            return new ClassStmt(binding.Text, definition) { Span = SpanFrom(start.Start) };
        }
        finally { _strict = outerStrict; }
    }

    private void RegisterPrivateReference(string name, Token token)
    {
        if (_privateNameScope is null) throw Error("Private name used outside a class", token);
        _privateNameScope.References.Add((name, token));
    }

    private void ValidatePrivateNameReferences()
    {
        foreach (var scope in _privateNameScopes)
        foreach (var (name, token) in scope.References)
        {
            var declared = false;
            for (var current = scope; current is not null; current = current.Parent)
                if (current.Declared.Contains(name))
                {
                    declared = true;
                    break;
                }
            if (!declared) throw Error($"Private name '#{name}' must be declared in an enclosing class", token);
        }
    }

    private ClassExpr ParseClass(string? name, Token start)
    {
        var outerStrict = _strict;
        var outerPrivateScope = _privateNameScope;
        var privateScope = new PrivateNameScope(outerPrivateScope);
        _privateNameScope = privateScope;
        _strict = true;
        try
        {
            Expr? superClass = null;
            if (Current.Kind == TokenKind.Identifier && Current.Text == "extends")
            {
                Take();
                superClass = Expression(14);
            }
            Need(TokenKind.LeftBrace);
            List<ClassElement> elements = [];
            var constructorSeen = false;
            var privateNames = privateScope.Declared;
            while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.End)
            {
                if (Match(TokenKind.Semicolon)) continue;
                if (Current.Kind == TokenKind.Identifier && Current.Text == "static" && PeekToken(1).Kind == TokenKind.LeftBrace)
                {
                    Take();
                    elements.Add(new ClassElement(new LiteralExpr("<static-block>"), null, null, true, false,
                        StaticBlockBody: Block()));
                    continue;
                }
                var isStatic = Current.Kind == TokenKind.Identifier && Current.Text == "static" &&
                    PeekToken(1).Kind != TokenKind.LeftParen && PeekToken(1).Kind != TokenKind.Equal && PeekToken(1).Kind != TokenKind.Semicolon && PeekToken(1).Kind != TokenKind.RightBrace && PeekToken(1).Kind != TokenKind.LeftBrace;
                if (isStatic) Take();
                var methodStart = Current.Start;
                var accessorKind = ObjectPropertyKind.Data;
                if (Current.Kind == TokenKind.Identifier && Current.Text is "get" or "set" &&
                    (IsIdentifierName(PeekToken(1)) || PeekToken(1).Kind is TokenKind.String or TokenKind.Number or TokenKind.LeftBracket or TokenKind.Hash))
                {
                    accessorKind = Current.Text == "get" ? ObjectPropertyKind.Getter : ObjectPropertyKind.Setter;
                    Take();
                }
                var isAsync = Current.Kind == TokenKind.Identifier && Current.Text == "async" &&
                    (IsIdentifierName(PeekToken(1)) || PeekToken(1).Kind is TokenKind.Hash or TokenKind.LeftBracket or
                        TokenKind.Star or TokenKind.String or TokenKind.Number) && !PeekToken(1).HasLineTerminatorBefore;
                if (isAsync) Take();
                var isGenerator = Match(TokenKind.Star);
                var isPrivate = Match(TokenKind.Hash);
                Expr key;
                var computed = !isPrivate && Match(TokenKind.LeftBracket);
                if (isPrivate)
                {
                    var privateToken = Need(TokenKind.Identifier);
                    key = new PrivateNameExpr(privateToken.Text) { Span = privateToken.Span };
                    if (!privateNames.Add(privateToken.Text)) throw Error($"Duplicate private name '#{privateToken.Text}'", privateToken);
                }
                else if (computed)
                {
                    key = ExpressionWithIn();
                    Need(TokenKind.RightBracket);
                }
                else
                {
                    var token = Take();
                    key = token.Kind switch
                    {
                        TokenKind.String => StringLiteral(token),
                        TokenKind.Number => new LiteralExpr(Number(token)),
                        _ when IsIdentifierName(token) => new LiteralExpr(token.Text),
                        _ => throw Error("Expected class member name", token)
                    };
                }
                if (Current.Kind is TokenKind.LeftParen or TokenKind.Less)
                {
                    if (Current.Kind == TokenKind.Less) throw Error("Generic class methods are not supported", Current);
                    var methodName = key is LiteralExpr { Value: string text } ? text : null;
                    var isConstructor = accessorKind == ObjectPropertyKind.Data && !isStatic && !computed && methodName == "constructor";
                    if (isConstructor && constructorSeen) throw Error("Duplicate class constructor", Current);
                    constructorSeen |= isConstructor;
                    var parameters = Parameters();
                    var defaults = _lastParameterDefaults.ToArray();
                    var rest = _lastRestParameterIndex;
                    var firstDefault = _lastFirstDefaultParameterIndex;
                    var body = FunctionBody(null, parameters, isAsync, isGenerator, rest, firstDefault.HasValue);
                    var method = new FunctionExpr(parameters.Select(parameter => parameter.Text).ToList(), body)
                    {
                        IsMethod = true, IsAsync = isAsync, IsGenerator = isGenerator, RestParameterIndex = rest, FirstDefaultParameterIndex = firstDefault,
                        ParameterDefaults = defaults, ParameterPatterns = _lastParameterPatterns.ToArray(), Name = methodName,
                        SourceText = SourceFrom(methodStart)
                    };
                    if (isPrivate && accessorKind != ObjectPropertyKind.Data)
                        throw Error("Private accessors are not supported", Current);
                    if (accessorKind == ObjectPropertyKind.Getter && parameters.Count != 0 ||
                        accessorKind == ObjectPropertyKind.Setter && parameters.Count != 1)
                        throw Error("Invalid class accessor parameter count", Current);
                    elements.Add(new ClassElement(key, method, null, isStatic, isConstructor, accessorKind, isPrivate));
                }
                else
                {
                    Expr? initializer = Match(TokenKind.Equal) ? ExpressionWithIn(1) : null;
                    elements.Add(new ClassElement(key, null, initializer, isStatic, false, IsPrivate: isPrivate));
                    Match(TokenKind.Semicolon);
                }
            }
            Need(TokenKind.RightBrace);
            _privateNameScopes.Add(privateScope);
            return new ClassExpr(name, superClass, elements) { Span = SpanFrom(start.Start), SourceText = SourceFrom(start.Start) };
        }
        finally { _strict = outerStrict; _privateNameScope = outerPrivateScope; }
    }

    private void SkipBalanced(TokenKind opening)
    {
        var closing = opening switch
        {
            TokenKind.LeftParen => TokenKind.RightParen,
            TokenKind.LeftBracket => TokenKind.RightBracket,
            TokenKind.LeftBrace => TokenKind.RightBrace,
            _ => throw Error("Expected balanced delimiter", Current)
        };
        var depth = 0;
        while (Current.Kind != TokenKind.End)
        {
            var kind = Take().Kind;
            if (kind == opening) depth++;
            else if (kind == closing && --depth == 0) return;
        }
        throw Error("Unterminated balanced expression", Current);
    }

    private FunctionStmt FunctionDeclaration(string? anonymousName = null)
    {
        var start = Current.Start;
        var isAsync = AsyncFunctionAhead;
        if (isAsync) Take();
        Need(TokenKind.Function);
        var isGenerator = Match(TokenKind.Star);
        Token? name = anonymousName is not null && Current.Kind == TokenKind.LeftParen ? null : Need(TokenKind.Identifier);
        var typeParameters = typeScript && Current.Kind == TokenKind.Less ? ParseTypeParameters() : [];
        var parameters = Parameters();
        var parameterTypes = _lastParameterTypes.ToArray();
        var parameterDefaults = _lastParameterDefaults.ToArray();
        var restParameterIndex = _lastRestParameterIndex;
        var firstDefaultParameterIndex = _lastFirstDefaultParameterIndex;
        var returnType = typeScript && Match(TokenKind.Colon) ? ParseType() : null;
        return new FunctionStmt(name?.Text ?? anonymousName!, parameters.Select(token => token.Text).ToList(), FunctionBody(name, parameters, isAsync, isGenerator, restParameterIndex, firstDefaultParameterIndex.HasValue))
        {
            IsAsync = isAsync,
            IsGenerator = isGenerator,
            RestParameterIndex = restParameterIndex,
            FirstDefaultParameterIndex = firstDefaultParameterIndex,
            ParameterDefaults = parameterDefaults,
            ParameterPatterns = _lastParameterPatterns.ToArray(),
            ParameterTypes = parameterTypes,
            TypeParameters = typeParameters,
            ReturnType = returnType,
            SourceText = SourceFrom(start),
            Span = SpanFrom(start)
        };
    }

    private BlockStmt FunctionBody(Token? name, List<Token> parameters, bool isAsync = false, bool isGenerator = false, int? restParameterIndex = null, bool hasDefaultParameters = false, bool arrow = false)
    {
        var patterns = _lastParameterPatterns;
        if (!arrow && patterns.Any(pattern => pattern is not IdentifierBindingPattern))
        {
            hasDefaultParameters = true;
            parameters = patterns.SelectMany((pattern, i) => PatternNames(pattern).Select(boundName =>
                new Token(TokenKind.Identifier, boundName, parameters[i].Offset, parameters[i].Line, parameters[i].Column))).ToList();
        }
        var outerAsync = _asyncFunction;
        var outerGenerator = _generatorFunction;
        _asyncFunction = isAsync;
        _generatorFunction = isGenerator;
        var outerAllowIn = _allowIn;
        _allowIn = true;
        var outerStrict = _strict;
        var outerLoopDepth = _loopDepth;
        var outerSwitchDepth = _switchDepth;
        var outerLabels = _labels.ToArray();
        _labels.Clear();
        _loopDepth = _switchDepth = 0;
        _functionDepth++;
        try
        {
            var body = Block(directives: true, rejectStrictDirective: restParameterIndex.HasValue || hasDefaultParameters);
            if (name.HasValue) ValidateBinding(name.Value);
            var lexicalNames = DirectDeclarations(body.Body)
                .Where(declaration => declaration.Kind != TokenKind.Var)
                .SelectMany(declaration => declaration.BoundNames())
                .ToHashSet(StringComparer.Ordinal);
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (var parameter in parameters)
            {
                ValidateBinding(parameter);
                if (lexicalNames.Contains(parameter.Text)) throw Error("Parameter conflicts with a lexical declaration", parameter);
                if ((_strict || restParameterIndex.HasValue || hasDefaultParameters) && !names.Add(parameter.Text))
                    throw Error("Duplicate parameter in strict or non-simple parameter list", parameter);
            }
            return body;
        }
        finally
        {
            _lastParameterPatterns = patterns;
            _strict = outerStrict;
            _asyncFunction = outerAsync;
            _generatorFunction = outerGenerator;
            _allowIn = outerAllowIn;
            _loopDepth = outerLoopDepth;
            _switchDepth = outerSwitchDepth;
            _labels.Clear();
            _labels.AddRange(outerLabels);
            _functionDepth--;
        }
    }

    private Stmt LoopBody()
    {
        _loopDepth++;
        try { return Statement(allowDeclaration: false); }
        finally { _loopDepth--; }
    }

    private Stmt LabelledStatement()
    {
        var labels = new List<Token>();
        while (Current.Kind == TokenKind.Identifier && PeekToken(1).Kind == TokenKind.Colon)
        {
            var label = Take();
            Take();
            if (_labels.Any(active => active.Name == label.Text) || labels.Any(active => active.Text == label.Text))
                throw Error($"Duplicate label '{label.Text}'", label);
            labels.Add(label);
        }
        var target = Current.Kind is TokenKind.For or TokenKind.While or TokenKind.Do;
        foreach (var label in labels) _labels.Add((label.Text, target));
        try
        {
            var body = Statement(allowDeclaration: false);
            for (var i = labels.Count - 1; i >= 0; i--)
                body = new LabelledStmt(labels[i].Text, body) { Span = new(labels[i].Start, body.Span.End) };
            return body;
        }
        finally { _labels.RemoveRange(_labels.Count - labels.Count, labels.Count); }
    }

    private Stmt ForStatement()
    {
        if (Current.Kind == TokenKind.Identifier && Current.Text == "await")
        {
            if (!_asyncFunction && !(goal == ParseGoal.Module && _functionDepth == 0))
                throw Error("for await...of is only valid in an async function or module", Current);
            Take();
            Need(TokenKind.LeftParen);
            if (Current.Kind is TokenKind.Var or TokenKind.Let or TokenKind.Const)
                _ = VariableDeclaration(allowMissingConstInitializer: true);
            else
                _ = ExpressionStatementWithoutSemicolon();
            if (Current.Kind != TokenKind.Identifier || Current.Text != "of")
                throw Error("Expected 'of' in for await...of statement", Current);
            Take();
            _ = Expression(1);
            Need(TokenKind.RightParen);
            _ = LoopBody();
            return new SyntaxOnlyStmt("for-await");
        }
        Need(TokenKind.LeftParen);
        if (Match(TokenKind.Semicolon))
        {
            var test = Current.Kind == TokenKind.Semicolon ? null : Expression();
            Need(TokenKind.Semicolon);
            var update = Current.Kind == TokenKind.RightParen ? null : Expression();
            Need(TokenKind.RightParen);
            return new ForStmt(null, test, update, LoopBody());
        }

        var declaration = Current.Kind is TokenKind.Var or TokenKind.Let or TokenKind.Const;
        var previousAllowIn = _allowIn;
        Stmt init;
        try
        {
            _allowIn = false;
            init = declaration
                ? VariableDeclaration(allowMissingConstInitializer: true)
                : ExpressionStatementWithoutSemicolon();
        }
        finally { _allowIn = previousAllowIn; }

        if (Current.Kind == TokenKind.In || Current.Kind == TokenKind.Identifier && Current.Text == "of")
        {
            var delimiter = Take();
            if (declaration)
            {
                if (init is VarListStmt || init is VarStmt { Init: not null })
                    throw Error("Invalid for-in/of declaration", delimiter);
            }
            else if (init is ExprStmt target)
            {
                if (target.Expression is ArrayExpr or ObjectExpr)
                    init = target with { Expression = AssignmentPattern(target.Expression, delimiter) };
                else ValidateTarget(target.Expression, delimiter);
            }
            var source = Expression(delimiter.Kind == TokenKind.In ? 0 : 1);
            Need(TokenKind.RightParen);
            var iterationBody = LoopBody();
            ValidateLoopBindings(init, iterationBody);
            return delimiter.Kind == TokenKind.In ? new ForInStmt(init, source, iterationBody) : new ForOfStmt(init, source, iterationBody);
        }

        foreach (var variable in DirectDeclarations([init]))
            if (variable.Init is null && (variable.Kind == TokenKind.Const || variable.Pattern is not IdentifierBindingPattern))
                throw Error("Loop declaration requires an initializer", Current);
        Need(TokenKind.Semicolon);
        var testExpression = Current.Kind == TokenKind.Semicolon ? null : Expression();
        Need(TokenKind.Semicolon);
        var updateExpression = Current.Kind == TokenKind.RightParen ? null : Expression();
        Need(TokenKind.RightParen);
        var body = LoopBody();
        ValidateLoopBindings(init, body);
        return new ForStmt(init, testExpression, updateExpression, body);
    }

    private void ValidateLoopBindings(Stmt init, Stmt body)
    {
        var lexical = DirectDeclarations([init]).Where(item => item.Kind != TokenKind.Var)
            .SelectMany(item => item.BoundNames()).ToHashSet(StringComparer.Ordinal);
        if (lexical.Count != 0)
            foreach (var (name, start) in VarDeclaredNames([body], includeFunctions: false))
                if (lexical.Contains(name)) throw Error("Declaration conflicts with a loop binding", start);
    }

    private ExprStmt ExpressionStatementWithoutSemicolon()
    {
        var expression = Expression();
        return new ExprStmt(expression) { Span = expression.Span };
    }

    private SwitchStmt SwitchStatement()
    {
        var discriminant = ParenthesizedExpression();
        Need(TokenKind.LeftBrace);
        List<SwitchCase> cases = [];
        var sawDefault = false;
        _switchDepth++;
        try
        {
            while (Current.Kind != TokenKind.RightBrace)
            {
                var start = Current;
                Expr? test;
                if (Match(TokenKind.Case)) test = Expression();
                else
                {
                    Need(TokenKind.Default);
                    if (sawDefault) throw Error("Duplicate default clause", start);
                    sawDefault = true;
                    test = null;
                }
                Need(TokenKind.Colon);
                List<Stmt> body = [];
                while (Current.Kind is not (TokenKind.Case or TokenKind.Default or TokenKind.RightBrace or TokenKind.End))
                    body.Add(Statement());
                cases.Add(new SwitchCase(test, body) { Span = SpanFrom(start.Start) });
            }
            Take();
            ValidateDeclarations(cases.SelectMany(clause => clause.Body), functionsAreLexical: true);
        }
        finally { _switchDepth--; }
        return new SwitchStmt(discriminant, cases);
    }

    private TryStmt TryStatement()
    {
        var body = Block();
        string? catchName = null;
        BindingPattern? catchPattern = null;
        BlockStmt? catchBody = null;
        if (Match(TokenKind.Catch))
        {
            if (Match(TokenKind.LeftParen))
            {
                var binding = BindingTarget();
                if (binding is IdentifierBindingPattern identifier) catchName = identifier.Name;
                else catchPattern = binding;
                Need(TokenKind.RightParen);
            }
            catchBody = Block();
            HashSet<string> caught = new(StringComparer.Ordinal);
            if (catchName is not null) caught.Add(catchName);
            foreach (var name in PatternNames(catchPattern))
                if (!caught.Add(name)) throw Error("Duplicate catch binding", catchBody.Span.Start);
            foreach (var (name, start) in LexicalNames(catchBody.Body, functionsAreLexical: true))
                if (caught.Contains(name)) throw Error("Declaration conflicts with a catch binding", start);
            if (catchPattern is not null)
                foreach (var (name, start) in VarDeclaredNames(catchBody.Body, includeFunctions: false))
                    if (caught.Contains(name)) throw Error("Declaration conflicts with a catch binding", start);
        }
        var finallyBody = Match(TokenKind.Finally) ? Block() : null;
        if (catchBody is null && finallyBody is null) throw Error("Expected catch or finally", Current);
        return new TryStmt(body, catchName, catchBody, finallyBody) { CatchPattern = catchPattern };
    }

    private Expr Expression(int minPrecedence = 0)
    {
        EnterParse();
        try { return ExpressionCore(minPrecedence); }
        finally { _parseDepth--; }
    }

    private Expr ExpressionCore(int minPrecedence)
    {
        if (minPrecedence <= 1 && TryArrow(out var arrow)) return ContinueAfterPostfix(arrow, minPrecedence);
        var left = Primary();
        while (true)
        {
            if (typeScript && minPrecedence <= 14 && Current.Kind == TokenKind.Less && TryGenericCall(left, out var genericCall))
            {
                left = genericCall;
                continue;
            }
            if (minPrecedence <= 14 && Current.Kind == TokenKind.OptionalChain)
            {
                left = OptionalChain(left);
                continue;
            }
            if (minPrecedence <= 14 && TryMember(left, out var member))
            {
                left = member;
                continue;
            }
            if (minPrecedence <= 14 && Current.Kind == TokenKind.LeftParen)
            {
                left = left is SuperExpr
                    ? new SuperCallExpr(Arguments()) { Span = SpanFrom(left.Span.Start) }
                    : new CallExpr(left, Arguments()) { Span = SpanFrom(left.Span.Start) };
                continue;
            }
            if (minPrecedence <= 14 && Current.Kind is TokenKind.Template or TokenKind.TemplateHead)
            {
                var template = TemplateLiteral(Take());
                left = new TaggedTemplateExpr(left, template) { Span = SpanFrom(left.Span.Start) };
                continue;
            }
            if (typeScript && minPrecedence <= 14 && !LineBreak && Current.Kind == TokenKind.Bang)
            {
                Take();
                left = new NonNullExpr(left) { Span = SpanFrom(left.Span.Start) };
                continue;
            }
            if (minPrecedence <= 14 && !LineBreak && Current.Kind is TokenKind.PlusPlus or TokenKind.MinusMinus)
            {
                var op = Take();
                ValidateTarget(left, op);
                return ContinueAfterPostfix(new UpdateExpr(left, op.Kind, Prefix: false) { Span = SpanFrom(left.Span.Start) }, minPrecedence);
            }
            return ContinueAfterPostfix(left, minPrecedence);
        }
    }

    // TypeScript 'as'/'satisfies' assertions share the postfix stage with conditional,
    // assignment, and binary operators, but are never emitted as JavaScript operations.
    private Expr ContinueAfterPostfix(Expr left, int minPrecedence)
    {
        while (true)
        {
            if (typeScript && minPrecedence <= 9 && !LineBreak && Current.Kind == TokenKind.Identifier && Current.Text is "as" or "satisfies")
            {
                var keyword = Take();
                var type = ParseType();
                left = keyword.Text == "as"
                    ? new TypeAssertionExpr(left, type) { Span = SpanFrom(left.Span.Start) }
                    : new SatisfiesExpr(left, type) { Span = SpanFrom(left.Span.Start) };
                continue;
            }
            if (minPrecedence <= 2 && Match(TokenKind.Question))
            {
                var then = ExpressionWithIn(1);
                Need(TokenKind.Colon);
                left = new ConditionalExpr(left, then, Expression(1)) { Span = SpanFrom(left.Span.Start) };
                continue;
            }
            if (!_allowIn && Current.Kind == TokenKind.In) return left;
            var precedence = Precedence(Current.Kind);
            if (precedence < minPrecedence) return left;
            var op = Take();
            var start = left.Span.Start;
            if (precedence == 1)
            {
                var right = Expression(1);
                if (op.Kind == TokenKind.Equal && left is (ArrayExpr or ObjectExpr))
                    left = new DestructuringAssignExpr(AssignmentPattern(left, op), right);
                else
                {
                    ValidateTarget(left, op);
                    left = op.Kind == TokenKind.Equal ? new AssignExpr(left, right) : new CompoundAssignExpr(left, UnderlyingOperator(op.Kind), right);
                }
            }
            else if (op.Kind == TokenKind.Comma)
            {
                var items = new List<Expr> { left, Expression(1) };
                while (Match(TokenKind.Comma)) items.Add(Expression(1));
                left = new SequenceExpr(items);
            }
            else
            {
                if (op.Kind == TokenKind.Power && left is UnaryExpr { IsParenthesized: false })
                    throw Error("An unparenthesized unary expression cannot precede '**'", op);
                var right = Expression(op.Kind == TokenKind.Power ? precedence : precedence + 1);
                if (MixesNullishAndLogical(op.Kind, left) || MixesNullishAndLogical(op.Kind, right))
                    throw Error("Nullish coalescing cannot mix with logical operators without parentheses", op);
                left = new BinaryExpr(left, op.Kind, right);
            }
            left = left with { Span = SpanFrom(start) };
        }
    }

    private Expr Primary()
    {
        if (_lexer is not null && Current.Kind is TokenKind.Slash or TokenKind.SlashEqual)
            _lexer.ReadRegExp(_index);
        var token = Take();
        Expr expression = token.Kind switch
        {
            TokenKind.Number => new LiteralExpr(Number(token)),
            TokenKind.BigInt => new BigIntExpr(Integer(token.Text[..^1])),
            TokenKind.RegExp => RegExpLiteral(token),
            TokenKind.String => StringLiteral(token),
            TokenKind.Template or TokenKind.TemplateHead => TemplateLiteral(token),
            TokenKind.True => new LiteralExpr(true),
            TokenKind.False => new LiteralExpr(false),
            TokenKind.Null => new LiteralExpr(null),
            TokenKind.Identifier when token.Text == "async" && Current.Kind == TokenKind.Function && !LineBreak => AsyncFunctionExpression(),
            TokenKind.Identifier when token.Text == "await" && AllowAwait => new AwaitExpr(Expression(14)),
            TokenKind.Identifier when token.Text == "yield" && _generatorFunction => ParseYieldExpression(token),
            TokenKind.Identifier when token.Text == "import" && goal == ParseGoal.Module && Match(TokenKind.Dot) => ParseImportMeta(),
            TokenKind.Identifier when token.Text == "import" && Current.Kind == TokenKind.LeftParen => DynamicImport(),
            TokenKind.Identifier when token.Text == "super" => new SuperExpr(),
            TokenKind.Identifier or TokenKind.Undefined => Identifier(token),
            TokenKind.Hash => PrivateNameExpression(token),
            TokenKind.Class => ClassExpression(token),
            TokenKind.This => new ThisExpr(),
            TokenKind.Bang or TokenKind.Minus or TokenKind.Plus or TokenKind.Typeof or TokenKind.Void or TokenKind.Delete or TokenKind.Tilde => Unary(token),
            TokenKind.PlusPlus or TokenKind.MinusMinus => PrefixUpdate(token),
            TokenKind.LeftParen => Group(),
            TokenKind.Less when typeScript => ParseAngleAssertion(),
            TokenKind.LeftBracket => ArrayLiteral(),
            TokenKind.LeftBrace => ObjectLiteral(),
            TokenKind.Function => FunctionExpression(),
            TokenKind.New => NewExpression(),
            _ => throw Error("Expected expression", token)
        };
        if (expression is FunctionExpr function && token.Kind != TokenKind.LeftParen)
            return function with { Span = SpanFrom(token.Start), SourceText = SourceFrom(token.Start) };
        return expression with { Span = SpanFrom(token.Start) };
    }

    private YieldExpr ParseYieldExpression(Token token)
    {
        var delegating = !LineBreak && Match(TokenKind.Star);
        Expr? value = null;
        if (delegating || !LineBreak && Current.Kind is not (TokenKind.Semicolon or TokenKind.RightBrace or TokenKind.End or TokenKind.RightParen or TokenKind.RightBracket or TokenKind.Comma or TokenKind.Colon))
            value = Expression(1);
        return new YieldExpr(value, delegating) { Span = SpanFrom(token.Start) };
    }

    private Expr DynamicImport()
    {
        var start = Current;
        var arguments = Arguments();
        if (arguments.Count is < 1 or > 2 || arguments.Any(argument => argument is SpreadExpr))
            throw Error("Invalid dynamic import arguments", start);
        return new DynamicImportExpr(arguments[0], arguments.Count == 2 ? arguments[1] : null);
    }

    private Expr PrivateNameExpression(Token hash)
    {
        var name = Need(TokenKind.Identifier);
        RegisterPrivateReference(name.Text, hash);
        return new PrivateNameExpr(name.Text) { Span = SpanFrom(hash.Start) };
    }

    private Expr Unary(Token token)
    {
        var operand = Expression(14);
        if (_strict && token.Kind == TokenKind.Delete && operand is IdentifierExpr)
            throw Error("Cannot delete an unqualified identifier in strict mode", token);
        return new UnaryExpr(token.Kind, operand);
    }

    private Expr PrefixUpdate(Token token)
    {
        var operand = Expression(14);
        ValidateTarget(operand, token);
        return new UpdateExpr(operand, token.Kind, Prefix: true);
    }

    private static RegExpLiteralExpr RegExpLiteral(Token token)
    {
        var flags = token.RegExpFlags ?? "";
        try
        {
            return new RegExpLiteralExpr(token.Text, flags)
            {
                Definition = Runtime.Builtins.RegExpBuiltins.Compile(token.Text, flags)
            };
        }
        catch (ArgumentException error) { throw Error(error.Message, token); }
    }

    private LiteralExpr StringLiteral(Token token)
    {
        ValidateString(token);
        return new LiteralExpr(token.Text);
    }

    private TemplateExpr TemplateLiteral(Token first)
    {
        var quasis = new List<TemplateElement> { new(first.Raw, first.Text, first.Span) };
        List<Expr> expressions = [];
        if (first.Kind == TokenKind.TemplateHead)
        {
            do
            {
                expressions.Add(ExpressionWithIn());
                if (Current.Kind is not (TokenKind.TemplateMiddle or TokenKind.TemplateTail))
                    throw Error("Expected end of template substitution", Current);
                var part = Take();
                quasis.Add(new TemplateElement(part.Raw, part.Text, part.Span));
            } while (Previous.Kind == TokenKind.TemplateMiddle);
        }
        return new TemplateExpr(quasis, expressions);
    }

    private IdentifierExpr Identifier(Token token)
    {
        if (IsReserved(token.Text)) throw Error("Unexpected reserved identifier", token);
        return new IdentifierExpr(token.Text);
    }

    private Expr ParenthesizedExpression()
    {
        Need(TokenKind.LeftParen);
        return Group();
    }

    private Expr ExpressionWithIn(int minPrecedence = 0)
    {
        var outerAllowIn = _allowIn;
        _allowIn = true;
        try { return Expression(minPrecedence); }
        finally { _allowIn = outerAllowIn; }
    }

    private Expr Group()
    {
        var expression = ExpressionWithIn();
        Need(TokenKind.RightParen);
        return expression with { IsParenthesized = true };
    }

    private ArrayExpr ArrayLiteral()
    {
        var elements = new List<Expr>();
        while (Current.Kind != TokenKind.RightBracket)
        {
            if (Match(TokenKind.Comma))
            {
                elements.Add(new ArrayHoleExpr { Span = Previous.Span });
                continue;
            }
            elements.Add(Match(TokenKind.Ellipsis) ? new SpreadExpr(ExpressionWithIn(1)) : ExpressionWithIn(1));
            if (!Match(TokenKind.Comma)) break;
        }
        var trailingComma = Previous.Kind == TokenKind.Comma;
        Need(TokenKind.RightBracket);
        return new ArrayExpr(elements) { TrailingComma = trailingComma };
    }

    private List<Expr> Arguments()
    {
        Need(TokenKind.LeftParen);
        return DelimitedExpressions(TokenKind.RightParen);
    }

    private List<Expr> DelimitedExpressions(TokenKind end)
    {
        List<Expr> expressions = [];
        while (Current.Kind != end)
        {
            expressions.Add(Match(TokenKind.Ellipsis) ? new SpreadExpr(ExpressionWithIn(1)) : ExpressionWithIn(1));
            if (!Match(TokenKind.Comma)) break;
        }
        Need(end);
        return expressions;
    }

    private ObjectExpr ObjectLiteral()
    {
        var properties = new List<ObjectProperty>();
        var hasProto = false;
        while (Current.Kind != TokenKind.RightBrace)
        {
            var start = Current;
            if (Match(TokenKind.Ellipsis))
            {
                var spread = ExpressionWithIn(1);
                properties.Add(new ObjectProperty(new LiteralExpr(string.Empty), spread, ObjectPropertyKind.Spread));
                if (!Match(TokenKind.Comma)) break;
                continue;
            }
            var kind = ObjectPropertyKind.Data;
            var isAsyncMethod = false;
            if (start.Kind == TokenKind.Identifier &&
                (IsIdentifierName(PeekToken(1)) || PeekToken(1).Kind is TokenKind.String or TokenKind.Number or TokenKind.LeftBracket))
            {
                if (start.Text == "get") kind = ObjectPropertyKind.Getter;
                if (start.Text == "set") kind = ObjectPropertyKind.Setter;
                isAsyncMethod = start.Text == "async" && !PeekToken(1).HasLineTerminatorBefore;
                if (isAsyncMethod || kind != ObjectPropertyKind.Data) Take();
            }
            var isGeneratorMethod = Match(TokenKind.Star);
            var key = Take();
            var computed = key.Kind == TokenKind.LeftBracket;
            Expr name;
            if (computed)
            {
                name = ExpressionWithIn();
                Need(TokenKind.RightBracket);
            }
            else if (key.Kind == TokenKind.String) name = StringLiteral(key) with { Span = key.Span };
            else if (key.Kind == TokenKind.Number) name = new LiteralExpr(Number(key)) { Span = key.Span };
            else if (IsIdentifierName(key)) name = new LiteralExpr(key.Text) { Span = key.Span };
            else throw Error("Expected property name", key);

            Expr value;
            var isShoneInitializer = false;
            if (!isAsyncMethod && kind == ObjectPropertyKind.Data && key.Kind == TokenKind.Identifier && Match(TokenKind.Equal))
            {
                value = ExpressionWithIn(1);
                isShoneInitializer = true;
            }
            else if (!isAsyncMethod && kind == ObjectPropertyKind.Data && Match(TokenKind.Colon))
            {
                if (!computed && key.Text == "__proto__")
                {
                    if (hasProto) throw Error("Duplicate __proto__ property", key);
                    hasProto = true;
                    kind = ObjectPropertyKind.Prototype;
                }
                value = ExpressionWithIn(1);
            }
            else if (Current.Kind == TokenKind.LeftParen || typeScript && Current.Kind == TokenKind.Less)
            {
                var typeParameters = typeScript && Current.Kind == TokenKind.Less ? ParseTypeParameters() : [];
                var parameters = Parameters();
                var parameterTypes = _lastParameterTypes.ToArray();
                var parameterDefaults = _lastParameterDefaults.ToArray();
                var restParameterIndex = _lastRestParameterIndex;
                var firstDefaultParameterIndex = _lastFirstDefaultParameterIndex;
                var returnType = typeScript && Match(TokenKind.Colon) ? ParseType() : null;
                if (kind == ObjectPropertyKind.Getter && parameters.Count != 0 || kind == ObjectPropertyKind.Setter && parameters.Count != 1)
                    throw Error("Invalid accessor parameter count", start);
                if (kind == ObjectPropertyKind.Setter && restParameterIndex.HasValue)
                    throw Error("Setter cannot have a rest parameter", start);
                var body = FunctionBody(null, parameters, isAsyncMethod, isGeneratorMethod, restParameterIndex, firstDefaultParameterIndex.HasValue);
                if (_lastParameterPatterns.All(pattern => pattern is IdentifierBindingPattern) &&
                    parameters.Select(parameter => parameter.Text).Distinct(StringComparer.Ordinal).Count() != parameters.Count)
                    throw Error("Duplicate method parameters", key);
                value = new FunctionExpr(parameters.Select(parameter => parameter.Text).ToList(), body)
                {
                    IsMethod = true,
                    IsAsync = isAsyncMethod,
                    IsGenerator = isGeneratorMethod,
                    RestParameterIndex = restParameterIndex,
                    FirstDefaultParameterIndex = firstDefaultParameterIndex,
                    ParameterDefaults = parameterDefaults,
                    ParameterPatterns = _lastParameterPatterns.ToArray(),
                    ParameterTypes = parameterTypes,
                    TypeParameters = typeParameters,
                    ReturnType = returnType,
                    SourceText = SourceFrom(start.Start),
                    Span = SpanFrom(key.Span.Start)
                };
            }
            else if (!isAsyncMethod && kind == ObjectPropertyKind.Data && key.Kind == TokenKind.Identifier)
            {
                value = Identifier(key) with { Span = key.Span };
            }
            else throw Error("Expected property initializer or method", Current);
            properties.Add(new ObjectProperty(name, value, kind, isShoneInitializer));
            if (!Match(TokenKind.Comma)) break;
        }
        var trailingComma = Previous.Kind == TokenKind.Comma;
        Need(TokenKind.RightBrace);
        return new ObjectExpr(properties) { TrailingComma = trailingComma };
    }

    private FunctionExpr AsyncFunctionExpression()
    {
        Need(TokenKind.Function);
        return FunctionExpression(isAsync: true);
    }

    private FunctionExpr FunctionExpression(bool isAsync = false)
    {
        var isGenerator = Match(TokenKind.Star);
        Token? name = Current.Kind == TokenKind.Identifier ? Take() : null;
        var typeParameters = typeScript && Current.Kind == TokenKind.Less ? ParseTypeParameters() : [];
        var parameters = Parameters();
        var parameterTypes = _lastParameterTypes.ToArray();
        var parameterDefaults = _lastParameterDefaults.ToArray();
        var restParameterIndex = _lastRestParameterIndex;
        var firstDefaultParameterIndex = _lastFirstDefaultParameterIndex;
        var returnType = typeScript && Match(TokenKind.Colon) ? ParseType() : null;
        return new FunctionExpr(parameters.Select(token => token.Text).ToList(), FunctionBody(name, parameters, isAsync, isGenerator, restParameterIndex, firstDefaultParameterIndex.HasValue))
        {
            IsAsync = isAsync,
            IsGenerator = isGenerator,
            RestParameterIndex = restParameterIndex,
            FirstDefaultParameterIndex = firstDefaultParameterIndex,
            ParameterDefaults = parameterDefaults,
            ParameterPatterns = _lastParameterPatterns.ToArray(),
            Name = name?.Text,
            ParameterTypes = parameterTypes,
            TypeParameters = typeParameters,
            ReturnType = returnType
        };
    }

    private Expr NewExpression()
    {
        if (Current.Kind == TokenKind.Dot && PeekToken(1) is { Kind: TokenKind.Identifier, Text: "target" })
        {
            if (_functionDepth == 0) throw Error("new.target is only valid inside a function", Current);
            Take();
            Take();
            return new NewTargetExpr();
        }
        if (Current.Kind == TokenKind.Identifier && Current.Text == "import" && PeekToken(1).Kind == TokenKind.LeftParen)
            throw Error("Dynamic import cannot be a constructor target", Current);
        var target = Primary();
        while (TryMember(target, out var member)) target = member;
        if (Current.Kind == TokenKind.OptionalChain) throw Error("Optional chain cannot be a constructor target", Current);
        return new NewExpr(target, Current.Kind == TokenKind.LeftParen ? Arguments() : []);
    }

    private OptionalChainExpr OptionalChain(Expr target)
    {
        List<OptionalChainSegment> segments = [];
        while (true)
        {
            var optional = Match(TokenKind.OptionalChain);
            if (Current.Kind == TokenKind.LeftParen) segments.Add(new ChainCall(Arguments(), optional));
            else if (Match(TokenKind.LeftBracket))
            {
                var key = ExpressionWithIn();
                Need(TokenKind.RightBracket);
                segments.Add(new ChainMember(key, optional));
            }
            else if (optional || Match(TokenKind.Dot)) segments.Add(new ChainMember(PropertyName(), optional));
            else break;
        }
        return new OptionalChainExpr(target, segments) { Span = SpanFrom(target.Span.Start) };
    }

    private Expr PropertyName()
    {
        if (Current.Kind == TokenKind.Hash)
        {
            var hash = Take();
            var name = Need(TokenKind.Identifier);
            RegisterPrivateReference(name.Text, hash);
            return new PrivateNameExpr(name.Text) { Span = SpanFrom(hash.Start) };
        }
        var property = Take();
        if (!IsIdentifierName(property)) throw Error("Expected property name", property);
        return new LiteralExpr(property.Text) { Span = property.Span };
    }

    private bool TryMember(Expr target, out Expr member)
    {
        Expr key;
        if (Match(TokenKind.Dot)) key = PropertyName();
        else if (Match(TokenKind.LeftBracket))
        {
            key = ExpressionWithIn();
            Need(TokenKind.RightBracket);
        }
        else
        {
            member = target;
            return false;
        }
        member = target is SuperExpr ? new SuperMemberExpr(key) { Span = SpanFrom(target.Span.Start) }
            : new MemberExpr(target, key) { Span = SpanFrom(target.Span.Start) };
        return true;
    }

    // Conversion is context-sensitive: legacy leading-zero literals are valid in sloppy
    // JavaScript but rejected in strict scripts and modules.
    private double Number(Token token)
    {
        var text = token.Text;
        if (text.Length > 1 && text[0] == '0' && char.IsAsciiDigit(text[1]))
        {
            if (_strict) throw Error("Leading-zero numeric literal in strict mode", token);
            if (text.All(ch => ch is >= '0' and <= '7')) return (double)Integer(text, legacyOctal: true);
        }
        if (text.Length > 2 && text[0] == '0' && text[1] is 'x' or 'X' or 'o' or 'O' or 'b' or 'B')
            return (double)Integer(text);
        if (double.TryParse(text.Replace("_", "", StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return value;
        throw Error("Invalid numeric literal", token);
    }

    private BigInt Integer(string text, bool legacyOctal = false)
    {
        var radix = legacyOctal ? 8 : 10;
        var start = 0;
        if (text.Length > 2 && text[0] == '0')
        {
            radix = char.ToLowerInvariant(text[1]) switch { 'x' => 16, 'o' => 8, 'b' => 2, _ => radix };
            if (!legacyOctal && radix != 10) start = 2;
        }
        BigInt result = 0;
        foreach (var digit in text.AsSpan(start))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (digit == '_') continue;
            var value = char.IsAsciiDigit(digit) ? digit - '0' : char.ToLowerInvariant(digit) - 'a' + 10;
            result = result * radix + value;
        }
        return result;
    }

    private bool IsReserved(string identifier) => identifier is "enum" or "class" or "extends" or "super" or
        "import" or "export" or "do" or "with" or "debugger" || _generatorFunction && identifier == "yield" ||
        (goal == ParseGoal.Module || _asyncFunction) && identifier == "await" ||
        _strict && identifier is "implements" or "interface" or "package" or "private" or "protected" or "public" or "static" or "yield" &&
        !(typeScript && identifier is "implements" or "interface" or "private" or "protected" or "public" or "static");

    private void ValidateBinding(Token token)
    {
        if (IsReserved(token.Text) || _strict && token.Text is "eval" or "arguments")
            throw Error("Invalid binding identifier", token);
    }

    private static IEnumerable<VarStmt> DirectDeclarations(IEnumerable<Stmt> statements)
    {
        foreach (var statement in statements)
        {
            if (statement is VarStmt declaration) yield return declaration;
            else if (statement is VarListStmt list)
                foreach (var item in list.Declarations) yield return item;
        }
    }

    private static IEnumerable<Stmt> NestedStatements(Stmt statement) => statement switch
    {
        BlockStmt block => block.Body,
        WithStmt with => [with.Body],
        IfStmt { Else: not null } conditional => [conditional.Then, conditional.Else],
        IfStmt conditional => [conditional.Then],
        WhileStmt loop => [loop.Body],
        DoWhileStmt loop => [loop.Body],
        ForOfStmt loop => [loop.Init, loop.Body],
        ForStmt { Init: not null } loop => [loop.Init, loop.Body],
        ForStmt loop => [loop.Body],
        ForInStmt loop => [loop.Init, loop.Body],
        SwitchStmt selection => selection.Cases.SelectMany(clause => clause.Body),
        TryStmt handling => new[] { handling.Body, handling.CatchBody, handling.FinallyBody }.OfType<Stmt>(),
        _ => []
    };

    private static IEnumerable<(string Name, SourcePosition Start)> VarDeclaredNames(IEnumerable<Stmt> statements, bool includeFunctions)
    {
        foreach (var declaration in DirectDeclarations(statements))
            if (declaration.Kind == TokenKind.Var)
                foreach (var name in declaration.BoundNames()) yield return (name, declaration.Span.Start);
        foreach (var statement in statements)
        {
            if (includeFunctions && statement is FunctionStmt function)
                yield return (function.Name, function.Span.Start);
            foreach (var name in VarDeclaredNames(NestedStatements(statement), includeFunctions: false))
                yield return name;
        }
    }

    private static IEnumerable<(string Name, SourcePosition Start)> LexicalNames(IEnumerable<Stmt> statements, bool functionsAreLexical)
    {
        foreach (var declaration in DirectDeclarations(statements))
            if (declaration.Kind != TokenKind.Var)
                foreach (var name in declaration.BoundNames()) yield return (name, declaration.Span.Start);
        if (functionsAreLexical)
            foreach (var statement in statements)
                if (statement is FunctionStmt function) yield return (function.Name, function.Span.Start);
    }

    private void ValidateDeclarations(IEnumerable<Stmt> statements, bool functionsAreLexical)
    {
        HashSet<string> lexical = new(StringComparer.Ordinal);
        if (typeScript)
            foreach (var enumeration in statements.OfType<EnumStmt>())
                if (!lexical.Add(enumeration.Name)) throw Error("Duplicate enum declaration", enumeration.Span.Start);
        foreach (var (name, start) in LexicalNames(statements, functionsAreLexical: false))
            if (!lexical.Add(name)) throw Error("Duplicate lexical declaration", start);
        if (functionsAreLexical)
        {
            HashSet<string> functions = new(StringComparer.Ordinal);
            foreach (var function in statements.OfType<FunctionStmt>())
                if (lexical.Contains(function.Name) || !functions.Add(function.Name) && _strict)
                    throw Error("Duplicate lexical declaration", function.Span.Start);
            lexical.UnionWith(functions);
        }
        if (lexical.Count == 0) return;
        foreach (var (name, start) in VarDeclaredNames(statements, includeFunctions: !functionsAreLexical))
            if (lexical.Contains(name)) throw Error("Declaration conflicts with a lexical declaration", start);
    }

    private void ValidateString(Token token)
    {
        if (_strict && token.HasLegacyOctalEscape) throw Error("Legacy numeric escape in strict mode", token);
    }

    private void ValidateTarget(Expr target, Token op)
    {
        if (target is not (IdentifierExpr or MemberExpr or SuperMemberExpr) ||
            _strict && target is IdentifierExpr { Name: "eval" or "arguments" })
            throw Error("Invalid assignment or update target", op);
    }

    // Keep a slice, not a copy per nested function. Function.prototype.toString must
    // preserve comments, escapes and whitespace from the original source.
    private ReadOnlyMemory<char> SourceFrom(SourcePosition start) =>
        _lexer is null ? default : _lexer.SourceText[start.Offset..Previous.End.Offset];

    private SourceSpan SpanFrom(SourcePosition start) => new(start, Previous.End);

    private static bool IsIdentifierName(Token token) => token.Kind is TokenKind.Identifier or TokenKind.Undefined or TokenKind.Class ||
        token.Kind is >= TokenKind.Let and <= TokenKind.This ||
        token.Kind is >= TokenKind.Typeof and <= TokenKind.Finally ||
        token.Kind is TokenKind.Delete or TokenKind.Instanceof or TokenKind.In or TokenKind.Do ||
        token.Kind is >= TokenKind.For and <= TokenKind.Continue || token.Kind == TokenKind.With;

    private static int Precedence(TokenKind kind) => kind switch
    {
        TokenKind.Comma => 0,
        TokenKind.Equal or TokenKind.PlusEqual or TokenKind.MinusEqual or TokenKind.StarEqual or TokenKind.SlashEqual or TokenKind.PercentEqual or
            TokenKind.BitwiseAndEqual or TokenKind.BitwiseOrEqual or TokenKind.BitwiseXorEqual or
            TokenKind.ShiftLeftEqual or TokenKind.ShiftRightEqual or TokenKind.ShiftUnsignedRightEqual or TokenKind.PowerEqual or
            TokenKind.AndAndEqual or TokenKind.OrOrEqual or TokenKind.NullishAssign => 1,
        TokenKind.OrOr or TokenKind.NullishCoalescing => 3,
        TokenKind.AndAnd => 4,
        TokenKind.BitwiseOr => 5,
        TokenKind.BitwiseXor => 6,
        TokenKind.BitwiseAnd => 7,
        TokenKind.EqualEqual or TokenKind.StrictEqual or TokenKind.NotEqual or TokenKind.StrictNotEqual => 8,
        TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual or TokenKind.Instanceof or TokenKind.In => 9,
        TokenKind.ShiftLeft or TokenKind.ShiftRight or TokenKind.ShiftUnsignedRight => 10,
        TokenKind.Plus or TokenKind.Minus => 11,
        TokenKind.Star or TokenKind.Slash or TokenKind.Percent => 12,
        TokenKind.Power => 13,
        _ => -1
    };

    private static bool MixesNullishAndLogical(TokenKind op, Expr operand) =>
        operand is BinaryExpr { IsParenthesized: false } binary &&
        (op == TokenKind.NullishCoalescing && binary.Op is TokenKind.AndAnd or TokenKind.OrOr ||
         op is TokenKind.AndAnd or TokenKind.OrOr && binary.Op == TokenKind.NullishCoalescing);

    private static TokenKind UnderlyingOperator(TokenKind kind) => kind switch
    {
        TokenKind.PlusEqual => TokenKind.Plus,
        TokenKind.MinusEqual => TokenKind.Minus,
        TokenKind.StarEqual => TokenKind.Star,
        TokenKind.SlashEqual => TokenKind.Slash,
        TokenKind.PercentEqual => TokenKind.Percent,
        TokenKind.BitwiseAndEqual => TokenKind.BitwiseAnd,
        TokenKind.BitwiseOrEqual => TokenKind.BitwiseOr,
        TokenKind.BitwiseXorEqual => TokenKind.BitwiseXor,
        TokenKind.ShiftLeftEqual => TokenKind.ShiftLeft,
        TokenKind.ShiftRightEqual => TokenKind.ShiftRight,
        TokenKind.ShiftUnsignedRightEqual => TokenKind.ShiftUnsignedRight,
        TokenKind.PowerEqual => TokenKind.Power,
        TokenKind.AndAndEqual => TokenKind.AndAnd,
        TokenKind.OrOrEqual => TokenKind.OrOr,
        TokenKind.NullishAssign => TokenKind.NullishCoalescing,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static JsSyntaxException Error(string message, Token token) => Error(message, token.Start);

    private static JsSyntaxException Error(string message, SourcePosition position) => new(message, position.Line, position.Column)
    {
        Offset = position.Offset
    };
}
