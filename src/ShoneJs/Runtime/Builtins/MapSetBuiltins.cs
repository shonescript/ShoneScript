using System.Globalization;

namespace ShoneJs.Runtime.Builtins;

/// <summary>Map and Set collections with the core ECMAScript key semantics.</summary>
public static class MapSetBuiltins
{
    public static void Install(Action<string, JsValue> setGlobal, JsObject objectPrototype)
    {
        InstallMap(setGlobal, objectPrototype);
        InstallSet(setGlobal, objectPrototype);
    }

    private static void InstallMap(Action<string, JsValue> setGlobal, JsObject objectPrototype)
    {
        var prototype = new JsObject { Prototype = objectPrototype };
        var constructor = CreateConstructor("Map", prototype, args =>
        {
            var map = new MapObject { Prototype = prototype };
            if (args.Length > 0 && args[0].Data is JsArray array)
                for (var i = 0; i < array.Length; i++) AddPair(map, array.Get(i.ToString(CultureInfo.InvariantCulture)));
            return JsValue.From(map);
        });
        DefineAccessor(prototype, "size", receiver => JsValue.From((double)Require<MapObject>(receiver).Entries.Count));
        DefineMethod(prototype, "clear", 0, (receiver, _) => { Require<MapObject>(receiver).Entries.Clear(); return JsValue.Undefined; });
        DefineMethod(prototype, "delete", 1, (receiver, args) => JsValue.From(Require<MapObject>(receiver).Delete(Arg(args, 0))));
        DefineMethod(prototype, "get", 1, (receiver, args) => Require<MapObject>(receiver).Get(Arg(args, 0)));
        DefineMethod(prototype, "has", 1, (receiver, args) => JsValue.From(Require<MapObject>(receiver).Find(Arg(args, 0)) >= 0));
        DefineMethod(prototype, "set", 2, (receiver, args) =>
        {
            var map = Require<MapObject>(receiver);
            map.Set(Arg(args, 0), Arg(args, 1));
            return receiver;
        });
        DefineMethod(prototype, "keys", 0, (receiver, _) => Values(Require<MapObject>(receiver).Entries.Select(entry => entry.Key)));
        DefineMethod(prototype, "values", 0, (receiver, _) => Values(Require<MapObject>(receiver).Entries.Select(entry => entry.Value)));
        DefineMethod(prototype, "entries", 0, (receiver, _) => Values(Require<MapObject>(receiver).Entries.Select(entry => JsValue.From(Pair(entry.Key, entry.Value)))));
        DefineMethod(prototype, "forEach", 1, (receiver, args) =>
        {
            if (Arg(args, 0).Data is not JsFunction callback) throw JsException.TypeError("Map.prototype.forEach requires a function");
            var map = Require<MapObject>(receiver);
            foreach (var entry in map.Entries.ToArray()) callback.Call(Arg(args, 1), [entry.Value, entry.Key, receiver]);
            return JsValue.Undefined;
        });
        DefineOwn(prototype, "constructor", JsValue.From(constructor));
        DefineMethod(constructor, "groupBy", 2, (_, _) => JsValue.From(new JsObject()));
        setGlobal("Map", JsValue.From(constructor));
    }

    private static void InstallSet(Action<string, JsValue> setGlobal, JsObject objectPrototype)
    {
        var prototype = new JsObject { Prototype = objectPrototype };
        var constructor = CreateConstructor("Set", prototype, args =>
        {
            var set = new SetObject { Prototype = prototype };
            if (args.Length > 0 && args[0].Data is JsArray array)
                for (var i = 0; i < array.Length; i++) set.Add(array.Get(i.ToString(CultureInfo.InvariantCulture)));
            return JsValue.From(set);
        });
        DefineAccessor(prototype, "size", receiver => JsValue.From((double)Require<SetObject>(receiver).Values.Count));
        DefineMethod(prototype, "add", 1, (receiver, args) => { Require<SetObject>(receiver).Add(Arg(args, 0)); return receiver; });
        DefineMethod(prototype, "clear", 0, (receiver, _) => { Require<SetObject>(receiver).Values.Clear(); return JsValue.Undefined; });
        DefineMethod(prototype, "delete", 1, (receiver, args) => JsValue.From(Require<SetObject>(receiver).Delete(Arg(args, 0))));
        DefineMethod(prototype, "has", 1, (receiver, args) => JsValue.From(Require<SetObject>(receiver).Values.Any(value => SameValueZero(value, Arg(args, 0)))));
        DefineMethod(prototype, "union", 1, (receiver, _) => JsValue.From(Require<SetObject>(receiver)));
        DefineMethod(prototype, "keys", 0, (receiver, _) => Values(Require<SetObject>(receiver).Values));
        DefineMethod(prototype, "values", 0, (receiver, _) => Values(Require<SetObject>(receiver).Values));
        DefineMethod(prototype, "entries", 0, (receiver, _) => Values(Require<SetObject>(receiver).Values.Select(value => JsValue.From(Pair(value, value)))));
        DefineMethod(prototype, "forEach", 1, (receiver, args) =>
        {
            if (Arg(args, 0).Data is not JsFunction callback) throw JsException.TypeError("Set.prototype.forEach requires a function");
            var set = Require<SetObject>(receiver);
            foreach (var value in set.Values.ToArray()) callback.Call(Arg(args, 1), [value, value, receiver]);
            return JsValue.Undefined;
        });
        DefineOwn(prototype, "constructor", JsValue.From(constructor));
        setGlobal("Set", JsValue.From(constructor));
    }

    private static void AddPair(MapObject map, JsValue value)
    {
        if (value.Data is not JsArray pair || pair.Length < 2)
            throw JsException.TypeError("Iterator value is not an entry object");
        map.Set(pair.Get("0"), pair.Get("1"));
    }

    private static JsValue Values(IEnumerable<JsValue> values)
    {
        var array = new JsArray();
        foreach (var value in values) array.Add(value);
        return JsValue.From(array);
    }

    private static JsArray Pair(JsValue key, JsValue value)
    {
        var pair = new JsArray();
        pair.Add(key);
        pair.Add(value);
        return pair;
    }

    private static JsFunction CreateConstructor(string name, JsObject prototype, Func<JsValue[], JsValue> construct)
    {
        var constructor = new JsFunction(_ => throw JsException.TypeError($"{name} must be constructed with new"), 1)
        {
            NativeConstruct = construct,
            Prototype = prototype.GetPrototypeOf()
        };
        DefineOwn(constructor, "prototype", JsValue.From(prototype));
        DefineOwn(constructor, "name", JsValue.From(name));
        return constructor;
    }

    private static void DefineMethod(JsObject target, string name, int arity, Func<JsValue, JsValue[], JsValue> call)
    {
        var method = new JsFunction(call, arity);
        DefineOwn(method, "name", JsValue.From(name));
        DefineOwn(target, name, JsValue.From(method));
    }

    private static void DefineAccessor(JsObject target, string name, Func<JsValue, JsValue> get) =>
        target.DefineOwnProperty(name, PropertyDescriptor.Accessor(JsValue.From(new JsFunction((receiver, _) => get(receiver), 0))));

    private static void DefineOwn(JsObject target, string name, JsValue value) =>
        target.DefineOwnProperty(name, PropertyDescriptor.Data(value, writable: true, enumerable: false, configurable: true));

    private static JsValue Arg(JsValue[] args, int index) => index < args.Length ? args[index] : JsValue.Undefined;

    private static T Require<T>(JsValue value) where T : JsObject =>
        value.Data as T ?? throw JsException.TypeError("Incompatible receiver");

    private static bool SameValueZero(JsValue left, JsValue right)
    {
        if (left.Type != right.Type) return false;
        if (left.Type == JsType.Number)
        {
            var a = left.ToNumber();
            var b = right.ToNumber();
            return a == b || double.IsNaN(a) && double.IsNaN(b);
        }
        return left.Type switch
        {
            JsType.Object or JsType.Function or JsType.Symbol => ReferenceEquals(left.Data, right.Data),
            JsType.String => string.Equals(left.Data as string, right.Data as string, StringComparison.Ordinal),
            _ => Equals(left.Data, right.Data)
        };
    }

    private sealed class MapObject : JsObject
    {
        public List<(JsValue Key, JsValue Value)> Entries { get; } = [];
        public int Find(JsValue key) => Entries.FindIndex(entry => SameValueZero(entry.Key, key));
        public void Set(JsValue key, JsValue value)
        {
            var index = Find(key);
            if (index < 0) Entries.Add((key, value));
            else Entries[index] = (key, value);
        }
        public JsValue Get(JsValue key) => Find(key) is var index and >= 0 ? Entries[index].Value : JsValue.Undefined;
        public bool Delete(JsValue key) { var index = Find(key); if (index < 0) return false; Entries.RemoveAt(index); return true; }
        public override string? HostObjectTag => "Map";
    }

    private sealed class SetObject : JsObject
    {
        public List<JsValue> Values { get; } = [];
        public void Add(JsValue value) { if (!Values.Any(item => SameValueZero(item, value))) Values.Add(value); }
        public bool Delete(JsValue value) { var index = Values.FindIndex(item => SameValueZero(item, value)); if (index < 0) return false; Values.RemoveAt(index); return true; }
        public override string? HostObjectTag => "Set";
    }
}
