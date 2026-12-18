namespace ShoneHtml.JsDiff;

/// <summary>One JavaScript probe in the feature library.</summary>
public sealed class FeatureCase
{
    public string Id { get; set; } = "";
    public string Group { get; set; } = "";
    public string Feature { get; set; } = "";
    public string Era { get; set; } = "";
    public string Mode { get; set; } = "parse";
    public string Surface { get; set; } = "core";
    public string Source { get; set; } = "";
    public string? Expected { get; set; }
    public string? Note { get; set; }

    public bool IsRun => string.Equals(Mode, "run", StringComparison.OrdinalIgnoreCase);
    public bool NeedsDom => string.Equals(Surface, "dom", StringComparison.OrdinalIgnoreCase);
}

public sealed class CorpusDocument
{
    public int Version { get; set; }
    public string Description { get; set; } = "";
    public List<FeatureCase> Cases { get; set; } = [];
}

/// <summary>Normalized outcome of running one probe on one engine.</summary>
public sealed record EngineOutcome
{
    public bool ParseOk { get; init; }
    public string? ParseErrorClass { get; init; }
    public string? ParseError { get; init; }
    public bool ExecAttempted { get; init; }
    public bool ExecOk { get; init; }
    public string? ExecErrorClass { get; init; }
    public string? ExecError { get; init; }
    public string? Result { get; init; }

    public static EngineOutcome Parsed(bool run) => new() { ParseOk = true, ExecAttempted = run };
    public static EngineOutcome ParseFailure(string errorClass, string message) =>
        new() { ParseOk = false, ParseErrorClass = errorClass, ParseError = message };

    public string ParseDisplay => ParseOk ? "OK" : $"{ParseErrorClass}: {ParseError}";
    public string ExecDisplay => !ExecAttempted ? "n/a"
        : ExecOk ? Result ?? "undefined"
        : $"{ExecErrorClass}: {ExecError}";
}

public enum DivergenceKind
{
    Match,
    BothReject,
    ParseDivergence,
    RuntimeDivergence,
    ResultDivergence,
    ErrorClassDivergence,
    ExpectationMiss
}

/// <summary>One probe measured on all three engines, with each alternative compared against V8.</summary>
public sealed record CaseResult(
    FeatureCase Case,
    EngineOutcome V8,
    EngineOutcome ShoneJs,
    EngineOutcome Jaunt,
    DivergenceKind Kind,
    DivergenceKind ShoneJsVsV8,
    DivergenceKind JauntVsV8,
    string Summary)
{
    public bool IsDivergence => IsDivergent(Kind);
    public bool ShoneJsDiverges => IsDivergent(ShoneJsVsV8);
    public bool JauntDiverges => IsDivergent(JauntVsV8);

    public static bool IsDivergent(DivergenceKind kind) => kind is
        DivergenceKind.ParseDivergence or DivergenceKind.RuntimeDivergence
        or DivergenceKind.ResultDivergence or DivergenceKind.ErrorClassDivergence;
}

public sealed class DiffReport
{
    public DateTime GeneratedAtUtc { get; set; }
    public string V8Version { get; set; } = "";
    public string ShoneJsVersion { get; set; } = "";
    public string JauntVersion { get; set; } = "";
    public string CorpusDescription { get; set; } = "";
    public List<CaseResult> Results { get; } = [];

    public int Total => Results.Count;
    public int Divergences => Results.Count(r => r.IsDivergence);
    public int ExpectationMisses => Results.Count(r => r.Kind == DivergenceKind.ExpectationMiss);
    public int Matches => Results.Count(r => r.Kind == DivergenceKind.Match);
    public int BothRejects => Results.Count(r => r.Kind == DivergenceKind.BothReject);

    public int ShoneJsDivergences => Results.Count(r => r.ShoneJsDiverges);
    public int JauntDivergences => Results.Count(r => r.JauntDiverges);
    public int JauntParseDivergences => Results.Count(r => r.JauntVsV8 == DivergenceKind.ParseDivergence);
    public int JauntRuntimeDivergences => Results.Count(r => r.JauntVsV8 == DivergenceKind.RuntimeDivergence);
    public int JauntResultDivergences => Results.Count(r => r.JauntVsV8 == DivergenceKind.ResultDivergence);
    public int JauntErrorClassDivergences => Results.Count(r => r.JauntVsV8 == DivergenceKind.ErrorClassDivergence);

    public IReadOnlyDictionary<DivergenceKind, int> Counts => Results
        .GroupBy(r => r.Kind)
        .ToDictionary(g => g.Key, g => g.Count());

    public IReadOnlyDictionary<DivergenceKind, int> JauntVsV8Counts => Results
        .GroupBy(r => r.JauntVsV8)
        .ToDictionary(g => g.Key, g => g.Count());

    public IReadOnlyDictionary<DivergenceKind, int> ShoneJsVsV8Counts => Results
        .GroupBy(r => r.ShoneJsVsV8)
        .ToDictionary(g => g.Key, g => g.Count());
}
