using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using KeywordGraph.Web.Models;
using Microsoft.AspNetCore.Components.Forms;

namespace KeywordGraph.Web.Services;

public class UploadFile
{
    /// <summary>Ім'я файлу, як його вибрав користувач.</summary>
    public string Name { get; set; } = "";
    public long Size { get; set; }
    /// <summary>Тимчасовий файл на сервері сайту: вміст прочитано з браузера одразу після вибору.</summary>
    public string LocalPath { get; set; } = "";
    /// <summary>auto | uk | en</summary>
    public string Lang { get; set; } = "auto";
}

public class AnalysisForm
{
    public int K { get; set; } = 5;
    public string Method { get; set; } = "auto";
    public string Mode { get; set; } = "auto";
    public string Weight { get; set; } = "auto";
    public string CorpusName { get; set; } = "Комп'ютерні науки";
    public string? CorpusFolder { get; set; }
    public string Embedder { get; set; } = "auto";
    public string Translator { get; set; } = "auto";
    public double EdgeBudget { get; set; } = 2.5;
    public string Community { get; set; } = "louvain";
}

/// <summary>Клієнт ASP.NET Core API (так само, як MaterialsService у вашому Blazor-проєкті).</summary>
public class AnalysisService
{
    public const long MaxFileBytes = 100L * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private readonly HttpClient _http;
    private readonly string _publicUrl;

    public AnalysisService(HttpClient http, IConfiguration cfg)
    {
        _http = http;
        _publicUrl = (cfg["Api:PublicUrl"] ?? cfg["Api:BaseUrl"] ?? "http://localhost:5100").TrimEnd('/');
    }

    /// <summary>Посилання для завантаження файлу результату (відкривається браузером).</summary>
    public string FileUrl(string id, string name) => $"{_publicUrl}/api/analysis/{id}/files/{name}";
    public string ZipUrl(string id) => $"{_publicUrl}/api/analysis/{id}/zip";
    /// <summary>Пакет корпусу (ZIP): статті, metadata.csv, таблиці, результати.</summary>
    public string CorpusExportUrl(int corpusId, bool allRuns = false) => $"{_publicUrl}/api/corpora/{corpusId}/export?allRuns={(allRuns ? "true" : "false")}";
    /// <summary>Усі таблиці БД у CSV (ZIP).</summary>
    public string DbExportUrl(bool withText = false) => $"{_publicUrl}/api/db/export?withText={(withText ? "true" : "false")}";

    public async Task<string> StartAsync(AnalysisForm f, IEnumerable<UploadFile> files, UploadFile? concepts, bool demo, UploadFile? metadata = null, UploadFile? pairs = null)
    {
        using var content = new MultipartFormDataContent();
        if (!demo)
        {
            foreach (var u in files)
            {
                content.Add(new StreamContent(System.IO.File.OpenRead(u.LocalPath)), "Articles", u.Name);
                content.Add(new StringContent(u.Lang), "Languages");
            }
            if (concepts != null)
                content.Add(new StreamContent(System.IO.File.OpenRead(concepts.LocalPath)), "Concepts", concepts.Name);
            if (pairs != null)
                content.Add(new StreamContent(System.IO.File.OpenRead(pairs.LocalPath)), "Pairs", pairs.Name);
            if (metadata != null)
                content.Add(new StreamContent(System.IO.File.OpenRead(metadata.LocalPath)), "Metadata", metadata.Name);
        }
        content.Add(new StringContent(f.CorpusName ?? ""), "CorpusName");
        if (!string.IsNullOrEmpty(f.CorpusFolder)) content.Add(new StringContent(f.CorpusFolder), "CorpusFolder");
        content.Add(new StringContent(demo ? "true" : "false"), "UseDemo");
        content.Add(new StringContent(f.K.ToString(CultureInfo.InvariantCulture)), "K");
        content.Add(new StringContent(f.Method), "Method");
        content.Add(new StringContent(f.Mode), "Mode");
        content.Add(new StringContent(f.Weight), "Weight");
        content.Add(new StringContent(f.Embedder), "Embedder");
        content.Add(new StringContent(f.Translator), "Translator");
        content.Add(new StringContent(f.EdgeBudget.ToString(CultureInfo.InvariantCulture)), "EdgeBudget");
        content.Add(new StringContent(f.Community), "Community");

        using var resp = await _http.PostAsync("api/analysis", content);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            string msg = body;
            try { using var d = JsonDocument.Parse(body); if (d.RootElement.TryGetProperty("error", out var e)) msg = e.GetString() ?? body; } catch { /* не JSON */ }
            throw new InvalidOperationException($"API: {(int)resp.StatusCode} {msg}");
        }
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("id").GetString()!;
    }

    public async Task<JobInfo?> GetJobAsync(string id)
    {
        using var resp = await _http.GetAsync($"api/analysis/{id}");
        if (!resp.IsSuccessStatusCode) return null;
        return JsonSerializer.Deserialize<JobInfo>(await resp.Content.ReadAsStringAsync(), Json);
    }

    public async Task<AnalysisResult?> GetResultAsync(string id)
    {
        using var resp = await _http.GetAsync($"api/analysis/{id}/result");
        if (!resp.IsSuccessStatusCode) return null;
        return JsonSerializer.Deserialize<AnalysisResult>(await resp.Content.ReadAsStringAsync(), Json);
    }

    public async Task<List<JobInfo>> ListAsync()
    {
        using var resp = await _http.GetAsync("api/analysis");
        if (!resp.IsSuccessStatusCode) return new();
        return JsonSerializer.Deserialize<List<JobInfo>>(await resp.Content.ReadAsStringAsync(), Json) ?? new();
    }

    public async Task<bool> DeleteAsync(string id)
    {
        using var resp = await _http.DeleteAsync($"api/analysis/{id}");
        return resp.IsSuccessStatusCode;
    }

    // ----- база даних -----
    private async Task<T?> GetAsync<T>(string url)
    {
        using var resp = await _http.GetAsync(url);
        if (!resp.IsSuccessStatusCode) return default;
        return JsonSerializer.Deserialize<T>(await resp.Content.ReadAsStringAsync(), Json);
    }

    private static string Q(params (string Key, object? Val)[] p) =>
        string.Join("&", p.Where(x => x.Val != null && x.Val.ToString() != "").Select(x =>
            x.Key + "=" + Uri.EscapeDataString(Convert.ToString(x.Val, CultureInfo.InvariantCulture) ?? "")));

    public Task<StatsDto?> GetStatsAsync() => GetAsync<StatsDto>("api/db/stats");
    public async Task<List<CorpusDto>> GetCorporaAsync() => await GetAsync<List<CorpusDto>>("api/corpora") ?? new();
    public async Task<List<JournalDto>> GetJournalsAsync() => await GetAsync<List<JournalDto>>("api/journals") ?? new();
    public async Task<List<RunRow>> GetRunsAsync() => await GetAsync<List<RunRow>>("api/runs") ?? new();
    public async Task<List<CorpusFolder>> GetCorpusFoldersAsync() => await GetAsync<List<CorpusFolder>>("api/analysis/corpus-folders") ?? new();

    public Task<Paged<ArticleRow>?> GetArticlesAsync(int? corpusId, string? lang, int? year, int? journalId, string? q, int page, int pageSize) =>
        GetAsync<Paged<ArticleRow>>("api/articles?" + Q(("corpusId", corpusId), ("lang", lang), ("year", year), ("journalId", journalId), ("q", q), ("page", page), ("pageSize", pageSize)));

    public Task<ArticleDetail?> GetArticleAsync(int id, int? runId) =>
        GetAsync<ArticleDetail>($"api/articles/{id}?" + Q(("runId", runId)));

    public Task<Paged<ConceptRow>?> GetConceptsAsync(int runId, string? q, string? lang, int page, int pageSize) =>
        GetAsync<Paged<ConceptRow>>("api/concepts?" + Q(("runId", runId), ("q", q), ("lang", lang), ("page", page), ("pageSize", pageSize)));

    public Task<ConceptDetail?> GetConceptAsync(int id) => GetAsync<ConceptDetail>($"api/concepts/{id}");
    public Task<ExampleDto?> GetExampleAsync(int runId, int a, int b) => GetAsync<ExampleDto>($"api/methodology/example?runId={runId}&a={a}&b={b}");

    public async Task<List<MetricDb>> GetMetricsAsync(int runId) => await GetAsync<List<MetricDb>>($"api/runs/{runId}/metrics") ?? new();
    public Task<Dictionary<string, JsonElement>?> GetRunSummaryAsync(int runId) => GetAsync<Dictionary<string, JsonElement>>($"api/runs/{runId}/summary");

    public Task<GraphDb?> GetGraphAsync(int runId, double minWeight, int maxEdges) =>
        GetAsync<GraphDb>($"api/runs/{runId}/graph?" + Q(("minWeight", minWeight), ("maxEdges", maxEdges)));
    public Task<FreqDto?> GetFrequencyAsync(int runId, int top, string? lang) =>
        GetAsync<FreqDto>($"api/runs/{runId}/frequency?" + Q(("top", top), ("lang", lang)));

    public async Task<bool> DeleteRunAsync(int id)
    {
        using var resp = await _http.DeleteAsync($"api/runs/{id}");
        return resp.IsSuccessStatusCode;
    }

    // ----- збереження, імпорт, автори -----
    private static async Task<string> ErrorOf(HttpResponseMessage resp)
    {
        var body = await resp.Content.ReadAsStringAsync();
        try { using var d = JsonDocument.Parse(body); if (d.RootElement.TryGetProperty("error", out var e)) return e.GetString() ?? body; } catch { /* не JSON */ }
        return $"{(int)resp.StatusCode} {body}";
    }

    public async Task<ImportResultDto> ImportCorpusAsync(UploadFile zip, string? name)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StreamContent(System.IO.File.OpenRead(zip.LocalPath)), "file", zip.Name);
        if (!string.IsNullOrWhiteSpace(name)) content.Add(new StringContent(name), "name");
        using var resp = await _http.PostAsync("api/corpora/import", content);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(await ErrorOf(resp));
        return JsonSerializer.Deserialize<ImportResultDto>(await resp.Content.ReadAsStringAsync(), Json)!;
    }

    public async Task DeleteCorpusAsync(int id, bool deleteFiles)
    {
        using var resp = await _http.DeleteAsync($"api/corpora/{id}?deleteFiles={(deleteFiles ? "true" : "false")}");
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(await ErrorOf(resp));
    }

    public async Task<ExtractAuthorsResult> ExtractAuthorsAsync(int corpusId, bool overwrite)
    {
        using var resp = await _http.PostAsync($"api/corpora/{corpusId}/extract-authors?overwrite={(overwrite ? "true" : "false")}", null);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(await ErrorOf(resp));
        return JsonSerializer.Deserialize<ExtractAuthorsResult>(await resp.Content.ReadAsStringAsync(), Json)!;
    }

    public Task<CoGraphDto?> GetAuthorsGraphAsync(int? corpusId, int minShared, bool includeIsolated) =>
        GetAsync<CoGraphDto>("api/authors/graph?" + Q(("corpusId", corpusId), ("minShared", minShared), ("includeIsolated", includeIsolated ? "true" : "false")));

    public Task<AuthorDetailDto?> GetAuthorAsync(int id) => GetAsync<AuthorDetailDto>($"api/authors/{id}");

    public async Task MergeAuthorsAsync(int fromId, int toId)
    {
        using var resp = await _http.PostAsJsonAsync("api/authors/merge", new { fromId, toId });
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(await ErrorOf(resp));
    }

    public async Task RenameAuthorAsync(int id, string name)
    {
        using var resp = await _http.PutAsJsonAsync($"api/authors/{id}", new { name });
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(await ErrorOf(resp));
    }

    public async Task EditArticleAsync(int id, ArticleEditDto edit)
    {
        using var resp = await _http.PutAsJsonAsync($"api/articles/{id}", edit);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(await ErrorOf(resp));
    }
}
