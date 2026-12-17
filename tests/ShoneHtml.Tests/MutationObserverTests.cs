using ShoneHtml;

namespace ShoneHtml.Tests;

public sealed class MutationObserverTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void NativeObserverDeliversOneBatchWithRequestedRecordFields(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <div id="root"><span id="child"></span></div>
            <script>
              var root = document.getElementById('root'), child = document.getElementById('child');
              var calls = 0, details = '';
              var observer = new MutationObserver(function(records) {
                calls++;
                details = records.map(function(record) {
                  return record.type + ':' + (record.attributeName || '') + ':' + record.oldValue + ':' +
                    record.addedNodes.length + ':' + record.removedNodes.length;
                }).join('|');
                document.title = calls + '|' + details;
              });
              observer.observe(root, {attributeFilter:['data-state'], attributeOldValue:true, childList:true, subtree:true, characterDataOldValue:true});
              child.setAttribute('data-ignore', 'unused');
              var text = document.createTextNode('old'); child.appendChild(text); text.data = 'new';
              child.setAttribute('data-state', 'first');
              child.setAttribute('data-state', 'second');
              root.appendChild(document.createElement('b'));
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });

        page.PumpTasks();

        Assert.Empty(errors);
        Assert.Equal("1", page.Title.Split('|')[0]);
        Assert.DoesNotContain("data-ignore", page.Title);
        Assert.Contains("characterData::old:0:0", page.Title);
        Assert.Contains("attributes:data-state:null:0:0", page.Title);
        Assert.Contains("attributes:data-state:first:0:0", page.Title);
        Assert.Contains("childList::null:1:0", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void CallbackFailureDoesNotSkipOtherObservers(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <div id="target"></div>
            <script>
              var target = document.getElementById('target');
              var first = new MutationObserver(function() { throw 'first failed'; });
              var second = new MutationObserver(function() { document.title = 'delivered'; });
              first.observe(target, {attributes:true});
              second.observe(target, {attributes:true});
              target.setAttribute('data-state', 'changed');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });

        page.PumpTasks();

        Assert.Equal("delivered", page.Title);
        Assert.Contains(errors, error => error.Exception.Message.Contains("first failed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void TakeRecordsReturnsQueuedRecordsAndDisconnectDropsFutureDelivery(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <div id="target"></div>
            <script>
              var target = document.getElementById('target'), calls = 0;
              var observer = new MutationObserver(function() { calls++; });
              observer.observe(target, {attributes:true, attributeOldValue:true});
              target.setAttribute('data-state', 'queued');
              var records = observer.takeRecords();
              observer.disconnect();
              target.setAttribute('data-state', 'after-disconnect');
              document.title = records.length + ':' + records[0].type + ':' + records[0].oldValue + ':' + calls;
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });

        page.PumpTasks();

        Assert.Empty(errors);
        Assert.Equal("1:attributes:null:0", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void ObserveRejectsInvalidOptionsAndForeignOwnerNodes(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <div id="target"></div>
            <script>
              var target = document.getElementById('target'), observer = new MutationObserver(function() {}), count = 0;
              try { observer.observe(target, {}); } catch (error) { if (error.name === 'TypeError') count++; }
              try { observer.observe(target, {attributes:false, attributeOldValue:true}); } catch (error) { if (error.name === 'TypeError') count++; }
              var other = document.implementation.createHTMLDocument('other');
              try { observer.observe(other.body, {childList:true}); } catch (error) { if (error.name === 'TypeError') count++; }
              document.title = String(count);
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });

        Assert.Empty(errors);
        Assert.Equal("3", page.Title);
    }
}
