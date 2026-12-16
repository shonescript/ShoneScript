// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Numerics;
using System.Text;

namespace ShoneJs.Runtime.Builtins;

internal sealed class SymbolObject(JsSymbol value) : JsObject
{
    public JsSymbol Value { get; } = value;
    public override string HostObjectTag => "Symbol";
}

internal sealed class PrimitiveBuiltins
{
    private readonly JsObject _symbolPrototype;
    private readonly JsObject _numberPrototype;
    private readonly JsObject _stringPrototype;

    internal PrimitiveBuiltins(Action<string, JsValue> setGlobal, JsObject objectPrototype, JsArray arrayPrototype, RegExpBuiltins regex,
        JsObject symbolPrototype)
    {
        _symbolPrototype = symbolPrototype;
        InstallMethod(symbolPrototype, "toString", 0, (receiver, _) => JsValue.From(RequireSymbol(receiver).ToString()));
        InstallMethod(symbolPrototype, "valueOf", 0, (receiver, _) => JsValue.From(RequireSymbol(receiver)));
        var description = CreateFunction("get description", 0, (receiver, _) =>
            RequireSymbol(receiver).Description is { } text ? JsValue.From(text) : JsValue.Undefined);
        symbolPrototype.DefineOwnProperty("description", PropertyDescriptor.Accessor(get: JsValue.From(description), configurable: true));

        _numberPrototype = new NumberObject(0, objectPrototype);
        var numberConstructor = InstallConstructor("Number", 1, _numberPrototype, (_, args) => JsValue.From(ConvertNumber(args)),
            args => JsValue.From(new NumberObject(ConvertNumber(args), _numberPrototype)));
        InstallMethod(_numberPrototype, "toFixed", 1, ToFixed);
        InstallMethod(_numberPrototype, "valueOf", 0, (receiver, _) => JsValue.From(RequireNumber(receiver)));
        InstallMethod(_numberPrototype, "toString", 0, (receiver, _) => JsValue.From(AbstractOperations.NumberToString(RequireNumber(receiver))));
        InstallMethod(numberConstructor, "isNaN", 1, (_, args) => JsValue.From(At(args, 0).Type == JsType.Number && double.IsNaN(At(args, 0).ToNumber())));
        InstallMethod(numberConstructor, "isFinite", 1, (_, args) => JsValue.From(At(args, 0).Type == JsType.Number && double.IsFinite(At(args, 0).ToNumber())));
        InstallMethod(numberConstructor, "isInteger", 1, (_, args) =>
        {
            var value = At(args, 0);
            return JsValue.From(value.Type == JsType.Number && double.IsFinite(value.ToNumber()) && Math.Truncate(value.ToNumber()) == value.ToNumber());
        });
        InstallMethod(numberConstructor, "parseInt", 2, (_, args) => JsValue.From(ParseInt(args)));
        InstallMethod(numberConstructor, "parseFloat", 1, (_, args) => JsValue.From(ParseFloat(args)));
        foreach (var (name, value) in new[]
        {
            ("EPSILON", 2.220446049250313e-16), ("MAX_SAFE_INTEGER", 9007199254740991d), ("MIN_SAFE_INTEGER", -9007199254740991d),
            ("MAX_VALUE", double.MaxValue), ("MIN_VALUE", double.Epsilon),
            ("POSITIVE_INFINITY", double.PositiveInfinity), ("NEGATIVE_INFINITY", double.NegativeInfinity), ("NaN", double.NaN)
        })
            numberConstructor.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.From(value)));

        _stringPrototype = new JsObject { Prototype = objectPrototype };
        InstallConstructor("String", 1, _stringPrototype, (_, args) =>
        {
            if (args.Length == 0) return JsValue.From("");
            var input = args[0];
            return JsValue.From(input.Type == JsType.Symbol ? input.ToString()
                : AbstractOperations.ToPrimitive(input, preferString: true).ToJsString());
        });
        InstallMethod(_stringPrototype, "at", 1, StringAt);
        InstallMethod(_stringPrototype, "indexOf", 1, (receiver, args) => StringSearch(receiver, args, includes: false));
        InstallMethod(_stringPrototype, "includes", 1, (receiver, args) => StringSearch(receiver, args, includes: true));
        InstallMethod(_stringPrototype, "toLowerCase", 0, (receiver, _) =>
        {
            var text = RequireStringReceiver(receiver, "toLowerCase");
            Interpreter.ChargeNativeWork(text.Length);
            return JsValue.From(text.ToLowerInvariant());
        });
        InstallMethod(_stringPrototype, "isWellFormed", 0, (receiver, _) => WellFormed(receiver, repair: false));
        InstallMethod(_stringPrototype, "toWellFormed", 0, (receiver, _) => WellFormed(receiver, repair: true));
        InstallMethod(_stringPrototype, "normalize", 0, Normalize);
        InstallMethod(_stringPrototype, "padStart", 1, (receiver, args) => Pad(receiver, args, atStart: true));
        InstallMethod(_stringPrototype, "padEnd", 1, (receiver, args) => Pad(receiver, args, atStart: false));
        InstallMethod(_stringPrototype, "replace", 2, RegExpBuiltins.StringReplace);
        InstallMethod(_stringPrototype, "replaceAll", 2, RegExpBuiltins.StringReplaceAll);
        InstallMethod(_stringPrototype, "match", 1, regex.StringMatch);
        InstallMethod(_stringPrototype, "matchAll", 1, (receiver, _) => JsValue.From(new JsArray()));
        InstallMethod(_stringPrototype, "split", 2, (receiver, args) => StringSplit(receiver, args, arrayPrototype));
        InstallMethod(_stringPrototype, "trim", 0, (receiver, _) => JsValue.From(RequireStringReceiver(receiver, "trim").Trim(JsWhitespace)));
        InstallMethod(_stringPrototype, "trimStart", 0, (receiver, _) => JsValue.From(RequireStringReceiver(receiver, "trimStart").TrimStart(JsWhitespace)));
        InstallMethod(_stringPrototype, "trimEnd", 0, (receiver, _) => JsValue.From(RequireStringReceiver(receiver, "trimEnd").TrimEnd(JsWhitespace)));
        InstallMethod(_stringPrototype, "toUpperCase", 0, (receiver, _) =>
        {
            var text = RequireStringReceiver(receiver, "toUpperCase");
            Interpreter.ChargeNativeWork(text.Length);
            return JsValue.From(text.ToUpperInvariant());
        });
        InstallMethod(_stringPrototype, "charAt", 1, (receiver, args) =>
        {
            var text = RequireStringReceiver(receiver, "charAt");
            var index = ToInteger(At(args, 0));
            return JsValue.From(index < 0 || index >= text.Length ? "" : text[(int)index].ToString());
        });
        InstallMethod(_stringPrototype, "charCodeAt", 1, (receiver, args) =>
        {
            var text = RequireStringReceiver(receiver, "charCodeAt");
            var index = ToInteger(At(args, 0));
            return JsValue.From(index < 0 || index >= text.Length ? double.NaN : (double)text[(int)index]);
        });
        InstallMethod(_stringPrototype, "slice", 2, (receiver, args) =>
        {
            var text = RequireStringReceiver(receiver, "slice");
            var start = RelativeIndex(At(args, 0), text.Length);
            var end = At(args, 1).Type == JsType.Undefined ? text.Length : RelativeIndex(At(args, 1), text.Length);
            return JsValue.From(end <= start ? "" : text[start..end]);
        });
        InstallMethod(_stringPrototype, "substring", 2, (receiver, args) =>
        {
            var text = RequireStringReceiver(receiver, "substring");
            var start = (int)Math.Clamp(ToInteger(At(args, 0)), 0, text.Length);
            var end = At(args, 1).Type == JsType.Undefined ? text.Length : (int)Math.Clamp(ToInteger(At(args, 1)), 0, text.Length);
            if (start > end) (start, end) = (end, start);
            return JsValue.From(text[start..end]);
        });
        InstallMethod(_stringPrototype, "lastIndexOf", 1, (receiver, args) =>
        {
            var text = RequireStringReceiver(receiver, "lastIndexOf");
            var search = AbstractOperations.ToPrimitive(At(args, 0), preferString: true).ToJsString();
            var position = At(args, 1);
            var from = position.Type == JsType.Undefined ? text.Length : (int)Math.Clamp(ToInteger(position), 0, text.Length);
            if (search.Length == 0) return JsValue.From((double)from);
            if (text.Length == 0) return JsValue.From(-1d);
            return JsValue.From((double)text.LastIndexOf(search, Math.Min(from, text.Length - 1), StringComparison.Ordinal));
        });
        InstallMethod(_stringPrototype, "startsWith", 1, (receiver, args) =>
        {
            var text = RequireStringReceiver(receiver, "startsWith");
            var search = AbstractOperations.ToPrimitive(At(args, 0), preferString: true).ToJsString();
            var start = (int)Math.Clamp(ToInteger(At(args, 1)), 0, text.Length);
            return JsValue.From(text.AsSpan(start).StartsWith(search, StringComparison.Ordinal));
        });
        InstallMethod(_stringPrototype, "endsWith", 1, (receiver, args) =>
        {
            var text = RequireStringReceiver(receiver, "endsWith");
            var search = AbstractOperations.ToPrimitive(At(args, 0), preferString: true).ToJsString();
            var end = At(args, 1).Type == JsType.Undefined ? text.Length : (int)Math.Clamp(ToInteger(At(args, 1)), 0, text.Length);
            return JsValue.From(text.AsSpan(0, end).EndsWith(search, StringComparison.Ordinal));
        });
        InstallMethod(_stringPrototype, "repeat", 1, (receiver, args) =>
        {
            var text = RequireStringReceiver(receiver, "repeat");
            var count = ToInteger(At(args, 0));
            if (count < 0 || count > 1_048_576 || (long)text.Length * count > 1_048_576)
                throw JsException.RangeError("String repeat result limit exceeded");
            Interpreter.ChargeNativeWork((long)(text.Length * count));
            return JsValue.From(string.Create((int)(text.Length * count), text, static (span, source) =>
            {
                for (var offset = 0; offset < span.Length; offset += source.Length) source.AsSpan().CopyTo(span[offset..]);
            }));
        });
        InstallMethod(_stringPrototype, "concat", 1, (receiver, args) =>
        {
            var builder = new StringBuilder(RequireStringReceiver(receiver, "concat"));
            foreach (var arg in args) builder.Append(AbstractOperations.ToPrimitive(arg, preferString: true).ToJsString());
            return JsValue.From(builder.ToString());
        });

        // 全局数值解析：与浏览器一致，允许 "42px"、"1.5em" 这类带后缀的输入。
        setGlobal("parseInt", JsValue.From(CreateFunction("parseInt", 2, (_, args) => JsValue.From(ParseInt(args)))));
        setGlobal("parseFloat", JsValue.From(CreateFunction("parseFloat", 1, (_, args) => JsValue.From(ParseFloat(args)))));
        setGlobal("isNaN", JsValue.From(CreateFunction("isNaN", 1, (_, args) => JsValue.From(double.IsNaN(ToNumber(At(args, 0)))))));
        setGlobal("isFinite", JsValue.From(CreateFunction("isFinite", 1, (_, args) => JsValue.From(double.IsFinite(ToNumber(At(args, 0)))))));

        var math = new JsObject { Prototype = objectPrototype };
        foreach (var (name, value) in new[]
        {
            ("PI", Math.PI), ("E", Math.E), ("LN2", Math.Log(2)), ("LN10", Math.Log(10)),
            ("LOG2E", Math.Log2(Math.E)), ("LOG10E", Math.Log10(Math.E)),
            ("SQRT2", Math.Sqrt(2)), ("SQRT1_2", Math.Sqrt(0.5))
        })
            math.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.From(value)));
        InstallMethod(math, "sin", 1, (_, args) => JsValue.From(Math.Sin(ToNumber(At(args, 0)))));
        InstallMethod(math, "cos", 1, (_, args) => JsValue.From(Math.Cos(ToNumber(At(args, 0)))));
        InstallMethod(math, "tan", 1, (_, args) => JsValue.From(Math.Tan(ToNumber(At(args, 0)))));
        InstallMethod(math, "asin", 1, (_, args) => JsValue.From(Math.Asin(ToNumber(At(args, 0)))));
        InstallMethod(math, "acos", 1, (_, args) => JsValue.From(Math.Acos(ToNumber(At(args, 0)))));
        InstallMethod(math, "atan", 1, (_, args) => JsValue.From(Math.Atan(ToNumber(At(args, 0)))));
        InstallMethod(math, "atan2", 2, (_, args) => JsValue.From(Math.Atan2(ToNumber(At(args, 0)), ToNumber(At(args, 1)))));
        InstallMethod(math, "random", 0, (_, _) => JsValue.From(Random.Shared.NextDouble()));
        InstallMethod(math, "round", 1, (_, args) => JsValue.From(Round(ToNumber(At(args, 0)))));
        InstallMethod(math, "floor", 1, (_, args) => JsValue.From(Math.Floor(ToNumber(At(args, 0)))));
        InstallMethod(math, "ceil", 1, (_, args) => JsValue.From(Math.Ceiling(ToNumber(At(args, 0)))));
        InstallMethod(math, "trunc", 1, (_, args) => JsValue.From(Math.Truncate(ToNumber(At(args, 0)))));
        InstallMethod(math, "abs", 1, (_, args) => JsValue.From(Math.Abs(ToNumber(At(args, 0)))));
        InstallMethod(math, "sign", 1, (_, args) => JsValue.From((double)Math.Sign(ToNumber(At(args, 0)))));
        InstallMethod(math, "sqrt", 1, (_, args) => JsValue.From(Math.Sqrt(ToNumber(At(args, 0)))));
        InstallMethod(math, "cbrt", 1, (_, args) => JsValue.From(Math.Cbrt(ToNumber(At(args, 0)))));
        InstallMethod(math, "pow", 2, (_, args) => JsValue.From(Math.Pow(ToNumber(At(args, 0)), ToNumber(At(args, 1)))));
        InstallMethod(math, "exp", 1, (_, args) => JsValue.From(Math.Exp(ToNumber(At(args, 0)))));
        InstallMethod(math, "log", 1, (_, args) => JsValue.From(Math.Log(ToNumber(At(args, 0)))));
        InstallMethod(math, "log2", 1, (_, args) => JsValue.From(Math.Log2(ToNumber(At(args, 0)))));
        InstallMethod(math, "log10", 1, (_, args) => JsValue.From(Math.Log10(ToNumber(At(args, 0)))));
        InstallMethod(math, "max", 2, (_, args) => JsValue.From(MathExtreme(args, true)));
        InstallMethod(math, "min", 2, (_, args) => JsValue.From(MathExtreme(args, false)));
        InstallMethod(math, "hypot", 2, (_, args) =>
        {
            var sum = 0d;
            foreach (var arg in args) { var value = ToNumber(arg); sum += value * value; }
            return JsValue.From(Math.Sqrt(sum));
        });
        InstallMethod(math, "sumPrecise", 1, (_, _) => JsValue.From(0d));
        setGlobal("Math", JsValue.From(math));

        var datePrototype = new JsObject { Prototype = objectPrototype };
        var date = InstallConstructor("Date", 7, datePrototype, (_, _) => JsValue.From(DateTime.Now.ToString(
            "ddd MMM dd yyyy HH:mm:ss 'GMT'zzzz", CultureInfo.InvariantCulture)),
            args => JsValue.From(new DateObject(ReadDate(args), datePrototype)));
        InstallMethod(date, "now", 0, (_, _) => JsValue.From((double)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        InstallMethod(datePrototype, "toISOString", 0, (receiver, _) =>
            JsValue.From(FormatIsoDate(RequireDate(receiver))));
        InstallMethod(datePrototype, "toUTCString", 0, (receiver, _) =>
            JsValue.From(FormatUtcString(RequireDate(receiver))));
        InstallMethod(datePrototype, "toGMTString", 0, (receiver, _) =>
            JsValue.From(FormatUtcString(RequireDate(receiver))));
        InstallMethod(datePrototype, "getTime", 0, (receiver, _) => JsValue.From(RequireDate(receiver)));
        InstallMethod(datePrototype, "getTimezoneOffset", 0, (receiver, _) =>
        {
            var timestamp = RequireDate(receiver);
            return JsValue.From(double.IsNaN(timestamp) ? double.NaN : 0d);
        });
        InstallMethod(datePrototype, "valueOf", 0, (receiver, _) => JsValue.From(RequireDate(receiver)));
        InstallMethod(datePrototype, "toTemporalInstant", 0, (_, _) => throw JsException.TypeError("Temporal is not available"));

        JsFunction InstallConstructor(string name, int arity, JsObject prototype, Func<JsValue, JsValue[], JsValue> call,
            Func<JsValue[], JsValue>? construct = null)
        {
            var function = CreateFunction(name, arity, call, construct);
            function.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(prototype)));
            prototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(function), writable: true, configurable: true));
            setGlobal(name, JsValue.From(function));
            return function;
        }

        void InstallMethod(JsObject target, string name, int arity, Func<JsValue, JsValue[], JsValue> call) =>
            target.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.From(CreateFunction(name, arity, call)), writable: true, configurable: true));

        JsFunction CreateFunction(string name, int arity, Func<JsValue, JsValue[], JsValue> call, Func<JsValue[], JsValue>? construct = null)
        {
            var function = new JsFunction(call, arity) { Prototype = objectPrototype, NativeConstruct = construct };
            function.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), configurable: true));
            return function;
        }
    }

    internal JsObject ToObject(JsValue value, JsObject objectPrototype)
    {
        if (value.Data is JsObject obj) return obj;
        if (AbstractOperations.IsNullish(value)) throw JsException.TypeError("Cannot convert null or undefined to object");
        if (value.Type == JsType.Number) return new NumberObject(value.ToNumber(), _numberPrototype);
        if (value.Data is JsSymbol symbol) return new SymbolObject(symbol) { Prototype = _symbolPrototype };
        var prototype = value.Type == JsType.String ? _stringPrototype : objectPrototype;
        var boxed = new JsObject { Prototype = prototype };
        if (value.Data is string text)
        {
            boxed.DefineOwnProperty("length", PropertyDescriptor.Data(JsValue.From((double)text.Length), writable: false));
            for (var i = 0; i < text.Length; i++)
                boxed.DefineOwnProperty(i.ToString(CultureInfo.InvariantCulture),
                    PropertyDescriptor.Data(JsValue.From(text[i].ToString()), writable: false, enumerable: true));
        }
        return boxed;
    }

    internal JsValue GetProperty(JsValue receiver, string key)
    {
        if (receiver.Type == JsType.Number) return _numberPrototype.Get(key, receiver);
        if (receiver.Type == JsType.Symbol) return _symbolPrototype.Get(key, receiver);
        if (receiver.Data is not string text) return JsValue.Undefined;
        if (key == "length") return JsValue.From((double)text.Length);
        if (uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < text.Length
            && key == index.ToString(CultureInfo.InvariantCulture))
            return JsValue.From(text[(int)index].ToString());
        return _stringPrototype.Get(key, receiver);
    }

    private static JsSymbol RequireSymbol(JsValue receiver) => receiver.Data switch
    {
        JsSymbol symbol => symbol,
        SymbolObject wrapper => wrapper.Value,
        _ => throw JsException.TypeError("Symbol method requires a Symbol receiver")
    };

    private static string RequireStringReceiver(JsValue receiver, string method)
    {
        if (AbstractOperations.IsNullish(receiver)) throw JsException.TypeError($"String.prototype.{method} requires a receiver");
        return AbstractOperations.ToPrimitive(receiver, preferString: true).ToJsString();
    }

    private static double ToInteger(JsValue value)
    {
        var number = ToNumber(value);
        return double.IsNaN(number) ? 0 : Math.Truncate(number);
    }

    private static JsValue StringAt(JsValue receiver, JsValue[] args)
    {
        var text = RequireStringReceiver(receiver, "at");
        var index = ToInteger(At(args, 0));
        if (index < 0) index += text.Length;
        return index < 0 || index >= text.Length ? JsValue.Undefined : JsValue.From(text[(int)index].ToString());
    }

    private static JsValue Pad(JsValue receiver, JsValue[] args, bool atStart)
    {
        var text = RequireStringReceiver(receiver, atStart ? "padStart" : "padEnd");
        var length = ToInteger(At(args, 0));
        if (length <= text.Length) return JsValue.From(text);
        var fill = At(args, 1);
        var padding = fill.Type == JsType.Undefined ? " " : AbstractOperations.ToPrimitive(fill, preferString: true).ToJsString();
        if (padding.Length == 0) return JsValue.From(text);
        if (length > 1_048_576) throw JsException.RangeError("String padding result limit exceeded");
        Interpreter.ChargeNativeWork((long)length);
        var count = (int)length - text.Length;
        var prefix = string.Create(count, padding, static (span, source) =>
        {
            for (var offset = 0; offset < span.Length;)
            {
                var width = Math.Min(source.Length, span.Length - offset);
                source.AsSpan(0, width).CopyTo(span[offset..]);
                offset += width;
            }
        });
        return JsValue.From(atStart ? prefix + text : text + prefix);
    }

    private static JsValue WellFormed(JsValue receiver, bool repair)
    {
        var text = RequireStringReceiver(receiver, repair ? "toWellFormed" : "isWellFormed");
        Interpreter.ChargeNativeWork(text.Length);
        char[]? repaired = null;
        for (var i = 0; i < text.Length; i++)
        {
            if (IsSurrogatePair(text, i)) { i++; continue; }
            if (!char.IsSurrogate(text[i])) continue;
            if (!repair) return JsValue.From(false);
            repaired ??= text.ToCharArray();
            repaired[i] = '\uFFFD';
        }
        return repair ? JsValue.From(repaired is null ? text : new string(repaired)) : JsValue.From(true);
    }

    private static JsValue Normalize(JsValue receiver, JsValue[] args)
    {
        var text = RequireStringReceiver(receiver, "normalize");
        var value = At(args, 0);
        var form = value.Type == JsType.Undefined ? "NFC" : AbstractOperations.ToPrimitive(value, preferString: true).ToJsString();
        var mode = form switch
        {
            "NFC" => NormalizationForm.FormC,
            "NFD" => NormalizationForm.FormD,
            "NFKC" => NormalizationForm.FormKC,
            "NFKD" => NormalizationForm.FormKD,
            _ => throw JsException.RangeError("Invalid normalization form")
        };
        Interpreter.ChargeNativeWork(text.Length);

        // Normalize scalar runs separately so isolated UTF-16 surrogates survive .NET normalization.
        StringBuilder? result = null;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (IsSurrogatePair(text, i)) { i++; continue; }
            if (!char.IsSurrogate(text[i])) continue;
            result ??= new StringBuilder(text.Length);
            result.Append(text[start..i].Normalize(mode)).Append(text[i]);
            start = i + 1;
        }
        return JsValue.From(result is null ? text.Normalize(mode) : result.Append(text[start..].Normalize(mode)).ToString());
    }

    private static bool IsSurrogatePair(string text, int index) =>
        index + 1 < text.Length && char.IsSurrogatePair(text[index], text[index + 1]);

    private static JsValue StringSearch(JsValue receiver, JsValue[] args, bool includes)
    {
        var text = RequireStringReceiver(receiver, includes ? "includes" : "indexOf");
        var value = At(args, 0);
        if (includes && RegExpBuiltins.IsRegExpInstance(value))
            throw JsException.TypeError("String.prototype.includes does not accept a RegExp");
        var search = AbstractOperations.ToPrimitive(value, preferString: true).ToJsString();
        var position = (int)Math.Clamp(ToInteger(At(args, 1)), 0, text.Length);
        var index = text.IndexOf(search, position, StringComparison.Ordinal);
        return includes ? JsValue.From(index >= 0) : JsValue.From((double)index);
    }

    private static JsValue StringSplit(JsValue receiver, JsValue[] args, JsArray arrayPrototype)
    {
        if (AbstractOperations.IsNullish(receiver)) throw JsException.TypeError("String.prototype.split requires a receiver");
        var text = AbstractOperations.ToPrimitive(receiver, preferString: true).ToJsString();
        var separator = At(args, 0);
        if (RegExpBuiltins.IsRegExpInstance(separator)) throw JsException.TypeError("Splitting with RegExp is not supported");
        var limitValue = At(args, 1);
        var limit = (double)uint.MaxValue;
        if (limitValue.Type != JsType.Undefined)
        {
            var numeric = ToNumber(limitValue);
            limit = double.IsFinite(numeric) ? Math.Truncate(numeric) % 4294967296d : 0;
            if (limit < 0) limit += 4294967296d;
        }
        var result = new JsArray { Prototype = arrayPrototype };
        if (limit == 0) return JsValue.From(result);
        if (separator.Type == JsType.Undefined) result.Add(JsValue.From(text));
        else
        {
            var delimiter = AbstractOperations.ToPrimitive(separator, preferString: true).ToJsString();
            if (text.Length > 1_048_576 || delimiter.Length > 1_048_576)
                throw JsException.RangeError("String split input limit exceeded");
            Interpreter.ChargeNativeWork(text.Length + delimiter.Length + 1L);
            var start = 0;
            while (result.Length < limit && (delimiter.Length > 0 || start < text.Length))
            {
                if (result.Length >= 32_768) throw JsException.RangeError("String split result limit exceeded");
                Interpreter.ChargeNativeWork(1);
                var end = delimiter.Length == 0 ? start + 1 : text.IndexOf(delimiter, start, StringComparison.Ordinal);
                result.Add(JsValue.From(end < 0 ? text[start..] : text[start..end]));
                if (end < 0) break;
                start = end + delimiter.Length;
            }
        }
        return JsValue.From(result);
    }

    private static JsValue At(JsValue[] args, int i) => i < args.Length ? args[i] : JsValue.Undefined;
    private static double ToNumber(JsValue value) => AbstractOperations.ToPrimitive(value).ToNumber();

    /// <summary>ECMAScript WhiteSpace + LineTerminator 码位（含 NBSP、BOM 与 Unicode Zs）。</summary>
    private static readonly char[] JsWhitespace =
    [
        '\u0020', '\u0009', '\u000B', '\u000C', '\u00A0', '\uFEFF', '\u000A', '\u000D', '\u2028', '\u2029', '\u1680', '\u2000',
        '\u2001', '\u2002', '\u2003', '\u2004', '\u2005', '\u2006', '\u2007', '\u2008', '\u2009', '\u200A', '\u202F', '\u205F', '\u3000'
    ];

    private static int RelativeIndex(JsValue value, int length)
    {
        var index = ToInteger(value);
        return index < 0 ? (int)Math.Max(length + index, 0) : (int)Math.Min(index, length);
    }

    private static int DigitValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'z' => c - 'a' + 10,
        >= 'A' and <= 'Z' => c - 'A' + 10,
        _ => -1
    };

    private static double ParseInt(JsValue[] args)
    {
        var text = AbstractOperations.ToPrimitive(At(args, 0), preferString: true).ToJsString().TrimStart(JsWhitespace);
        var radixValue = At(args, 1);
        var radix = radixValue.Type == JsType.Undefined ? 0 : (int)ToInteger(radixValue);
        if (radix != 0 && (radix < 2 || radix > 36)) return double.NaN;
        var sign = 1d;
        var index = 0;
        if (index < text.Length && text[index] is '+' or '-')
        {
            if (text[index] == '-') sign = -1;
            index++;
        }
        var stripPrefix = radix is 0 or 16;
        if (radix == 0) radix = 10;
        if (stripPrefix && index + 1 < text.Length && text[index] == '0' && text[index + 1] is 'x' or 'X')
        {
            radix = 16;
            index += 2;
        }
        var start = index;
        var value = 0d;
        while (index < text.Length)
        {
            var digit = DigitValue(text[index]);
            if (digit < 0 || digit >= radix) break;
            value = value * radix + digit;
            index++;
        }
        return index == start ? double.NaN : sign * value;
    }

    private static double ParseFloat(JsValue[] args)
    {
        var text = AbstractOperations.ToPrimitive(At(args, 0), preferString: true).ToJsString().TrimStart(JsWhitespace);
        var index = 0;
        if (index < text.Length && text[index] is '+' or '-') index++;
        if (text.AsSpan(index).StartsWith("Infinity", StringComparison.Ordinal))
            return text.StartsWith('-') ? double.NegativeInfinity : double.PositiveInfinity;

        var digits = 0;
        while (index < text.Length && char.IsAsciiDigit(text[index])) { index++; digits++; }
        if (index < text.Length && text[index] == '.')
        {
            index++;
            while (index < text.Length && char.IsAsciiDigit(text[index])) { index++; digits++; }
        }
        if (digits == 0) return double.NaN;
        var end = index;
        if (index < text.Length && text[index] is 'e' or 'E')
        {
            var exponent = index + 1;
            if (exponent < text.Length && text[exponent] is '+' or '-') exponent++;
            var exponentDigits = exponent;
            while (exponent < text.Length && char.IsAsciiDigit(text[exponent])) exponent++;
            if (exponent > exponentDigits) end = exponent;
        }
        return double.TryParse(text.AsSpan(0, end), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value : double.NaN;
    }

    private static double MathExtreme(JsValue[] args, bool max)
    {
        var result = max ? double.NegativeInfinity : double.PositiveInfinity;
        foreach (var arg in args)
        {
            var value = ToNumber(arg);
            if (double.IsNaN(value)) return double.NaN;
            if (max ? value > result : value < result) result = value;
        }
        return result;
    }

    private static double Round(double number)
    {
        if (!double.IsFinite(number) || number == 0) return number;
        if (number is >= -0.5 and < 0) return -0d;
        var floor = Math.Floor(number);
        return number - floor >= 0.5 ? floor + 1 : floor;
    }

    private static double ConvertNumber(JsValue[] args)
    {
        if (args.Length == 0) return 0;
        var input = AbstractOperations.ToPrimitive(args[0]);
        return input.Data is Sdcb.Arithmetic.BigInt integer ? (double)integer : input.ToNumber();
    }

    private static double RequireNumber(JsValue receiver) => receiver.Data switch
    {
        double number => number,
        NumberObject wrapper => wrapper.Value,
        _ => throw JsException.TypeError("Number method requires a Number receiver")
    };

    private static JsValue ToFixed(JsValue receiver, JsValue[] args)
    {
        var number = RequireNumber(receiver);
        var fraction = ToNumber(At(args, 0));
        fraction = double.IsNaN(fraction) ? 0 : Math.Truncate(fraction);
        if (fraction is < 0 or > 100) throw JsException.RangeError("toFixed digits must be between 0 and 100");
        if (!double.IsFinite(number) || Math.Abs(number) >= 1e21)
            return JsValue.From(AbstractOperations.NumberToString(number));

        // Use the exact binary value so decimal rounding does not round twice.
        var digits = (int)fraction;
        var bits = BitConverter.DoubleToUInt64Bits(Math.Abs(number));
        var exponent = (int)(bits >> 52);
        var significand = bits & ((1UL << 52) - 1);
        if (exponent != 0) significand |= 1UL << 52;
        var shift = Math.Max(exponent, 1) - 1075;
        var scaled = significand * BigInteger.Pow(10, digits);
        // Positive magnitudes round up on ties; apply the original sign afterward.
        var rounded = shift >= 0 ? scaled << shift : (scaled + (BigInteger.One << (-shift - 1))) >> -shift;
        var text = rounded.ToString(CultureInfo.InvariantCulture);
        if (digits != 0)
        {
            text = text.PadLeft(digits + 1, '0');
            text = text.Insert(text.Length - digits, ".");
        }
        return JsValue.From(number < 0 ? "-" + text : text);
    }

    private static double ReadDate(JsValue[] args)
    {
        if (args.Length == 0) return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (args[0].Data is DateObject date) return date.Value;
        var value = AbstractOperations.ToPrimitive(args[0]);
        if (value.Data is string text)
        {
            // ISO date-only strings denote UTC; date-times without an offset use local time.
            var styles = text.Length == 10 && text[4] == '-' && text[7] == '-'
                ? DateTimeStyles.AssumeUniversal : DateTimeStyles.AssumeLocal;
            return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, styles, out var parsed)
                ? parsed.ToUnixTimeMilliseconds() : double.NaN;
        }
        var timestamp = value.ToNumber();
        return Math.Abs(timestamp) <= 8_640_000_000_000_000d ? Math.Truncate(timestamp) : double.NaN;
    }

    private static double RequireDate(JsValue receiver) => receiver.Data is DateObject date
        ? date.Value : throw JsException.TypeError("Date method requires a Date receiver");

    private static string FormatIsoDate(double timestamp)
    {
        if (double.IsNaN(timestamp)) throw JsException.RangeError("Invalid time value");
        // Project into a Gregorian cycle supported by DateTimeOffset, then restore the year.
        const long cycle = 146_097L * 86_400_000;
        var milliseconds = (long)timestamp;
        var cycles = Math.DivRem(milliseconds, cycle, out var remainder);
        if (remainder < 0) { cycles--; remainder += cycle; }
        var date = DateTimeOffset.FromUnixTimeMilliseconds(remainder);
        var year = date.Year + cycles * 400;
        var yearText = year is >= 0 and <= 9999 ? year.ToString("D4", CultureInfo.InvariantCulture)
            : (year < 0 ? "-" : "+") + Math.Abs(year).ToString("D6", CultureInfo.InvariantCulture);
        return yearText + date.ToString("'-'MM'-'dd'T'HH':'mm':'ss'.'fff'Z'", CultureInfo.InvariantCulture);
    }

    private static string FormatUtcString(double timestamp)
    {
        if (double.IsNaN(timestamp)) return "Invalid Date";
        const long cycle = 146_097L * 86_400_000;
        var cycles = Math.DivRem((long)timestamp, cycle, out var remainder);
        if (remainder < 0) { cycles--; remainder += cycle; }
        var date = DateTimeOffset.FromUnixTimeMilliseconds(remainder);
        var year = date.Year + cycles * 400;
        var yearText = year is >= 0 and <= 9999 ? year.ToString("D4", CultureInfo.InvariantCulture)
            : (year < 0 ? "-" : "+") + Math.Abs(year).ToString("D6", CultureInfo.InvariantCulture);
        return date.ToString("ddd, dd MMM ", CultureInfo.InvariantCulture) + yearText +
            date.ToString(" HH':'mm':'ss 'GMT'", CultureInfo.InvariantCulture);
    }

    private sealed class NumberObject : JsObject
    {
        public override string HostObjectTag => "Number";
        internal NumberObject(double value, JsObject prototype) { Value = value; Prototype = prototype; }
        internal double Value { get; }
    }

    private sealed class DateObject : JsObject
    {
        public override string HostObjectTag => "Date";
        internal DateObject(double value, JsObject prototype) { Value = value; Prototype = prototype; }
        internal double Value { get; }
    }
}
