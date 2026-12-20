namespace ShoneHtml.Tests;

public sealed class HtmlDomNamedPropertyTests
{
    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void DocumentAndFormNamesResolveTheActualControls(JsEngineEnum engine) => Run(engine, """
        <form id="searchId" name="siteSearch">
          <input id="firstField" name="query" value="one">
          <input name="SerchKey" value="two">
          <input name="excluded" form="otherId">
        </form>
        <form id="otherId"></form>
        <input name="outside" form="searchId" value="three">
        <script>
          const form = document.siteSearch;
          form.extra = 12;
          document.title = [form === document.forms.siteSearch, form === window.siteSearch,
            form === window.searchId, document.searchId === undefined, form[0] === form.firstField,
            form.query.value, form.SerchKey.value, form.serchkey === undefined, form.outside.value,
            form.excluded === undefined, form.length, form.elements.outside === form.outside,
            form.extra, 'query' in form, Object.hasOwn(document, 'siteSearch')].join('|');
        </script>
        """, "true|true|true|true|true|one|two|true|three|true|3|true|12|true|true");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void NamesTrackMutationsAndDoNotReplaceWindowProperties(JsEngineEnum engine) => Run(engine, """
        <div id="document"></div><div id="onlyById" name="notExposed"></div>
        <form name="lookup"><input name="part"><input name="part"></form>
        <script>
          const f = document.lookup, fields = f.part;
          const results = [window.document === document, document.onlyById === undefined,
            window.onlyById === document.getElementById('onlyById'), window.notExposed === undefined,
            fields.length, fields[0] === f[0]];
          f[0].remove();
          results.push(fields.length, f.part === f[0]);
          f.name = 'updated';
          results.push(document.lookup === undefined, window.lookup === undefined, window.updated === f);
          window.updated = 42;
          results.push(window.updated === 42, document.updated === f);
          const second = document.createElement('form');
          second.name = 'updated';
          document.body.appendChild(second);
          const group = document.updated;
          results.push(group.length, group[0] === f, group[1] === second);
          f.remove();
          results.push(group.length, document.updated === second);
          document.title = results.join('|');
        </script>
        """, "true|true|true|true|2|true|1|true|true|true|true|true|true|2|true|true|1|true");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void BlankFrameHasAnIsolatedDocumentAndLiveWindowAliases(JsEngineEnum engine) => Run(engine, """
        <iframe name="previewPane" id="frameNode"></iframe>
        <script>
          const frame = document.getElementById('frameNode'), view = frame.contentWindow;
          const child = window.frames.previewPane.document;
          child.write('<form name="nestedForm"><input name="term" value="inside"></form>');
          const results = [window.length, window[0] === view, document.previewPane === view,
            window.frameNode === frame, child === frame.contentDocument, child !== document,
            child.defaultView === view, view.frameElement === frame, view.parent === window,
            child.nestedForm.term.value, document.nestedForm === undefined];
          frame.name = 'renamedPane';
          results.push(window.previewPane === undefined, window.renamedPane === view);
          frame.remove();
          results.push(window.length, window.renamedPane === undefined, frame.contentWindow === null);
          document.title = results.join('|');
        </script>
        """, "1|true|true|true|true|true|true|true|true|inside|true|true|true|0|true|true");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void UnavailableFrameContentDoesNotAliasTheParentDocument(JsEngineEnum engine) => Run(engine, """
        <iframe name="restricted" sandbox></iframe><iframe name="remoteFrame" src="https://example.invalid/"></iframe>
        <script>
          document.title = [window.frames.length, frames[1] === window.remoteFrame,
            document.restricted.document === null, document.remoteFrame.document === null,
            document.querySelector('iframe').contentDocument === null].join('|');
        </script>
        """, "2|true|true|true|true");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void FrameStreamReplacesOnlyTheChildAndLeavesScriptsInert(JsEngineEnum engine) => Run(engine, """
        <div id="parentMarker"></div><iframe name="slotFrame"></iframe>
        <script>
          const child = window.slotFrame.document;
          child.write('<form name="oldForm"></form>');
          const old = child.oldForm;
          const results = [!!old, child.open() === child, child.oldForm === undefined];
          child.write('<form name="childForm"><input name="word" value="ok"></form>');
          child.writeln('<span id="second"></span>');
          child.write('<script>parent.frameCodeRan = true;<\/script>');
          child.close();
          results.push(child.childForm.word.value, !!child.getElementById('second'),
            !window.frameCodeRan, document.childForm === undefined, !!document.getElementById('parentMarker'));
          child.write('<b id="fresh"></b>');
          results.push(child.childForm === undefined, !!child.getElementById('fresh'),
            document.getElementById('fresh') === null, child === frames[0].document);
          document.title = results.join('|');
        </script>
        """, "true|true|true|ok|true|true|true|true|true|true|true|true");

    private static void Run(JsEngineEnum engine, string html, string expected)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse(html, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        page.PumpTasks();
        Assert.Empty(errors);
        Assert.Equal(expected, page.Title);
    }
}
