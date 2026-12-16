using Jaunt;
using ModuleEntry = ShoneHtml.HtmlScriptHost.ModuleEntry;

namespace ShoneHtml;

internal sealed partial class HtmlJauntScriptHost
{
    internal void EvaluateModule(Uri root, IReadOnlyDictionary<Uri, ModuleEntry> sources)
    {
        // A pending async root would keep the engine busy while page callbacks need to enter it.
        // LoadModule rejects top-level await before executing any module in the graph.
        _engine.LoadModule(sources[root].Source.JauntModule!, new ModuleResolver(sources), root.AbsoluteUri, _executionToken);
    }

    private sealed class ModuleResolver(IReadOnlyDictionary<Uri, ModuleEntry> sources) : IJsModuleResolver
    {
        public JsModuleSource? Resolve(string specifier, string? referrerId)
        {
            // Only serve edges already resolved and checked by DownloadGraphAsync, including for import().
            if (!Uri.TryCreate(referrerId, UriKind.Absolute, out var parent) ||
                !sources.TryGetValue(parent, out var entry) ||
                !entry.Resolutions.TryGetValue(specifier, out var address)) return null;
            return new(address.AbsoluteUri, sources[address].Source.JauntModule!);
        }
    }
}
