// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneHtml.Tests;

public sealed class ScriptComputedStyleTests
{
    [Fact]
    public void ReadsStayLiveButPropertyNamesBelongToTheOriginalStyle()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <div></div><script>
                const target = document.querySelector('div'), saved = getComputedStyle(target);
                const result = [saved.position, saved['--brand-color']];
                target.className = 'changed';
                result.push(saved.position, saved['--brand-color'], saved.marginTop, saved['margin-top'],
                    saved.POSITION === undefined, saved.getPropertyValue('--new-token'), saved['--new-token'] === undefined,
                    saved.getPropertyPriority('position'), saved.item(2), saved.item(4), saved.length,
                    getComputedStyle(target)['--new-token']);
                document.title = result.join('|');
            </script>
            """, new()
        {
            ScriptEngine = JsEngineEnum.Jaunt,
            OnScriptError = errors.Add,
            GetComputedStyle = element => element.ClassName == "changed"
                ? new Dictionary<string, string> { ["position"] = "fixed", ["margin-top"] = "8px", ["--new-token"] = "new", ["width"] = "20px" }
                : new Dictionary<string, string> { ["position"] = "static", ["margin-top"] = "4px", ["--brand-color"] = "red" }
        });
        Assert.Empty(errors);
        Assert.Equal("static|red|fixed||8px|8px|true|new|true||--new-token||4|new", page.Title);
    }

    [Fact]
    public void ReflectionAndWritesPreserveOrdinaryOwnAccessorsAndPrototype()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <div></div><script>
                const target = document.querySelector('div'), style = getComputedStyle(target);
                const result = [style.position, Object.getPrototypeOf(style) === Object.prototype,
                    style.toString(), style.getPropertyValue('--brand-color'), style.BrandColor];
                const read = style.getPropertyValue;
                result.push(Object.getOwnPropertyNames(style).join(','), Object.keys(style).length,
                    read === style.getPropertyValue, '--brand-color' in style, style.hasOwnProperty('marginTop'));
                const descriptor = Object.getOwnPropertyDescriptor(style, 'position');
                result.push(descriptor.get(), descriptor.set === undefined, descriptor.configurable, descriptor.enumerable,
                    Reflect.set(style, 'position', 'fixed'), Reflect.deleteProperty(style, 'position'));
                const other = getComputedStyle(target);
                other.extra = 42;
                result.push(style !== other, other.extra, style.extra === undefined, other.position);
                Object.preventExtensions(getComputedStyle(target));
                document.title = result.join('|');
            </script>
            """, new()
        {
            ScriptEngine = JsEngineEnum.Jaunt,
            OnScriptError = errors.Add,
            GetComputedStyle = _ => new Dictionary<string, string>
            {
                ["position"] = "absolute", ["margin-top"] = "4px", ["--brand-color"] = "red"
            }
        });
        Assert.Empty(errors);
        Assert.Equal("absolute|true|[object Object]|red|red|position,margin-top,marginTop,--brand-color,BrandColor," +
            "getPropertyValue,getPropertyPriority,item,length|0|true|true|true|absolute|true|false|false|false|false|true|42|true|absolute",
            page.Title);
    }
}
