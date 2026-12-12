namespace ShoneHtml;

/// <summary>Optional host-specific CSS capability provider used by UI adapters.</summary>
internal static class HtmlCssSupport
{
    private static Func<string, string?, bool?>? _provider;

    internal static void Register(Func<string, string?, bool?> provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        Interlocked.CompareExchange(ref _provider, provider, null);
    }

    internal static bool? TrySupports(string subject, string? value)
    {
        try
        {
            return Volatile.Read(ref _provider)?.Invoke(subject, value);
        }
        catch
        {
            // CSS.supports() is a feature query. A host provider must not turn a
            // malformed query into a page-script failure; the core fallback will
            // make the final decision when the provider cannot answer it.
            return null;
        }
    }
}
