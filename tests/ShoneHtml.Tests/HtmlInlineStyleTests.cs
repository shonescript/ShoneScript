namespace ShoneHtml.Tests;

public sealed class HtmlInlineStyleTests
{
    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void EmptyStyleReportsKnownNamesWithoutCreatingDeclarations(JsEngineEnum engine) => Run(engine, """
            <script>
              const node = document.createElement('div'), style = node.style;
              const missing = ['width', 'height', 'verticalAlign', 'paddingLeft', 'display', 'padding-left',
                'backgroundColor', 'borderTopLeftRadius', 'gridTemplateColumns', 'flex', 'cssFloat',
                'columnCount', 'offsetPath', 'WebkitTransform', 'webkitTransform', 'MozTransformOrigin',
                'msTransform', 'OTransform', 'WebkitUserSelect', 'cssText', 'setProperty']
                .filter(name => !(name in style));
              const unexpected = ['undefined', 'Width', 'paddingleft', 'madeUpProperty',
                'WebkitMadeUpProperty', 'WebkitWidth', '--custom'].filter(name => name in style);
              document.title = [missing.join(','), unexpected.join(','), style.width, style.cssText,
                style.length, node.hasAttribute('style'), Object.hasOwn(style, 'width')].join('|');
            </script>
            """, "||||0|false|false");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void VueStyleProbeWritesWidthsAndCamelCasePropertiesToTheCorrectElements(JsEngineEnum engine) => Run(engine, """
            <div id="label"></div><div id="field"></div>
            <script>
              const probe = document.createElement('div').style;
              function normalize(name) {
                const prop = name.replace(/-(\w)/g, (_, c) => c.toUpperCase());
                if (prop !== 'filter' && prop in probe) return prop;
                const cap = prop.charAt(0).toUpperCase() + prop.slice(1);
                for (const prefix of ['Webkit', 'Moz', 'ms']) {
                  if (prefix + cap in probe) return prefix + cap;
                }
              }
              const labelNode = document.getElementById('label'), fieldNode = document.getElementById('field');
              labelNode.style[normalize('width')] = '100px';
              labelNode.style[normalize('vertical-align')] = 'middle';
              fieldNode.style[normalize('width')] = '514px';
              fieldNode.style[normalize('padding-left')] = '8px';
              fieldNode.style[normalize('display')] = 'inline-block';
              document.title = [labelNode.style.width, fieldNode.style.width, normalize('filter'), probe.length,
                labelNode.getAttribute('style'), fieldNode.getAttribute('style')].join('|');
            </script>
            """, "100px|514px|WebkitFilter|0|width: 100px; vertical-align: middle;|width: 514px; padding-left: 8px; display: inline-block;");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void CssTextAndNamedAccessShareLiveDeclarationsAndTransformAliases(JsEngineEnum engine) => Run(engine, """
            <script>
              const style = document.createElement('div').style;
              style.cssText = 'padding-left: 9px !important; --Theme: blue;';
              const values = [style.paddingLeft, style.getPropertyPriority('padding-left')];
              style.paddingLeft = null;
              style.webkitTransform = 'scale(2)';
              style.msTransformOrigin = 'top left';
              style.cssFloat = 'right';
              values.push(style.WebkitTransform, style.transform, style.MozTransformOrigin,
                style.getPropertyValue('float'), style.removeProperty('-o-transform'), style.transform,
                'transform' in style, style.cssText);
              document.title = values.join('|');
            </script>
            """, "9px|important|scale(2)|scale(2)|top left|right|scale(2)||true|--Theme: blue; transform-origin: top left; float: right;");

    private static void Run(JsEngineEnum engine, string html, string expected)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse(html, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        page.PumpTasks();
        Assert.Empty(errors);
        Assert.Equal(expected, page.Title);
    }
}
