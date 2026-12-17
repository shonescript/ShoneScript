using System.Text;
using System.Text.Json;

namespace ShoneHtml.JsDiff;

public static class CorpusLoader
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static (CorpusDocument Corpus, string Shim) Load(string corpusPath, string shimPath)
    {
        var document = JsonSerializer.Deserialize<CorpusDocument>(File.ReadAllText(corpusPath), Options)
            ?? throw new InvalidDataException($"Corpus is empty: {corpusPath}");
        if (document.Cases.Count == 0) throw new InvalidDataException($"Corpus has no cases: {corpusPath}");
        using var shim = new StreamReader(shimPath, new UTF8Encoding(true, true), detectEncodingFromByteOrderMarks: false);
        return (document, shim.ReadToEnd());
    }

    public static string BuildSource(FeatureCase feature, string shim) =>
        feature.NeedsDom ? shim + Environment.NewLine + feature.Source : feature.Source;
}
