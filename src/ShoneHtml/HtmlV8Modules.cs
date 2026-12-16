using Microsoft.ClearScript;
using Microsoft.ClearScript.JavaScript;
using ShoneJs.Runtime;
using ModuleSource = ShoneHtml.HtmlScriptHost.ModuleSource;

namespace ShoneHtml;

internal sealed partial class HtmlV8ScriptHost
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Uri, StringDocument> _modules = new();
    private Func<Uri?, string, Task<ModuleSource>>? _dynamicResolver;

    internal void ConfigureImports(Func<Uri?, string, Task<ModuleSource>> resolver)
    {
        _dynamicResolver = resolver;
        _engine.DocumentSettings.AccessFlags = DocumentAccessFlags.None;
        _engine.DocumentSettings.Loader = new ModuleLoader(_modules, null, null, resolver);
    }

    internal JsValue EvaluateModule(ModuleSource root, Func<Uri, string, Task<ModuleSource>> resolve, out Task? pending)
    {
        var loader = new ModuleLoader(_modules, root, resolve, _dynamicResolver);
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
        finally
        {
            // A completed static graph must not become the resolver for a later import().
            if (_dynamicResolver != null) ConfigureImports(_dynamicResolver);
        }
    }

    private sealed class ModuleLoader(System.Collections.Concurrent.ConcurrentDictionary<Uri, StringDocument> cache, ModuleSource? root,
        Func<Uri, string, Task<ModuleSource>>? resolve, Func<Uri?, string, Task<ModuleSource>>? dynamicResolver) : DocumentLoader
    {
        public Task? Pending { get; private set; }

        public override async Task<Document> LoadDocumentAsync(DocumentSettings settings, DocumentInfo? sourceInfo,
            string specifier, DocumentCategory category, DocumentContextCallback contextCallback)
        {
            if (category != ModuleCategory.Standard) throw new IOException("Only JavaScript modules are supported.");
            var source = root;
            if (root == null || sourceInfo?.Uri == null && specifier != "root")
            {
                if (dynamicResolver == null) throw new IOException("Missing module referrer.");
                source = await dynamicResolver(sourceInfo?.Uri, specifier).ConfigureAwait(false);
            }
            else if (sourceInfo?.Uri is { } parent)
            {
                var dependency = resolve!(parent, specifier);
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

            if (source == null) throw new IOException("Missing module source.");
            return cache.GetOrAdd(source.Address, address =>
            {
                var info = new DocumentInfo(address)
                {
                    Category = ModuleCategory.Standard,
                    ContextCallback = static info => new Dictionary<string, object> { ["url"] = info.Uri.AbsoluteUri }
                };
                return new StringDocument(info, source.Text!);
            });
        }
    }
}
