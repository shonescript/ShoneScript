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
    private readonly JsObject _booleanPrototype;
    internal JsObject BigIntPrototype { get; } = new();

    private sealed class BoxedPrimitive(JsValue value) : JsObject
    {
        internal JsValue Value { get; } = value;
        public override string HostObjectTag => Value.Type.ToString();
    }

    private static JsValue Unbox(JsValue receiver, JsType type)
    {
        var value = receiver.Data is BoxedPrimitive box ? box.Value : receiver;
        return value.Type == type ? value : throw JsException.TypeError($"Expected {type} receiver");
    }

    internal PrimitiveBuiltins(Action<string, JsValue> setGlobal, JsObject objectPrototype, JsArray arrayPrototype, RegExpBuiltins regex,
        JsObject symbolPrototype)
    {
        BigIntPrototype.Prototype = objectPrototype;
        BigIntPrototype.DefineOwnProperty(JsSymbol.ToStringTag, PropertyDescriptor.Data(JsValue.From("BigInt"), configurable: true));
        InstallMethod(BigIntPrototype, "valueOf", 0, (receiver, _) => Unbox(receiver, JsType.BigInt));
        InstallMethod(BigIntPrototype, "toString", 1, (receiver, args) =>
        {
            var integer = (Sdcb.Arithmetic.BigInt)Unbox(receiver, JsType.BigInt).Data!;
            var radix = At(args, 0).Type == JsType.Undefined ? 10 : (int)ToInteger(args[0]);
            if (radix is < 2 or > 36) throw JsException.RangeError("Radix must be between 2 and 36");
            Interpreter.ChargeNativeWork(integer.GetBitLength());
            return JsValue.From(integer.ToString(radix));
        });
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
        InstallMethod(_numberPrototype, "toString", 1, (receiver, args) => NumberToString(RequireNumber(receiver), At(args, 0)));
        InstallMethod(numberConstructor, "isNaN", 1, (_, args) => JsValue.From(At(args, 0).Type == JsType.Number && double.IsNaN(At(args, 0).ToNumber())));
        InstallMethod(numberConstructor, "isFinite", 1, (_, args) => JsValue.From(At(args, 0).Type == JsType.Number && double.IsFinite(At(args, 0).ToNumber())));
        InstallMethod(numberConstructor, "isSafeInteger", 1, (_, args) => JsValue.From(
            At(args, 0).Data is double value && double.IsInteger(value) && Math.Abs(value) <= 9_007_199_254_740_991d));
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

        _booleanPrototype = new BoxedPrimitive(JsValue.From(false)) { Prototype = objectPrototype };
        InstallConstructor("Boolean", 1, _booleanPrototype, (_, args) => JsValue.From(At(args, 0).ToBoolean()),
            args => JsValue.From(new BoxedPrimitive(JsValue.From(At(args, 0).ToBoolean())) { Prototype = _booleanPrototype }));
        InstallMethod(_booleanPrototype, "valueOf", 0, (receiver, _) => Unbox(receiver, JsType.Boolean));
        InstallMethod(_booleanPrototype, "toString", 0, (receiver, _) => JsValue.From(Unbox(receiver, JsType.Boolean).ToJsString()));

        _stringPrototype = new BoxedPrimitive(JsValue.From("")) { Prototype = objectPrototype };
        _stringPrototype.DefineOwnProperty("length", PropertyDescriptor.Data(JsValue.From(0d)));
        InstallMethod(_stringPrototype, "valueOf", 0, (receiver, _) => Unbox(receiver, JsType.String));
        InstallMethod(_stringPrototype, "toString", 0, (receiver, _) => Unbox(receiver, JsType.String));
        var stringConstructor = InstallConstructor("String", 1, _stringPrototype, (_, args) =>
        {
            if (args.Length == 0) return JsValue.From("");
            var input = args[0];
            return JsValue.From(input.Type == JsType.Symbol ? input.ToString()
                : AbstractOperations.ToPrimitive(input, preferString: true).ToJsString());
        }, args => JsValue.From(ToObject(JsValue.From(args.Length == 0 ? "" :
            AbstractOperations.ToPrimitive(args[0], preferString: true).ToJsString()), objectPrototype)));
        InstallMethod(stringConstructor, "fromCharCode", 1, (_, args) =>
        {
            var chars = new char[args.Length];
            Interpreter.ChargeNativeWork(args.Length);
            for (var i = 0; i < args.Length; i++) chars[i] = (char)(int)(ToInteger(args[i]) % 65536);
            return JsValue.From(new string(chars));
        });
        InstallMethod(stringConstructor, "fromCodePoint", 1, (_, args) =>
        {
            var builder = new StringBuilder();
            foreach (var arg in args)
            {
                var number = ToNumber(arg);
                if (!double.IsFinite(number) || number != Math.Truncate(number) || number is < 0 or > 0x10FFFF)
                    throw JsException.RangeError("Invalid code point");
                if (number <= char.MaxValue) builder.Append((char)number);
                else builder.Append(char.ConvertFromUtf32((int)number));
            }
            return JsValue.From(builder.ToString());
        });
        InstallMethod(stringConstructor, "raw", 1, (_, args) =>
        {
            var template = At(args, 0);
            var raw = template.Data is JsObject obj ? obj.Get("raw", template).Data as JsObject : null;
            if (raw is null) throw JsException.TypeError("String.raw requires a template object");
            var length = Math.Clamp((int)ToInteger(raw.Get("length", JsValue.From(raw))), 0, 1_048_576);
            var builder = new StringBuilder();
            for (var i = 0; i < length; i++)
            {
                builder.Append(AbstractOperations.ToPrimitive(raw.Get(i.ToString(CultureInfo.InvariantCulture), JsValue.From(raw)), true).ToJsString());
                if (i + 1 < length && i + 1 < args.Length) builder.Append(AbstractOperations.ToPrimitive(args[i + 1], true).ToJsString());
            }
            return JsValue.From(builder.ToString());
        });
        InstallMethod(_stringPrototype, "at", 1, StringAt);
        InstallMethod(_stringPrototype, "substr", 2, (receiver, args) =>
        {
            var text = RequireStringReceiver(receiver, "substr");
            var start = ToInteger(At(args, 0));
            var index = start < 0 ? (int)Math.Max(text.Length + start, 0) : (int)Math.Min(start, text.Length);
            var count = At(args, 1).Type == JsType.Undefined ? text.Length - index : (int)Math.Clamp(ToInteger(At(args, 1)), 0, text.Length - index);
            return JsValue.From(text.Substring(index, count));
        });
        InstallMethod(_stringPrototype, "toLocaleLowerCase", 0, (receiver, _) => JsValue.From(RequireStringReceiver(receiver, "toLocaleLowerCase").ToLowerInvariant()));
        InstallMethod(_stringPrototype, "localeCompare", 1, (receiver, args) => JsValue.From((double)Math.Sign(string.Compare(
            RequireStringReceiver(receiver, "localeCompare"), AbstractOperations.ToPrimitive(At(args, 0), true).ToJsString(), StringComparison.CurrentCulture))));
        InstallMethod(_stringPrototype, "codePointAt", 1, (receiver, args) =>
        {
            var text = RequireStringReceiver(receiver, "codePointAt");
            var index = ToInteger(At(args, 0));
            if (index < 0 || index >= text.Length) return JsValue.Undefined;
            var position = (int)index;
            return JsValue.From(char.IsSurrogatePair(text, position) ? (double)char.ConvertToUtf32(text, position) : text[position]);
        });
        InstallMethod(_stringPrototype, "indexOf", 1, (receiver, args) => StringSearch(receiver, args, includes: false));
        InstallMethod(_stringPrototype, "includes", 1, (receiver, args) => StringSearch(receiver, args, includes: true));
        InstallMethod(_stringPrototype, "search", 1, regex.StringSearch);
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
        InstallMethod(_stringPrototype, "split", 2, (receiver, args) =>
            RegExpBuiltins.IsRegExpInstance(At(args, 0)) ? regex.StringSplit(receiver, args, arrayPrototype) : StringSplit(receiver, args, arrayPrototype));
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
        InstallMethod(math, "imul", 2, (_, args) => JsValue.From((double)unchecked(
            Interpreter.ToInt32(ToNumber(At(args, 0))) * Interpreter.ToInt32(ToNumber(At(args, 1))))));
        InstallMethod(math, "clz32", 1, (_, args) => JsValue.From((double)BitOperations.LeadingZeroCount(
            unchecked((uint)Interpreter.ToInt32(ToNumber(At(args, 0)))))));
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
        InstallMethod(date, "parse", 1, (_, args) => JsValue.From(ParseDate(At(args, 0))));
        InstallMethod(date, "UTC", 7, (_, args) => JsValue.From(BuildDate(args, utc: true)));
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
            if (double.IsNaN(timestamp)) return JsValue.From(double.NaN);
            try { return JsValue.From(-TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.FromUnixTimeMilliseconds((long)timestamp).UtcDateTime).TotalMinutes); }
            catch (ArgumentOutOfRangeException) { return JsValue.From(0d); }
        });
        InstallMethod(datePrototype, "valueOf", 0, (receiver, _) => JsValue.From(RequireDate(receiver)));
        InstallMethod(datePrototype, "toTemporalInstant", 0, (_, _) => throw JsException.TypeError("Temporal is not available"));
        InstallMethod(datePrototype, "toString", 0, (receiver, _) => JsValue.From(DateTimeString(RequireDate(receiver))));
        InstallMethod(datePrototype, "toDateString", 0, (receiver, _) => JsValue.From(DateString(RequireDate(receiver))));
        InstallMethod(datePrototype, "toLocaleDateString", 0, (receiver, _) =>
        {
            var timestamp = RequireDate(receiver);
            return JsValue.From(double.IsNaN(timestamp) ? "Invalid Date" : LocalDateParts(timestamp).ToString("M/d/yyyy", CultureInfo.InvariantCulture));
        });
        InstallMethod(datePrototype, "toLocaleString", 0, (receiver, _) => JsValue.From(DateLocaleString(RequireDate(receiver))));
        InstallMethod(datePrototype, "toLocaleTimeString", 0, (receiver, _) => JsValue.From(DateLocaleTimeString(RequireDate(receiver))));
        InstallMethod(datePrototype, "toTimeString", 0, (receiver, _) => JsValue.From(DateTimeString(RequireDate(receiver), timeOnly: true)));
        InstallMethod(datePrototype, "toJSON", 1, (receiver, _) => double.IsNaN(RequireDate(receiver)) ? JsValue.Null : JsValue.From(FormatIsoDate(RequireDate(receiver))));
        foreach (var (name, component) in new[]
        {
            ("getFullYear", 0), ("getUTCFullYear", 0), ("getMonth", 1), ("getUTCMonth", 1),
            ("getDate", 2), ("getUTCDate", 2), ("getDay", 3), ("getUTCDay", 3),
            ("getHours", 4), ("getUTCHours", 4), ("getMinutes", 5), ("getUTCMinutes", 5),
            ("getSeconds", 6), ("getUTCSeconds", 6), ("getMilliseconds", 7), ("getUTCMilliseconds", 7)
        }) InstallMethod(datePrototype, name, 0, (receiver, _) => DateComponent(RequireDate(receiver), component, name.StartsWith("getUTC", StringComparison.Ordinal)));
        InstallMethod(datePrototype, "setTime", 1, (receiver, args) =>
        {
            if (receiver.Data is not DateObject target) throw JsException.TypeError("Expected a Date receiver");
            var number = ToNumber(At(args, 0));
            target.Value = Math.Abs(number) <= 8_640_000_000_000_000d ? Math.Truncate(number) : double.NaN;
            return JsValue.From(target.Value);
        });
        foreach (var (part, index, arity) in new[] { ("FullYear", 0, 3), ("Month", 1, 2), ("Date", 2, 1),
            ("Hours", 3, 4), ("Minutes", 4, 3), ("Seconds", 5, 2), ("Milliseconds", 6, 1) })
        {
            InstallMethod(datePrototype, "set" + part, arity, (receiver, args) => SetDate(receiver, args, index, arity, utc: false));
            InstallMethod(datePrototype, "setUTC" + part, arity, (receiver, args) => SetDate(receiver, args, index, arity, utc: true));
        }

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
        var prototype = value.Type switch
        {
            JsType.String => _stringPrototype,
            JsType.Boolean => _booleanPrototype,
            JsType.BigInt => BigIntPrototype,
            _ => objectPrototype
        };
        var boxed = new BoxedPrimitive(value) { Prototype = prototype };
        if (value.Data is string text)
        {
            Interpreter.ChargeNativeWork(text.Length);
            boxed.DefineOwnProperty("length", PropertyDescriptor.Data(JsValue.From((double)text.Length), writable: false));
            for (var i = 0; i < text.Length; i++)
                boxed.DefineOwnProperty(i.ToString(CultureInfo.InvariantCulture),
                    PropertyDescriptor.Data(JsValue.From(text[i].ToString()), writable: false, enumerable: true));
        }
        return boxed;
    }

    internal JsValue GetProperty(JsValue receiver, string key) => GetProperty(receiver, new JsPropertyKey(key));

    internal JsValue GetProperty(JsValue receiver, JsPropertyKey key)
    {
        if (receiver.Type == JsType.Boolean) return _booleanPrototype.Get(key, receiver);
        if (receiver.Type == JsType.BigInt) return BigIntPrototype.Get(key, receiver);
        if (key.IsSymbol)
        {
            if (receiver.Type == JsType.Number) return _numberPrototype.Get(key, receiver);
            if (receiver.Type == JsType.Symbol) return _symbolPrototype.Get(key, receiver);
            return receiver.Data is string ? _stringPrototype.Get(key, receiver) : JsValue.Undefined;
        }
        var name = key.String!;
        if (receiver.Type == JsType.Number) return _numberPrototype.Get(name, receiver);
        if (receiver.Type == JsType.Symbol) return _symbolPrototype.Get(name, receiver);
        if (receiver.Data is not string text) return JsValue.Undefined;
        if (name == "length") return JsValue.From((double)text.Length);
        if (uint.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < text.Length
            && name == index.ToString(CultureInfo.InvariantCulture))
            return JsValue.From(text[(int)index].ToString());
        return _stringPrototype.Get(name, receiver);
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
                throw JsException.BudgetRangeError("String split input limit exceeded");
            Interpreter.ChargeNativeWork(text.Length + delimiter.Length + 1L);
            var start = 0;
            while (result.Length < limit && (delimiter.Length > 0 || start < text.Length))
            {
                if (result.Length >= Interpreter.ActiveMaximumStringSplitResults)
                    throw JsException.BudgetRangeError("String split result limit exceeded");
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

    private static JsValue NumberToString(double value, JsValue radixValue)
    {
        var radix = radixValue.Type == JsType.Undefined ? 10 : (int)ToInteger(radixValue);
        if (radix is < 2 or > 36) throw JsException.RangeError("Radix must be between 2 and 36");
        if (radix == 10 || !double.IsFinite(value) || value == 0)
            return JsValue.From(AbstractOperations.NumberToString(value));

        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        var magnitude = Math.Abs(value);
        var integer = new BigInteger(magnitude);
        // The largest finite double has at most 1024 binary integer digits.
        Span<char> buffer = stackalloc char[1025];
        var start = buffer.Length;
        do
        {
            integer = BigInteger.DivRem(integer, radix, out var remainder);
            buffer[--start] = digits[(int)remainder];
        } while (!integer.IsZero);
        if (value < 0) buffer[--start] = '-';
        var fraction = magnitude - Math.Truncate(magnitude);
        if (fraction == 0) return JsValue.From(new string(buffer[start..]));
        var result = new StringBuilder().Append(buffer[start..]).Append('.');
        var tolerance = Math.Max(double.Epsilon, (Math.BitIncrement(magnitude) - magnitude) / 2);
        do
        {
            fraction *= radix;
            var digit = (int)fraction;
            result.Append(digits[digit]);
            fraction -= digit;
            tolerance *= radix;
        } while (fraction > tolerance);
        return JsValue.From(result.ToString());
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
        if (args.Length > 1) return BuildDate(args, utc: false);
        if (args[0].Data is DateObject date) return date.Value;
        var value = AbstractOperations.ToPrimitive(args[0]);
        if (value.Data is string) return ParseDate(value);
        var timestamp = value.ToNumber();
        return Math.Abs(timestamp) <= 8_640_000_000_000_000d ? Math.Truncate(timestamp) : double.NaN;
    }

    private static double RequireDate(JsValue receiver) => receiver.Data is DateObject date
        ? date.Value : throw JsException.TypeError("Date method requires a Date receiver");

    private static DateTimeOffset DateParts(double timestamp)
    {
        if (double.IsNaN(timestamp)) throw JsException.RangeError("Invalid time value");
        var milliseconds = (long)timestamp;
        if (milliseconds >= DateTimeOffset.MinValue.ToUnixTimeMilliseconds() && milliseconds <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
        const long cycle = 146_097L * 86_400_000;
        var remainder = milliseconds % cycle;
        if (remainder < 0) remainder += cycle;
        return DateTimeOffset.FromUnixTimeMilliseconds(remainder);
    }

    private static double DateYear(double timestamp, DateTimeOffset parts)
    {
        if (timestamp >= DateTimeOffset.MinValue.ToUnixTimeMilliseconds() && timestamp <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            return parts.Year;
        return parts.Year + Math.Floor(timestamp / (146_097d * 86_400_000d)) * 400;
    }

    private static JsValue DateComponent(double timestamp, int part, bool utc)
    {
        if (double.IsNaN(timestamp)) return JsValue.From(double.NaN);
        var d = utc ? DateParts(timestamp) : LocalDateParts(timestamp);
        var value = part switch { 0 => DateYear(timestamp, d), 1 => d.Month - 1, 2 => d.Day, 3 => (int)d.DayOfWeek,
            4 => d.Hour, 5 => d.Minute, 6 => d.Second, _ => d.Millisecond };
        return JsValue.From(value);
    }

    private static string DateString(double timestamp)
    {
        if (double.IsNaN(timestamp)) return "Invalid Date";
        var d = LocalDateParts(timestamp);
        return d.ToString("ddd MMM dd yyyy", CultureInfo.InvariantCulture);
    }

    private static string DateTimeString(double timestamp, bool timeOnly = false)
    {
        if (double.IsNaN(timestamp)) return "Invalid Date";
        var d = LocalDateParts(timestamp);
        var zone = TimeZoneInfo.Local;
        var zoneName = zone.IsDaylightSavingTime(d) ? zone.DaylightName : zone.StandardName;
        var offset = zone.GetUtcOffset(d);
        return d.ToString(timeOnly ? "HH:mm:ss" : "ddd MMM dd yyyy HH:mm:ss", CultureInfo.InvariantCulture) +
            (offset < TimeSpan.Zero ? " GMT-" : " GMT+") + offset.ToString("hhmm", CultureInfo.InvariantCulture) + " (" + zoneName + ")";
    }

    private static string DateLocaleString(double timestamp)
    {
        if (double.IsNaN(timestamp)) return "Invalid Date";
        return LocalDateParts(timestamp).ToString("M/d/yyyy, h:mm:ss tt", CultureInfo.InvariantCulture);
    }

    private static string DateLocaleTimeString(double timestamp)
    {
        if (double.IsNaN(timestamp)) return "Invalid Date";
        return LocalDateParts(timestamp).ToString("h:mm:ss tt", CultureInfo.InvariantCulture);
    }

    private static JsValue SetDate(JsValue receiver, JsValue[] args, int index, int arity, bool utc)
    {
        if (receiver.Data is not DateObject date) throw JsException.TypeError("Date method requires a Date receiver");
        if (args.Length == 0 || double.IsNaN(date.Value) && index != 0) return JsValue.From(date.Value = double.NaN);
        var current = double.IsNaN(date.Value) ? DateTime.UnixEpoch : utc ? DateParts(date.Value).UtcDateTime : LocalDateParts(date.Value);
        var vals = new[] { current.Year, current.Month - 1, current.Day, current.Hour, current.Minute, current.Second, current.Millisecond };
        for (var i = 0; i < Math.Min(args.Length, arity); i++)
        {
            var number = ToNumber(args[i]);
            if (!double.IsFinite(number) || Math.Truncate(number) < int.MinValue || Math.Truncate(number) > int.MaxValue)
            {
                date.Value = double.NaN;
                return JsValue.From(double.NaN);
            }
            vals[index + i] = (int)Math.Truncate(number);
        }
        try
        {
            var baseDate = new DateTime(vals[0], 1, 1, 0, 0, 0, DateTimeKind.Unspecified).AddMonths(vals[1]).AddDays(vals[2] - 1).AddHours(vals[3]).AddMinutes(vals[4]).AddSeconds(vals[5]).AddMilliseconds(vals[6]);
            var asUtc = utc ? DateTime.SpecifyKind(baseDate, DateTimeKind.Utc) : TimeZoneInfo.ConvertTimeToUtc(baseDate, TimeZoneInfo.Local);
            date.Value = new DateTimeOffset(asUtc).ToUnixTimeMilliseconds();
        }
        catch (ArgumentException) { date.Value = double.NaN; }
        return JsValue.From(date.Value);
    }

    private static DateTime LocalDateParts(double timestamp)
    {
        var utc = DateParts(timestamp).UtcDateTime;
        return TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.Local);
    }

    private static double ParseDate(JsValue value)
    {
        var text = AbstractOperations.ToPrimitive(value, preferString: true).ToJsString();
        var dateOnly = text.Length == 10 && text[4] == '-' && text[7] == '-';
        var styles = dateOnly ? DateTimeStyles.AssumeUniversal : DateTimeStyles.AssumeLocal;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, styles, out var parsed)
            ? parsed.ToUnixTimeMilliseconds() : double.NaN;
    }

    private static double BuildDate(JsValue[] args, bool utc)
    {
        if (args.Length == 0) return double.NaN;
        var values = new int[7];
        for (var i = 0; i < Math.Min(args.Length, 7); i++)
        {
            var number = ToNumber(args[i]);
            if (!double.IsFinite(number)) return double.NaN;
            var truncated = Math.Truncate(number);
            if (truncated < int.MinValue || truncated > int.MaxValue) return double.NaN;
            values[i] = (int)truncated;
        }
        if (args.Length < 2) values[1] = 0;
        if (args.Length < 3) values[2] = 1;
        if (values[0] is >= 0 and <= 99) values[0] += 1900;
        try
        {
            var date = new DateTime(values[0], 1, 1, 0, 0, 0, DateTimeKind.Unspecified)
                .AddMonths(values[1]).AddDays(values[2] - 1).AddHours(values[3]).AddMinutes(values[4]).AddSeconds(values[5]).AddMilliseconds(values[6]);
            var asUtc = utc ? DateTime.SpecifyKind(date, DateTimeKind.Utc) : TimeZoneInfo.ConvertTimeToUtc(date, TimeZoneInfo.Local);
            var milliseconds = new DateTimeOffset(asUtc).ToUnixTimeMilliseconds();
            return Math.Abs((double)milliseconds) <= 8_640_000_000_000_000d ? milliseconds : double.NaN;
        }
        catch (ArgumentOutOfRangeException) { return double.NaN; }
        catch (ArgumentException) { return double.NaN; }
    }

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

    internal sealed class DateObject : JsObject
    {
        public override string HostObjectTag => "Date";
        internal DateObject(double value, JsObject prototype) { Value = value; Prototype = prototype; }
        internal double Value { get; set; }
    }
}
