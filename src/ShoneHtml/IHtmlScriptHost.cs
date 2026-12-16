using AngleSharp.Dom;

namespace ShoneHtml;

public enum JsEngineEnum
{
    ShoneJs,
    /// <summary>Trusted inline or in-process browser documents. Requires the platform-specific ClearScript V8 native package.</summary>
    ClearScriptV8,
    /// <summary>Fully managed Jaunt engine for trusted inline or in-process browser documents.</summary>
    Jaunt
}

internal interface IHtmlScriptHost : IDisposable
{
    void RunInlineScript(IElement element, string text, int index);
    void FinishParsing();
    bool DispatchEvent(IElement target, string type, bool bubbles, bool cancelable, bool trustedUserActivation = false);
    void DispatchMouseBoundary(IElement target, string type, IElement? relatedTarget, double x, double y);
    void PumpTasks();
    void PumpFrame();
    void NotifyHistory(Uri previous, bool traversing);
    bool ValidateForm(IElement element, bool report);
}
