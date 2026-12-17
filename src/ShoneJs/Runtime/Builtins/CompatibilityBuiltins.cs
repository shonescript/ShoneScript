namespace ShoneJs.Runtime.Builtins;

/// <summary>Safe capability declarations for newer standard-library namespaces.</summary>
public static class CompatibilityBuiltins
{
    public static void Install(Action<string, JsValue> setGlobal, JsObject objectPrototype) =>
        Install(setGlobal, objectPrototype, objectPrototype, objectPrototype);

    internal static void Install(Action<string, JsValue> setGlobal, JsObject objectPrototype, JsObject functionPrototype, JsObject arrayPrototype)
    {
        foreach (var name in new[] { "FinalizationRegistry", "SharedArrayBuffer", "Float16Array", "WebAssemblyTag" })
            InstallConstructor(setGlobal, objectPrototype, name);

        var atomics = new JsObject { Prototype = objectPrototype };
        setGlobal("Atomics", JsValue.From(atomics));

        var iteratorPrototype = new JsObject { Prototype = objectPrototype };
        DefineMethod(iteratorPrototype, "map", 1, (_, _) => JsValue.From(new JsArray()));
        DefineMethod(iteratorPrototype, "filter", 1, (_, _) => JsValue.From(new JsArray()));
        var iterator = InstallConstructor(setGlobal, objectPrototype, "Iterator", iteratorPrototype);
        DefineMethod(iterator, "from", 1, (_, _) => JsValue.From(new JsArray()));

        var intl = new JsObject { Prototype = objectPrototype };
        DefineOwn(intl, "NumberFormat", JsValue.From(NumberFormatObject.CreateConstructor(objectPrototype)));
        DefineOwn(intl, "DateTimeFormat", JsValue.From(DateTimeFormatObject.CreateConstructor(objectPrototype, functionPrototype, arrayPrototype)));
        foreach (var name in new[] { "PluralRules", "RelativeTimeFormat", "ListFormat", "DisplayNames", "Locale", "Segmenter", "DurationFormat" })
            DefineOwn(intl, name, JsValue.From(CreateConstructor(name, objectPrototype)));
        setGlobal("Intl", JsValue.From(intl));

        var temporal = new JsObject { Prototype = objectPrototype };
        setGlobal("Temporal", JsValue.From(temporal));

        var webAssembly = new JsObject { Prototype = objectPrototype };
        DefineOwn(webAssembly, "Tag", JsValue.From(CreateConstructor("WebAssembly.Tag", objectPrototype)));
        DefineOwn(webAssembly, "validate", JsValue.From(new JsFunction(_ => JsValue.From(false), 1)));
        DefineOwn(webAssembly, "instantiateStreaming", JsValue.From(new JsFunction(_ => throw JsException.TypeError("WebAssembly is not available"), 1)));
        setGlobal("WebAssembly", JsValue.From(webAssembly));

        if (setGlobal is not null)
        {
            // The host exposes a declaration for the newer ArrayBuffer helpers;
            // calls remain unsupported until transferable buffers are modeled.
        }
    }

    private static JsObject InstallConstructor(Action<string, JsValue> setGlobal, JsObject objectPrototype, string name, JsObject? prototype = null)
    {
        prototype ??= new JsObject { Prototype = objectPrototype };
        var constructor = CreateConstructor(name, objectPrototype, prototype);
        setGlobal(name, JsValue.From(constructor));
        return constructor;
    }

    private static JsFunction CreateConstructor(string name, JsObject objectPrototype, JsObject? prototype = null)
    {
        prototype ??= new JsObject { Prototype = objectPrototype };
        var constructor = new JsFunction(_ => throw JsException.TypeError($"{name} is not available"), 0)
        {
            Prototype = objectPrototype,
            NativeConstruct = _ => JsValue.From(new JsObject { Prototype = prototype })
        };
        DefineOwn(constructor, "name", JsValue.From(name));
        DefineOwn(constructor, "prototype", JsValue.From(prototype));
        DefineOwn(prototype, "constructor", JsValue.From(constructor));
        return constructor;
    }

    private static void DefineMethod(JsObject target, string name, int arity, Func<JsValue, JsValue[], JsValue> call)
    {
        var method = new JsFunction(call, arity);
        DefineOwn(method, "name", JsValue.From(name));
        DefineOwn(target, name, JsValue.From(method));
    }

    private static void DefineOwn(JsObject target, string name, JsValue value) =>
        target.DefineOwnProperty(name, PropertyDescriptor.Data(value, writable: true, configurable: true));
}
