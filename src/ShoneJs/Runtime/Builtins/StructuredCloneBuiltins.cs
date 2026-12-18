// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneJs.Runtime.Builtins;

internal static class StructuredCloneBuiltins
{
    private const int MaximumObjects = 100_000;
    private const int MaximumDepth = 512;
    private const int MaximumBytes = 64 * 1024 * 1024;

    internal static void InstallCaptureStackTrace(JsFunction errorConstructor)
    {
        var capture = new JsFunction((_, args) =>
        {
            if (args.Length == 0 || args[0].Data is not JsObject target)
                throw JsException.TypeError("Error.captureStackTrace target must be an object");
            var constructorOpt = args.Length > 1 ? args[1].Data as JsFunction : null;
            if (!target.DefineOwnProperty("stack", PropertyDescriptor.Data(JsValue.From(Interpreter.CaptureCurrentStack(constructorOpt)), writable: true, configurable: true)))
                throw JsException.TypeError("Unable to define stack property");
            return JsValue.Undefined;
        }, 2);
        errorConstructor.DefineOwnProperty("captureStackTrace", PropertyDescriptor.Data(JsValue.From(capture), writable: true, configurable: true));
    }

    internal static void Install(Action<string, JsValue> setGlobal, JsObject objectPrototype, JsArray arrayPrototype)
    {
        setGlobal("structuredClone", JsValue.From(new JsFunction((_, args) =>
        {
            if (args.Length == 0) return JsValue.Undefined;
            return Clone(args[0], objectPrototype, arrayPrototype);
        }, 1)));
    }

    private static JsValue Clone(JsValue value, JsObject objectPrototype, JsArray arrayPrototype)
    {
        var seen = new Dictionary<JsObject, JsObject>(ReferenceEqualityComparer.Instance);
        var bytesCopied = 0;
        return Copy(value, 0);

        JsValue Copy(JsValue source, int depth)
        {
            if (source.Data is not JsObject original)
            {
                if (source.Type is JsType.Symbol)
                    throw CloneError("Value cannot be cloned");
                return source;
            }
            if (source.Data is JsFunction || ProxyBuiltins.IsProxy(original))
                throw CloneError("Value cannot be cloned");
            if (seen.TryGetValue(original, out var prior)) return JsValue.From(prior);
            if (depth >= MaximumDepth || seen.Count >= MaximumObjects || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                throw JsException.RangeError("structuredClone resource limit exceeded");
            Interpreter.ChargeNativeWork();

            JsObject clone;
            switch (original)
            {
                case TypedArrayBuiltins.BufferObject buffer:
                    ChargeBytes(buffer.ByteLength);
                    clone = new TypedArrayBuiltins.BufferObject(buffer.ByteLength) { Prototype = buffer.Prototype };
                    buffer.Bytes.CopyTo(((TypedArrayBuiltins.BufferObject)clone).Bytes, 0);
                    break;
                case TypedArrayBuiltins.ViewObject view:
                    var clonedBuffer = (TypedArrayBuiltins.BufferObject)Copy(JsValue.From(view.Buffer), depth + 1).Data!;
                    clone = new TypedArrayBuiltins.ViewObject(clonedBuffer, view.Length, view.ElementKind, view.Prototype, view.ByteOffset);
                    break;
                case TypedArrayBuiltins.DataViewObject view:
                    var dataBuffer = (TypedArrayBuiltins.BufferObject)Copy(JsValue.From(view.Buffer), depth + 1).Data!;
                    clone = new TypedArrayBuiltins.DataViewObject(dataBuffer, view.ByteOffset, view.ByteLength, view.Prototype ?? throw CloneError("DataView prototype is missing"));
                    break;
                case PrimitiveBuiltins.DateObject date:
                    clone = new PrimitiveBuiltins.DateObject(date.Value, date.Prototype ?? throw CloneError("Date prototype is missing"));
                    break;
                case MapSetBuiltins.MapObject map:
                    clone = new MapSetBuiltins.MapObject { Prototype = map.Prototype };
                    break;
                case MapSetBuiltins.SetObject set:
                    clone = new MapSetBuiltins.SetObject { Prototype = set.Prototype };
                    break;
                case JsObject regex when RegExpBuiltins.IsRegExpInstance(JsValue.From(regex)):
                    clone = RegExpBuiltins.CloneInstance(regex);
                    break;
                case JsArray:
                    clone = new JsArray { Prototype = arrayPrototype };
                    break;
                case JsError error:
                    clone = new JsError(error.Name, error.Message) { Prototype = error.Prototype };
                    break;
                default:
                    if (original.HostObjectTag is not null) throw CloneError("Host object cannot be cloned");
                    clone = new JsObject { Prototype = objectPrototype };
                    break;
            }
            seen.Add(original, clone);

            if (original is MapSetBuiltins.MapObject sourceMap)
                foreach (var (key, item) in sourceMap.Entries.ToArray())
                {
                    Interpreter.ChargeNativeWork();
                    ((MapSetBuiltins.MapObject)clone).Set(Copy(key, depth + 1), Copy(item, depth + 1));
                }
            else if (original is MapSetBuiltins.SetObject sourceSet)
                foreach (var item in sourceSet.Values.ToArray())
                {
                    Interpreter.ChargeNativeWork();
                    ((MapSetBuiltins.SetObject)clone).Add(Copy(item, depth + 1));
                }

            if (original is TypedArrayBuiltins.BufferObject or TypedArrayBuiltins.ViewObject or TypedArrayBuiltins.DataViewObject
                or PrimitiveBuiltins.DateObject or MapSetBuiltins.MapObject or MapSetBuiltins.SetObject or RegExpBuiltins.Instance)
                return JsValue.From(clone);

            foreach (var key in original.OwnPropertyKeys())
            {
                Interpreter.ChargeNativeWork();
                if (key == "length" && original is JsArray) continue;
                if (original.GetOwnProperty(key)?.Enumerable != true) continue;
                var propertyValue = Copy(original.Get(key), depth + 1);
                clone.DefineOwnProperty(key, PropertyDescriptor.Data(propertyValue, writable: true, enumerable: true, configurable: true));
            }
            if (original is JsArray originalArray)
                clone.DefineOwnProperty("length", PropertyDescriptor.Data(JsValue.From((double)originalArray.ArrayLength)));
            return JsValue.From(clone);
        }

        void ChargeBytes(int count)
        {
            if (count > MaximumBytes - bytesCopied) throw JsException.RangeError("structuredClone byte limit exceeded");
            bytesCopied += count;
            Interpreter.ChargeNativeWork((count + 15L) / 16);
        }
    }

    private static JsException CloneError(string message) => new(JsValue.From(new JsError("DataCloneError", message)));
}
