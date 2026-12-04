using System.Text.Json;
using System.Text.Json.Serialization;

namespace KeywordGraph.Web.Models;

public class JobInfo
{
    public string Id { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public int Articles { get; set; }
    public bool Demo { get; set; }
    public string Summary { get; set; } = "";
    public string? Error { get; set; }
    public string Log { get; set; } = "";
    public string CorpusName { get; set; } = "";
    public int? RunId { get; set; }
    public string? ImportError { get; set; }
    public bool IsRunning => Status is "Queued" or "Running";
}

public class FormDto
{
    [JsonPropertyName("form")] public string Form { get; set; } = "";
    [JsonPropertyName("lang")] public string Lang { get; set; } = "";
}

public class NodeDto
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("forms")] public List<FormDto> Forms { get; set; } = new();
    [JsonPropertyName("langs")] public List<string> Langs { get; set; } = new();
    [JsonPropertyName("degree")] public int Degree { get; set; }
    [JsonPropertyName("weighted_degree")] public double WeightedDegree { get; set; }
    [JsonPropertyName("betweenness")] public double? Betweenness { get; set; }
    [JsonPropertyName("community")] public int Community { get; set; }
    [JsonPropertyName("participation")] public double? Participation { get; set; }
    [JsonPropertyName("df")] public int Df { get; set; }
    public string LangKey => string.Join("+", Langs.OrderBy(x => x));
}

public class EdgeDto
{
    [JsonPropertyName("source")] public int Source { get; set; }
    [JsonPropertyName("target")] public int Target { get; set; }
    [JsonPropertyName("weight")] public double Weight { get; set; }
}

public class KeywordDto
{
    [JsonPropertyName("keyword")] public string Keyword { get; set; } = "";
    [JsonPropertyName("weight")] public double Weight { get; set; }
}

public class ArticleDto
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("lang")] public string Lang { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("author_keywords")] public List<string> AuthorKeywords { get; set; } = new();
    [JsonPropertyName("keywords")] public List<KeywordDto> Keywords { get; set; } = new();
}

public class AnalysisResult
{
    [JsonPropertyName("summary")] public Dictionary<string, JsonElement> Summary { get; set; } = new();
    [JsonPropertyName("articles")] public List<ArticleDto> Articles { get; set; } = new();
    [JsonPropertyName("nodes")] public List<NodeDto> Nodes { get; set; } = new();
    [JsonPropertyName("edges")] public List<EdgeDto> Edges { get; set; } = new();
    [JsonPropertyName("stage1")] public List<Dictionary<string, JsonElement>> Stage1 { get; set; } = new();
    [JsonPropertyName("stage2a")] public List<Dictionary<string, JsonElement>> Stage2a { get; set; } = new();
    [JsonPropertyName("stage2b")] public List<Dictionary<string, JsonElement>> Stage2b { get; set; } = new();
    [JsonPropertyName("end_to_end")] public List<Dictionary<string, JsonElement>> EndToEnd { get; set; } = new();
}

/// <summary>Допоміжні методи читання значень із динамічних рядків таблиць.</summary>
public static class Row
{
    public static double D(Dictionary<string, JsonElement> r, string key) =>
        r.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;

    public static string S(Dictionary<string, JsonElement> r, string key) =>
        r.TryGetValue(key, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString()) : "";

    public static string Show(JsonElement v, int decimals = 3) => v.ValueKind switch
    {
        JsonValueKind.Number => v.TryGetInt64(out var l) ? l.ToString() : v.GetDouble().ToString("F" + decimals, System.Globalization.CultureInfo.InvariantCulture),
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.True => "так",
        JsonValueKind.False => "ні",
        JsonValueKind.Null => "—",
        _ => v.ToString()
    };
}
