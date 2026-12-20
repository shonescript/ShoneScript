namespace ShoneHtml.Tests;

public sealed class HtmlSvgGeometryTests
{
    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void SvgImagesHaveTheirOwnNonConstructibleInterface(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <svg><image id="icon"/></svg><img id="photo">
            <script>
              var icon = document.getElementById('icon');
              var other = document.createElementNS('http://www.w3.org/2000/svg', 'image');
              var illegal = false;
              try { new SVGImageElement(); } catch (e) { illegal = e instanceof TypeError; }
              document.title = [icon instanceof SVGImageElement, other instanceof SVGElement,
                  other.constructor === SVGImageElement, icon instanceof SVGGeometryElement,
                  document.getElementById('photo') instanceof SVGImageElement, illegal].join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true|true|true|false|false|true", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void DetachedPathTracksChangesAndDoesNotConnectSubpaths(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
              var p = document.createElementNS('http://www.w3.org/2000/svg', 'path');
              var result = [p.getTotalLength(), p.getBBox().width];
              p.setAttribute('d', 'M-2 -3 l3 4 h-3 z M20 1 v2');
              var b = p.getBBox();
              result.push(p.getTotalLength(), b.x, b.y, b.width, b.height);
              p.setAttribute('d', 'M0 0 C0 100 100 100 100 0');
              result.push(Math.round(p.getTotalLength()), p.getBBox().height, b.width);
              document.title = result.join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("0|0|14|-2|-3|22|6|200|75|22", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void NestedTransformsAffectAncestorBoundsButNotLocalGeometry(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <svg id="icon" viewBox="0 0 200 200" width="400" height="400">
              <defs><rect width="1000" height="1000"/></defs>
              <g transform="translate(10 20) scale(2)">
                <rect id="tile" x="1" y="2" width="3" height="4" transform="translate(5,1)"/>
              </g>
            </svg>
            <script>
              var r = document.getElementById('tile'), local = r.getBBox();
              var bounds = document.getElementById('icon').getBBox();
              document.title = [local.x, local.y, local.width, local.height, r.getTotalLength(),
                  bounds.x, bounds.y, bounds.width, bounds.height].join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("1|2|3|4|14|22|26|6|8", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ShapesUseUserUnitsAndIgnoreStroke(JsEngineEnum engine)
    {
        using var page = HtmlPage.Parse("""
            <svg><circle id="c" cx="4" cy="7" r="3" stroke="red" stroke-width="8"/>
              <polygon id="p" points="0,0 3,0 3,4"/><polyline id="l" points="0,0 3,0 3,4"/></svg>
            <script>
              var c = document.getElementById('c'), box = c.getBBox();
              document.title = [box.x, box.y, box.width, box.height, Math.round(c.getTotalLength()),
                  document.getElementById('p').getTotalLength(), document.getElementById('l').getTotalLength()].join('|');
            </script>
            """, new() { ScriptEngine = engine });
        Assert.Equal("1|4|6|6|19|12|7", page.Title);
    }
}
