// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;

namespace ShoneJs.Runtime.Builtins;

internal sealed class NumberFormatObject : JsObject
{
    private readonly CultureInfo _culture;
    private readonly string _style, _currencyDisplay, _signDisplay;
    private readonly string? _currency, _grouping;
    private readonly int _minInteger, _minFraction, _maxFraction;
    private JsFunction? _boundFormat;

    public override string HostObjectTag => "Intl.NumberFormat";

    internal static JsFunction CreateConstructor(JsObject objectPrototype)
    {
        var prototype = new JsObject { Prototype = objectPrototype };
        JsValue Construct(JsValue[] args) => JsValue.From(new NumberFormatObject(args) { Prototype = prototype });
        var constructor = new JsFunction(Construct, 0) { Prototype = objectPrototype, NativeConstruct = Construct };
        constructor.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From("NumberFormat"), configurable: true));
        constructor.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(prototype)));
        prototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(constructor), writable: true, configurable: true));

        static NumberFormatObject Require(JsValue receiver) => receiver.Data as NumberFormatObject
            ?? throw JsException.TypeError("Intl.NumberFormat method requires a NumberFormat receiver");
        var getter = new JsFunction((receiver, _) =>
        {
            var instance = Require(receiver);
            return JsValue.From(instance._boundFormat ??= instance.CreateFormat(objectPrototype));
        }) { Prototype = objectPrototype };
        getter.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From("get format"), configurable: true));
        prototype.DefineOwnProperty("format", PropertyDescriptor.Accessor(get: JsValue.From(getter), configurable: true));
        var resolved = new JsFunction((receiver, _) => Require(receiver).ResolvedOptions(objectPrototype)) { Prototype = objectPrototype };
        resolved.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From("resolvedOptions"), configurable: true));
        prototype.DefineOwnProperty("resolvedOptions", PropertyDescriptor.Data(JsValue.From(resolved), writable: true, configurable: true));
        return constructor;
    }

    private JsFunction CreateFormat(JsObject objectPrototype)
    {
        var format = new JsFunction(args => JsValue.From(Format(args.Length == 0 ? JsValue.Undefined : args[0])), 1)
            { Prototype = objectPrototype };
        format.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(""), configurable: true));
        return format;
    }

    private NumberFormatObject(JsValue[] args)
    {
        _culture = ResolveCulture(args.Length > 0 ? args[0] : JsValue.Undefined);
        if (args.Length > 1 && args[1].Type == JsType.Null) throw JsException.TypeError("Invalid NumberFormat options");
        var options = args.Length > 1 ? args[1].ObjectValue : null;
        JsValue Get(string name) => options?.Get(name) ?? JsValue.Undefined;
        string Choice(string name, string fallback, params string[] choices)
        {
            var value = Get(name);
            if (value.Type == JsType.Undefined) return fallback;
            var text = AbstractOperations.ToPrimitive(value, preferString: true).ToJsString();
            return choices.Contains(text) ? text : throw JsException.RangeError($"Invalid {name}");
        }
        int? Digits(string name, int min, int max)
        {
            var value = Get(name);
            if (value.Type == JsType.Undefined) return null;
            var number = AbstractOperations.ToPrimitive(value).ToNumber();
            if (!(number >= min && number <= max)) throw JsException.RangeError($"Invalid {name}");
            return (int)number;
        }

        _style = Choice("style", "decimal", "decimal", "percent", "currency");
        var currency = Get("currency");
        if (currency.Type != JsType.Undefined)
        {
            var code = AbstractOperations.ToPrimitive(currency, preferString: true).ToJsString();
            if (code.Length != 3 || !code.All(char.IsAsciiLetter)) throw JsException.RangeError("Invalid currency code");
            if (_style == "currency") _currency = code.ToUpperInvariant();
        }
        else if (_style == "currency") throw JsException.TypeError("Currency code is required");
        _currencyDisplay = Choice("currencyDisplay", "symbol", "symbol", "narrowSymbol", "code");
        _minInteger = Digits("minimumIntegerDigits", 1, 21) ?? 1;
        var min = Digits("minimumFractionDigits", 0, 100);
        var max = Digits("maximumFractionDigits", 0, 100);
        var digits = _currency switch
        {
            null or "JPY" or "KRW" or "VND" or "CLP" or "ISK" => 0,
            "BHD" or "JOD" or "KWD" or "OMR" or "TND" => 3,
            _ => 2
        };
        _minFraction = min ?? Math.Min(digits, max ?? digits);
        _maxFraction = max ?? Math.Max(_minFraction, _style == "decimal" ? 3 : digits);
        if (_minFraction > _maxFraction) throw JsException.RangeError("Invalid fraction digit range");
        var grouping = Get("useGrouping");
        _grouping = grouping.Type switch
        {
            JsType.Undefined => "auto",
            JsType.Boolean when grouping.ToBoolean() => "always",
            _ when !grouping.ToBoolean() => null,
            _ => AbstractOperations.ToPrimitive(grouping, preferString: true).ToJsString() switch
            {
                "true" or "false" => "auto",
                var mode and ("always" or "auto" or "min2") => mode,
                _ => throw JsException.RangeError("Invalid useGrouping")
            }
        };
        _signDisplay = Choice("signDisplay", "auto", "auto", "always", "never", "exceptZero", "negative");
    }

    private static CultureInfo ResolveCulture(JsValue locales)
    {
        if (locales.Type == JsType.Null) throw JsException.TypeError("Invalid locales");
        if (locales.Data is JsArray list) locales = list.Get("0");
        var name = locales.Type == JsType.Undefined ? "en-US" : AbstractOperations.ToPrimitive(locales, preferString: true).ToJsString();
        if (name.Length == 0 || name.Contains('_')) throw JsException.RangeError("Invalid locale");
        try { return CultureInfo.GetCultureInfo(name); }
        catch (CultureNotFoundException) { throw JsException.RangeError("Invalid locale"); }
    }

    private JsValue ResolvedOptions(JsObject objectPrototype)
    {
        var result = new JsObject { Prototype = objectPrototype };
        result.Set("locale", JsValue.From(_culture.Name));
        result.Set("style", JsValue.From(_style));
        if (_currency is not null)
        {
            result.Set("currency", JsValue.From(_currency));
            result.Set("currencyDisplay", JsValue.From(_currencyDisplay));
        }
        result.Set("minimumIntegerDigits", JsValue.From((double)_minInteger));
        result.Set("minimumFractionDigits", JsValue.From((double)_minFraction));
        result.Set("maximumFractionDigits", JsValue.From((double)_maxFraction));
        result.Set("useGrouping", _grouping is null ? JsValue.From(false) : JsValue.From(_grouping));
        result.Set("signDisplay", JsValue.From(_signDisplay));
        return JsValue.From(result);
    }

    private string Format(JsValue input)
    {
        var value = AbstractOperations.ToPrimitive(input);
        var info = _culture.NumberFormat;
        var number = value.Type == JsType.BigInt ? 0 : value.ToNumber();
        var raw = value.Type == JsType.BigInt ? value.ToJsString() : AbstractOperations.NumberToString(number);
        Interpreter.ChargeNativeWork(raw.Length);
        var negative = raw.StartsWith('-') || (!double.IsNaN(number) && double.IsNegative(number));
        var zero = false;
        var text = double.IsNaN(number) ? info.NaNSymbol : double.IsInfinity(number) ? "∞"
            : FormatFinite(raw.TrimStart('-'), info, out zero);
        if (_style == "percent") text = info.PercentPositivePattern switch
        {
            0 => text + "\u00a0" + info.PercentSymbol,
            2 => info.PercentSymbol + text,
            3 => info.PercentSymbol + "\u00a0" + text,
            _ => text + info.PercentSymbol
        };
        if (_currency is not null)
        {
            var symbol = _currencyDisplay == "code" ? _currency : _currency switch
            {
                "USD" => "$", "EUR" => "€", "GBP" => "£", "JPY" => _culture.Name == "ja-JP" ? "￥" : "¥",
                "CNY" => _culture.Name == "zh-CN" || _currencyDisplay == "narrowSymbol" ? "¥" : "CN¥",
                "INR" => "₹", "KRW" => "₩", "RUB" => "₽", "BRL" => "R$",
                "CAD" => _culture.Name == "en-CA" || _currencyDisplay == "narrowSymbol" ? "$" : "CA$",
                "AUD" => _culture.Name == "en-AU" || _currencyDisplay == "narrowSymbol" ? "$" : "A$",
                _ => _currency
            };
            text = info.CurrencyPositivePattern switch
            {
                1 or 3 => text + "\u00a0" + symbol,
                2 => symbol + "\u00a0" + text,
                _ => symbol + (symbol == _currency ? "\u00a0" : "") + text
            };
        }
        if (_signDisplay == "never" || (_signDisplay is "exceptZero" or "negative" && zero)) return text;
        if (negative) return info.NegativeSign + text;
        return _signDisplay == "always" || (_signDisplay == "exceptZero" && !double.IsNaN(number)) ? info.PositiveSign + text : text;
    }

    // Round the shortest decimal representation, not the binary approximation (e.g. 1.005).
    private string FormatFinite(string raw, NumberFormatInfo info, out bool zero)
    {
        var exponent = raw.IndexOf('e');
        var point = exponent < 0 ? raw.IndexOf('.') : 1 + int.Parse(raw.AsSpan(exponent + 1), CultureInfo.InvariantCulture);
        if (exponent >= 0) raw = raw[..exponent];
        else if (point < 0) point = raw.Length;
        if (_style == "percent") point += 2;
        var digits = raw.Replace(".", "");
        if (point <= 0)
        {
            digits = new string('0', 1 - point) + digits;
            point = 1;
        }
        digits = digits.PadRight(point, '0');
        var cut = point + _maxFraction;
        if (digits.Length > cut)
        {
            var rounded = digits[..cut].ToCharArray();
            if (digits[cut] >= '5')
            {
                var i = cut - 1;
                while (i >= 0 && rounded[i] == '9') rounded[i--] = '0';
                if (i >= 0) rounded[i]++;
                else { rounded = ['1', .. rounded]; point++; }
            }
            digits = new string(rounded);
        }
        zero = digits.All(c => c == '0');
        var integer = digits[..point].TrimStart('0').PadLeft(_minInteger, '0');
        var fraction = digits[point..].TrimEnd('0').PadRight(_minFraction, '0');
        var sizes = info.NumberGroupSizes;
        if (_grouping != null && integer.Length >= sizes[0] + (_grouping == "min2" ? 2 : 1))
        {
            var groups = new Stack<string>();
            var end = integer.Length;
            for (var i = 0; sizes[i] > 0 && end > sizes[i]; i = Math.Min(i + 1, sizes.Length - 1))
            {
                groups.Push(integer[(end - sizes[i])..end]);
                end -= sizes[i];
            }
            groups.Push(integer[..end]);
            integer = string.Join(info.NumberGroupSeparator, groups);
        }
        return fraction.Length == 0 ? integer : integer + info.NumberDecimalSeparator + fraction;
    }
}
