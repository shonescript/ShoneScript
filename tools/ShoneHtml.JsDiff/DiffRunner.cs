namespace ShoneHtml.JsDiff;

/// <summary>Runs every probe on V8, ShoneJs and Jaunt; each alternative is compared against V8 as reference.</summary>
public sealed class DiffRunner(
    Func<IJsEngineAdapter> v8Factory,
    Func<IJsEngineAdapter> shoneFactory,
    Func<IJsEngineAdapter> jauntFactory)
{
    public DiffReport Run(IEnumerable<FeatureCase> cases, string shim, Action<CaseResult>? onCase = null)
    {
        var report = new DiffReport { GeneratedAtUtc = DateTime.UtcNow };
        using (var probe = v8Factory()) report.V8Version = probe.Version;
        using (var probe = shoneFactory()) report.ShoneJsVersion = probe.Version;
        using (var probe = jauntFactory()) report.JauntVersion = probe.Version;

        foreach (var feature in cases)
        {
            var source = CorpusLoader.BuildSource(feature, shim);

            EngineOutcome v8;
            using (var adapter = v8Factory()) v8 = adapter.Probe(feature, source);

            EngineOutcome shone;
            using (var adapter = shoneFactory()) shone = adapter.Probe(feature, source);

            EngineOutcome jaunt;
            using (var adapter = jauntFactory()) jaunt = adapter.Probe(feature, source);

            var (shoneKind, shoneSummary) = Compare(feature, v8, shone, "V8", "ShoneJs");
            var (jauntKind, jauntSummary) = Compare(feature, v8, jaunt, "V8", "Jaunt");
            var (kind, summary) = Merge(shoneKind, shoneSummary, jauntKind, jauntSummary);

            var result = new CaseResult(feature, v8, shone, jaunt, kind, shoneKind, jauntKind, summary);
            report.Results.Add(result);
            onCase?.Invoke(result);
        }

        return report;
    }

    /// <summary>Combine the two reference comparisons into one overall verdict for the probe.</summary>
    private static (DivergenceKind Kind, string Summary) Merge(
        DivergenceKind shoneKind, string shoneSummary, DivergenceKind jauntKind, string jauntSummary)
    {
        var shoneDivergent = CaseResult.IsDivergent(shoneKind);
        var jauntDivergent = CaseResult.IsDivergent(jauntKind);
        if (shoneDivergent && jauntDivergent)
            return (Severity(shoneKind) >= Severity(jauntKind) ? shoneKind : jauntKind,
                $"ShoneJs: {shoneSummary} | Jaunt: {jauntSummary}");
        if (shoneDivergent) return (shoneKind, "ShoneJs: " + shoneSummary);
        if (jauntDivergent) return (jauntKind, "Jaunt: " + jauntSummary);
        return (shoneKind == DivergenceKind.ExpectationMiss ? shoneKind : jauntKind, shoneSummary);
    }

    private static int Severity(DivergenceKind kind) => kind switch
    {
        DivergenceKind.ParseDivergence => 4,
        DivergenceKind.RuntimeDivergence => 3,
        DivergenceKind.ResultDivergence => 2,
        DivergenceKind.ErrorClassDivergence => 1,
        _ => 0
    };

    public static (DivergenceKind Kind, string Summary) Compare(
        FeatureCase feature, EngineOutcome reference, EngineOutcome candidate,
        string referenceName = "V8", string candidateName = "ShoneJs")
    {
        if (!reference.ParseOk && !candidate.ParseOk)
        {
            var kind = BothAgreeWithSpec(feature, null) ? DivergenceKind.BothReject : DivergenceKind.ExpectationMiss;
            return (kind, $"both reject — {referenceName} {reference.ParseErrorClass}, {candidateName} {candidate.ParseErrorClass}");
        }

        if (reference.ParseOk != candidate.ParseOk)
        {
            var accepted = reference.ParseOk ? referenceName : candidateName;
            var rejected = reference.ParseOk ? candidateName : referenceName;
            var detail = reference.ParseOk ? candidate.ParseError : reference.ParseError;
            return (DivergenceKind.ParseDivergence, $"{accepted} parses, {rejected} rejects: {detail}");
        }

        if (!feature.IsRun) return (DivergenceKind.Match, "both parse");

        if (!reference.ExecOk && !candidate.ExecOk)
        {
            var sameClass = string.Equals(reference.ExecErrorClass, candidate.ExecErrorClass, StringComparison.Ordinal);
            var kind = sameClass ? DivergenceKind.Match : DivergenceKind.ErrorClassDivergence;
            return (kind, $"both throw — {referenceName} {reference.ExecErrorClass}, {candidateName} {candidate.ExecErrorClass}");
        }

        if (reference.ExecOk != candidate.ExecOk)
        {
            var thrower = reference.ExecOk ? candidateName : referenceName;
            var detail = reference.ExecOk ? candidate.ExecError : reference.ExecError;
            return (DivergenceKind.RuntimeDivergence, $"{thrower} throws at runtime: {detail}");
        }

        if (!string.Equals(reference.Result, candidate.Result, StringComparison.Ordinal))
            return (DivergenceKind.ResultDivergence,
                $"result differs — {referenceName} '{reference.Result}', {candidateName} '{candidate.Result}'");

        if (!BothAgreeWithSpec(feature, reference.Result))
            return (DivergenceKind.ExpectationMiss,
                $"engines agree but differ from spec — expected '{feature.Expected}', got '{reference.Result}'");

        return (DivergenceKind.Match, $"same result '{reference.Result}'");
    }

    private static bool BothAgreeWithSpec(FeatureCase feature, string? result) =>
        feature.Expected is null || string.Equals(feature.Expected, result, StringComparison.Ordinal);
}
