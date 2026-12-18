using Jaunt;
using ModuleEntry = ShoneHtml.HtmlScriptHost.ModuleEntry;

namespace ShoneHtml;

internal sealed partial class HtmlJauntScriptHost
{
    internal Action<string?, string, IReadOnlyDictionary<string, string>, Jaunt.JsDynamicImportPhase, CancellationToken,
        Action<IReadOnlyDictionary<Uri, ModuleEntry>>, Action<JsModuleSource?, Exception?>>? DynamicModuleImport { get; set;}
    private ModuleResolver? _moduleResolver;

    internal void ConfigureDynamicModuleImport(
        Action<string?, string, IReadOnlyDictionary<string, string>, Jaunt.JsDynamicImportPhase, CancellationToken,
            Action<IReadOnlyDictionary<Uri, ModuleEntry>>, Action<JsModuleSource?, Exception?>> loader)
    {
        DynamicModuleImport = loader;
        _moduleResolver ??= new ModuleResolver(this);
        _engine.SetDynamicModuleResolver(_moduleResolver);
    }

    private ModuleResolver GetModuleResolver() => _moduleResolver ??= new ModuleResolver(this);

    internal void EvaluateModule(Uri root, IReadOnlyDictionary<Uri, ModuleEntry> sources)
    {
        var resolver = GetModuleResolver();
        resolver.Merge(sources);
        _engine.LoadModule(sources[root].Source.JauntModule!, resolver, root.AbsoluteUri, _executionToken);
    }

    internal async Task EvaluateModuleAsync(Uri root, IReadOnlyDictionary<Uri, ModuleEntry> sources, CancellationToken token)
    {
        var resolver = GetModuleResolver();
        resolver.Merge(sources);
        await _engine.LoadModuleAsync(sources[root].Source.JauntModule!, resolver, root.AbsoluteUri, token).ConfigureAwait(false);
    }

    private sealed class ModuleResolver(HtmlJauntScriptHost host) : IJsDynamicModuleResolver
    {
        private readonly Dictionary<Uri, ModuleEntry> _sources = [];

        public JsModuleSource? Resolve(string specifier, string? referrerId)
        {
            // Only serve edges already resolved and checked by DownloadGraphAsync, including for import().
            if (!Uri.TryCreate(referrerId, UriKind.Absolute, out var parent) ||
                !_sources.TryGetValue(parent, out var entry) ||
                !entry.Resolutions.TryGetValue(specifier, out var address) || !_sources.TryGetValue(address, out var target)) return null;
            return new(address.AbsoluteUri, target.Source.JauntModule!);
        }

        public void ResolveDynamicImport(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes,
            JsDynamicImportPhase phase, CancellationToken cancellationToken, Action<JsModuleSource?, Exception?> complete)
        {
            if (host.DynamicModuleImport is not { } load)
            {
                complete(null, new InvalidOperationException("Asynchronous dynamic module loading is not configured."));
                return;
            }
            load(referrerId, specifier, attributes, phase, cancellationToken, Merge, complete);
        }

        internal void Merge(IReadOnlyDictionary<Uri, ModuleEntry> graph)
        {
            foreach (var (address, entry) in graph) _sources[address] = entry;
        }
    }
}
