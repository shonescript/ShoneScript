using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class DateTimeFormatTests
{
    [Fact]
    public void FormatsUsingLocaleOptionsAndRequestedTimeZone()
    {
        var engine = new JsEngine();
        var result = engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'America/Los_Angeles', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hour12: false }).format(new Date('2024-01-02T03:04:00Z'))");
        Assert.Contains("01", result.ToJsString());
        Assert.Contains("02", result.ToJsString());
        Assert.Contains("19", result.ToJsString());
    }

    [Fact]
    public void ResolvedOptionsExposeTheResolvedTimeZone()
    {
        var result = new JsEngine().Evaluate("new Intl.DateTimeFormat('fr-FR', { timeZone: 'UTC', year: 'numeric', month: 'long', day: 'numeric' }).resolvedOptions().timeZone");
        Assert.Equal("UTC", result.ToJsString());
    }

    [Fact]
    public void FormatToPartsAndRangeMethodsReturnParts()
    {
        var engine = new JsEngine();
        var parts = engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', year: 'numeric', month: '2-digit', day: '2-digit' }).formatToParts(new Date('2024-01-02T00:00:00Z'))");
        Assert.Equal(5, ((ShoneJs.Runtime.JsArray)parts.Data!).Length);
        Assert.Equal("month", ((ShoneJs.Runtime.JsObject)((ShoneJs.Runtime.JsArray)parts.Data!).Get("0").Data!).Get("type").ToJsString());
        Assert.Contains(" – ", engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', year: 'numeric' }).formatRange(new Date('2023-01-01T00:00:00Z'), new Date('2024-01-02T00:00:00Z'))").ToJsString());
        Assert.True(engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', year: 'numeric' }).formatRangeToParts(new Date('2023-01-01T00:00:00Z'), new Date('2024-01-02T00:00:00Z')).length > 0").ToBoolean());
    }

    [Theory]
    [InlineData("new Intl.DateTimeFormat('en-US', { timeZone: 'Mars/Olympus' })", "RangeError")]
    [InlineData("new Intl.DateTimeFormat('not_a_locale')", "RangeError")]
    [InlineData("new Intl.DateTimeFormat('en-US', { dateStyle: 'short', year: 'numeric' })", "TypeError")]
    public void RejectsInvalidLocaleAndOptions(string expression, string errorName) =>
        Assert.True(new JsEngine().Evaluate($"try {{ {expression}; false; }} catch (err) {{ err instanceof {errorName}; }}").ToBoolean());
}
