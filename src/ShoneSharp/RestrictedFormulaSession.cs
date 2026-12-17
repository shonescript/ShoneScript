using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;

namespace ShoneCs;

/// <summary>Persistent, synchronous formulas for controlled inputs only. Not a security sandbox.
/// The step budget limits syntax nodes; cancellation is cooperative, not a CLR execution interrupt.</summary>
public sealed class RestrictedFormulaSession
{
    private readonly RestrictedFormulaGlobals _globals;
    private readonly ScriptOptions _options;
    private ScriptState<object?>? _state;

    internal RestrictedFormulaSession(Func<string> getTitle, Action<string> setTitle,
        Func<string> getHref, Action<string, string> log)
    {
        ArgumentNullException.ThrowIfNull(getTitle);
        ArgumentNullException.ThrowIfNull(setTitle);
        ArgumentNullException.ThrowIfNull(getHref);
        ArgumentNullException.ThrowIfNull(log);
        _globals = new RestrictedFormulaGlobals(getTitle, setTitle, getHref, log);
        _options = ScriptOptions.Default
            .WithReferences(typeof(object).Assembly, typeof(RestrictedFormulaGlobals).Assembly)
            .WithImports();
    }

    /// <summary>Executes one validated submission synchronously on the calling thread.</summary>
    public object? Execute(string source, int maximumSteps, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (maximumSteps < 1) throw new ArgumentOutOfRangeException(nameof(maximumSteps));
        token.ThrowIfCancellationRequested();

        // Parse as script before constructing any scripting compilation; directives are never evaluated.
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest, kind: SourceCodeKind.Script);
        var tree = CSharpSyntaxTree.ParseText(source, parseOptions, cancellationToken: token);
        var root = tree.GetCompilationUnitRoot(token);
        if (root.ContainsDirectives)
            throw new SharpCompilationException("Preprocessor directives are not allowed in restricted formulas.");
        var parseErrors = tree.GetDiagnostics(token).Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (parseErrors.Length != 0) throw new SharpCompilationException(parseErrors);
        if (root.Members.Any(member => member is not (GlobalStatementSyntax or FieldDeclarationSyntax)) || root.Usings.Count != 0 || root.Externs.Count != 0 || root.AttributeLists.Count != 0)
            throw new SharpCompilationException("Only formula statements are allowed.");
        RestrictedSyntaxValidator.CheckBudget(root, maximumSteps, token);
        RestrictedSyntaxValidator.Validate(root);

        token.ThrowIfCancellationRequested();
        var script = _state is null
            ? CSharpScript.Create<object?>(source, _options, typeof(RestrictedFormulaGlobals))
            : _state.Script.ContinueWith<object?>(source, _options);
        var compilation = script.GetCompilation();
        var diagnostics = compilation.GetDiagnostics(token)
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (diagnostics.Length != 0) throw new SharpCompilationException(diagnostics);
        var semanticTree = compilation.SyntaxTrees.Single();
        RestrictedSyntaxValidator.ValidateSymbols(semanticTree.GetRoot(token), compilation.GetSemanticModel(semanticTree), token);
        token.ThrowIfCancellationRequested();

        // No awaits, continuations, or task scheduling: host callbacks remain on this thread.
        _state = _state is null
            ? script.RunAsync(_globals, cancellationToken: token).GetAwaiter().GetResult()
            : script.RunFromAsync(_state, cancellationToken: token).GetAwaiter().GetResult();
        token.ThrowIfCancellationRequested();
        return _state.ReturnValue;
    }
}

/// <summary>The only host values visible to restricted formulas.</summary>
public sealed class RestrictedFormulaGlobals
{
    internal RestrictedFormulaGlobals(Func<string> getTitle, Action<string> setTitle,
        Func<string> getHref, Action<string, string> log)
    {
        window = new RestrictedWindow(getTitle, setTitle, getHref);
        console = new RestrictedConsole(log);
    }

    public RestrictedWindow window { get; }
    public RestrictedConsole console { get; }
}

public sealed class RestrictedWindow
{
    internal RestrictedWindow(Func<string> getTitle, Action<string> setTitle, Func<string> getHref)
    {
        document = new RestrictedDocument(getTitle, setTitle);
        location = new RestrictedLocation(getHref);
    }
    public RestrictedDocument document { get; }
    public RestrictedLocation location { get; }
}

public sealed class RestrictedDocument
{
    private readonly Func<string> _getTitle;
    private readonly Action<string> _setTitle;
    internal RestrictedDocument(Func<string> getTitle, Action<string> setTitle) { _getTitle = getTitle; _setTitle = setTitle; }
    public string title { get => _getTitle(); set => _setTitle(value); }
}

public sealed class RestrictedLocation
{
    private readonly Func<string> _getHref;
    internal RestrictedLocation(Func<string> getHref) => _getHref = getHref;
    public string href => _getHref();
}

public sealed class RestrictedConsole
{
    private readonly Action<string, string> _log;
    internal RestrictedConsole(Action<string, string> log) => _log = log;
    public void log(params object?[] values) => Write("log", values);
    public void info(params object?[] values) => Write("info", values);
    public void warn(params object?[] values) => Write("warn", values);
    public void error(params object?[] values) => Write("error", values);
    private void Write(string level, object?[] values) => _log(level, string.Join(" ", values.Select(value => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "")));
}

internal static class RestrictedSyntaxValidator
{
    internal static void Validate(CompilationUnitSyntax root)
    {
        if (root.DescendantNodes().Any(node => node is AttributeListSyntax)) Reject();
        foreach (var field in root.Members.OfType<FieldDeclarationSyntax>())
        {
            if (field.Modifiers.Count != 0 || field.Declaration.Variables.Any(v => v.Initializer is null)) Reject();
            if (!IsAllowedType(field.Declaration.Type)) Reject();
            foreach (var variable in field.Declaration.Variables) ValidateExpression(variable.Initializer!.Value);
        }
        foreach (var statement in root.Members.OfType<GlobalStatementSyntax>().Select(x => x.Statement))
        {
            if (statement is LocalDeclarationStatementSyntax local)
            {
                if (local.UsingKeyword != default || local.AwaitKeyword != default || local.Declaration.Variables.Any(v => v.Initializer is null))
                    Reject();
                if (!IsAllowedType(local.Declaration.Type)) Reject();
                foreach (var variable in local.Declaration.Variables) ValidateExpression(variable.Initializer!.Value);
            }
            else if (statement is ExpressionStatementSyntax expression) ValidateExpression(expression.Expression);
            else Reject();
        }
    }

    private static void ValidateExpression(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax:
            case IdentifierNameSyntax:
                return;
            case ParenthesizedExpressionSyntax p:
                ValidateExpression(p.Expression); return;
            case MemberAccessExpressionSyntax member:
                if (Path(member) is not ("window.document.title" or "window.location.href" or "window.document" or "window.location")) Reject();
                return;
            case InvocationExpressionSyntax call:
                if (call.Expression is not MemberAccessExpressionSyntax method ||
                    Path(method) is not ("console.log" or "console.info" or "console.warn" or "console.error") ||
                    call.ArgumentList.Arguments.Any(argument => argument.NameColon is not null || argument.RefKindKeyword != default)) Reject();
                foreach (var argument in call.ArgumentList.Arguments) ValidateExpression(argument.Expression);
                return;
            case AssignmentExpressionSyntax assignment when assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) ||
                assignment.IsKind(SyntaxKind.AddAssignmentExpression) || assignment.IsKind(SyntaxKind.SubtractAssignmentExpression) ||
                assignment.IsKind(SyntaxKind.MultiplyAssignmentExpression) || assignment.IsKind(SyntaxKind.DivideAssignmentExpression):
                if (assignment.Left is not IdentifierNameSyntax && Path(assignment.Left) != "window.document.title") Reject();
                ValidateExpression(assignment.Right); return;
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression) || binary.IsKind(SyntaxKind.SubtractExpression) ||
                binary.IsKind(SyntaxKind.MultiplyExpression) || binary.IsKind(SyntaxKind.DivideExpression) || binary.IsKind(SyntaxKind.ModuloExpression) ||
                binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression) || binary.IsKind(SyntaxKind.LessThanExpression) ||
                binary.IsKind(SyntaxKind.LessThanOrEqualExpression) || binary.IsKind(SyntaxKind.GreaterThanExpression) || binary.IsKind(SyntaxKind.GreaterThanOrEqualExpression) ||
                binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression):
                ValidateExpression(binary.Left); ValidateExpression(binary.Right); return;
            case PrefixUnaryExpressionSyntax unary when unary.IsKind(SyntaxKind.UnaryMinusExpression) || unary.IsKind(SyntaxKind.UnaryPlusExpression) ||
                unary.IsKind(SyntaxKind.LogicalNotExpression):
                ValidateExpression(unary.Operand); return;
            case ConditionalExpressionSyntax conditional:
                ValidateExpression(conditional.Condition); ValidateExpression(conditional.WhenTrue); ValidateExpression(conditional.WhenFalse); return;
            default: Reject(); return;
        }
    }

    internal static void CheckBudget(SyntaxNode root, int steps, CancellationToken token)
    {
        var pending = new Stack<(SyntaxNode Node, int Depth)>();
        pending.Push((root, 1));
        while (pending.TryPop(out var item))
        {
            if (item.Depth > 128) throw new SharpCompilationException("The restricted formula exceeds the maximum syntax depth.");
            foreach (var child in item.Node.ChildNodes())
            {
                token.ThrowIfCancellationRequested();
                if (--steps < 0) throw new TimeoutException("The restricted formula exceeded its step budget.");
                pending.Push((child, item.Depth + 1));
            }
        }
    }

    internal static void ValidateSymbols(SyntaxNode root, SemanticModel model, CancellationToken token)
    {
        foreach (var node in root.DescendantNodes())
        {
            token.ThrowIfCancellationRequested();
            if (node is not (IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax)) continue;
            var symbol = model.GetSymbolInfo(node, token).Symbol;
            if (symbol is IMethodSymbol { ContainingType.Name: nameof(RestrictedConsole), Name: "log" or "info" or "warn" or "error" }) continue;
            if (node is InvocationExpressionSyntax) Reject();
            if (symbol is IPropertySymbol property && (property.ContainingType.Name, property.Name) is
                (nameof(RestrictedFormulaGlobals), "window" or "console") or (nameof(RestrictedWindow), "document" or "location") or
                (nameof(RestrictedDocument), "title") or (nameof(RestrictedLocation), "href")) continue;
            if (node is IdentifierNameSyntax && symbol is ILocalSymbol or IFieldSymbol { ContainingType.IsScriptClass: true }) continue;
            if (node is IdentifierNameSyntax { IsVar: true } && symbol is INamedTypeSymbol { SpecialType:
                SpecialType.System_Int32 or SpecialType.System_String or SpecialType.System_Boolean or
                SpecialType.System_Double or SpecialType.System_Int64 or SpecialType.System_Decimal }) continue;
            Reject();
        }
    }

    private static bool IsAllowedType(TypeSyntax type) => type switch
    {
        PredefinedTypeSyntax predefined => predefined.Keyword.Kind() is SyntaxKind.IntKeyword or SyntaxKind.StringKeyword or
            SyntaxKind.BoolKeyword or SyntaxKind.DoubleKeyword or SyntaxKind.LongKeyword or SyntaxKind.DecimalKeyword,
        IdentifierNameSyntax { Identifier.ValueText: "var" } => true,
        _ => false
    };

    private static string Path(SyntaxNode node) => node switch
    {
        IdentifierNameSyntax id => id.Identifier.ValueText,
        MemberAccessExpressionSyntax member => Path(member.Expression) + "." + member.Name.Identifier.ValueText,
        _ => ""
    };

    private static void Reject() => throw new SharpCompilationException("The restricted formula contains a disallowed syntax construct.");
}
