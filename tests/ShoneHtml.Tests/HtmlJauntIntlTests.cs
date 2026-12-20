namespace ShoneHtml.Tests;

public sealed class HtmlJauntIntlTests
{
    [Theory]
    [InlineData("window.Intl === Intl && new Intl.NumberFormat() instanceof Intl.NumberFormat", "true")]
    [InlineData("Intl.NumberFormat(['de-DE'], { useGrouping: false, minimumFractionDigits: 2 }).format(1234.5)", "1234,50")]
    [InlineData("Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' }).format(1234.5)", "$1,234.50")]
    [InlineData("Intl.NumberFormat('en-US').format('9007199254740993')", "9,007,199,254,740,993")]
    [InlineData("Intl.NumberFormat('en-US').formatToParts(1234.5).map(part => part.type).join(',')", "integer,group,integer,decimal,fraction")]
    public void JauntPageExposesNativeNumberFormat(string expression, string expected)
    {
        AssertPageTitle($"document.title = String({expression});", expected);
    }

    [Theory]
    [InlineData("new Intl.NumberFormat('en-US', { style: 'currency' })", "TypeError")]
    [InlineData("new Intl.NumberFormat('en-US', { minimumFractionDigits: 3, maximumFractionDigits: 2 })", "RangeError")]
    public void JauntPageCanCatchNativeNumberFormatErrors(string expression, string expected)
    {
        AssertPageTitle($$"""
            try { {{expression}}; }
            catch (error) { document.title = error.name; }
            """, expected);
    }

    private static void AssertPageTitle(string script, string expected)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse($"<script>{script}</script>", new()
        {
            ScriptEngine = JsEngineEnum.Jaunt,
            OnScriptError = errors.Add
        });

        Assert.Empty(errors);
        Assert.Equal(expected, page.Title);
    }
}
