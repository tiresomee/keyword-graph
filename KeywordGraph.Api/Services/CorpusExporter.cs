using System.IO.Compression;
using System.Text;
using System.Text.Json;
using KeywordGraph.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace KeywordGraph.Api.Services;

/// <summary>Вивантаження даних: пакет корпусу (статті + метадані + результати) і вся база у CSV.</summary>
public class CorpusExporter
{
    private readonly AppDb _db;
    private readonly CorpusStore _store;
    public CorpusExporter(AppDb db, CorpusStore store) { _db = db; _store = store; }

    private static void AddCsv(ZipArchive zip, string path, IEnumerable<string> header, IEnumerable<IEnumerable<object?>> rows)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var s = entry.Open();
        Csv.Write(s, header, rows);
    }

    private static void AddText(ZipArchive zip, string path, string text)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var s = entry.Open();
        var b = new UTF8Encoding(false).GetBytes(text);
        s.Write(b, 0, b.Length);
    }

    private const string Readme = @"Пакет корпусу (Двомовний граф ключових слів)
=============================================

articles/        оригінальні файли статей (PDF/HTML/TXT). Якщо оригіналу вже немає, лежить очищений текст .txt з бази даних.
metadata.csv     назва, мова, рік, журнал, DOI, URL, авторські ключові слова, автори. Це можна редагувати в Excel
                 (у колонках keywords і authors значення розділяються символом «;»).
concepts.csv     еталонні поняття (якщо були завантажені)
pairs.csv        експертна розмітка пар понять (якщо була завантажена)
data/            таблиці з бази даних у CSV: статті, автори, співавторство, запуски
run_<N>/         результати запуску: поняття, ключові слова зі статей, ребра графа, метрики

Як повернутися до корпусу: на сторінці «База даних» -> «Імпорт корпусу з ZIP» -> оберіть цей файл.
Статті й метадані відновляться в папці корпусу; далі на сторінці «Новий аналіз» оберіть цей корпус
(можна одночасно додати нові статті) і запустіть аналіз.
";

    public async Task WriteCorpusZipAsync(Corpus corpus, bool allRuns, Stream output)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var folder = _store.FolderFor(corpus.Name);

        var arts = await _db.Articles.AsNoTracking().Where(a => a.CorpusId == corpus.Id).OrderBy(a => a.Id)
            .Select(a => new { a.Id, a.FileKey, a.Title, a.Lang, a.Year, Journal = a.Journal != null ? a.Journal.Name : "", a.Doi, a.Url, a.WordCount }).ToListAsync();
        var kws = (await _db.AuthorKeywords.AsNoTracking().Where(k => k.Article.CorpusId == corpus.Id)
            .Select(k => new { k.ArticleId, k.Form }).ToListAsync()).GroupBy(k => k.ArticleId).ToDictionary(g => g.Key, g => g.Select(x => x.Form).ToList());
        var auth = await _db.ArticleAuthors.AsNoTracking().Where(x => x.Article.CorpusId == corpus.Id).OrderBy(x => x.Position)
            .Select(x => new { x.ArticleId, x.AuthorId, x.Author.Name, x.Position }).ToListAsync();
        var authBy = auth.GroupBy(x => x.ArticleId).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Position).Select(x => x.Name).ToList());
        var runs = await _db.Runs.AsNoTracking().Where(r => r.CorpusId == corpus.Id).OrderBy(r => r.CreatedAt).ToListAsync();

        // оригінальні файли: спочатку папка корпусу, потім завдання (jobs/{id}/raw) — для статей, завантажених до появи постійної папки
        var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in CorpusStore.ArticleFiles(folder)) sources[Path.GetFileNameWithoutExtension(f)] = f;
        foreach (var r in runs.AsEnumerable().Reverse())
        {
            var raw = Path.Combine(_store.JobsDir, r.JobId, "raw");
            foreach (var f in CorpusStore.ArticleFiles(raw)) sources.TryAdd(Path.GetFileNameWithoutExtension(f), f);
        }

        var fileNameOf = new Dictionary<int, string>();
        int originals = 0, fromText = 0;
        foreach (var a in arts)
        {
            if (sources.TryGetValue(a.FileKey, out var src))
            {
                var name = Path.GetFileName(src);
                zip.CreateEntryFromFile(src, "articles/" + name, CompressionLevel.NoCompression);
                fileNameOf[a.Id] = name; originals++;
            }
            else
            {
                var text = await _db.Articles.AsNoTracking().Where(x => x.Id == a.Id).Select(x => x.Text).FirstOrDefaultAsync() ?? "";
                var name = a.FileKey + ".txt";
                AddText(zip, "articles/" + name, text);
                fileNameOf[a.Id] = name; fromText++;
            }
        }

        // metadata.csv — з бази (там усі правки, зроблені на сайті)
        AddCsv(zip, "metadata.csv", CorpusStore.MetaCols, arts.Select(a => (IEnumerable<object?>)new object?[]
        {
            fileNameOf[a.Id], a.Title, a.Lang, a.Year, a.Journal, a.Doi, a.Url,
            string.Join("; ", kws.GetValueOrDefault(a.Id) ?? new()), string.Join("; ", authBy.GetValueOrDefault(a.Id) ?? new()),
        }));
        foreach (var side in new[] { "concepts.csv", "pairs.csv" })
        {
            var p = Path.Combine(folder, side);
            if (File.Exists(p)) zip.CreateEntryFromFile(p, side, CompressionLevel.Optimal);
        }

        // таблиці
        AddCsv(zip, "data/articles.csv", new[] { "id", "file", "title", "lang", "year", "journal", "doi", "url", "words", "authors", "author_keywords" },
            arts.Select(a => (IEnumerable<object?>)new object?[]
            {
                a.Id, fileNameOf[a.Id], a.Title, a.Lang, a.Year, a.Journal, a.Doi, a.Url, a.WordCount,
                string.Join("; ", authBy.GetValueOrDefault(a.Id) ?? new()), string.Join("; ", kws.GetValueOrDefault(a.Id) ?? new()),
            }));
        AddCsv(zip, "data/article_authors.csv", new[] { "article_id", "file", "author_id", "author", "position" },
            auth.Select(x => (IEnumerable<object?>)new object?[] { x.ArticleId, fileNameOf.GetValueOrDefault(x.ArticleId), x.AuthorId, x.Name, x.Position }));
        var artBy = arts.ToDictionary(a => a.Id);
        var rows = auth.Select(x => new AuthorRow(x.ArticleId, artBy[x.ArticleId].Title, artBy[x.ArticleId].Year, artBy[x.ArticleId].Lang, x.AuthorId, x.Name, x.Position)).ToList();
        var graph = CoauthorGraph.Build(rows, 1, true);
        var nm = graph.Nodes.ToDictionary(n => n.Id, n => n.Name);
        AddCsv(zip, "data/authors.csv", new[] { "id", "name", "articles", "coauthors", "shared_articles_total", "component" },
            graph.Nodes.Select(n => (IEnumerable<object?>)new object?[] { n.Id, n.Name, n.Articles, n.Coauthors, n.SharedTotal, n.Component }));
        AddCsv(zip, "data/coauthor_edges.csv", new[] { "author_a", "author_b", "shared_articles", "articles" },
            graph.Edges.Select(e => (IEnumerable<object?>)new object?[] { nm[e.S], nm[e.T], e.W, string.Join(" | ", e.Articles.Select(x => x.Title)) }));
        AddCsv(zip, "data/runs.csv", new[] { "run", "job_id", "created_at", "extractor", "mode", "weight", "K", "embedder", "translator", "articles", "nodes", "edges", "communities", "modularity", "nmi" },
            runs.Select(r => (IEnumerable<object?>)new object?[] { r.Id, r.JobId, r.CreatedAt, r.Extractor, r.Mode, r.Weight, r.K, r.Embedder, r.Translator, r.ArticlesCount, r.NodesCount, r.EdgesCount, r.CommunitiesCount, r.Modularity, r.Nmi }));

        foreach (var r in (allRuns ? runs : runs.TakeLast(1)))
            await WriteRunAsync(zip, r, $"run_{r.Id}/");

        AddText(zip, "manifest.json", JsonSerializer.Serialize(new
        {
            format = "kwgraph-corpus", version = 1, corpus = corpus.Name, exportedAt = DateTime.UtcNow,
            articles = arts.Count, originalFiles = originals, textOnly = fromText, runs = runs.Count,
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        AddText(zip, "README.txt", Readme);
    }

    private async Task WriteRunAsync(ZipArchive zip, Run r, string dir)
    {
        var concepts = await _db.Concepts.AsNoTracking().Where(c => c.RunId == r.Id).OrderByDescending(c => c.WeightedDegree).ToListAsync();
        var forms = (await _db.ConceptForms.AsNoTracking().Where(f => f.Concept.RunId == r.Id).Select(f => new { f.ConceptId, f.Form, f.Lang }).ToListAsync())
            .GroupBy(f => f.ConceptId).ToDictionary(g => g.Key, g => string.Join(" | ", g.Select(x => $"{x.Form} ({x.Lang})")));
        AddCsv(zip, dir + "concepts.csv", new[] { "id", "label", "forms", "articles_df", "degree", "weighted_degree", "betweenness", "community", "participation" },
            concepts.Select(c => (IEnumerable<object?>)new object?[] { c.Id, c.Label, forms.GetValueOrDefault(c.Id), c.Df, c.Degree, c.WeightedDegree, c.Betweenness, c.Community, c.Participation }));
        var ek = await _db.ExtractedKeywords.AsNoTracking().Where(k => k.RunId == r.Id)
            .Select(k => new { File = k.Article.FileKey, k.Article.Title, Concept = k.Concept.Label, k.Form, k.Rank, k.Omega }).ToListAsync();
        AddCsv(zip, dir + "extracted_keywords.csv", new[] { "article_file", "article_title", "concept", "form", "rank", "omega" },
            ek.Select(k => (IEnumerable<object?>)new object?[] { k.File, k.Title, k.Concept, k.Form, k.Rank, k.Omega }));
        var ed = await _db.ConceptEdges.AsNoTracking().Where(e => e.RunId == r.Id)
            .Select(e => new { Source = e.Source.Label, Target = e.Target.Label, e.Weight, e.Count, e.Jaccard, e.Npmi, e.Cosine, e.Combined }).ToListAsync();
        AddCsv(zip, dir + "edges.csv", new[] { "source", "target", "weight", "count", "jaccard", "npmi", "cosine", "combined" },
            ed.Select(e => (IEnumerable<object?>)new object?[] { e.Source, e.Target, e.Weight, e.Count, e.Jaccard, e.Npmi, e.Cosine, e.Combined }));
        var mt = await _db.Metrics.AsNoTracking().Where(m => m.RunId == r.Id).OrderBy(m => m.Stage).ThenBy(m => m.Name).ToListAsync();
        AddCsv(zip, dir + "metrics.csv", new[] { "stage", "name", "variant", "precision", "recall", "f1" },
            mt.Select(m => (IEnumerable<object?>)new object?[] { m.Stage, m.Name, m.Variant, m.Precision, m.Recall, m.F1 }));
        AddText(zip, dir + "summary.json", r.SummaryJson);
    }

    /// <summary>Усі таблиці бази даних у CSV (для резервної копії й аналізу в Excel).</summary>
    public async Task WriteAllTablesZipAsync(bool withText, Stream output)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        AddCsv(zip, "Corpora.csv", new[] { "Id", "Name", "Domain", "CreatedAt" },
            (await _db.Corpora.AsNoTracking().ToListAsync()).Select(c => (IEnumerable<object?>)new object?[] { c.Id, c.Name, c.Domain, c.CreatedAt }));
        AddCsv(zip, "Journals.csv", new[] { "Id", "Name" },
            (await _db.Journals.AsNoTracking().ToListAsync()).Select(c => (IEnumerable<object?>)new object?[] { c.Id, c.Name }));
        var arts = await _db.Articles.AsNoTracking().Select(a => new { a.Id, a.CorpusId, a.JournalId, a.Title, a.Lang, a.Year, a.Doi, a.Url, a.FileKey, a.ContentHash, a.WordCount, a.CreatedAt, Text = withText ? a.Text : "" }).ToListAsync();
        AddCsv(zip, "Articles.csv", new[] { "Id", "CorpusId", "JournalId", "Title", "Lang", "Year", "Doi", "Url", "FileKey", "ContentHash", "WordCount", "CreatedAt", "Text" },
            arts.Select(a => (IEnumerable<object?>)new object?[] { a.Id, a.CorpusId, a.JournalId, a.Title, a.Lang, a.Year, a.Doi, a.Url, a.FileKey, a.ContentHash, a.WordCount, a.CreatedAt, a.Text }));
        AddCsv(zip, "AuthorKeywords.csv", new[] { "Id", "ArticleId", "Form" },
            (await _db.AuthorKeywords.AsNoTracking().ToListAsync()).Select(k => (IEnumerable<object?>)new object?[] { k.Id, k.ArticleId, k.Form }));
        AddCsv(zip, "Authors.csv", new[] { "Id", "Name", "NormKey" },
            (await _db.Authors.AsNoTracking().ToListAsync()).Select(k => (IEnumerable<object?>)new object?[] { k.Id, k.Name, k.NormKey }));
        AddCsv(zip, "ArticleAuthors.csv", new[] { "Id", "ArticleId", "AuthorId", "Position" },
            (await _db.ArticleAuthors.AsNoTracking().ToListAsync()).Select(k => (IEnumerable<object?>)new object?[] { k.Id, k.ArticleId, k.AuthorId, k.Position }));
        AddCsv(zip, "Runs.csv", new[] { "Id", "JobId", "CorpusId", "CreatedAt", "Extractor", "Mode", "Weight", "K", "Embedder", "Translator", "ArticlesCount", "NodesCount", "EdgesCount", "CommunitiesCount", "Modularity", "Nmi" },
            (await _db.Runs.AsNoTracking().ToListAsync()).Select(r => (IEnumerable<object?>)new object?[] { r.Id, r.JobId, r.CorpusId, r.CreatedAt, r.Extractor, r.Mode, r.Weight, r.K, r.Embedder, r.Translator, r.ArticlesCount, r.NodesCount, r.EdgesCount, r.CommunitiesCount, r.Modularity, r.Nmi }));
        AddCsv(zip, "Concepts.csv", new[] { "Id", "RunId", "LocalIndex", "Label", "Df", "Degree", "WeightedDegree", "Betweenness", "Community", "Participation" },
            (await _db.Concepts.AsNoTracking().ToListAsync()).Select(c => (IEnumerable<object?>)new object?[] { c.Id, c.RunId, c.LocalIndex, c.Label, c.Df, c.Degree, c.WeightedDegree, c.Betweenness, c.Community, c.Participation }));
        AddCsv(zip, "ConceptForms.csv", new[] { "Id", "ConceptId", "Form", "Lang" },
            (await _db.ConceptForms.AsNoTracking().ToListAsync()).Select(c => (IEnumerable<object?>)new object?[] { c.Id, c.ConceptId, c.Form, c.Lang }));
        AddCsv(zip, "ExtractedKeywords.csv", new[] { "Id", "RunId", "ArticleId", "ConceptId", "Form", "Rank", "Omega" },
            (await _db.ExtractedKeywords.AsNoTracking().ToListAsync()).Select(c => (IEnumerable<object?>)new object?[] { c.Id, c.RunId, c.ArticleId, c.ConceptId, c.Form, c.Rank, c.Omega }));
        AddCsv(zip, "CandidateScores.csv", new[] { "Id", "RunId", "ArticleId", "Form", "Freq", "RNorm" },
            (await _db.CandidateScores.AsNoTracking().ToListAsync()).Select(c => (IEnumerable<object?>)new object?[] { c.Id, c.RunId, c.ArticleId, c.Form, c.Freq, c.RNorm }));
        AddCsv(zip, "ConceptEdges.csv", new[] { "Id", "RunId", "SourceId", "TargetId", "Weight", "Count", "Jaccard", "Npmi", "Cosine", "Combined" },
            (await _db.ConceptEdges.AsNoTracking().ToListAsync()).Select(c => (IEnumerable<object?>)new object?[] { c.Id, c.RunId, c.SourceId, c.TargetId, c.Weight, c.Count, c.Jaccard, c.Npmi, c.Cosine, c.Combined }));
        AddCsv(zip, "Metrics.csv", new[] { "Id", "RunId", "Stage", "Name", "Variant", "Precision", "Recall", "F1" },
            (await _db.Metrics.AsNoTracking().ToListAsync()).Select(c => (IEnumerable<object?>)new object?[] { c.Id, c.RunId, c.Stage, c.Name, c.Variant, c.Precision, c.Recall, c.F1 }));
        AddText(zip, "README.txt", "Усі таблиці бази даних KeywordGraph у форматі CSV (UTF-8). Дані для відновлення корпусу — це експорт корпусу (сторінка «База даних»). Тут — повний зріз для аналізу й архіву.");
    }
}
