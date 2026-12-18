namespace ShoneHtml.Tests;

public sealed class HtmlJauntBuiltinsTests
{
    [Fact]
    public void DefaultLightweightPageRunsLegacyAndModernJavaScriptBuiltinsInJaunt()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
            const checks = [];
            const check = (name, value) => checks.push(name + ':' + Boolean(value));
            const object = Object.create({ inherited: 1 });
            Object.defineProperty(object, 'own', { value: 2, enumerable: true });
            check('object', Object.keys(object).join() === 'own' && Object.getOwnPropertyDescriptor(object, 'own').value === 2 && Object.getPrototypeOf(object).inherited === 1);
            check('object-integrity', Object.isFrozen(Object.freeze({ a: 1 })) && Object.isSealed(Object.seal({ a: 1 })) && !Object.isExtensible(Object.preventExtensions({})));
            check('array-methods', Array.isArray([1]) && [1, 2, 3].indexOf(2) === 1 && [1, 2, 1].lastIndexOf(1) === 2 && [1, 2].map(x => x * 2).join() === '2,4' && [1, 2, 3].filter(x => x > 1).join() === '2,3' && [1, 2, 3].reduce((a, b) => a + b) === 6 && [1, 2, 3].reduceRight((a, b) => a + b) === 6);
            check('string-methods', '  Shone  '.trim() === 'Shone' && 'JavaScript'.indexOf('Script') === 4 && 'Shone'.toUpperCase() === 'SHONE');
            check('function-bind', (function (x) { return this.n + x; }).bind({ n: 4 }, 3)() === 7);
            check('date-number', Number.isFinite(Date.now()) && Number.isNaN(NaN) && Number.isInteger(42) && Number.MAX_VALUE > 1e300);
            check('regexp', /a(b)?/i.exec('A')[0] === 'A' && /\d+/.test('v8'));
            check('json', JSON.parse(JSON.stringify({ a: [1, 2] })).a.join() === '1,2');
            check('collections', new Map([['x', 1]]).get('x') === 1 && new Set([1, 1]).size === 1 && new WeakMap().set({}, 2) instanceof WeakMap);
            check('typed-arrays', new Uint8Array([65, 66]).join() === '65,66' && new DataView(new ArrayBuffer(4)).getUint8(0) === 0);
            check('promise-reflect-symbol', typeof Symbol.iterator === 'symbol' && Reflect.apply(x => x + 1, null, [2]) === 3 && Promise.resolve(4) instanceof Promise);
            check('host-object-descriptors', Object.isFrozen(navigator.languages) && !Object.isExtensible(navigator.languages) && Object.getOwnPropertyDescriptor(navigator.languages, '0').writable === false);
            document.title = checks.join('|');
            </script>
            """, new() { OnScriptError = errors.Add });

        Assert.Empty(errors);
        Assert.Equal("object:true|object-integrity:true|array-methods:true|string-methods:true|function-bind:true|date-number:true|regexp:true|json:true|collections:true|typed-arrays:true|promise-reflect-symbol:true|host-object-descriptors:true", page.Title);
    }

    [Fact]
    public void JsLanguageTagUsesJauntBuiltinsAndSharesJauntPagesRealm()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <js>document.title = typeof WebAssembly.Module;</js>
            <script>document.title += ':' + (Object.hasOwn({ x: 1 }, 'x') && [1, 2].includes(2));</script>
            """, new() { OnScriptError = errors.Add });

        Assert.Empty(errors);
        Assert.Equal("function:true", page.Title);
    }
}
