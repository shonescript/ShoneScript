using ShoneHtml;

namespace ShoneHtml.Tests;

public sealed class HtmlBrowserApiTests
{
    [Fact]
    public void ConsoleApiIsSafeForThirdPartyScriptsAndLaterTasksContinue()
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <div id='result'>before</div>
            <script>
              console.log('hello', { value: 1 });
              console.warn('warning');
              document.getElementById('result').textContent = 'after';
            </script>
            """, new HtmlPageOptions { OnScriptError = errors.Add });

        Assert.Equal("after", page.Document.GetElementById("result")!.TextContent);
        Assert.Empty(errors);
    }

    [Fact]
    public void UnsupportedScriptExceptionDoesNotAbortFollowingTask()
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <div id='result'>before</div>
            <script>
              try { document.startViewTransition(() => {}); } catch (error) { console.error(error); }
              document.getElementById('result').textContent = 'after';
            </script>
            """, new HtmlPageOptions { OnScriptError = errors.Add });

        Assert.Equal("after", page.Document.GetElementById("result")!.TextContent);
        Assert.Empty(errors);
    }
}
