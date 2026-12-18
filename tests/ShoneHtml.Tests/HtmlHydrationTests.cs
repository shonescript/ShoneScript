namespace ShoneHtml.Tests;

public sealed class HtmlHydrationTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void TextCodecsUseRealmBuffersAndStreamingState(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <body><script>
            const encoder = new TextEncoder(), decoder = new TextDecoder('utf8');
            const bytes = encoder.encode('X你😀Y');
            const parts = [bytes instanceof Uint8Array, bytes.buffer instanceof ArrayBuffer];
            bytes[0] = 65;
            parts.push(decoder.decode(bytes.buffer));
            const dst = bytes.subarray(1, 7);
            const result = encoder.encodeInto('B😀你', dst);
            parts.push(result.read, result.written, bytes[0], bytes[6]);
            parts.push(decoder.decode(new DataView(bytes.buffer, 1, 3), {stream:true}) + decoder.decode(bytes.subarray(4,6)));
            parts.push(decoder.decode(new Uint8Array([239]), {stream:true}) + decoder.decode(new Uint8Array([187,191,67])));
            parts.push(decoder.decode(encoder.encode('\ud800')));
            try { new TextDecoder('utf-8',{fatal:true}).decode(new Uint8Array([255])); } catch(e) { parts.push(e.name); }
            try { encoder.encodeInto('x', new Uint8ClampedArray(2)); } catch(e) { parts.push(e.name); }
            document.title = parts.join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true|true|A你😀Y|3|5|65|152|B😀|C|�|TypeError|TypeError", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void NextStyleFlightQueueAttachesDelegatedEventsToExistingMarkup(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <body><nav><button id="menu" aria-expanded="false">Menu</button></nav>
            <script>(self.__next_f = self.__next_f || []).push([1, '菜单']);</script>
            <script>
            const element = document.getElementById('menu');
            const encoder = new TextEncoder(), decoder = new TextDecoder();
            const stream = new ReadableStream({ start(controller) {
                function receive([type, text]) { if (type === 1) controller.enqueue(encoder.encode(text)); }
                self.__next_f.forEach(receive);
                self.__next_f.push = receive;
                document.addEventListener('DOMContentLoaded', () => controller.close());
            }});
            const reader = stream.getReader();
            let label = '';
            function read() {
                reader.read().then(chunk => {
                    if (!chunk.done) { label += decoder.decode(chunk.value, {stream:true}); read(); return; }
                    const params = new URL('https://example.test/?q=1&q=2').searchParams;
                    for (const [key, value] of params.entries()) label += key + value;
                    for (const [key, value] of params) label += key + value;
                    element.textContent = label + decoder.decode();
                    document.addEventListener('click', e => {
                        if (e.target === element) element.setAttribute('aria-expanded', 'true');
                    });
                });
            }
            read();
            </script>
            <script>self.__next_f.push([1, '🔍']);</script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        page.PumpTasks();
        Assert.Empty(errors);
        var button = page.Document.GetElementById("menu")!;
        Assert.Equal("菜单🔍q1q2q1q2", button.TextContent);
        page.ClickElement(button);
        Assert.Empty(errors);
        Assert.Equal("true", button.GetAttribute("aria-expanded"));
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void GlobalAndDocumentEventReceiversRemainDistinct(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <body><script>
            'use strict';
            let calls = '';
            function handler(e) { calls += this === window && e.currentTarget === window ? 'w' : 'd'; }
            addEventListener('ping', handler);
            window.addEventListener('ping', handler);
            document.addEventListener('ping', handler);
            self.dispatchEvent(new Event('ping'));
            document.dispatchEvent(new Event('ping'));
            removeEventListener('ping', handler);
            dispatchEvent(new Event('ping'));
            try { EventTarget.prototype.addEventListener.call({}, 'ping', handler); } catch(e) { calls += e.name; }
            for (const target of [navigation, visualViewport, performance, new BroadcastChannel('test'), matchMedia('screen')]) {
                target.addEventListener('navigate', e => { if (e.target === target) calls += 't'; });
                target.dispatchEvent(new Event('navigate'));
            }
            document.title = calls + ':' + typeof navigator.addEventListener + ':' + typeof document.querySelectorAll('div').addEventListener;
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("wdTypeErrorttttt:undefined:undefined", page.Title);
    }
}
