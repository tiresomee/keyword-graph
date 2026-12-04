using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KeywordGraph.Api.Data;
using KeywordGraph.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace KeywordGraph.Api.Services;

/// <summary>Переносить result.json (результат Python-рушія) у реляційну БД.</summary>
public class ResultImporter
{
    private readonly AppDb _db;
    private readonly AuthorService _authors;
    private readonly ILogger<ResultImporter> _log;

    public ResultImporter(AppDb db, AuthorService authors, ILogger<ResultImporter> log)
    {
        _db = db;
        _authors = authors;
        _log = log;
    }

    private static string Hash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string Str(JsonElement e, string name, string def = "") =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? def : def;

    private static double Num(JsonElement e, string name, double def = 0) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : def;

    private static double? NumOrNull(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static int Int(JsonElement e, string name, int def = 0) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : def;

    /// <summary>Читає metadata.csv (file_name або file, title, year, journal, doi, url, keywords, authors) → за ім'ям файлу без розширення.</summary>
    private static Dictionary<string, Dictionary<string, string>> ReadMetadata(string? path)
    {
        var res = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return res;
        var (_, rows) = Csv.Read(File.ReadAllText(path, Encoding.UTF8));
        foreach (var row in rows)
        {
            var fn = row.GetValueOrDefault("file_name");
            if (string.IsNullOrWhiteSpace(fn)) fn = row.GetValueOrDefault("file");
            if (!string.IsNullOrWhiteSpace(fn)) res[Path.GetFileNameWithoutExtension(fn.Trim())] = row;
        }
        return res;
    }

    private static List<string> AuthorsOf(JsonElement a, Func<string, string> meta)
    {
        var fromMeta = AuthorNames.Split(meta("authors"));
        if (fromMeta.Count > 0) return fromMeta;
        var list = new List<string>();
        if (a.TryGetProperty("authors", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var n in arr.EnumerateArray()) if (n.ValueKind == JsonValueKind.String) list.Add(n.GetString() ?? "");
        return list;
    }

    private async Task SetAuthorsFromResultAsync(int articleId, JsonElement a, Func<string, string> meta)
    {
        var names = AuthorsOf(a, meta);
        if (names.Count > 0) await _authors.SetAuthorsAsync(articleId, names);
    }

    /// <summary>Стаття вже є в базі (той самий текст): порожні поля доповнюються з metadata.csv, а авторів
    /// додаємо, якщо їх ще не було. Значення, які вже є (в т.ч. виправлені вручну на сайті), не перезаписуються.</summary>
    private async Task FillMissingAsync(int articleId, JsonElement a, Func<string, string> meta, Dictionary<string, int> journals, (string Text, string Hash)? newText)
    {
        var art = await _db.Articles.FirstOrDefaultAsync(x => x.Id == articleId);
        if (art == null) return;
        bool changed = false;
        if (newText is { } nt && art.ContentHash != nt.Hash)
        {
            art.Text = nt.Text; art.ContentHash = nt.Hash;
            art.WordCount = nt.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            changed = true;
        }
        if (art.Year == null && int.TryParse(meta("year"), out var y) && y > 1900 && y < 2100) { art.Year = y; changed = true; }
        if (string.IsNullOrEmpty(art.Doi) && meta("doi").Length > 0) { art.Doi = meta("doi"); changed = true; }
        if (string.IsNullOrEmpty(art.Url) && meta("url").Length > 0) { art.Url = meta("url"); changed = true; }
        var jname = meta("journal").Trim();
        if (art.JournalId == null && jname.Length > 0)
        {
            if (!journals.TryGetValue(jname, out var jid))
            {
                var j = new Journal { Name = jname };
                _db.Journals.Add(j);
                await _db.SaveChangesAsync();
                journals[jname] = j.Id; jid = j.Id;
            }
            art.JournalId = jid; changed = true;
        }
        if (changed) await _db.SaveChangesAsync();
        if (!await _authors.HasAuthorsAsync(articleId)) await SetAuthorsFromResultAsync(articleId, a, meta);
    }

    public async Task<int> ImportAsync(JobInfo job, string resultJsonPath, string corpusName, string? metadataPath)
    {
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(resultJsonPath));
        var root = doc.RootElement;
        var summary = root.GetProperty("summary");
        var meta = ReadMetadata(metadataPath);

        // 1. корпус
        var corpus = await _db.Corpora.FirstOrDefaultAsync(c => c.Name == corpusName);
        if (corpus == null)
        {
            corpus = new Corpus { Name = corpusName, Domain = corpusName };
            _db.Corpora.Add(corpus);
            await _db.SaveChangesAsync();
        }

        // 2. статті (дублі за хешем тексту не створюються)
        var existing = await _db.Articles.Where(a => a.CorpusId == corpus.Id).Select(a => new { a.Id, a.ContentHash, a.FileKey }).ToListAsync();
        var byHash = existing.ToDictionary(a => a.ContentHash, a => a.Id);
        var byKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in existing) byKey.TryAdd(e.FileKey, e.Id);
        var journals = await _db.Journals.ToDictionaryAsync(j => j.Name, j => j.Id);
        var articleIds = new Dictionary<string, int>();   // id у рушії → Article.Id

        foreach (var a in root.GetProperty("articles").EnumerateArray())
        {
            var key = Str(a, "id");
            var text = Str(a, "text");
            var hash = Hash(text);
            meta.TryGetValue(key, out var m);
            string Meta(string k) => m != null && m.TryGetValue(k, out var v) ? v : "";

            if (byHash.TryGetValue(hash, out var exId))
            {
                articleIds[key] = exId;
                await FillMissingAsync(exId, a, Meta, journals, null);
                continue;
            }
            // той самий файл, але текст інший (рушій оновили й очищення змінилося): оновлюємо текст, а не створюємо дубль
            if (byKey.TryGetValue(key, out var sameFile))
            {
                articleIds[key] = sameFile;
                await FillMissingAsync(sameFile, a, Meta, journals, (text, hash));
                byHash[hash] = sameFile;
                continue;
            }

            int? journalId = null;
            var jname = Meta("journal").Trim();
            if (jname.Length > 0)
            {
                if (!journals.TryGetValue(jname, out var jid))
                {
                    var j = new Journal { Name = jname };
                    _db.Journals.Add(j);
                    await _db.SaveChangesAsync();
                    journals[jname] = j.Id;
                    jid = j.Id;
                }
                journalId = jid;
            }

            var title = Meta("title");
            if (title.Length == 0) title = Str(a, "title", key);
            int? year = int.TryParse(Meta("year"), out var y) && y > 1900 && y < 2100 ? y : null;

            var art = new Article
            {
                CorpusId = corpus.Id,
                JournalId = journalId,
                Title = title.Length > 1000 ? title[..1000] : title,
                Lang = Str(a, "lang", "en"),
                Year = year,
                Doi = Meta("doi") is { Length: > 0 } d ? d : null,
                Url = Meta("url") is { Length: > 0 } u ? u : null,
                FileKey = key.Length > 300 ? key[..300] : key,
                ContentHash = hash,
                Text = text,
                WordCount = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length,
            };
            if (a.TryGetProperty("author_keywords", out var akw))
                foreach (var k in akw.EnumerateArray())
                    art.AuthorKeywords.Add(new AuthorKeyword { Form = (k.GetString() ?? "").Trim() });
            _db.Articles.Add(art);
            await _db.SaveChangesAsync();
            byHash[hash] = art.Id;
            articleIds[key] = art.Id;
            await SetAuthorsFromResultAsync(art.Id, a, Meta);
        }

        // 3. запуск
        var run = new Run
        {
            JobId = job.Id,
            CorpusId = corpus.Id,
            Extractor = Str(summary, "extractor"),
            Mode = Str(summary, "mode"),
            Weight = Str(summary, "weight"),
            K = Int(summary, "K"),
            Embedder = Str(summary, "embedder"),
            Translator = Str(summary, "translator"),
            ArticlesCount = Int(root, "n_articles"),
            NodesCount = Int(summary, "nodes"),
            EdgesCount = Int(summary, "edges"),
            CommunitiesCount = Int(summary, "communities"),
            Modularity = NumOrNull(summary, "modularity_Q"),
            Nmi = NumOrNull(summary, "NMI(communities, gold topics)"),
            SummaryJson = summary.GetRawText(),
        };
        _db.Runs.Add(run);
        await _db.SaveChangesAsync();

        // 4. поняття і мовні форми
        var concepts = new Dictionary<int, Concept>();
        foreach (var n in root.GetProperty("nodes").EnumerateArray())
        {
            var c = new Concept
            {
                RunId = run.Id,
                LocalIndex = Int(n, "id"),
                Label = Str(n, "label"),
                Df = Int(n, "df"),
                Degree = Int(n, "degree"),
                WeightedDegree = Num(n, "weighted_degree"),
                Betweenness = Num(n, "betweenness"),
                Community = Int(n, "community", -1),
                Participation = Num(n, "participation"),
            };
            foreach (var f in n.GetProperty("forms").EnumerateArray())
                c.Forms.Add(new ConceptForm { Form = Str(f, "form"), Lang = Str(f, "lang") });
            concepts[c.LocalIndex] = c;
        }
        _db.Concepts.AddRange(concepts.Values);
        await _db.SaveChangesAsync();

        // 5. відібрані ключові слова й кандидати
        var kws = new List<ExtractedKeyword>();
        var cands = new List<CandidateScore>();
        foreach (var a in root.GetProperty("articles").EnumerateArray())
        {
            if (!articleIds.TryGetValue(Str(a, "id"), out var aid)) continue;
            foreach (var k in a.GetProperty("keywords").EnumerateArray())
            {
                if (!concepts.TryGetValue(Int(k, "concept"), out var c)) continue;
                kws.Add(new ExtractedKeyword
                {
                    RunId = run.Id, ArticleId = aid, ConceptId = c.Id,
                    Form = Str(k, "keyword"), Rank = Int(k, "rank"), Omega = Num(k, "weight"),
                });
            }
            if (a.TryGetProperty("candidates", out var cs))
                foreach (var k in cs.EnumerateArray())
                    cands.Add(new CandidateScore { RunId = run.Id, ArticleId = aid, Form = Str(k, "form"), Freq = Int(k, "freq"), RNorm = Num(k, "r_norm") });
        }
        _db.ExtractedKeywords.AddRange(kws);
        _db.CandidateScores.AddRange(cands);
        await _db.SaveChangesAsync();

        // 6. ребра
        var edges = new List<ConceptEdge>();
        foreach (var e in root.GetProperty("edges").EnumerateArray())
        {
            if (!concepts.TryGetValue(Int(e, "source"), out var s) || !concepts.TryGetValue(Int(e, "target"), out var t)) continue;
            edges.Add(new ConceptEdge
            {
                RunId = run.Id, SourceId = s.Id, TargetId = t.Id, Weight = Num(e, "weight"),
                Count = Num(e, "count"), Jaccard = Num(e, "jaccard"), Npmi = Num(e, "npmi"),
                Cosine = Num(e, "cosine"), Combined = Num(e, "combined"),
            });
        }
        _db.ConceptEdges.AddRange(edges);
        await _db.SaveChangesAsync();

        // 7. метрики
        var metrics = new List<MetricRow>();
        foreach (var r in root.GetProperty("stage1").EnumerateArray())
        {
            if (Str(r, "lang") != "all") continue;
            metrics.Add(new MetricRow
            {
                RunId = run.Id, Stage = "extraction", Name = Str(r, "method"),
                Variant = "K=" + Int(r, "K").ToString(CultureInfo.InvariantCulture) + ";" + Str(r, "match"),
                Precision = NumOrNull(r, "P@K"), Recall = NumOrNull(r, "R@K"), F1 = NumOrNull(r, "F1@K"),
            });
        }
        foreach (var r in root.GetProperty("stage2a").EnumerateArray())
        {
            metrics.Add(new MetricRow
            {
                RunId = run.Id, Stage = "matching", Name = Str(r, "mode"), Variant = "test",
                Precision = NumOrNull(r, "test_P"), Recall = NumOrNull(r, "test_R"), F1 = NumOrNull(r, "test_F1"),
                ExtraJson = r.GetRawText(),
            });
        }
        foreach (var r in root.GetProperty("stage2b").EnumerateArray())
        {
            metrics.Add(new MetricRow
            {
                RunId = run.Id, Stage = "edges", Name = Str(r, "weight"), Variant = Str(r, "mode"),
                Precision = NumOrNull(r, "test_P"), Recall = NumOrNull(r, "test_R"), F1 = NumOrNull(r, "test_F1"),
                ExtraJson = r.GetRawText(),
            });
        }
        _db.Metrics.AddRange(metrics);
        await _db.SaveChangesAsync();

        _log.LogInformation("Імпортовано запуск {Run}: {Concepts} понять, {Edges} ребер, {Kw} ключових слів", run.Id, concepts.Count, edges.Count, kws.Count);
        return run.Id;
    }
}
