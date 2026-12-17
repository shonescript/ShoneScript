namespace ShoneHtml.JsDiff;

/// <summary>Runs every probe on both engines and classifies the difference.</summary>
public sealed class DiffRunner(Func<IJsEngineAdapter> v8Factory, Func<IJsEngineAdapter> shoneFactory)
{
    public DiffReport Run(IEnumerable<FeatureCase> cases, string shim, Action<CaseResult>? onCase = null)
    {
        var report = new DiffReport { GeneratedAtUtc = DateTime.UtcNow };
        using (var probe = v8Factory()) report.V8Version = probe.Version;
        using (var probe = shoneFactory()) report.ShoneJsVersion = probe.Version;

        foreach (var feature in cases)
        {
            var source = CorpusLoader.BuildSource(feature, shim);

            EngineOutcome v8;
            using (var adapter = v8Factory()) v8 = adapter.Probe(feature, source);

            EngineOutcome shone;
            using (var adapter = shoneFactory()) shone = adapter.Probe(feature, source);

            var (kind, summary) = Compare(feature, v8, shone);
            var result = new CaseResult(feature, v8, shone, kind, summary);
            report.Results.Add(result);
            onCase?.Invoke(result);
        }

        return report;
    }

    private static (DivergenceKind Kind, string Summary) Compare(
        FeatureCase feature, EngineOutcome v8, EngineOutcome shone)
    {
        if (!v8.ParseOk && !shone.ParseOk)
        {
            var kind = BothAgreeWithSpec(feature, null) ? DivergenceKind.BothReject : DivergenceKind.ExpectationMiss;
            return (kind, $"both reject — V8 {v8.ParseErrorClass}, ShoneJs {shone.ParseErrorClass}");
        }

        if (v8.ParseOk != shone.ParseOk)
        {
            var accepted = v8.ParseOk ? "V8" : "ShoneJs";
            var rejected = v8.ParseOk ? "ShoneJs" : "V8";
            var detail = v8.ParseOk ? shone.ParseError : v8.ParseError;
            return (DivergenceKind.ParseDivergence, $"{accepted} parses, {rejected} rejects: {detail}");
        }

        if (!feature.IsRun) return (DivergenceKind.Match, "both parse");

        if (!v8.ExecOk && !shone.ExecOk)
        {
            var sameClass = string.Equals(v8.ExecErrorClass, shone.ExecErrorClass, StringComparison.Ordinal);
            var kind = sameClass ? DivergenceKind.Match : DivergenceKind.ErrorClassDivergence;
            return (kind, $"both throw — V8 {v8.ExecErrorClass}, ShoneJs {shone.ExecErrorClass}");
        }

        if (v8.ExecOk != shone.ExecOk)
        {
            var thrower = v8.ExecOk ? "ShoneJs" : "V8";
            var detail = v8.ExecOk ? shone.ExecError : v8.ExecError;
            return (DivergenceKind.RuntimeDivergence, $"{thrower} throws at runtime: {detail}");
        }

        if (!string.Equals(v8.Result, shone.Result, StringComparison.Ordinal))
            return (DivergenceKind.ResultDivergence, $"result differs — V8 '{v8.Result}', ShoneJs '{shone.Result}'");

        if (!BothAgreeWithSpec(feature, v8.Result))
            return (DivergenceKind.ExpectationMiss,
                $"engines agree but differ from spec — expected '{feature.Expected}', got '{v8.Result}'");

        return (DivergenceKind.Match, $"same result '{v8.Result}'");
    }

    private static bool BothAgreeWithSpec(FeatureCase feature, string? result) =>
        feature.Expected is null || string.Equals(feature.Expected, result, StringComparison.Ordinal);
}
