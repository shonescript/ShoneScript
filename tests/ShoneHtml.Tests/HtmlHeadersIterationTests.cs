namespace ShoneHtml.Tests;

public sealed class HtmlHeadersIterationTests
{
    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void HeadersImplementsEntriesKeysValuesAndDefaultIteration(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <title></title><script>
              const headers = new Headers({ 'X-Zed': 'last', 'X-Alpha': 'first' });
              const entries = [...headers];
              const keys = [...headers.keys()];
              const values = [...headers.values()];
              const copied = new Headers(headers);
              const iterator = headers.entries();
              const iteratorReturnsItself = iterator[Symbol.iterator]() === iterator;
              const valid = JSON.stringify(entries) === '[["x-alpha","first"],["x-zed","last"]]' &&
                JSON.stringify(keys) === '["x-alpha","x-zed"]' &&
                JSON.stringify(values) === '["first","last"]' &&
                JSON.stringify([...copied]) === JSON.stringify(entries) && iteratorReturnsItself;
              document.title = valid ? 'passed' : 'failed';
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });

        Assert.Empty(errors);
        Assert.Equal("passed", page.Title);
    }
}
