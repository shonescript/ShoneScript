// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneJs.Runtime;

/// <summary>A lexical scope whose bindings may remain uninitialized until declaration execution.</summary>
public sealed class EnvironmentRecord(EnvironmentRecord? parent = null, JsObject? withBindingObject = null)
{
    internal sealed class Binding(bool mutable, bool lexical)
    {
        internal bool Lexical { get; } = lexical;
        private bool _initialized;
        private JsValue _value;
        private Func<JsValue>? _readAlias;

        internal void Initialize(JsValue value)
        {
            _value = value;
            _initialized = true;
        }

        internal void InitializeReader(Func<JsValue> read)
        {
            _readAlias = read;
            _initialized = true;
        }

        internal JsValue Read(string name)
        {
            CheckInitialized(name);
            if (_readAlias is not { } read) return _value;
            if (!mutable) return read(); // Imports are live, but arguments is materialized only once.
            _value = read();
            _readAlias = null;
            return _value;
        }

        internal void Write(string name, JsValue value)
        {
            CheckInitialized(name);
            if (!mutable) throw JsException.TypeError($"Assignment to constant '{name}'");
            _readAlias = null;
            _value = value;
        }

        // Uninitialized lexical bindings implement the temporal dead zone.
        private void CheckInitialized(string name)
        {
            if (!_initialized) throw JsException.ReferenceError($"Cannot access '{name}' before initialization");
        }
    }

    // A simple for-let iteration needs an independent captured binding, not a whole dictionary.
    private readonly string? _iterationName;
    private readonly Binding? _iterationBinding;
    private Dictionary<string, Binding>? _bindings;

    internal EnvironmentRecord(EnvironmentRecord parent, string name, bool mutable, JsValue value) : this(parent)
    {
        _iterationName = name;
        _iterationBinding = new Binding(mutable, lexical: true);
        _iterationBinding.Initialize(value);
    }
    public EnvironmentRecord? Parent { get; } = parent;
    internal JsObject? WithBindingObject { get; } = withBindingObject;
    internal bool HasOwn(string name) => name == _iterationName || _bindings?.ContainsKey(name) == true;
    internal bool HasLexical(string name) => name == _iterationName || _bindings?.TryGetValue(name, out var binding) == true && binding.Lexical;

    /// <summary>Creates and initializes a mutable non-lexical binding.</summary>
    public void Declare(string name, JsValue value) => Create(name, mutable: true, lexical: false).Initialize(value);

    internal Binding Create(string name, bool mutable, bool lexical)
    {
        var binding = new Binding(mutable, lexical);
        ArgumentNullException.ThrowIfNull(name);
        if (name == _iterationName || !(_bindings ??= new(StringComparer.Ordinal)).TryAdd(name, binding))
            throw new JsException(JsValue.From(new JsError("SyntaxError", $"Identifier '{name}' has already been declared")));
        return binding;
    }

    internal void CreateImport(string name, Func<JsValue> read) => Create(name, mutable: false, lexical: true).InitializeReader(read);

    private bool _implicitArguments;
    internal void CreateArguments(Func<JsValue> create)
    {
        Create("arguments", mutable: true, lexical: false).InitializeReader(create);
        _implicitArguments = true;
    }

    internal bool HasParameter(string name) => HasOwn(name) && !(_implicitArguments && name == "arguments");

    internal void Initialize(string name, JsValue value) =>
        ((name == _iterationName ? _iterationBinding : _bindings?[name]) ?? throw new KeyNotFoundException()).Initialize(value);

    internal Binding? ResolveBinding(string name, out EnvironmentRecord? environment)
    {
        for (environment = this; environment is not null; environment = environment.Parent)
        {
            if (environment._iterationName == name) return environment._iterationBinding;
            if (environment._bindings?.TryGetValue(name, out var binding) == true) return binding;
            if (environment.WithBindingObject?.HasProperty(name) == true) return null;
        }
        return null;
    }

    public JsValue Get(string name) => RequireBinding(name).Read(name);

    public void Set(string name, JsValue value) => RequireBinding(name).Write(name, value);

    private Binding RequireBinding(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ResolveBinding(name, out _) ?? throw JsException.ReferenceError($"'{name}' is not defined");
    }
}
