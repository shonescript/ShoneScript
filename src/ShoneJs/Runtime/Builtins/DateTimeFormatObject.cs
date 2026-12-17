// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;

namespace ShoneJs.Runtime.Builtins;

internal sealed class DateTimeFormatObject : JsObject
{
    private readonly CultureInfo _culture;
    private readonly TimeZoneInfo _timeZone;
    private readonly string? _dateStyle, _timeStyle, _weekday, _era, _year, _month, _day, _dayPeriod, _hour, _minute, _second, _timeZoneName;
    private readonly int _fractionalSecondDigits;
    private readonly bool _hour12;
    private readonly string _hourCycle, _calendar, _numberingSystem;
    private JsFunction? _boundFormat;
    private readonly JsObject _arrayPrototype;
    private readonly JsObject _objectPrototype;

    public override string HostObjectTag => "Intl.DateTimeFormat";

    internal static JsFunction CreateConstructor(JsObject objectPrototype, JsObject functionPrototype, JsObject arrayPrototype)
    {
        var prototype = new JsObject { Prototype = objectPrototype };
        JsValue Construct(JsValue[] args) => JsValue.From(new DateTimeFormatObject(args, objectPrototype, arrayPrototype) { Prototype = prototype });
        var constructor = new JsFunction(Construct, 0) { Prototype = objectPrototype, NativeConstruct = Construct };
        constructor.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From("DateTimeFormat"), configurable: true));
        constructor.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(prototype)));
        prototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(constructor), writable: true, configurable: true));

        static DateTimeFormatObject Require(JsValue receiver) => receiver.Data as DateTimeFormatObject
            ?? throw JsException.TypeError("Intl.DateTimeFormat method requires a DateTimeFormat receiver");
        var getter = new JsFunction((receiver, _) =>
        {
            var instance = Require(receiver);
            return JsValue.From(instance._boundFormat ??= instance.CreateFormat(functionPrototype));
        }) { Prototype = objectPrototype };
        getter.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From("get format"), configurable: true));
        prototype.DefineOwnProperty("format", PropertyDescriptor.Accessor(get: JsValue.From(getter), configurable: true));
        AddMethod("resolvedOptions", 0, (_, receiver) => Require(receiver).ResolvedOptions(objectPrototype));
        AddMethod("formatToParts", 1, (args, receiver) => Require(receiver).FormatToParts(Arg(args, 0)));
        AddMethod("formatRange", 2, (args, receiver) => Require(receiver).FormatRange(Arg(args, 0), Arg(args, 1)));
        AddMethod("formatRangeToParts", 2, (args, receiver) => Require(receiver).FormatRangeToParts(Arg(args, 0), Arg(args, 1)));
        var supported = new JsFunction(args => SupportedLocales(Arg(args, 0), arrayPrototype), 1) { Prototype = objectPrototype };
        supported.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From("supportedLocalesOf"), configurable: true));
        constructor.DefineOwnProperty("supportedLocalesOf", PropertyDescriptor.Data(JsValue.From(supported), writable: true, configurable: true));
        return constructor;

        void AddMethod(string name, int arity, Func<JsValue[], JsValue, JsValue> call)
        {
            var method = new JsFunction((receiver, args) => call(args, receiver), arity) { Prototype = objectPrototype };
            method.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), configurable: true));
            prototype.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.From(method), writable: true, configurable: true));
        }
    }

    private DateTimeFormatObject(JsValue[] args, JsObject objectPrototype, JsObject arrayPrototype)
    {
        _objectPrototype = objectPrototype;
        _arrayPrototype = arrayPrototype;
        _culture = ResolveCulture(Arg(args, 0));
        var optionsValue = Arg(args, 1);
        if (optionsValue.Type == JsType.Null) throw JsException.TypeError("Invalid DateTimeFormat options");
        var options = optionsValue.ObjectValue;
        JsValue Get(string key) => options?.Get(key) ?? JsValue.Undefined;
        string? Choice(string key, params string[] values)
        {
            var value = Get(key);
            if (value.Type == JsType.Undefined) return null;
            var text = String(value);
            return values.Contains(text, StringComparer.Ordinal) ? text : throw JsException.RangeError($"Invalid {key}");
        }
        _dateStyle = Choice("dateStyle", "full", "long", "medium", "short");
        _timeStyle = Choice("timeStyle", "full", "long", "medium", "short");
        _weekday = Choice("weekday", "long", "short", "narrow");
        _era = Choice("era", "long", "short", "narrow");
        _year = Choice("year", "numeric", "2-digit");
        _month = Choice("month", "numeric", "2-digit", "long", "short", "narrow");
        _day = Choice("day", "numeric", "2-digit");
        _dayPeriod = Choice("dayPeriod", "narrow", "short", "long");
        _hour = Choice("hour", "numeric", "2-digit");
        _minute = Choice("minute", "numeric", "2-digit");
        _second = Choice("second", "numeric", "2-digit");
        _timeZoneName = Choice("timeZoneName", "short", "long", "shortOffset", "longOffset", "shortGeneric", "longGeneric");
        var fraction = Get("fractionalSecondDigits");
        _fractionalSecondDigits = fraction.Type == JsType.Undefined ? 0 : (int)NumberOption(fraction, 1, 3, "fractionalSecondDigits");
        var tzValue = Get("timeZone");
        var tzId = tzValue.Type == JsType.Undefined ? TimeZoneInfo.Local.Id : String(tzValue);
        try { _timeZone = TimeZoneInfo.FindSystemTimeZoneById(tzId); }
        catch (TimeZoneNotFoundException) { throw JsException.RangeError("Invalid time zone"); }
        catch (InvalidTimeZoneException) { throw JsException.RangeError("Invalid time zone"); }

        var cycle = Choice("hourCycle", "h11", "h12", "h23", "h24");
        var hour12Value = Get("hour12");
        var hasHour12 = hour12Value.Type != JsType.Undefined;
        _hour12 = hasHour12 ? hour12Value.ToBoolean() : cycle is "h11" or "h12" || cycle is null && _culture.DateTimeFormat.ShortTimePattern.Contains('h');
        _hourCycle = cycle ?? (_hour12 ? "h12" : "h23");
        _calendar = OptionString(Get("calendar"), "gregory");
        _numberingSystem = OptionString(Get("numberingSystem"), "latn");

        if (_dateStyle is not null || _timeStyle is not null)
        {
            if (_weekday is not null || _era is not null || _year is not null || _month is not null || _day is not null ||
                _dayPeriod is not null || _hour is not null || _minute is not null || _second is not null || _timeZoneName is not null || _fractionalSecondDigits != 0)
                throw JsException.TypeError("dateStyle and timeStyle cannot be combined with component options");
        }
        else if (_year is null && _month is null && _day is null && _weekday is null && _era is null &&
                 _hour is null && _minute is null && _second is null && _fractionalSecondDigits == 0)
            _year = _month = _day = "numeric";
    }

    private JsFunction CreateFormat(JsObject functionPrototype)
    {
        var function = new JsFunction(args => JsValue.From(Format(Arg(args, 0))), 1) { Prototype = functionPrototype };
        function.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(""), configurable: true));
        return function;
    }

    private JsValue ResolvedOptions(JsObject objectPrototype)
    {
        var result = new JsObject { Prototype = objectPrototype };
        result.Set("locale", JsValue.From(_culture.Name));
        result.Set("calendar", JsValue.From(_calendar));
        result.Set("numberingSystem", JsValue.From(_numberingSystem));
        result.Set("timeZone", JsValue.From(_timeZone.Id));
        if (_dateStyle is not null) result.Set("dateStyle", JsValue.From(_dateStyle));
        if (_timeStyle is not null) result.Set("timeStyle", JsValue.From(_timeStyle));
        if (_weekday is not null) result.Set("weekday", JsValue.From(_weekday));
        if (_era is not null) result.Set("era", JsValue.From(_era));
        if (_year is not null) result.Set("year", JsValue.From(_year));
        if (_month is not null) result.Set("month", JsValue.From(_month));
        if (_day is not null) result.Set("day", JsValue.From(_day));
        if (_hour is not null) { result.Set("hour", JsValue.From(_hour)); result.Set("hourCycle", JsValue.From(_hourCycle)); result.Set("hour12", JsValue.From(_hour12)); }
        if (_minute is not null) result.Set("minute", JsValue.From(_minute));
        if (_second is not null) result.Set("second", JsValue.From(_second));
        if (_fractionalSecondDigits != 0) result.Set("fractionalSecondDigits", JsValue.From((double)_fractionalSecondDigits));
        if (_timeZoneName is not null) result.Set("timeZoneName", JsValue.From(_timeZoneName));
        return JsValue.From(result);
    }

    private DateTimeOffset ReadInstant(JsValue value)
    {
        if (value.Type == JsType.Undefined) return TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, _timeZone);
        var timestamp = value.Data is PrimitiveBuiltins.DateObject date ? date.Value : AbstractOperations.ToPrimitive(value).ToNumber();
        if (!double.IsFinite(timestamp) || timestamp < -8.64e15 || timestamp > 8.64e15) throw JsException.RangeError("Invalid time value");
        DateTimeOffset instant;
        try { instant = DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Truncate(timestamp)); }
        catch (ArgumentOutOfRangeException) { throw JsException.RangeError("Invalid time value"); }
        return TimeZoneInfo.ConvertTime(instant, _timeZone);
    }

    private string Format(JsValue value) => string.Concat(Parts(value).Select(part => part.Value));

    private JsValue FormatToParts(JsValue value)
    {
        var result = new JsArray { Prototype = _arrayPrototype };
        foreach (var part in Parts(value)) result.Add(JsValue.From(Part(part.Type, part.Value)));
        return JsValue.From(result);
    }

    private IEnumerable<(string Type, string Value)> Parts(JsValue value)
    {
        var pieces = PartValues(ReadInstant(value));
        for (var i = 0; i < pieces.Count; i++)
        {
            if (i > 0) yield return ("literal", DateSeparator(pieces[i - 1].Type, pieces[i].Type));
            yield return pieces[i];
        }
    }

    private List<(string Type, string Value)> PartValues(DateTimeOffset value)
    {
        var pieces = new List<(string Type, string Value)>();
        if (_dateStyle == "full" || _weekday is not null) Add("weekday", _weekday, value.ToString(_weekday is "narrow" or "short" ? "ddd" : "dddd", _culture));
        if (_era is not null) Add("era", _era, value.ToString("gg", _culture));
        var dateFields = new Dictionary<string, (string Option, string Pattern)>(StringComparer.Ordinal)
        {
            ["year"] = (_year ?? "numeric", _year == "2-digit" ? "yy" : "yyyy"),
            ["month"] = (_month ?? "numeric", _month switch { "2-digit" => "MM", "long" => "MMMM", "short" or "narrow" => "MMM", _ => "%M" }),
            ["day"] = (_day ?? "numeric", _day == "2-digit" ? "dd" : "%d")
        };
        var requestedDate = new[] { ("year", _year is not null || _dateStyle is not null), ("month", _month is not null || _dateStyle is not null), ("day", _day is not null || _dateStyle is not null) }
            .Where(field => field.Item2).Select(field => field.Item1).ToArray();
        var dateOrder = DateOrder(requestedDate);
        foreach (var field in dateOrder)
        {
            var (option, pattern) = dateFields[field];
            Add(field, option, value.ToString(pattern, _culture));
        }
        if (_hour is not null || _timeStyle is not null)
        {
            var hour = _hour12 ? value.Hour % 12 : value.Hour;
            if (_hourCycle == "h24" && hour == 0) hour = 24;
            if (_hour12 && hour == 0) hour = 12;
            Add("hour", _hour ?? "numeric", _hour == "2-digit" ? hour.ToString("00", _culture) : hour.ToString(_culture));
        }
        if (_minute is not null || _timeStyle is not null) Add("minute", _minute, value.ToString(_minute == "numeric" && _hour is null ? "%m" : "mm", _culture));
        if (_second is not null || _timeStyle is not null and not "short") Add("second", _second, value.ToString(_second == "numeric" && _minute is null ? "%s" : "ss", _culture));
        if (_fractionalSecondDigits > 0) Add("fractionalSecond", _fractionalSecondDigits.ToString(CultureInfo.InvariantCulture), (value.Millisecond / (int)Math.Pow(10, 3 - _fractionalSecondDigits)).ToString(new string('0', _fractionalSecondDigits), CultureInfo.InvariantCulture));
        if (_dayPeriod is not null || _hour12 && (_hour is not null || _timeStyle is not null))
            Add("dayPeriod", _dayPeriod, value.Hour < 12 ? _culture.DateTimeFormat.AMDesignator : _culture.DateTimeFormat.PMDesignator);
        if (_timeZoneName is not null) Add("timeZoneName", _timeZoneName, _timeZone.IsDaylightSavingTime(value) ? _timeZone.DaylightName : _timeZone.StandardName);
        if (pieces.Count == 0) pieces.Add(("year", ""));
        return pieces;
        void Add(string type, string? _, string text) => pieces.Add((type, text));
    }

    private JsValue FormatRange(JsValue start, JsValue end)
    {
        var first = Format(start);
        var last = Format(end);
        if (first == last) return JsValue.From(first);
        return JsValue.From(first + " – " + last);
    }

    private JsValue FormatRangeToParts(JsValue start, JsValue end)
    {
        var result = new JsArray { Prototype = _arrayPrototype };
        var first = Parts(start).ToArray();
        var last = Parts(end).ToArray();
        var equal = first.SequenceEqual(last);
        foreach (var part in first) result.Add(JsValue.From(Part(part.Type, part.Value, equal ? "shared" : "startRange")));
        if (equal) return JsValue.From(result);
        result.Add(JsValue.From(Part("literal", " – ", "shared")));
        foreach (var part in last) result.Add(JsValue.From(Part(part.Type, part.Value, "endRange")));
        return JsValue.From(result);
    }

    private JsObject Part(string type, string value, string? source = null)
    {
        var part = new JsObject { Prototype = _objectPrototype };
        part.Set("type", JsValue.From(type));
        part.Set("value", JsValue.From(value));
        if (source is not null) part.Set("source", JsValue.From(source));
        return part;
    }

    private string[] DateOrder(string[] requested)
    {
        var pattern = _culture.DateTimeFormat.ShortDatePattern;
        var order = new List<string>(3);
        foreach (var ch in pattern)
        {
            var field = ch is 'y' ? "year" : ch is 'M' or 'L' ? "month" : ch == 'd' ? "day" : null;
            if (field is not null && requested.Contains(field, StringComparer.Ordinal) && !order.Contains(field)) order.Add(field);
        }
        foreach (var field in requested) if (!order.Contains(field)) order.Add(field);
        return order.ToArray();
    }

    private string DateSeparator(string previous, string next) => next switch
    {
        "minute" or "second" => ":",
        "fractionalSecond" => ".",
        "timeZoneName" or "dayPeriod" => " ",
        "hour" => ", ",
        _ => previous == "weekday" ? ", " : _culture.DateTimeFormat.DateSeparator
    };

    private static JsValue SupportedLocales(JsValue locales, JsObject arrayPrototype)
    {
        var names = LocaleNames(locales);
        var result = new JsArray { Prototype = arrayPrototype };
        foreach (var name in names)
        {
            try { result.Add(JsValue.From(CultureInfo.GetCultureInfo(name).Name)); }
            catch (CultureNotFoundException) { }
        }
        return JsValue.From(result);
    }

    private static IEnumerable<string> LocaleNames(JsValue locales)
    {
        if (locales.Type == JsType.Undefined) return [];
        if (locales.Type == JsType.Null) throw JsException.TypeError("Invalid locales");
        if (locales.Data is JsArray array)
        {
            var names = new List<string>();
            var length = array.ArrayLength;
            Interpreter.ChargeNativeWork(length);
            if (length > 10_000) throw JsException.RangeError("Too many locale names");
            for (var i = 0; i < length; i++) names.Add(String(array.Get(i.ToString(CultureInfo.InvariantCulture))));
            return names;
        }
        return [String(locales)];
    }

    private static CultureInfo ResolveCulture(JsValue locales)
    {
        var name = LocaleNames(locales).FirstOrDefault() ?? "en-US";
        if (name.Length == 0 || name.Contains('_')) throw JsException.RangeError("Invalid locale");
        try { return CultureInfo.GetCultureInfo(name); }
        catch (CultureNotFoundException) { throw JsException.RangeError("Invalid locale"); }
    }

    private static string OptionString(JsValue value, string fallback) => value.Type == JsType.Undefined ? fallback : String(value);
    private static double NumberOption(JsValue value, int min, int max, string name)
    {
        var number = AbstractOperations.ToPrimitive(value).ToNumber();
        if (!double.IsFinite(number) || number < min || number > max || Math.Truncate(number) != number) throw JsException.RangeError($"Invalid {name}");
        return number;
    }
    private static string String(JsValue value) => AbstractOperations.ToPrimitive(value, preferString: true).ToJsString();
    private static JsValue Arg(JsValue[] args, int index) => index < args.Length ? args[index] : JsValue.Undefined;
}
