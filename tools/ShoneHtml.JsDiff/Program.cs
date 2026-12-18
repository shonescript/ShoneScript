using ShoneHtml.JsDiff;

var options = ParseOptions(args);
if (options.Help)
{
    PrintUsage();
    return;
}

var corpusPath = ResolvePath(options.CorpusPath, "corpus/features.json");
var shimPath = ResolvePath(options.ShimPath, "corpus/dom-shim.js");
var (corpus, shim) = CorpusLoader.Load(corpusPath, shimPath);

var selected = corpus.Cases.Where(c =>
    string.IsNullOrWhiteSpace(options.Filter) ||
    c.Id.Contains(options.Filter, StringComparison.OrdinalIgnoreCase) ||
    c.Group.Contains(options.Filter, StringComparison.OrdinalIgnoreCase) ||
    c.Feature.Contains(options.Filter, StringComparison.OrdinalIgnoreCase) ||
    c.Era.Contains(options.Filter, StringComparison.OrdinalIgnoreCase)).ToList();

if (selected.Count == 0)
{
    Console.Error.WriteLine($"No probes matched filter '{options.Filter}'.");
    return;
}

Console.WriteLine($"Loaded {selected.Count}/{corpus.Cases.Count} probes from {corpusPath}");
Console.WriteLine("Engines: ClearScript V8 / ShoneJs / Jaunt (V8 is the reference)");

if (!options.Quiet)
    Console.WriteLine("Running (fresh engine instance per probe)...");

var report = new DiffRunner(() => new V8EngineAdapter(), () => new ShoneJsEngineAdapter(), () => new JauntEngineAdapter())
    .Run(selected, shim, result =>
    {
        if (!options.Quiet && result.IsDivergence)
            Console.WriteLine($"  [{result.Kind}] {result.Case.Id}: {result.Summary}");
    });
report.CorpusDescription = corpus.Description;

var markdownPath = ResolveOutput(options.MarkdownPath, "reports/unified-diff.md");
var jsonPath = ResolveOutput(options.JsonPath, "reports/unified-diff.json");
ReportWriter.WriteMarkdown(report, markdownPath);
ReportWriter.WriteJson(report, jsonPath);
ReportWriter.WriteConsole(report);
Console.WriteLine();
Console.WriteLine($"Markdown: {markdownPath}");
Console.WriteLine($"JSON:     {jsonPath}");

static string ResolvePath(string? explicitPath, string fallback)
{
    var candidate = string.IsNullOrWhiteSpace(explicitPath) ? fallback : explicitPath;
    if (File.Exists(candidate)) return Path.GetFullPath(candidate);
    var fromBase = Path.Combine(AppContext.BaseDirectory, candidate);
    if (File.Exists(fromBase)) return fromBase;
    throw new FileNotFoundException($"Could not find '{candidate}' (also tried '{fromBase}').");
}

static string ResolveOutput(string? explicitPath, string fallback)
{
    var candidate = string.IsNullOrWhiteSpace(explicitPath) ? fallback : explicitPath;
    return Path.GetFullPath(Path.IsPathRooted(candidate)
        ? candidate
        : Path.Combine(AppContext.BaseDirectory, "..", "..", "..", candidate));
}

static CliOptions ParseOptions(string[] argv)
{
    var result = new CliOptions();
    for (var i = 0; i < argv.Length; i++)
    {
        switch (argv[i])
        {
            case "-h" or "--help": result.Help = true; break;
            case "-q" or "--quiet": result.Quiet = true; break;
            case "--corpus" when i + 1 < argv.Length: result.CorpusPath = argv[++i]; break;
            case "--shim" when i + 1 < argv.Length: result.ShimPath = argv[++i]; break;
            case "--filter" when i + 1 < argv.Length: result.Filter = argv[++i]; break;
            case "--md" when i + 1 < argv.Length: result.MarkdownPath = argv[++i]; break;
            case "--json" when i + 1 < argv.Length: result.JsonPath = argv[++i]; break;
            default:
                Console.Error.WriteLine($"Unknown option or missing value: {argv[i]}");
                result.Help = true;
                break;
        }
    }
    return result;
}

static void PrintUsage()
{
    Console.WriteLine("""
        ShoneHtml.JsDiff — compare ClearScriptV8, ShoneJs and Jaunt JavaScript support.

        Usage:
          dotnet run -c Release -- [options]

        Options:
          --corpus <path>   Feature manifest (default: corpus/features.json)
          --shim <path>     DOM shim injected into HTML5 probes (default: corpus/dom-shim.js)
          --filter <text>   Only run probes whose id/group/feature/era contains <text>
          --md <path>       Markdown report (default: reports/unified-diff.md)
          --json <path>     JSON report (default: reports/unified-diff.json)
          -q, --quiet       Suppress per-divergence console lines
          -h, --help        Show this help
        """);
}

internal sealed class CliOptions
{
    public bool Help { get; set; }
    public bool Quiet { get; set; }
    public string? CorpusPath { get; set; }
    public string? ShimPath { get; set; }
    public string? Filter { get; set; }
    public string? MarkdownPath { get; set; }
    public string? JsonPath { get; set; }
}
