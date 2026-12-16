// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Parsing;

namespace ShoneJs.Runtime;

public sealed partial class Interpreter
{
    private void CreateLexicalBindings(EnvironmentRecord scope, VarStmt variable)
    {
        foreach (var name in variable.BoundNames(ConsumeStep))
            scope.Create(name, variable.Kind == TokenKind.Let, lexical: true);
    }

    // Only resumable contexts can suspend in a computed key or initializer.
    private async JsOperation<JsValue> BindPattern(BindingPattern pattern, JsValue value, bool writeVar = false, bool async = false)
    {
        ConsumeStep();
        switch (pattern)
        {
            case IdentifierBindingPattern identifier:
                if (writeVar) WriteBinding(_varEnv, identifier.Name, value);
                else _env.Initialize(identifier.Name, value);
                break;
            case AssignmentTargetPattern assignment:
                var reference = async ? await ResolveAsync(assignment.Target) : Resolve(assignment.Target);
                reference.Write(value);
                break;
            case DefaultBindingPattern fallback:
                if (value.Type == JsType.Undefined)
                    value = async ? await EvalAsync(fallback.Default) : Eval(fallback.Default);
                await BindPattern(fallback.Target, value, writeVar, async);
                break;
            case ArrayBindingPattern array:
            {
                var iterator = GetIterator(value);
                try
                {
                    foreach (var element in array.Elements)
                    {
                        ConsumeStep();
                        var item = iterator.TryStep(out var next, readValue: element is not null) ? next : JsValue.Undefined;
                        if (element is not null) await BindPattern(element, item, writeVar, async);
                    }
                    if (array.Rest is not null)
                    {
                        var rest = new JsArray { Prototype = _arrayPrototype };
                        while (iterator.TryStep(out var next))
                        {
                            ConsumeStep();
                            rest.Add(next);
                        }
                        await BindPattern(array.Rest, JsValue.From(rest), writeVar, async);
                    }
                }
                catch (JsException)
                {
                    iterator.Close(throwing: true);
                    throw;
                }
                catch (GeneratorReturn)
                {
                    iterator.Close();
                    throw;
                }
                iterator.Close();
                break;
            }
            case ObjectBindingPattern obj:
            {
                var source = BindingObject(value);
                HashSet<string>? excluded = obj.Rest is null ? null : new(StringComparer.Ordinal);
                foreach (var property in obj.Properties)
                {
                    ConsumeStep();
                    var key = !property.Computed && property.Key is IdentifierExpr name ? name.Name
                        : Builtins.ObjectBuiltins.ToPropertyKey(async ? await EvalAsync(property.Key) : Eval(property.Key));
                    excluded?.Add(key);
                    await BindPattern(property.Value, source.Get(key), writeVar, async);
                }
                if (obj.Rest is not null)
                {
                    var rest = new JsObject { Prototype = _objectPrototype };
                    foreach (var key in source.OwnPropertyKeys())
                    {
                        ConsumeStep();
                        if (excluded!.Contains(key) || source.GetOwnProperty(key)?.Enumerable != true) continue;
                        rest.DefineOwnProperty(key, PropertyDescriptor.Data(source.Get(key), writable: true, enumerable: true, configurable: true));
                    }
                    await BindPattern(obj.Rest, JsValue.From(rest), writeVar, async);
                }
                break;
            }
            default: throw JsException.TypeError("Invalid binding pattern");
        }
        return value;
    }

    private JsObject BindingObject(JsValue value)
    {
        // Boxing a string materializes every UTF-16 index, even for an empty pattern.
        if (value.Data is string text) ChargeNativeWork(text.Length);
        return _primitives.ToObject(value, _objectPrototype);
    }

    private void PrepareIterationScope(Stmt init, EnvironmentRecord parent)
    {
        _env = parent;
        if (init is not VarStmt { Kind: not TokenKind.Var } variable) return;
        _env = new EnvironmentRecord(parent);
        CreateLexicalBindings(_env, variable);
    }

    private void BindIteration(Stmt init, JsValue value, EnvironmentRecord parent)
    {
        PrepareIterationScope(init, parent);
        switch (init)
        {
            case VarStmt { Kind: TokenKind.Var, Pattern: null or IdentifierBindingPattern } variable:
                WriteBinding(_varEnv, variable.Name, value);
                break;
            case VarStmt variable:
                InitializeVariable(variable, value);
                break;
            case ExprStmt { Expression: ArrayExpr or ObjectExpr } target:
                AssignDestructuring(target.Expression, value);
                break;
            case ExprStmt target:
                Resolve(target.Expression).Write(value);
                break;
            default: throw JsException.TypeError("Invalid loop target");
        }
    }

    private IEnumerable<JsValue> ForInKeys(JsValue value)
    {
        if (AbstractOperations.IsNullish(value)) yield break;
        HashSet<string> visited = new(StringComparer.Ordinal);
        HashSet<JsObject> chain = new(ReferenceEqualityComparer.Instance);
        for (var obj = BindingObject(value); obj is not null && chain.Add(obj); obj = obj.GetPrototypeOf())
        {
            ConsumeStep();
            foreach (var key in obj.OwnPropertyKeys())
            {
                ConsumeStep();
                if (key == JsSymbol.IteratorKey) continue;
                if (!visited.Contains(key) && obj.GetOwnProperty(key) is { } descriptor)
                {
                    visited.Add(key);
                    if (descriptor.Enumerable == true) yield return JsValue.From(key);
                }
            }
        }
    }

    private async JsOperation<Completion> ForIn(ForInStmt loop, IReadOnlyCollection<string>? labels = null, bool async = false)
    {
        var previous = _env;
        try
        {
            PrepareIterationScope(loop.Init, previous);
            var source = async ? await EvalAsync(loop.Source) : Eval(loop.Source);
            _env = previous;
            var result = Completion.Normal(JsValue.Undefined);
            foreach (var key in ForInKeys(source))
            {
                ConsumeIteration();
                BindIteration(loop.Init, key, previous);
                var completion = async ? await ExecAsync(loop.Body) : Exec(loop.Body);
                _env = previous;
                if (completion.Kind == CompletionKind.Break && (completion.Label is null || labels?.Contains(completion.Label) == true)) break;
                if (completion.Kind == CompletionKind.Continue && (completion.Label is null || labels?.Contains(completion.Label) == true)) continue;
                if (completion.IsAbrupt) return completion;
                result = completion;
            }
            return result;
        }
        finally { _env = previous; }
    }
}
