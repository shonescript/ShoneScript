// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Parsing;

namespace ShoneJs.Runtime;

public sealed partial class Interpreter
{
    private readonly JsObject _generatorPrototype = new();
    private readonly JsObject _asyncGeneratorPrototype = new();
    private bool _asyncGeneratorPrototypeInitialized;
    private Generator? _runningGenerator;

    private enum ResumeKind { Next, Return, Throw }

    // Unlike a JS throw, a return must bypass catch but still run finally and IteratorClose.
    private sealed class GeneratorReturn(JsValue value) : Exception
    {
        public JsValue Value { get; } = value;
    }

    private sealed class Generator(BlockStmt body, ExecutionContext context, DiagnosticFrame? diagnosticFrame, bool isAsync = false) : JsObject
    {
        public override string HostObjectTag => IsAsync ? "AsyncGenerator" : "Generator";
        public DiagnosticFrame? DiagnosticFrame = diagnosticFrame;
        public BlockStmt? Body = body;
        public ExecutionContext Context = context;
        public JsOperation<Completion>? Operation;
        public JsOperation<JsValue>? Suspension;
        public JsValue Result;
        public bool Running;
        public bool IsAsync = isAsync;
        public bool YieldPending;
        public bool RequestScheduled;
        public JsValue? PendingYieldRejection;
        public readonly Queue<AsyncGeneratorRequest> Requests = new();
        public AsyncGeneratorRequest? ActiveRequest;

        public void Finish()
        {
            Body = null;
            DiagnosticFrame = null;
            Context = default;
            Operation = null;
            Suspension = null;
            Result = default;
        }
    }

    private sealed record AsyncGeneratorRequest(ResumeKind Kind, JsValue Value, Action<JsValue> Resolve, Action<JsValue> Reject);

    private JsValue CreateGenerator(BlockStmt body, JsFunction function) =>
        JsValue.From(new Generator(body, CaptureContext(), CurrentDiagnosticFrame)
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

        if (_callDepth >= 512) throw DepthError(JsDepthGuard.GeneratorCallDepth, "Call depth limit exceeded");
        var diagnosticFrame = generator.DiagnosticFrame;
        if (diagnosticFrame is { } frame) _diagnosticFrames!.Add(frame);
        _callDepth++;
        var caller = CaptureContext();
        var outer = _runningGenerator;
        generator.Running = true;
        RestoreContext(generator.Context);
        _runningGenerator = generator;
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
            if (diagnosticFrame.HasValue) PopDiagnosticFrame();
            _callDepth--;
        }
    }

    private JsValue CreateAsyncGenerator(BlockStmt body, JsFunction function)
    {
        if (!_asyncGeneratorPrototypeInitialized)
        {
            _asyncGeneratorPrototype.Prototype = _objectPrototype;
            DefineAsync("next", ResumeKind.Next);
            DefineAsync("return", ResumeKind.Return);
            DefineAsync("throw", ResumeKind.Throw);
            _asyncGeneratorPrototype.DefineOwnProperty(new JsPropertyKey(JsSymbol.AsyncIterator), PropertyDescriptor.Data(
                JsValue.From(new JsFunction((receiver, _) => receiver) { Prototype = _functionPrototype }), writable: true, configurable: true));
            _asyncGeneratorPrototypeInitialized = true;
        }
        return JsValue.From(new Generator(body, CaptureContext(), CurrentDiagnosticFrame, isAsync: true)
        {
            Prototype = function.Get("prototype").ObjectValue ?? _asyncGeneratorPrototype
        });

        void DefineAsync(string name, ResumeKind kind)
        {
            var method = new JsFunction((receiver, args) => RunGuarded(() => EnqueueAsyncGeneratorRequest(receiver, args, kind)), 1)
            { Prototype = _functionPrototype };
            method.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), configurable: true));
            _asyncGeneratorPrototype.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.From(method), writable: true, configurable: true));
        }
    }

    private JsValue EnqueueAsyncGeneratorRequest(JsValue receiver, JsValue[] args, ResumeKind kind)
    {
        if (receiver.Data is not Generator { IsAsync: true } generator) throw JsException.TypeError("Invalid async generator receiver");
        ConsumeStep();
        if (generator.Requests.Count + (generator.ActiveRequest is null ? 0 : 1) >= _promises.MaximumPendingJobs)
            throw new InvalidOperationException("Microtask queue limit exceeded");
        var promise = _promises.Create(out var resolve, out var reject);
        generator.Requests.Enqueue(new AsyncGeneratorRequest(kind, args.Length == 0 ? JsValue.Undefined : args[0], resolve, reject));
        ProcessAsyncGeneratorRequest(generator);
        return promise;
    }

    private void ProcessAsyncGeneratorRequest(Generator generator)
    {
        if (generator.ActiveRequest is not null || generator.RequestScheduled || generator.Requests.Count == 0) return;
        var request = generator.ActiveRequest = generator.Requests.Dequeue();
        try
        {
            if (generator.Suspension is null && (generator.Body is null || request.Kind != ResumeKind.Next))
            {
                generator.Finish();
                if (request.Kind == ResumeKind.Throw) request.Reject(request.Value);
                else ResolveAsyncGeneratorRequest(request, request.Kind == ResumeKind.Return ? request.Value : JsValue.Undefined, true);
                FinishAsyncGeneratorRequest(generator);
                return;
            }
            if (_callDepth >= 512) throw DepthError(JsDepthGuard.AsyncGeneratorCallDepth, "Call depth limit exceeded");
            var diagnosticFrame = generator.DiagnosticFrame;
            if (diagnosticFrame is { } frame) _diagnosticFrames!.Add(frame);
            _callDepth++;
            var caller = CaptureContext();
            var outer = _runningGenerator;
            generator.Running = true;
            RestoreContext(generator.Context);
            _runningGenerator = generator;
            try
            {
                if (generator.Body is { } body)
                {
                    generator.Body = null;
                    generator.Operation = ExecListAsync(body.Body);
                    generator.Operation.UnsafeOnCompleted(() => CompleteAsyncGenerator(generator));
                }
                else
                {
                    var suspended = generator.Suspension!;
                    generator.Suspension = null;
                    var kind = generator.PendingYieldRejection.HasValue && request.Kind == ResumeKind.Next ? ResumeKind.Throw : request.Kind;
                    var input = generator.PendingYieldRejection ?? request.Value;
                    generator.PendingYieldRejection = null;
                    suspended.Complete(input, kind switch
                    {
                        ResumeKind.Throw => new JsException(input),
                        ResumeKind.Return => new GeneratorReturn(input),
                        _ => null
                    });
                }
                generator.Context = CaptureContext();
                if (generator.YieldPending) CompleteAsyncGeneratorYield(generator);
            }
            finally
            {
                generator.Running = false;
                _runningGenerator = outer;
                RestoreContext(caller);
                if (diagnosticFrame.HasValue) PopDiagnosticFrame();
                _callDepth--;
            }
        }
        catch (JsException error)
        {
            request.Reject(error.Value);
            generator.Finish();
            FinishAsyncGeneratorRequest(generator);
        }
    }

    private void CompleteAsyncGenerator(Generator generator)
    {
        var request = generator.ActiveRequest;
        if (request is null) return;
        try
        {
            var completion = generator.Operation!.GetResult();
            ResolveAsyncGeneratorRequest(request, FunctionCompletionValue(completion), true);
            generator.Finish();
        }
        catch (GeneratorReturn returned)
        {
            ResolveAsyncGeneratorRequest(request, returned.Value, true);
            generator.Finish();
        }
        catch (JsException error)
        {
            request.Reject(error.Value);
            generator.Finish();
        }
        FinishAsyncGeneratorRequest(generator);
    }

    private void CompleteAsyncGeneratorYield(Generator generator)
    {
        if (!generator.YieldPending || generator.ActiveRequest is not { } request) return;
        generator.YieldPending = false;
        var result = generator.Result;
        _promises.Observe(result, value =>
        {
            request.Resolve(IteratorResult(value, false));
            FinishAsyncGeneratorRequest(generator);
        }, error =>
        {
            // Awaited yielded values reject the current request and are injected as throw on resume.
            request.Reject(error);
            generator.PendingYieldRejection = error;
            FinishAsyncGeneratorRequest(generator);
        });
    }

    private void ResolveAsyncGeneratorRequest(AsyncGeneratorRequest request, JsValue value, bool done) =>
        _promises.Observe(value, resolved => request.Resolve(IteratorResult(resolved, done)), request.Reject);

    private void FinishAsyncGeneratorRequest(Generator generator)
    {
        var schedule = generator.ActiveRequest?.Kind == ResumeKind.Throw;
        generator.ActiveRequest = null;
        if (!schedule)
        {
            ProcessAsyncGeneratorRequest(generator);
            return;
        }
        generator.RequestScheduled = true;
        EnqueueMicrotask(() =>
        {
            generator.RequestScheduled = false;
            ProcessAsyncGeneratorRequest(generator);
        }, JsJobKind.AsyncGenerator);
    }

    private JsOperation<JsValue> SuspendYield(JsValue result)
    {
        var generator = _runningGenerator ?? throw JsException.TypeError("yield requires an executing generator");
        generator.Result = result;
        if (generator.IsAsync) generator.YieldPending = true;
        var suspension = generator.Suspension = new JsOperation<JsValue>();
        if (generator.IsAsync)
        {
            generator.Context = CaptureContext();
            CompleteAsyncGeneratorYield(generator);
        }
        return suspension;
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
