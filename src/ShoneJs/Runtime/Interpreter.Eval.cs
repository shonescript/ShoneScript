// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Parsing;

namespace ShoneJs.Runtime;

public sealed partial class Interpreter
{
    private JsFunction? _evalFunction;
    internal int MaximumSourceLength { get; set; } = 4_000_000;

    internal void InitializeEval()
    {
        var function = new JsFunction(args => EvaluateEval(args.Length == 0 ? JsValue.Undefined : args[0], direct: false), 1)
        {
            Prototype = _functionPrototype
        };
        function.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From("eval"), configurable: true));
        _evalFunction = function;
        SetGlobal("eval", JsValue.From(function));
    }

    private JsValue EvaluateEval(JsValue sourceValue, bool direct)
    {
        if (sourceValue.Type != JsType.String) return sourceValue;
        var source = (string)sourceValue.Data!;
        if (source.Length > MaximumSourceLength) throw new InvalidOperationException("Source length limit exceeded");
        CheckCancellation();

        var caller = CaptureContext();
        Parser parser;
        List<Stmt> statements;
        try
        {
            parser = new Parser(Lexer.CreateForParser(source, _operationCancellation, allowHtmlComments: true), forceStrict: direct && caller.Strict,
                typeScript: true, cancellationToken: _operationCancellation);
            statements = parser.ParseTypeScript();
        }
        catch (JsSyntaxException error)
        {
            throw new JsException(JsValue.From(new JsError("SyntaxError", error.Message)));
        }
        var strict = parser.IsStrict;
        var varEnvironment = direct
            ? strict ? new EnvironmentRecord(caller.Env) : caller.VarEnv
            : strict ? new EnvironmentRecord(_global) : _global;
        var lexicalEnvironment = direct
            ? new EnvironmentRecord(strict ? varEnvironment : caller.Env)
            : new EnvironmentRecord(varEnvironment);

        if (direct && !strict)
        {
            var varNames = HoistedVariables(statements)
                .SelectMany(variable => variable.BoundNames(ConsumeStep))
                .ToHashSet(StringComparer.Ordinal);
            foreach (var name in varNames)
                for (var scope = caller.Env; scope is not null; scope = scope.Parent)
                {
                    if (scope.HasLexical(name)) throw new JsException(JsValue.From(new JsError("SyntaxError", $"Identifier '{name}' has already been declared")));
                    if (scope == caller.VarEnv) break;
                }
        }

        _env = lexicalEnvironment;
        _varEnv = varEnvironment;
        _strict = strict;
        _this = direct ? caller.This : JsValue.From(_globalObject);
        _activeModule = null;
        try
        {
            PrepareScope(statements, _env, functionScope: true);
            return ScriptCompletionValue(ExecuteList(statements));
        }
        catch (JsException error)
        {
            AttachErrorPrototype(error);
            throw;
        }
        catch (JsSyntaxException error)
        {
            throw new JsException(JsValue.From(new JsError("SyntaxError", error.Message)));
        }
        finally
        {
            RestoreContext(caller);
        }
    }
}
