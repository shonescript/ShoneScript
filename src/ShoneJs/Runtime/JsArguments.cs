// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;

namespace ShoneJs.Runtime;

internal sealed class JsArguments : JsObject
{
    private readonly Dictionary<string, EnvironmentRecord.Binding>? _mapped;
    public override string HostObjectTag => "Arguments";

    internal JsArguments(JsValue[] args, JsObject prototype, JsValue iterator, JsFunction? mappedCallee,
        List<string> parameters, EnvironmentRecord environment, Action consumeStep)
    {
        Prototype = prototype;
        for (var i = 0; i < args.Length; i++)
        {
            consumeStep();
            base.DefineOwnProperty(i.ToString(CultureInfo.InvariantCulture),
                PropertyDescriptor.Data(args[i], writable: true, enumerable: true, configurable: true));
        }
        base.DefineOwnProperty("length", PropertyDescriptor.Data(JsValue.From((double)args.Length), writable: true, configurable: true));
        base.DefineOwnProperty(new JsPropertyKey(JsSymbol.Iterator), PropertyDescriptor.Data(iterator, writable: true, configurable: true));
        if (mappedCallee is null)
        {
            var restricted = JsValue.From(new JsFunction(_ => throw JsException.TypeError("Cannot access arguments.callee")));
            base.DefineOwnProperty("callee", PropertyDescriptor.Accessor(restricted, restricted));
            return;
        }
        base.DefineOwnProperty("callee", PropertyDescriptor.Data(JsValue.From(mappedCallee), writable: true, configurable: true));
        if (parameters.Count == 0 || args.Length == 0) return;

        // Of duplicate names, only the last formal can alias a supplied argument.
        _mapped = new(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = parameters.Count - 1; i >= 0; i--)
        {
            if (seen.Add(parameters[i]) && i < args.Length)
                _mapped.Add(i.ToString(CultureInfo.InvariantCulture), environment.ResolveBinding(parameters[i], out _)!);
        }
    }

    public override PropertyDescriptor? GetOwnProperty(string key)
    {
        var descriptor = base.GetOwnProperty(key);
        return _mapped?.TryGetValue(key, out var binding) == true ? descriptor! with { Value = binding.Read(key) } : descriptor;
    }

    public override bool DefineOwnProperty(string key, PropertyDescriptor descriptor)
    {
        if (_mapped is null || !_mapped.TryGetValue(key, out var binding)) return base.DefineOwnProperty(key, descriptor);
        if (descriptor is { Writable: false, Value: null }) descriptor = descriptor with { Value = binding.Read(key) };
        if (!base.DefineOwnProperty(key, descriptor)) return false;
        if (descriptor.Value is { } value) binding.Write(key, value);
        if (descriptor.IsAccessorDescriptor || descriptor.Writable == false) _mapped.Remove(key);
        return true;
    }

    public override bool Delete(string key)
    {
        if (!base.Delete(key)) return false;
        _mapped?.Remove(key);
        return true;
    }
}
