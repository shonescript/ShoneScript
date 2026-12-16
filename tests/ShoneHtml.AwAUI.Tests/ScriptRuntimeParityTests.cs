namespace ShoneHtml.AwAUI.Tests;

public sealed class ScriptRuntimeParityTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void LiveDomPrototypesAndEvents(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <form><input id=x required></form>
            <script>
              const x = document.querySelector('#x'), form = document.querySelector('form');
              const children = form.children, fragment = document.createDocumentFragment();
              fragment.append(document.createElement('span'), 'text');
              form.appendChild(fragment);
              x.classList.toggle('active'); x.dataset.itemId = '9'; x.style.color = 'red';
              document.title = [window === globalThis, x instanceof HTMLInputElement,
                x instanceof Element, children.length, children[0] === x, form.lastChild.nodeValue,
                x.dataset.itemId, x.style.color, x.classList.contains('active'), form.checkValidity()].join(':');
              x.value = 'ok';
              const removed = () => document.title += 'removed';
              x.addEventListener('click', removed);
              x.removeEventListener('click', removed);
              form.addEventListener('click', e => document.title += e.eventPhase, {capture:true, once:true});
              x.onclick = function(e) { if (this === x && e.target === x && form.checkValidity()) document.title += 'X'; return false; };
              form.addEventListener('click', {handleEvent(e) { document.title += e.eventPhase; }});
              x.addEventListener('test', e => document.title += e.detail.id);
              x.dispatchEvent(new CustomEvent('test', {detail:{id:'D'}}));
              addEventListener('load', () => document.title += 'L');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        var x = page.Document.GetElementById("x")!;
        Assert.False(page.DispatchEvent(x, "click", cancelable: true));
        Assert.False(page.DispatchEvent(x, "click", cancelable: true));
        Assert.Empty(errors);
        Assert.Equal("true:true:true:2:true:text:9:red:true:falseDL1X3X3", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    // Use the manual frame pump, not xUnit's non-thread-affine synchronization context.
    public Task PromisesSchedulingAndWebApis(JsEngineEnum engine) => Task.Run(() =>
    {
        var errors = new List<HtmlScriptError>();
        Action? frame = null;
        using var page = HtmlPage.Parse("""
            <title></title><script>
              const params = new URLSearchParams([['a','hello'],['a','world']]);
              const headers = new Headers({'x-data':params.getAll('a').join('-')});
              localStorage.setItem('test', headers.get('X-Data'));
              document.title = localStorage.getItem('test');
              const ac = new AbortController();
              const combined = AbortSignal.any([ac.signal]);
              combined.onabort = () => document.title += combined.reason;
              ac.abort('A');
              Promise.resolve().then(() => document.title += 'P');
              queueMicrotask(() => document.title += 'Q');
              new Response('{"s":"R"}').json().then(o => document.title += o.s);
              new Response('{').json().catch(error => document.title += error.name);
              scheduler.postTask(() => 'S').then(s => document.title += s);
              requestAnimationFrame(() => document.title += 'F');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add, ScheduleFrame = f => frame = f });
        Assert.Empty(errors);
        Assert.Equal("hello-worldAPQRSyntaxError", page.Title);
        Assert.NotNull(frame);
        frame();
        page.PumpFrame();
        Assert.Empty(errors);
        Assert.Equal("hello-worldAPQRSyntaxErrorSF", page.Title);
    });

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void CanvasVectorDrawingAndImageDataSharePixels(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <canvas width=16 height=16></canvas><script>
              const ctx = document.querySelector('canvas').getContext('2d', {alpha:false});
              const path = new Path2D(); path.arc(4,4,3,0,Math.PI*2);
              const gradient = ctx.createLinearGradient(0,0,10,0);
              gradient.addColorStop(0,'red'); gradient.addColorStop(1,'red');
              ctx.translate(4,0); ctx.fillStyle = gradient; ctx.fill(path);
              const bytes = new Uint8ClampedArray(4);
              const image = new ImageData(bytes,1,1);
              bytes[1] = 128; bytes[3] = 255; ctx.putImageData(image,0,0);
              document.title = [ctx.getContextAttributes().alpha, image.data === bytes,
                ctx.getImageData(0,0,1,1).data[1], ctx.getImageData(8,4,1,1).data[0],
                ctx.getImageData(15,15,1,1).data[3]].join(':');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("false:true:128:255:255", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void CanvasClampedArrayAndHostErrors(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <canvas width=2 height=2></canvas><script>
              const canvas = document.querySelector('canvas'), ctx = canvas.getContext('2d');
              const image = ctx.createImageData(1,1);
              image.data[1] = 300; image.data[3] = 255;
              ctx.putImageData(image, 0, 0);
              const pixels = ctx.getImageData(0,0,1,1).data;
              document.title = [ctx === canvas.getContext('2d'), pixels instanceof Uint8ClampedArray, pixels[1]].join(':');
              try { document.body.appendChild(null); } catch (e) { document.title += e.name; }
              try { new URL('invalid'); } catch (e) { document.title += e.name; }
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true:true:255TypeErrorTypeError", page.Title);
    }
}
