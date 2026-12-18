using Jaunt;
using ModuleEntry = ShoneHtml.HtmlScriptHost.ModuleEntry;

namespace ShoneHtml;

internal sealed partial class HtmlJauntScriptHost
{
    internal void EvaluateModule(Uri root, IReadOnlyDictionary<Uri, ModuleEntry> sources)
    {
        _engine.LoadModule(sources[root].Source.JauntModule!, new ModuleResolver(sources), root.AbsoluteUri, _executionToken);
    }

    internal async Task EvaluateModuleAsync(Uri root, IReadOnlyDictionary<Uri, ModuleEntry> sources, CancellationToken token)
    {
        await _engine.LoadModuleAsync(sources[root].Source.JauntModule!, new ModuleResolver(sources), root.AbsoluteUri, token).ConfigureAwait(false);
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
