using Microsoft.ClearScript;
using Microsoft.ClearScript.JavaScript;
using ShoneJs.Runtime;
using ModuleSource = ShoneHtml.HtmlScriptHost.ModuleSource;

namespace ShoneHtml;

internal sealed partial class HtmlV8ScriptHost
{
    private readonly Dictionary<Uri, StringDocument> _modules = [];

    internal JsValue EvaluateModule(ModuleSource root, Func<Uri, string, Task<ModuleSource>> resolve, out Task? pending)
    {
        var loader = new ModuleLoader(_modules, root, resolve);
        _engine.DocumentSettings.AccessFlags = DocumentAccessFlags.None;
        _engine.DocumentSettings.Loader = loader;
        pending = null;
        try
        {
            // A fresh importer observes failures and pending top-level await even for cached roots.
            var entry = new DocumentInfo("entry") { Category = ModuleCategory.Standard };
            return Import(_engine.Evaluate(entry, "import 'root';"));
        }
        catch (ScriptEngineException) when (loader.Pending is not null)
        {
            pending = loader.Pending;
            return JsValue.Undefined;
        }
    }

    private sealed class ModuleLoader(Dictionary<Uri, StringDocument> cache, ModuleSource root,
        Func<Uri, string, Task<ModuleSource>> resolve) : DocumentLoader
    {
        public Task? Pending { get; private set; }

        public override Task<Document> LoadDocumentAsync(DocumentSettings settings, DocumentInfo? sourceInfo,
            string specifier, DocumentCategory category, DocumentContextCallback contextCallback)
        {
            if (category != ModuleCategory.Standard) throw new IOException("Only JavaScript modules are supported.");
            var source = root;
            if (sourceInfo?.Uri is { } parent)
            {
                var dependency = resolve(parent, specifier);
                if (!dependency.IsCompletedSuccessfully)
                {
                    // ClearScript links synchronously. Suspend before any module body runs and
                    // retry linking on the page queue after the shared downloader has completed.
                    Pending = dependency;
                    throw new IOException("Module dependency is not ready.");
                }
                source = dependency.Result;
            }
            else if (specifier != "root") throw new IOException("Missing module referrer.");

            if (!cache.TryGetValue(source.Address, out var document))
            {
                var info = new DocumentInfo(source.Address)
                {
                    Category = ModuleCategory.Standard,
                    ContextCallback = static info => new Dictionary<string, object> { ["url"] = info.Uri.AbsoluteUri }
                };
                cache.Add(source.Address, document = new StringDocument(info, source.Text!));
            }
            return Task.FromResult<Document>(document);
        }
    }
}
