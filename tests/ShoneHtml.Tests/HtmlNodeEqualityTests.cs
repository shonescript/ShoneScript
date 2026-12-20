namespace ShoneHtml.Tests;

public sealed class HtmlNodeEqualityTests
{
    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.ShoneJs)]
    public void HeadReconciliationComparesAttributesAndOrderedSubtrees(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <meta id="old" name="description" content="page">
            <script>
              const old = document.getElementById('old');
              const fresh = document.createElement('meta');
              fresh.setAttribute('content', 'page');
              fresh.setAttribute('name', 'description');
              fresh.id = 'old';
              const checks = [old.isEqualNode(fresh), !old.isSameNode(fresh), !old.isEqualNode(null)];
              fresh.setAttribute('content', 'changed');
              checks.push(!old.isEqualNode(fresh));
              const a = document.createElement('div');
              a.innerHTML = '<span>one</span><!--comment--><span>two</span>';
              const b = a.cloneNode(true);
              checks.push(a.isEqualNode(b));
              b.lastChild.textContent = 'three';
              checks.push(!a.isEqualNode(b));
              b.removeChild(b.lastChild);
              checks.push(!a.isEqualNode(b), !b.isEqualNode(a));
              document.title = checks.join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true|true|true|true|true|true|true|true", page.Title);
    }
}
