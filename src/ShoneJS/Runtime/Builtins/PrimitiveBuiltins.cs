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
        InstallConstructor("Number", 1, _numberPrototype, (_, args) => JsValue.From(ConvertNumber(args)),
            args => JsValue.From(new NumberObject(ConvertNumber(args), _numberPrototype)));
        InstallMethod(_numberPrototype, "toFixed", 1, ToFixed);
        InstallMethod(_numberPrototype, "valueOf", 0, (receiver, _) => JsValue.From(RequireNumber(receiver)));
        InstallMethod(_numberPrototype, "toString", 0, (receiver, _) => JsValue.From(AbstractOperations.NumberToString(RequireNumber(receiver))));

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

        var math = new JsObject { Prototype = objectPrototype };
        math.DefineOwnProperty("PI", PropertyDescriptor.Data(JsValue.From(Math.PI)));
        InstallMethod(math, "sin", 1, (_, args) => JsValue.From(Math.Sin(ToNumber(At(args, 0)))));
        InstallMethod(math, "cos", 1, (_, args) => JsValue.From(Math.Cos(ToNumber(At(args, 0)))));
        InstallMethod(math, "tan", 1, (_, args) => JsValue.From(Math.Tan(ToNumber(At(args, 0)))));
        InstallMethod(math, "atan2", 2, (_, args) => JsValue.From(Math.Atan2(ToNumber(At(args, 0)), ToNumber(At(args, 1)))));
        InstallMethod(math, "random", 0, (_, _) => JsValue.From(Random.Shared.NextDouble()));
        InstallMethod(math, "round", 1, (_, args) => JsValue.From(Round(ToNumber(At(args, 0)))));
        InstallMethod(math, "sumPrecise", 1, (_, _) => JsValue.From(0d));
        setGlobal("Math", JsValue.From(math));

        var datePrototype = new JsObject { Prototype = objectPrototype };
        var date = InstallConstructor("Date", 7, datePrototype, (_, _) => JsValue.From(DateTime.Now.ToString(
            "ddd MMM dd yyyy HH:mm:ss 'GMT'zzzz", CultureInfo.InvariantCulture)),
            args => JsValue.From(new DateObject(ReadDate(args), datePrototype)));
        InstallMethod(date, "now", 0, (_, _) => JsValue.From((double)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        InstallMethod(datePrototype, "toISOString", 0, (receiver, _) =>
            JsValue.From(FormatIsoDate(RequireDate(receiver))));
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
