// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Sdcb.Arithmetic;
using ShoneJs.Parsing;

namespace ShoneJs.Runtime;

public sealed partial class Interpreter
{
    private readonly EnvironmentRecord _global = new();
    private readonly JsObject _globalObject = new();
    private readonly JsObject _objectPrototype;
    private readonly JsFunction _functionPrototype;
    private readonly JsArray _arrayPrototype;
    private readonly Builtins.PrimitiveBuiltins _primitives;
    private readonly Builtins.PromiseBuiltins _promises;
    private readonly Builtins.RegExpBuiltins _regularExpressions;
    private readonly Dictionary<string, JsObject> _errorPrototypes = new(StringComparer.Ordinal);
    private EnvironmentRecord _env;
    private EnvironmentRecord _varEnv;
    private bool _strict;
    private JsValue _this;
    [ThreadStatic]
    private static Interpreter? _executingInterpreter;
    private int _remainingIterations, _remainingSteps;
    private int _callDepth, _executionDepth;
    private readonly List<string> _callStack = [];
    private CancellationToken _operationCancellation;
    internal CancellationToken CancellationToken { get; set; }
    internal int MaximumExecutionSteps { get; set; } = 10_000_000;
    internal int MaximumRegExpInputLength { get; set; } = 262_144;
    internal int MaximumStringSplitResults { get; set; } = 32_768;
    internal int MaximumPendingJobs { get => _promises.MaximumPendingJobs; set => _promises.MaximumPendingJobs = value; }
    /// <summary>Maximum loop and queued-job steps permitted by one script execution.</summary>
    public int MaximumLoopIterations { get; set; } = 1_000_000;

    internal static string CaptureCurrentStack(JsFunction? constructorOpt = null)
    {
        var engine = _executingInterpreter;
        if (engine is null || engine._callStack.Count == 0) return "Error";
        var skipName = constructorOpt?.Get("name").Data as string;
        var lines = new List<string>(engine._callStack.Count + 1) { "Error" };
        var skip = skipName is null;
        for (var i = engine._callStack.Count - 1; i >= 0; i--)
        {
            if (!skip)
            {
                if (string.Equals(engine._callStack[i], skipName, StringComparison.Ordinal)) skip = true;
                continue;
            }
            lines.Add($"    at {engine._callStack[i]}");
        }
        return string.Join("\n", lines);
    }

    private enum CompletionKind { Normal, Return, Break, Continue }

    private readonly record struct Completion(CompletionKind Kind, JsValue Value, string? Label = null)
    {
        public bool IsAbrupt => Kind != CompletionKind.Normal;
        public static Completion Normal(JsValue value) => new(CompletionKind.Normal, value);
        public static Completion Return(JsValue value) => new(CompletionKind.Return, value);
        public static Completion Break(string? label) => new(CompletionKind.Break, JsValue.Undefined, label);
        public static Completion Continue(string? label) => new(CompletionKind.Continue, JsValue.Undefined, label);
    }

    private static JsValue ScriptCompletionValue(Completion completion) => completion.Kind switch
    {
        CompletionKind.Normal => completion.Value,
        _ => throw UnexpectedCompletion(completion.Kind)
    };

    private static JsValue FunctionCompletionValue(Completion completion) => completion.Kind switch
    {
        CompletionKind.Normal => JsValue.Undefined,
        CompletionKind.Return => completion.Value,
        _ => throw UnexpectedCompletion(completion.Kind)
    };

    // The parser rejects these escapes. The public interpreter also accepts manually built ASTs.
    private static JsException UnexpectedCompletion(CompletionKind kind) =>
        new(JsValue.From(new JsError("SyntaxError", $"Unexpected '{kind.ToString().ToLowerInvariant()}'")));

    public Interpreter() : this(enableBigFloat: false) { }

    internal Interpreter(bool enableBigFloat, bool isolateSymbolRegistry = false, bool enableStructuredClone = false, bool captureDepthDiagnostics = false)
    {
        if (captureDepthDiagnostics) _diagnosticFrames = [];
        _env = _varEnv = _global;
        _objectPrototype = Builtins.ObjectBuiltins.Install(SetGlobal, () => _arrayPrototype, out var symbolPrototype, out _functionPrototype,
            (value, prototype) => _primitives!.ToObject(value, prototype));
        _globalObject.Prototype = _objectPrototype;
        _arrayPrototype = Builtins.ArrayBuiltins.Install(SetGlobal, _objectPrototype);
        Builtins.JsonBuiltins.Install(SetGlobal, _objectPrototype, _arrayPrototype);
        Builtins.UriBuiltins.Install(SetGlobal, _functionPrototype);
        _regularExpressions = new Builtins.RegExpBuiltins(SetGlobal, _objectPrototype, _arrayPrototype);
        Builtins.ProxyBuiltins.Install(SetGlobal, _objectPrototype, _arrayPrototype);
        _this = JsValue.From(_globalObject);
        foreach (var (name, value) in new[] { ("undefined", JsValue.Undefined), ("NaN", JsValue.From(double.NaN)), ("Infinity", JsValue.From(double.PositiveInfinity)) })
        {
            _global.Create(name, mutable: false, lexical: false);
            _global.Initialize(name, value);
            _globalObject.DefineOwnProperty(name, PropertyDescriptor.Data(value));
        }
        SetGlobal("globalThis", _this);
        SetGlobal("print", JsValue.From(new JsFunction(args =>
        {
            Console.WriteLine(string.Join(" ", args.Select(x => x.ToJsString())));
            return JsValue.Undefined;
        })));
        var console = new JsObject();
        console.DefineOwnProperty("log", PropertyDescriptor.Data(JsValue.From(new JsFunction(args =>
        {
            Console.WriteLine(string.Join(" ", args.Select(x => x.ToJsString())));
            return JsValue.Undefined;
        })), writable: true, configurable: true));
        console.DefineOwnProperty("error", PropertyDescriptor.Data(JsValue.From(new JsFunction(args =>
        {
            Console.Error.WriteLine(string.Join(" ", args.Select(x => x.ToJsString())));
            return JsValue.Undefined;
        })), writable: true, configurable: true));
        SetGlobal("console", JsValue.From(console));
        _primitives = new Builtins.PrimitiveBuiltins(SetGlobal, _objectPrototype, _arrayPrototype, _regularExpressions, symbolPrototype);
        var bigInt = new JsFunction(args => ToBigInt(args.Length == 0 ? JsValue.Undefined : args[0]), 1);
        bigInt.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From("BigInt"), configurable: true));
        bigInt.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(_primitives.BigIntPrototype)));
        _primitives.BigIntPrototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(bigInt), writable: true, configurable: true));
        foreach (var (name, signed) in new[] { ("asIntN", true), ("asUintN", false) })
        {
            var method = new JsFunction(args => NarrowBigInt(args, signed), 2);
            method.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), configurable: true));
            bigInt.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.From(method), writable: true, configurable: true));
        }
        SetGlobal("BigInt", JsValue.From(bigInt));
        if (enableBigFloat) Builtins.BigFloatBuiltins.Install(SetGlobal, _objectPrototype);
        InstallSymbol(isolateSymbolRegistry ? new(StringComparer.Ordinal) : SymbolRegistry, symbolPrototype);
        Builtins.WeakBuiltins.Install(SetGlobal, _objectPrototype, static symbol => symbol.RegistryKey is not null);
        Builtins.MapSetBuiltins.Install(SetGlobal, _objectPrototype, _arrayPrototype,
            (source, consume) => ConsumeIterable(source, consume), NativeIterator);
        Builtins.CompatibilityBuiltins.Install(SetGlobal, _objectPrototype, _functionPrototype, _arrayPrototype);
        InstallIterators();
        var typedArrayPrototype = Builtins.TypedArrayBuiltins.Install(SetGlobal, _objectPrototype, ArrayFrom);
        typedArrayPrototype.DefineOwnProperty(JsSymbol.Iterator, _arrayPrototype.GetOwnProperty("values")!);
        foreach (var name in new[] { "values", "entries", "keys" })
            typedArrayPrototype.DefineOwnProperty(name, _arrayPrototype.GetOwnProperty(name)!);
        Builtins.TextCodecBuiltins.Install(SetGlobal, _objectPrototype,
            GetGlobal("Uint8Array").ObjectValue!.Get("prototype").ObjectValue!,
            GetGlobal("ArrayBuffer").ObjectValue!.Get("prototype").ObjectValue!);
        foreach (var name in new[] { "Error", "TypeError", "ReferenceError", "RangeError", "SyntaxError", "EvalError", "URIError" })
        {
            var prototype = new JsObject { Prototype = _errorPrototypes.GetValueOrDefault("Error") ?? _objectPrototype };
            _errorPrototypes.Add(name, prototype);
            JsValue ConstructError(JsValue[] args) => JsValue.From(new JsError(name, args.Length == 0 || args[0].Type == JsType.Undefined ? "" : args[0].ToJsString()) { Prototype = prototype });
            var constructor = new JsFunction((_, args) => ConstructError(args), 1, ConstructError) { Prototype = _functionPrototype };
            constructor.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), configurable: true));
            constructor.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(prototype)));
            prototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(constructor), writable: true, configurable: true));
            prototype.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), writable: true, configurable: true));
            prototype.DefineOwnProperty("message", PropertyDescriptor.Data(JsValue.From(""), writable: true, configurable: true));
            SetGlobal(name, JsValue.From(constructor));
        }
        Builtins.StructuredCloneBuiltins.InstallCaptureStackTrace((JsFunction)GetGlobal("Error").ObjectValue!);
        if (enableStructuredClone) Builtins.StructuredCloneBuiltins.Install(SetGlobal, _objectPrototype, _arrayPrototype);
        _promises = new Builtins.PromiseBuiltins(_objectPrototype, _arrayPrototype, AttachErrorPrototype, ConsumeStep, captureDepthDiagnostics);
        _promises.Install(SetGlobal);
        LinkIntrinsicFunctions();
    }

    // Link all builtin families once, before any script or host objects are installed.
    // Inspect descriptors rather than invoking getters, including those on shared prototypes.
    private void LinkIntrinsicFunctions()
    {
        var visited = new HashSet<JsObject>(ReferenceEqualityComparer.Instance);
        Visit(_globalObject);
        Visit(_generatorPrototype);

        void Visit(JsObject? obj)
        {
            if (obj is null || !visited.Add(obj)) return;
            var prototype = obj.GetPrototypeOf();
            if (obj is JsFunction && obj != _functionPrototype && (prototype is null || prototype == _objectPrototype))
                obj.Prototype = _functionPrototype;
            Visit(prototype);
            foreach (var key in obj.OwnPropertyKeysIncludingSymbols())
            {
                var descriptor = obj.GetOwnProperty(key)!;
                Visit(descriptor.Value?.ObjectValue);
                Visit(descriptor.Get?.ObjectValue);
                Visit(descriptor.Set?.ObjectValue);
            }
        }
    }

    private static readonly ConcurrentDictionary<string, JsSymbol> SymbolRegistry = new(StringComparer.Ordinal);

    private void InstallSymbol(ConcurrentDictionary<string, JsSymbol> registry, JsObject prototype)
    {
        var symbol = new JsFunction(args => JsValue.From(new JsSymbol(args.Length == 0 || args[0].Type == JsType.Undefined
            ? null : AbstractOperations.ToPrimitive(args[0], preferString: true).ToJsString()))) { Prototype = _objectPrototype };
        symbol.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From("Symbol"), configurable: true));
        symbol.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(prototype)));
        prototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(symbol), writable: true, configurable: true));
        AddMethod("for", args =>
        {
            var key = AbstractOperations.ToPrimitive(args.Length > 0 ? args[0] : JsValue.Undefined, preferString: true).ToJsString();
            return JsValue.From(registry.GetOrAdd(key, static name => new JsSymbol(name) { RegistryKey = name }));
        });
        AddMethod("keyFor", args =>
        {
            if (args.Length == 0 || args[0].Data is not JsSymbol input)
                throw JsException.TypeError("Symbol.keyFor requires a symbol");
            return input.RegistryKey is { } key ? JsValue.From(key) : JsValue.Undefined;
        });
        foreach (var (name, wellKnown) in new (string Name, JsSymbol Value)[]
        {
            ("iterator", JsSymbol.Iterator), ("asyncIterator", JsSymbol.AsyncIterator), ("toStringTag", JsSymbol.ToStringTag), ("species", JsSymbol.Species),
            ("isConcatSpreadable", JsSymbol.IsConcatSpreadable), ("match", JsSymbol.Match), ("replace", JsSymbol.Replace),
            ("search", JsSymbol.Search), ("split", JsSymbol.Split), ("hasInstance", JsSymbol.HasInstance),
            ("toPrimitive", JsSymbol.ToPrimitive), ("unscopables", JsSymbol.Unscopables)
        })
            symbol.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.From(wellKnown)));
        SetGlobal("Symbol", JsValue.From(symbol));

        void AddMethod(string name, Func<JsValue[], JsValue> call)
        {
            var method = new JsFunction(call, 1);
            method.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), configurable: true));
            symbol.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.From(method), writable: true, configurable: true));
        }
    }

    /// <summary>Runs pending promise jobs synchronously, subject to the execution iteration limit.</summary>
    public void DrainJobs() => DrainJobs(default);

    internal void DrainJobs(CancellationToken cancellationToken) =>
        RunGuarded(() => { _promises.DrainJobs(ConsumeIteration); return JsValue.Undefined; }, cancellationToken);

    internal JsValue RunGuarded(Func<JsValue> run, CancellationToken cancellationToken = default)
    {
        var previous = _operationCancellation;
        var previousInterpreter = _executingInterpreter;
        CancellationTokenSource? linked = null;
        if (_executionDepth == 0)
        {
            _remainingSteps = MaximumExecutionSteps;
            _remainingIterations = MaximumLoopIterations;
        }
        if (cancellationToken.CanBeCanceled && previous.CanBeCanceled && cancellationToken != previous)
            linked = CancellationTokenSource.CreateLinkedTokenSource(previous, cancellationToken);
        _operationCancellation = linked?.Token ?? (cancellationToken.CanBeCanceled ? cancellationToken : previous);
        _executionDepth++;
        _executingInterpreter = this;
        try
        {
            CheckCancellation();
            return run();
        }
        finally
        {
            _executionDepth--;
            _executingInterpreter = previousInterpreter;
            _operationCancellation = previous;
            linked?.Dispose();
        }
    }

    private void CheckCancellation()
    {
        CancellationToken.ThrowIfCancellationRequested();
        _operationCancellation.ThrowIfCancellationRequested();
    }

    private void ConsumeStep()
    {
        CheckCancellation();
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw DepthError(JsDepthGuard.InterpreterStack, "Execution nesting limit exceeded");
        if (_executionDepth > 0 && _remainingSteps-- <= 0) throw new InvalidOperationException("Execution step limit exceeded");
    }

    internal static int ActiveMaximumRegExpInputLength => _executingInterpreter?.MaximumRegExpInputLength ?? 262_144;
    internal static int ActiveMaximumStringSplitResults => _executingInterpreter?.MaximumStringSplitResults ?? 32_768;

    /// <summary>Charges work performed by a native callback to the active script execution budget.</summary>
    public static void ChargeNativeWork(long work = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(work);
        if (_executingInterpreter is not { } engine) return;
        engine.CheckCancellation();
        if (work > engine._remainingSteps) throw new InvalidOperationException("Execution step limit exceeded");
        engine._remainingSteps -= (int)work;
    }

    internal JsValue CreatePromise(out Action<JsValue> resolve, out Action<JsValue> reject)
    {
        CheckCancellation();
        var promise = _promises.Create(out var fulfill, out var fail);
        resolve = value => RunGuarded(() => { fulfill(value); return JsValue.Undefined; });
        reject = value => RunGuarded(() => { fail(value); return JsValue.Undefined; });
        return promise;
    }

    internal void EnqueueMicrotask(Action callback, JsJobKind kind = JsJobKind.HostMicrotask)
    {
        CheckCancellation();
        _promises.Enqueue(callback, kind);
    }

    private static JsValue NarrowBigInt(JsValue[] args, bool signed)
    {
        var bitCount = AbstractOperations.ToPrimitive(args.Length > 0 ? args[0] : JsValue.Undefined).ToNumber();
        bitCount = double.IsNaN(bitCount) ? 0 : Math.Truncate(bitCount);
        if (bitCount < 0 || bitCount > 9_007_199_254_740_991d)
            throw JsException.RangeError("Invalid BigInt bit count");

        var converted = ToBigInt(args.Length > 1 ? args[1] : JsValue.Undefined, allowNumber: false);
        var integer = (BigInt)converted.Data!;
        if (bitCount == 0 || integer.IsZero) return JsValue.From(BigInt.Zero);
        if (integer.GetBitLength() < bitCount && (signed || integer.Sign >= 0)) return converted;
        if (bitCount > MaximumBigIntResultBits) throw JsException.RangeError("BigInt result is too large");

        var modulus = BigInt.One << (int)bitCount;
        var remainder = integer & (modulus - BigInt.One);
        if (signed && remainder >= (modulus >> 1)) remainder -= modulus;
        return JsValue.From(remainder);
    }

    private static JsValue ToBigInt(JsValue value, bool allowNumber = true)
    {
        value = AbstractOperations.ToPrimitive(value);
        if (value.Type == JsType.BigInt) return value;
        if (value.Type == JsType.Boolean) return JsValue.From(new BigInt(value.ToNumber()));
        if (allowNumber && value.Type == JsType.Number)
        {
            var number = value.ToNumber();
            if (!double.IsFinite(number) || number != Math.Truncate(number)) throw JsException.RangeError("Number is not an integer");
            return JsValue.From(new BigInt(number));
        }
        if (value.Type == JsType.String)
        {
            if (AbstractOperations.TryParseBigInt((string)value.Data!, out var integer)) return JsValue.From(integer);
            throw new JsException(JsValue.From(new JsError("SyntaxError", "Invalid BigInt string")));
        }
        throw JsException.TypeError("Cannot convert value to BigInt");
    }

    /// <summary>Sets a global binding and mirrors non-lexical bindings on the global object.</summary>
    public void SetGlobal(string name, JsValue value)
    {
        if (_global.HasOwn(name)) _global.Set(name, value);
        else _global.Declare(name, value);
        if (!_global.HasLexical(name)) _globalObject.Set(name, value);
    }

    /// <summary>Reads a global binding, preferring lexical declarations over global-object properties.</summary>
    public JsValue GetGlobal(string name)
    {
        if (_global.HasLexical(name)) return _global.Get(name);
        if (_globalObject.HasProperty(name)) return _globalObject.Get(name);
        throw JsException.ReferenceError($"'{name}' is not defined");
    }

    /// <summary>Executes parsed statements as a non-strict script and returns its completion value.</summary>
    public JsValue Execute(List<Stmt> statements) => Execute(statements, false);

    internal JsValue Execute(List<Stmt> statements, bool strict, CancellationToken cancellationToken = default, Uri? scriptUrl = null) =>
        RunGuarded(() => ExecuteScript(statements, strict, scriptUrl), cancellationToken);

    private JsValue ExecuteScript(List<Stmt> statements, bool strict, Uri? scriptUrl)
    {
        var previous = CaptureContext();
        _env = _varEnv = _global;
        _strict = strict;
        _this = JsValue.From(_globalObject);
        _activeModule = null;
        _scriptUrl = scriptUrl;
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
        finally
        {
            RestoreContext(previous);
        }
    }

    private Completion ExecuteList(IEnumerable<Stmt> statements)
    {
        var result = Completion.Normal(JsValue.Undefined);
        foreach (var statement in statements)
        {
            var completion = Exec(statement);
            if (completion.IsAbrupt) return completion;
            if (ProducesListValue(statement)) result = completion;
        }
        return result;
    }

    private static bool ProducesListValue(Stmt statement) =>
        statement is not (VarStmt or VarListStmt or FunctionStmt or TypeAliasStmt or InterfaceStmt or EnumStmt);

    private static IEnumerable<VarStmt> ImmediateVariables(IEnumerable<Stmt> statements) => statements.SelectMany(statement => statement switch
    {
        VarStmt variable => [variable],
        VarListStmt list => list.Declarations,
        _ => Enumerable.Empty<VarStmt>()
    });

    private IEnumerable<VarStmt> HoistedVariables(IEnumerable<Stmt> statements)
    {
        // Scope analysis must not consume CLR frames proportional to statement nesting
        // on top of an already nested JS call. Preserve source order and per-node charging.
        var pending = new Stack<IEnumerator<Stmt>>();
        pending.Push(statements.GetEnumerator());
        try
        {
            while (pending.TryPeek(out var frame))
            {
                if (!frame.MoveNext())
                {
                    pending.Pop().Dispose();
                    continue;
                }
                ConsumeStep();
                var statement = frame.Current;
                if (statement is VarStmt { Kind: TokenKind.Var } variable)
                    yield return variable;
                else if (statement is VarListStmt list)
                {
                    foreach (var declaration in list.Declarations)
                        if (declaration.Kind == TokenKind.Var) yield return declaration;
                }
                else
                {
                    IEnumerable<Stmt>? children = statement switch
                    {
                        BlockStmt block => block.Body,
                        LabelledStmt labelled => [labelled.Body],
                        WithStmt with => [with.Body],
                        WhileStmt loop => [loop.Body],
                        DoWhileStmt loop => [loop.Body],
                        ForOfStmt loop => [loop.Init, loop.Body],
                        ForStmt loop => loop.Init is null ? [loop.Body] : [loop.Init, loop.Body],
                        ForInStmt loop => [loop.Init, loop.Body],
                        IfStmt branch => branch.Else is null ? [branch.Then] : [branch.Then, branch.Else],
                        TryStmt attempt => new[] { attempt.Body, attempt.CatchBody, attempt.FinallyBody }.OfType<Stmt>(),
                        SwitchStmt selection => selection.Cases.SelectMany(clause => clause.Body),
                        _ => null
                    };
                    if (children is not null) pending.Push(children.GetEnumerator());
                }
            }
        }
        finally
        {
            while (pending.TryPop(out var frame)) frame.Dispose();
        }
    }

    private void PrepareScope(List<Stmt> statements, EnvironmentRecord scope, bool functionScope = false, EnvironmentRecord? parameterScope = null)
    {
        var lexical = ImmediateVariables(statements).Where(variable => variable.Kind != TokenKind.Var).ToArray();
        var functionDeclarations = statements.OfType<FunctionStmt>().ToArray();
        var enums = statements.OfType<EnumStmt>().ToArray();
        var classes = statements.OfType<ClassStmt>().ToArray();
        var varNames = HoistedVariables(statements).SelectMany(variable => variable.BoundNames(ConsumeStep)).ToHashSet(StringComparer.Ordinal);
        var lexicalNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variable in lexical)
        foreach (var name in variable.BoundNames(ConsumeStep))
        {
            if (!lexicalNames.Add(name) || scope.HasOwn(name) || varNames.Contains(name) || parameterScope?.HasParameter(name) == true)
                throw new JsSyntaxException($"Identifier '{name}' has already been declared", variable.Span.Start.Line, variable.Span.Start.Column);
        }
        foreach (var declaration in enums)
        {
            if (!lexicalNames.Add(declaration.Name) || scope.HasOwn(declaration.Name) || varNames.Contains(declaration.Name) || parameterScope?.HasParameter(declaration.Name) == true)
                throw new JsSyntaxException($"Identifier '{declaration.Name}' has already been declared", declaration.Span.Start.Line, declaration.Span.Start.Column);
        }
        foreach (var declaration in classes)
        {
            if (!lexicalNames.Add(declaration.Name) || scope.HasOwn(declaration.Name) || varNames.Contains(declaration.Name) || parameterScope?.HasParameter(declaration.Name) == true)
                throw new JsSyntaxException($"Identifier '{declaration.Name}' has already been declared", declaration.Span.Start.Line, declaration.Span.Start.Column);
        }
        foreach (var function in functionDeclarations)
        {
            if (lexicalNames.Contains(function.Name) || scope.HasLexical(function.Name) || !functionScope && !lexicalNames.Add(function.Name))
                throw new JsSyntaxException($"Identifier '{function.Name}' has already been declared", function.Span.Start.Line, function.Span.Start.Column);
        }
        if (functionScope)
        {
            foreach (var name in varNames)
                if (_varEnv.HasLexical(name)) throw new JsSyntaxException($"Identifier '{name}' has already been declared", 1, 1);
        }

        foreach (var variable in lexical) CreateLexicalBindings(scope, variable);
        foreach (var declaration in enums) scope.Create(declaration.Name, mutable: true, lexical: true);
        foreach (var declaration in classes) scope.Create(declaration.Name, mutable: false, lexical: true);
        if (functionScope)
            foreach (var name in varNames)
                if (parameterScope?.HasOwn(name) != true && !_varEnv.HasOwn(name)) DeclareVar(_varEnv, name, JsValue.Undefined);

        foreach (var function in functionDeclarations)
        {
            var value = MakeFunction(function.Parameters, function.Body, scope, isAsync: function.IsAsync,
                restParameterIndex: function.RestParameterIndex, firstDefaultParameterIndex: function.FirstDefaultParameterIndex,
                parameterDefaults: function.ParameterDefaults, parameterPatterns: function.ParameterPatterns, isGenerator: function.IsGenerator,
                sourceText: function.SourceText, displayName: function.Name);
            var target = functionScope && parameterScope?.HasOwn(function.Name) == true ? parameterScope
                : functionScope ? _varEnv : scope;
            if (target.HasOwn(function.Name)) WriteBinding(target, function.Name, value);
            else if (functionScope) DeclareVar(target, function.Name, value);
            else
            {
                target.Create(function.Name, mutable: true, lexical: true);
                target.Initialize(function.Name, value);
            }
        }
    }

    private void DeclareVar(EnvironmentRecord target, string name, JsValue value)
    {
        target.Declare(name, value);
        if (target == _global && !_globalObject.HasOwn(name))
            _globalObject.DefineOwnProperty(name, PropertyDescriptor.Data(value, writable: true, enumerable: true));
    }

    private void WriteBinding(EnvironmentRecord target, string name, JsValue value)
    {
        if (target == _global && !_global.HasLexical(name))
        {
            if (!_globalObject.Set(name, value, JsValue.From(_globalObject)) && _strict)
                throw JsException.TypeError($"Cannot assign to global '{name}'");
            return;
        }
        target.Set(name, value);
    }

    private Completion Exec(Stmt statement)
    {
        while (true)
        {
            ConsumeStep();
            switch (statement)
            {
                case ExprStmt expression:
                    return Completion.Normal(Eval(expression.Expression));
                case IfStmt branch:
                    var selected = Eval(branch.Test).ToBoolean() ? branch.Then : branch.Else;
                    if (selected is null) return Completion.Normal(JsValue.Undefined);
                    statement = selected;
                    continue;
                case ForStmt loop:
                    return For(loop);
                case SwitchStmt selection:
                    return Switch(selection);
                case ReturnStmt returned:
                    return Completion.Return(returned.Value is null ? JsValue.Undefined : Eval(returned.Value));
                default:
                    return ExecOther(statement);
            }
        }
    }

    private Completion ExecOther(Stmt statement) => statement switch
    {
        BlockStmt block => ExecuteBlock(block),
        WithStmt with => ExecuteWith(with),
        VarStmt variable => Declare(variable),
        VarListStmt list => ExecuteList(list.Declarations),
        FunctionStmt or TypeAliasStmt or InterfaceStmt or SyntaxOnlyStmt => Completion.Normal(JsValue.Undefined),
        EnumStmt declaration => Completion.Normal(ExecuteEnum(declaration)),
        ClassStmt declaration => ExecuteClassDeclaration(declaration),
        WhileStmt loop => While(loop.Test, loop.Body),
        DoWhileStmt loop => While(loop.Test, loop.Body, runFirst: true),
        ForInStmt loop => ForIn(loop).GetResult(),
        ForOfStmt loop => ForOf(loop, resumable: false).GetResult(),
        LabelledStmt labelled => ExecuteLabelled(labelled),
        TryStmt attempt => Try(attempt),
        BreakStmt broken => Completion.Break(broken.Label),
        ContinueStmt continued => Completion.Continue(continued.Label),
        ThrowStmt thrown => throw new JsException(Eval(thrown.Value)),
        _ => throw new NotSupportedException($"Unsupported statement {statement.GetType().Name}")
    };

    private Completion ExecuteLabelled(LabelledStmt labelled)
    {
        var labels = new List<string>();
        Stmt target = labelled;
        while (target is LabelledStmt nested)
        {
            labels.Add(nested.Label);
            target = nested.Body;
        }
        var completion = target switch
        {
            WhileStmt loop => While(loop.Test, loop.Body, labels: labels),
            DoWhileStmt loop => While(loop.Test, loop.Body, runFirst: true, labels: labels),
            ForStmt loop => For(loop, labels),
            ForInStmt loop => ForIn(loop, labels).GetResult(),
            ForOfStmt loop => ForOf(loop, resumable: false, labels).GetResult(),
            SwitchStmt selection => Switch(selection, labels),
            _ => Exec(target)
        };
        return completion.Kind == CompletionKind.Break && completion.Label is not null && labels.Contains(completion.Label)
            ? Completion.Normal(JsValue.Undefined) : completion;
    }

    private Completion ExecuteWith(WithStmt statement)
    {
        if (_strict) throw new JsException(JsValue.From(new JsError("SyntaxError", "with is not allowed in strict mode")));
        var value = Eval(statement.Object);
        var target = ToWithObject(value);
        var previous = _env;
        _env = new EnvironmentRecord(previous, target);
        try { return Exec(statement.Body); }
        finally { _env = previous; }
    }

    private JsObject ToWithObject(JsValue value)
    {
        var target = _primitives.ToObject(value, _objectPrototype);
        if (Builtins.ProxyBuiltins.IsProxy(target))
            throw JsException.TypeError("with environments do not support Proxy objects");
        return target;
    }

    private Completion ExecuteBlock(BlockStmt block)
    {
        var previous = _env;
        _env = new EnvironmentRecord(previous);
        try
        {
            PrepareScope(block.Body, _env);
            return ExecuteList(block.Body);
        }
        finally { _env = previous; }
    }

    private Completion ExecuteClassDeclaration(ClassStmt declaration)
    {
        var value = Eval(declaration.Definition);
        _env.Initialize(declaration.Name, value);
        return Completion.Normal(JsValue.Undefined);
    }

    private Completion Declare(VarStmt variable)
    {
        return InitializeVariable(variable, variable.Init is null ? JsValue.Undefined : Eval(variable.Init));
    }

    private Completion InitializeVariable(VarStmt variable, JsValue value)
    {
        if (variable.Pattern is not null and not IdentifierBindingPattern)
            BindPattern(variable.Pattern, value, variable.Kind == TokenKind.Var).GetResult();
        else if (variable.Kind != TokenKind.Var) _env.Initialize(variable.Name, value);
        else if (variable.Init is not null) WriteBinding(_varEnv, variable.Name, value);
        return Completion.Normal(JsValue.Undefined);
    }

    private void ConsumeIteration()
    {
        ConsumeStep();
        if (_remainingIterations <= 0) throw new InvalidOperationException("Execution limit exceeded");
        _remainingIterations--;
    }

    private Completion While(Expr test, Stmt body, bool runFirst = false, IReadOnlyCollection<string>? labels = null)
    {
        var result = Completion.Normal(JsValue.Undefined);
        while (runFirst || Eval(test).ToBoolean())
        {
            runFirst = false;
            ConsumeIteration();
            var completion = Exec(body);
            if (completion.Kind == CompletionKind.Break && (completion.Label is null || labels?.Contains(completion.Label) == true)) break;
            if (completion.Kind == CompletionKind.Continue && (completion.Label is null || labels?.Contains(completion.Label) == true)) continue;
            if (completion.IsAbrupt) return completion;
            result = completion;
        }
        return result;
    }

    private Completion For(ForStmt loop, IReadOnlyCollection<string>? labels = null)
    {
        var previous = _env;
        try
        {
            var lexical = PrepareForScope(loop, previous);
            if (loop.Init is not null)
            {
                var initial = Exec(loop.Init);
                if (initial.IsAbrupt) return initial;
            }
            var result = Completion.Normal(JsValue.Undefined);
            while (loop.Test is null || Eval(loop.Test).ToBoolean())
            {
                ConsumeIteration();
                var completion = Exec(loop.Body);
                if (completion.Kind == CompletionKind.Break && (completion.Label is null || labels?.Contains(completion.Label) == true)) break;
                if (completion.Kind == CompletionKind.Continue && (completion.Label is null || labels?.Contains(completion.Label) == true))
                {
                    AdvanceForScope(lexical, previous);
                    if (loop.Update is not null) Eval(loop.Update);
                    continue;
                }
                if (completion.IsAbrupt) return completion;
                result = completion;
                AdvanceForScope(lexical, previous);
                if (loop.Update is not null) Eval(loop.Update);
            }
            return result;
        }
        finally { _env = previous; }
    }

    private VarStmt[] PrepareForScope(ForStmt loop, EnvironmentRecord parent)
    {
        var lexical = loop.Init is null ? [] : ImmediateVariables([loop.Init]).Where(variable => variable.Kind != TokenKind.Var).ToArray();
        if (lexical.Length > 0)
        {
            _env = new EnvironmentRecord(parent);
            foreach (var variable in lexical) CreateLexicalBindings(_env, variable);
        }
        return lexical;
    }

    private void AdvanceForScope(VarStmt[] lexical, EnvironmentRecord parent)
    {
        if (lexical.Length == 0) return;
        // BoundNames returns just Name without charging for simple identifiers.
        if (lexical is [{ Pattern: null or IdentifierBindingPattern } single])
        {
            _env = new EnvironmentRecord(parent, single.Name, single.Kind == TokenKind.Let, _env.Get(single.Name));
            return;
        }
        var current = _env;
        _env = new EnvironmentRecord(parent);
        foreach (var variable in lexical)
        foreach (var name in variable.BoundNames(ConsumeStep))
        {
            _env.Create(name, variable.Kind == TokenKind.Let, lexical: true);
            _env.Initialize(name, current.Get(name));
        }
    }

    private Completion Switch(SwitchStmt selection, IReadOnlyCollection<string>? labels = null)
    {
        var value = Eval(selection.Discriminant);
        var previous = _env;
        _env = new EnvironmentRecord(previous);
        try
        {
            PrepareScope(selection.Cases.SelectMany(clause => clause.Body).ToList(), _env);
            var match = -1;
            var fallback = -1;
            for (var i = 0; i < selection.Cases.Count; i++)
            {
                var test = selection.Cases[i].Test;
                if (test is null) fallback = i;
                else if (AbstractOperations.StrictEqual(Eval(test), value)) { match = i; break; }
            }
            if (match < 0) match = fallback;
            var result = Completion.Normal(JsValue.Undefined);
            if (match < 0) return result;
            for (var i = match; i < selection.Cases.Count; i++)
            {
                var completion = ExecuteList(selection.Cases[i].Body);
                if (completion.Kind == CompletionKind.Break && (completion.Label is null || labels?.Contains(completion.Label) == true)) break;
                if (completion.IsAbrupt) return completion;
                result = completion;
            }
            return result;
        }
        finally { _env = previous; }
    }

    private Completion Try(TryStmt attempt)
    {
        var result = default(Completion);
        ExceptionDispatchInfo? pendingThrow = null;
        try
        {
            try { result = ExecuteBlock(attempt.Body); }
            catch (JsException error) when (attempt.CatchBody is not null)
            {
                var previous = _env;
                try
                {
                    EnterCatchScope(attempt, error);
                    result = ExecuteBlock(attempt.CatchBody);
                }
                finally { _env = previous; }
            }
        }
        catch (JsException error) when (attempt.FinallyBody is not null)
        {
            pendingThrow = ExceptionDispatchInfo.Capture(error);
        }

        // Host failures escape before JS finally runs, including cancellation and budget failures.
        return attempt.FinallyBody is null ? result
            : FinishTry(result, pendingThrow, ExecuteBlock(attempt.FinallyBody));
    }

    private void EnterCatchScope(TryStmt attempt, JsException error)
    {
        AttachErrorPrototype(error);
        _env = new EnvironmentRecord(_env);
        if (attempt.CatchName is not null) _env.Declare(attempt.CatchName, error.Value);
        if (attempt.CatchPattern is { } pattern)
        {
            foreach (var name in pattern.BoundNames(ConsumeStep)) _env.Create(name, mutable: true, lexical: true);
            BindPattern(pattern, error.Value).GetResult();
        }
    }

    private static Completion FinishTry(Completion result, ExceptionDispatchInfo? pendingThrow, Completion final)
    {
        if (final.IsAbrupt) return final;
        pendingThrow?.Throw();
        return result;
    }

    private void AttachErrorPrototype(JsException error)
    {
        if (error.Value.Data is JsError { Prototype: null } value && _errorPrototypes.TryGetValue(value.Name, out var prototype))
            value.Prototype = prototype;
    }

    private JsValue MakeFunction(List<string> parameters, BlockStmt? body, EnvironmentRecord closure, string? name = null,
        bool isMethod = false, JsValue? lexicalThis = null, Expr? expressionBody = null, bool isAsync = false,
        int? restParameterIndex = null, int? firstDefaultParameterIndex = null, IReadOnlyList<Expr?>? parameterDefaults = null,
        bool hasArgumentsBinding = true, IReadOnlyList<BindingPattern?>? parameterPatterns = null, bool isGenerator = false,
        bool isClassMethod = false, DerivedConstructorContext? lexicalDerivedThis = null, bool isDerivedConstructor = false,
        ReadOnlyMemory<char> sourceText = default, string? displayName = null)
    {
        if (name is not null) closure = new EnvironmentRecord(closure);
        var strict = isClassMethod || _strict || body?.IsStrict == true;
        var constructible = !isAsync && !isGenerator && !isMethod && lexicalThis is null;
        var hasParameterExpressions = restParameterIndex.HasValue || parameterDefaults?.Any(initializer => initializer is not null) == true ||
            parameterPatterns?.Any(pattern => pattern is ArrayBindingPattern or ObjectBindingPattern) == true;
        var module = _activeModule;
        var scriptUrl = _scriptUrl;
        JsFunction? function = null;
        function = new JsFunction(InvokeFunction, Math.Min(firstDefaultParameterIndex ?? parameters.Count, restParameterIndex ?? parameters.Count))
        {
            SourceText = sourceText,
            DefaultConstructionPrototype = constructible ? _objectPrototype : null
        };

        JsValue InvokeFunction(JsValue receiver, JsValue[] arguments)
        {
            // A same-realm script call already owns an execution budget and cancellation
            // scope. Keep the per-call step/depth checks without another CLR guard frame.
            if (!ReferenceEquals(_executingInterpreter, this)) return RunGuarded(() => InvokeFunction(receiver, arguments));
            ConsumeStep();
            if (_callDepth >= 512) throw DepthError(JsDepthGuard.FunctionCallDepth, "Call depth limit exceeded");
            _callDepth++;
            var frameName = name ?? function?.GetOwnProperty("name")?.Value?.Data as string ?? "<anonymous>";
            _callStack.Add(frameName);
            PushDiagnosticFrame(displayName ?? frameName, module?.Url ?? scriptUrl, body?.Span ?? expressionBody?.Span);
            var previous = CaptureContext();
            var previousDerivedThis = _derivedConstructor;
            _derivedConstructor = isDerivedConstructor ? previousDerivedThis : lexicalDerivedThis;
            var parameterEnvironment = new EnvironmentRecord(closure);
            _varEnv = hasParameterExpressions ? new EnvironmentRecord(parameterEnvironment) : parameterEnvironment;
            _env = parameterEnvironment;
            _strict = strict;
            _activeModule = module;
            _scriptUrl = scriptUrl;
            _this = lexicalThis ?? (!strict && AbstractOperations.IsNullish(receiver) ? JsValue.From(_globalObject) : receiver);
            try
            {
                var callee = hasArgumentsBinding ? function : null;
                if (isAsync && !isGenerator) return StartAsync(() => InvokeAsyncFunction(parameters, arguments, body, expressionBody, restParameterIndex, parameterDefaults,
                    callee, parameterPatterns));
                var parameterScope = _env;
                BindParameters(parameters, arguments, restParameterIndex, parameterDefaults, callee, parameterPatterns);
                if (expressionBody is not null) return Eval(expressionBody);
                PrepareScope(body!.Body, _env, functionScope: true, parameterScope: parameterScope);
                if (isAsync && isGenerator) return CreateAsyncGenerator(body, function!);
                if (isGenerator) return CreateGenerator(body, function!);
                return FunctionCompletionValue(ExecuteList(body.Body));
            }
            finally
            {
                RestoreContext(previous);
                _derivedConstructor = previousDerivedThis;
                _callStack.RemoveAt(_callStack.Count - 1);
                PopDiagnosticFrame();
                _callDepth--;
            }
        }

        function.Prototype = _functionPrototype;
        if ((displayName ?? name) is { } functionName)
            function.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(functionName), configurable: true));
        if (isGenerator)
        {
            var prototype = new JsObject { Prototype = isAsync ? _asyncGeneratorPrototype : _generatorPrototype };
            function.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(prototype), writable: true));
        }
        if (constructible)
        {
            var prototype = new JsObject { Prototype = _objectPrototype };
            prototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(function), writable: true, configurable: true));
            function.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(prototype), writable: true));
        }
        var functionValue = JsValue.From(function);
        if (name is not null)
        {
            closure.Create(name, mutable: false, lexical: true);
            closure.Initialize(name, functionValue);
        }
        return functionValue;
    }

    private void BindParameters(List<string> parameters, JsValue[] arguments, int? restParameterIndex,
        IReadOnlyList<Expr?>? defaults, JsFunction? callee, IReadOnlyList<BindingPattern?>? parameterPatterns)
    {
        BindingPattern? PatternAt(int i) => parameterPatterns is not null && i < parameterPatterns.Count ? parameterPatterns[i] : null;
        var parameterEnvironment = _env;
        for (var i = 0; i < parameters.Count; i++)
        {
            ConsumeStep();
            var names = PatternAt(i)?.BoundNames(ConsumeStep) ?? [parameters[i]];
            foreach (var parameter in names)
                if (!parameterEnvironment.HasOwn(parameter)) parameterEnvironment.Create(parameter, mutable: true, lexical: false);
        }
        if (callee is not null && !parameterEnvironment.HasOwn("arguments"))
        {
            // Only non-strict functions with simple parameter lists alias their parameters.
            var mapped = !_strict && ReferenceEquals(parameterEnvironment, _varEnv);
            parameterEnvironment.CreateArguments(() => JsValue.From(new JsArguments(arguments, _objectPrototype, _arrayValues,
                mapped ? callee : null, parameters, parameterEnvironment, ConsumeStep)));
        }
        for (var i = 0; i < parameters.Count; i++)
        {
            ConsumeStep();
            var value = i < arguments.Length ? arguments[i] : JsValue.Undefined;
            if (value.Type == JsType.Undefined && defaults is not null && i < defaults.Count && defaults[i] is { } initializer)
                value = Eval(initializer);
            if (i == restParameterIndex)
            {
                var rest = new JsArray { Prototype = _arrayPrototype };
                for (var argumentIndex = i; argumentIndex < arguments.Length; argumentIndex++)
                {
                    ConsumeStep();
                    rest.Add(arguments[argumentIndex]);
                }
                value = JsValue.From(rest);
            }
            if (PatternAt(i) is { } pattern and not IdentifierBindingPattern) BindPattern(pattern, value).GetResult();
            else parameterEnvironment.Initialize(parameters[i], value);
        }
        _env = new EnvironmentRecord(_varEnv);
    }
}
