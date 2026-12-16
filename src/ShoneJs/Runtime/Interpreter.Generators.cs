// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Parsing;

namespace ShoneJs.Runtime;

public sealed partial class Interpreter
{
    private readonly JsObject _generatorPrototype = new();
    private Generator? _runningGenerator;

    private enum ResumeKind { Next, Return, Throw }

    // Unlike a JS throw, a return must bypass catch but still run finally and IteratorClose.
    private sealed class GeneratorReturn(JsValue value) : Exception
    {
        public JsValue Value { get; } = value;
    }

    private sealed class Generator(BlockStmt body, ExecutionContext context) : JsObject
    {
        public override string HostObjectTag => "Generator";
        public BlockStmt? Body = body;
        public ExecutionContext Context = context;
        public JsOperation<Completion>? Operation;
        public JsOperation<JsValue>? Suspension;
        public JsValue Result;
        public bool Running;

        public void Finish()
        {
            Body = null;
            Context = default;
            Operation = null;
            Suspension = null;
            Result = default;
        }
    }

    private JsValue CreateGenerator(BlockStmt body, JsFunction function) =>
        JsValue.From(new Generator(body, CaptureContext())
        {
            Prototype = function.Get("prototype").ObjectValue ?? _generatorPrototype
        });

    private JsValue ResumeGenerator(JsValue receiver, JsValue[] args, ResumeKind kind)
    {
        if (receiver.Data is not Generator generator) throw JsException.TypeError("Invalid generator receiver");
        if (generator.Running) throw JsException.TypeError("Generator is already running");
        ConsumeStep();
        var input = args.Length == 0 ? JsValue.Undefined : args[0];
        if (generator.Suspension is null && (generator.Body is null || kind != ResumeKind.Next))
        {
            generator.Finish();
            if (kind == ResumeKind.Throw) throw new JsException(input);
            return IteratorResult(kind == ResumeKind.Return ? input : JsValue.Undefined, true);
        }

        if (_callDepth >= 512) throw new InvalidOperationException("Call depth limit exceeded");
        _callDepth++;
        var caller = CaptureContext();
        var outer = _runningGenerator;
        _runningGenerator = generator;
        generator.Running = true;
        RestoreContext(generator.Context);
        try
        {
            if (generator.Body is { } body)
            {
                generator.Body = null;
                generator.Operation = ExecListAsync(body.Body);
            }
            else
            {
                var suspended = generator.Suspension!;
                generator.Suspension = null;
                suspended.Complete(input, kind switch
                {
                    ResumeKind.Throw => new JsException(input),
                    ResumeKind.Return => new GeneratorReturn(input),
                    _ => null
                });
            }
            if (generator.Suspension is not null)
            {
                generator.Context = CaptureContext();
                return generator.Result;
            }
            return IteratorResult(FunctionCompletionValue(generator.Operation!.GetResult()), true);
        }
        catch (GeneratorReturn returned) { return IteratorResult(returned.Value, true); }
        finally
        {
            if (generator.Suspension is null) generator.Finish();
            generator.Running = false;
            _runningGenerator = outer;
            RestoreContext(caller);
            _callDepth--;
        }
    }

    private JsOperation<JsValue> SuspendYield(JsValue result)
    {
        var generator = _runningGenerator ?? throw JsException.TypeError("yield requires an executing generator");
        generator.Result = result;
        return generator.Suspension = new JsOperation<JsValue>();
    }

    private async JsOperation<JsValue> DelegateYield(JsValue source)
    {
        var iterator = GetIterator(source);
        var result = iterator.Next([JsValue.Undefined]);
        var returning = false;
        while (!result.Get("done").ToBoolean())
        {
            returning = false;
            ConsumeIteration();
            JsValue sent;
            try { sent = await SuspendYield(JsValue.From(result)); }
            catch (GeneratorReturn returned)
            {
                var close = iterator.Method("return");
                if (close is null) throw;
                result = iterator.Invoke(close, [returned.Value]);
                returning = true;
                continue;
            }
            catch (JsException error)
            {
                var raise = iterator.Method("throw");
                if (raise is null)
                {
                    iterator.Close();
                    throw JsException.TypeError("Delegated iterator has no throw method");
                }
                result = iterator.Invoke(raise, [error.Value]);
                continue;
            }
            result = iterator.Next([sent]);
        }
        var value = result.Get("value");
        if (returning) throw new GeneratorReturn(value);
        return value;
    }
}
