using System.Collections.Concurrent;

namespace ShoneHtml.Tests;

public sealed class HtmlFetchStreamsTests
{
    [Fact]
    public async Task FetchIncludeCredentialsPassesCredentialedCorsChecksInJaunt()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        await using var target = new BrowserHttpFixture(request => BrowserHttpFixture.Response.Text("included") with
        {
            Headers = $"Access-Control-Allow-Origin: {request.Headers["Origin"]}\r\nAccess-Control-Allow-Credentials: true\r\n"
        });
        await using var server = new BrowserHttpFixture(_ => BrowserHttpFixture.Response.Text($$"""
            <title>pending</title><script type="module">
              try {
                const response = await fetch('{{target.Root}}data', {credentials: 'include'});
                document.title = await response.text();
              } catch (error) { document.title = error.name + ':' + error.message; }
            </script>
            """));
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            AllowTrustedCrossOriginRequests = true,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Enqueue }
        });

        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));

        Assert.Empty(errors);
        Assert.Equal("included", browser.Page!.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    public void TrustedTypesPoliciesApplyTheirConfiguredTransform(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <title></title><script>
              const policy = trustedTypes.createPolicy('page-policy', {
                createHTML: value => value + '-html',
                createScript: value => value + '-script',
                createScriptURL: value => value + '-url'
              });
              document.title = [policy.createHTML('a'), policy.createScript('b'), policy.createScriptURL('c'),
                trustedTypes.getPolicy('page-policy') === policy].join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });

        Assert.Empty(errors);
        Assert.Equal("a-html|b-script|c-url|true", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    public async Task ResponseBodiesPreserveBytesAndEnforceOneShotConsumption(JsEngineEnum engine)
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var bytes = new byte[] { 0x41, 0xFF, 0x42 };
        await using var server = new BrowserHttpFixture(request => request.Target == "/bytes"
            ? new BrowserHttpFixture.Response("application/octet-stream", bytes)
            : BrowserHttpFixture.Response.Text("""
                <title>waiting</title><script type="module">
                  const fetched = await fetch('/bytes');
                  const fetchedBuffer = await fetched.arrayBuffer();
                  const fetchedBytes = new Uint8Array(fetchedBuffer);
                  const made = new Response(new Uint8Array([65, 255, 66]));
                  const clone = made.clone();
                  const text = await clone.text();
                  const madeBuffer = await made.arrayBuffer();
                  const madeBytes = new Uint8Array(madeBuffer);
                  let reused = false;
                  try { await made.text(); } catch (error) { reused = error.name === 'TypeError'; }
                  const value = await new Response('{"count":7}', {headers:{'content-type':'application/json'}}).json();
                  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode('abc'));
                  const digestHex = [...new Uint8Array(digest)].map(value => value.toString(16).padStart(2, '0')).join('');
                  const largeDigest = await crypto.subtle.digest('SHA-256', new Uint8Array(5 * 1024 * 1024));
                  const absent = new Response(null);
                  const empty = new Response(new Uint8Array(0));
                  const noContent = new Response(null, {status:204});
                  const valid = fetchedBuffer instanceof ArrayBuffer && madeBuffer instanceof ArrayBuffer &&
                    digest instanceof ArrayBuffer && digest.byteLength === 32 && digestHex === 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad' &&
                    largeDigest instanceof ArrayBuffer && largeDigest.byteLength === 32 &&
                    fetchedBytes.length === 3 && fetchedBytes[0] === 65 && fetchedBytes[1] === 255 && fetchedBytes[2] === 66 &&
                    madeBytes.length === 3 && madeBytes[0] === 65 && madeBytes[1] === 255 && madeBytes[2] === 66 &&
                    text === 'A�B' && reused && value.count === 7 && absent.body === null && empty.body !== null && noContent.body === null;
                  document.title = valid ? 'passed' : 'failed';
                </script>
                """));
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = engine, OnScriptError = errors.Enqueue }
        });

        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));

        Assert.Empty(errors);
        Assert.Equal("passed", browser.Page!.Title);
    }

    [Fact]
    public async Task ReadableWritableTransformDecoderAndCompressionStreamsHandleChunks()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        await using var server = new BrowserHttpFixture(_ => BrowserHttpFixture.Response.Text("""
            <title>waiting</title><script type="module">
              const source = new ReadableStream({start(controller) { controller.enqueue('chunk'); controller.close(); }});
              const reader = source.getReader();
              let lockWorks = false;
              try { source.getReader(); } catch (error) { lockWorks = error.name === 'TypeError'; }
              const first = await reader.read();
              const second = await reader.read();
              reader.releaseLock();
              const canceled = new ReadableStream({cancel(reason) { return reason === 'stop'; }});
              const cancelResult = await canceled.cancel('stop');

              const transform = new TransformStream({transform(value, controller) { controller.enqueue(value + 1); }});
              const writer = transform.writable.getWriter();
              await writer.write(4);
              await writer.close();
              const transformed = await transform.readable.getReader().read();

              const decoder = new TextDecoderStream();
              const decoderWriter = decoder.writable.getWriter();
              await decoderWriter.write(new Uint8Array([240, 159]));
              await decoderWriter.write(new Uint8Array([152, 128]));
              await decoderWriter.close();
              const decoded = await decoder.readable.getReader().read();

              const compressor = new CompressionStream('gzip');
              const compressorWriter = compressor.writable.getWriter();
              await compressorWriter.write(new Uint8Array([104, 105]));
              await compressorWriter.close();
              const compressed = await compressor.readable.getReader().read();
              const decompressor = new DecompressionStream('gzip');
              const decompressorWriter = decompressor.writable.getWriter();
              await decompressorWriter.write(compressed.value);
              await decompressorWriter.close();
              const restored = await decompressor.readable.getReader().read();
              const restoredText = new TextDecoder().decode(restored.value);
              const valid = source.locked === false && lockWorks && first.value === 'chunk' && first.done === false && second.done &&
                cancelResult === undefined && canceled.locked === false && transformed.value === 5 && decoded.value === '😀' &&
                compressed.value.length > 0 && restoredText === 'hi';
              document.title = valid ? 'passed' : 'failed';
            </script>
            """));
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            EnableTrustedScripts = true,
            ScriptOptions = new() { OnScriptError = errors.Enqueue }
        });

        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));

        Assert.Empty(errors);
        Assert.Equal("passed", browser.Page!.Title);
    }

    [Fact]
    public async Task StreamsAwaitPullWriteAndTransformPromisesAndPipeSequentially()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        await using var server = new BrowserHttpFixture(_ => BrowserHttpFixture.Response.Text("""
            <title>waiting</title><script type="module">
              const source = new ReadableStream({
                pull(controller) {
                  return Promise.resolve().then(() => { controller.enqueue(3); controller.close(); });
                }
              });
              const seen = [];
              const sink = new WritableStream({
                write(value) { return Promise.resolve().then(() => seen.push(value)); },
                close() { seen.push('closed'); }
              });
              await source.pipeTo(sink);
              const transform = new TransformStream({
                transform(value, controller) { return Promise.resolve().then(() => controller.enqueue(value + 2)); },
                flush(controller) { return Promise.resolve().then(() => controller.enqueue('flushed')); }
              });
              const writer = transform.writable.getWriter();
              await writer.write(5);
              await writer.close();
              const reader = transform.readable.getReader();
              const first = await reader.read();
              const second = await reader.read();
              const third = await reader.read();
              document.title = [seen.join(','), first.value, second.value, third.done].join('|');
            </script>
            """));
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            EnableTrustedScripts = true,
            ScriptOptions = new() { OnScriptError = errors.Enqueue }
        });

        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));

        Assert.Empty(errors);
        Assert.Equal("3,closed|7|flushed|true", browser.Page!.Title);
    }

    [Fact]
    public async Task CompressionInputIsBounded()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        await using var server = new BrowserHttpFixture(_ => BrowserHttpFixture.Response.Text("""
            <title>waiting</title><script type="module">
              const stream = new CompressionStream('gzip');
              const writer = stream.writable.getWriter();
              const oversized = new Uint8Array(new ArrayBuffer(4 * 1024 * 1024 + 1));
              let bounded = false;
              try { await writer.write(oversized); }
              catch (error) { bounded = error.name === 'TypeError'; }
              document.title = bounded ? 'passed' : 'failed';
            </script>
            """));
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            EnableTrustedScripts = true,
            ScriptOptions = new() { OnScriptError = errors.Enqueue }
        });

        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));

        Assert.Empty(errors);
        Assert.Equal("passed", browser.Page!.Title);
    }
}
