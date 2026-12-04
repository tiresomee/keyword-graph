using KeywordGraph.Api.Data;
using KeywordGraph.Api.Models;
using KeywordGraph.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KeywordGraph.Api.Controllers;

/// <summary>Перегляд вмісту бази даних: статистика, статті, запуски, поняття, приклад обчислення формул.</summary>
[ApiController]
[Route("api")]
public class DataController : ControllerBase
{
    private readonly AppDb _db;
    private readonly AuthorService _authors;
    private readonly CorpusStore _store;
    private readonly CorpusExporter _exporter;
    private readonly AnalysisRunner _runner;

    public DataController(AppDb db, AuthorService authors, CorpusStore store, CorpusExporter exporter, AnalysisRunner runner)
    {
        _db = db; _authors = authors; _store = store; _exporter = exporter; _runner = runner;
    }

    // GET api/db/stats
    [HttpGet("db/stats")]
    public async Task<IActionResult> Stats()
    {
        var tables = new[]
        {
            new { table = "Corpora", description = "Корпуси статей", rows = await _db.Corpora.CountAsync() },
            new { table = "Journals", description = "Журнали / джерела", rows = await _db.Journals.CountAsync() },
            new { table = "Articles", description = "Статті (повний текст)", rows = await _db.Articles.CountAsync() },
            new { table = "AuthorKeywords", description = "Авторські ключові слова (еталон)", rows = await _db.AuthorKeywords.CountAsync() },
            new { table = "Authors", description = "Автори статей", rows = await _db.Authors.CountAsync() },
            new { table = "ArticleAuthors", description = "Зв'язок «стаття — автор» (основа графа співавторства)", rows = await _db.ArticleAuthors.CountAsync() },
            new { table = "Runs", description = "Запуски експерименту", rows = await _db.Runs.CountAsync() },
            new { table = "Concepts", description = "Канонічні ключові слова (вершини)", rows = await _db.Concepts.CountAsync() },
            new { table = "ConceptForms", description = "Мовні форми понять (κ: F→C)", rows = await _db.ConceptForms.CountAsync() },
            new { table = "ExtractedKeywords", description = "Ребра двочасткового графа B: ω(p,c)", rows = await _db.ExtractedKeywords.CountAsync() },
            new { table = "CandidateScores", description = "Кандидати: f_pc, r_norm", rows = await _db.CandidateScores.CountAsync() },
            new { table = "ConceptEdges", description = "Ребра графа G_C з усіма вагами", rows = await _db.ConceptEdges.CountAsync() },
            new { table = "Metrics", description = "Метрики P / R / F1", rows = await _db.Metrics.CountAsync() },
        };
        var corpora = (await _db.Corpora.Select(c => new { c.Id, c.Name, articles = c.Articles.Count }).ToListAsync())
            .Select(c => new { c.Id, c.Name, c.articles, files = CorpusStore.CountArticles(_store.FolderFor(c.Name)) }).ToList();
        var byLang = await _db.Articles.GroupBy(a => a.Lang).Select(g => new { lang = g.Key, count = g.Count() }).ToListAsync();
        var byYear = await _db.Articles.Where(a => a.Year != null).GroupBy(a => a.Year).Select(g => new { year = g.Key, count = g.Count() }).OrderBy(x => x.year).ToListAsync();
        return Ok(new { tables, corpora, byLang, byYear });
    }

    // GET api/corpora
    [HttpGet("corpora")]
    public async Task<IActionResult> Corpora() =>
        Ok(await _db.Corpora.OrderBy(c => c.Name).Select(c => new { c.Id, c.Name, articles = c.Articles.Count }).ToListAsync());

    // GET api/journals
    [HttpGet("journals")]
    public async Task<IActionResult> Journals() =>
        Ok(await _db.Journals.OrderBy(j => j.Name).Select(j => new { j.Id, j.Name, articles = j.Articles.Count }).ToListAsync());

    // GET api/articles?corpusId=&lang=&year=&journalId=&q=&page=&pageSize=
    [HttpGet("articles")]
    public async Task<IActionResult> Articles(int? corpusId, string? lang, int? year, int? journalId, string? q, int page = 1, int pageSize = 25)
    {
        pageSize = Math.Clamp(pageSize, 1, 100);
        page = Math.Max(1, page);
        var query = _db.Articles.AsNoTracking().AsQueryable();
        if (corpusId.HasValue) query = query.Where(a => a.CorpusId == corpusId.Value);
        if (!string.IsNullOrEmpty(lang)) query = query.Where(a => a.Lang == lang);
        if (year.HasValue) query = query.Where(a => a.Year == year.Value);
        if (journalId.HasValue) query = query.Where(a => a.JournalId == journalId.Value);
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(a => a.Title.Contains(q));
        var total = await query.CountAsync();
        var items = await query.OrderBy(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(a => new
            {
                a.Id, a.Title, a.Lang, a.Year, journal = a.Journal != null ? a.Journal.Name : null,
                a.Doi, a.Url, a.WordCount, authorKeywords = a.AuthorKeywords.Count,
                authors = a.Authors.OrderBy(x => x.Position).Select(x => x.Author.Name).ToList()
            }).ToListAsync();
        return Ok(new { total, page, pageSize, items });
    }

    // GET api/articles/{id}?runId=
    [HttpGet("articles/{id:int}")]
    public async Task<IActionResult> Article(int id, int? runId)
    {
        var a = await _db.Articles.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new
            {
                x.Id, x.Title, x.Lang, x.Year, journal = x.Journal != null ? x.Journal.Name : null,
                x.Doi, x.Url, x.WordCount, x.FileKey,
                excerpt = x.Text.Substring(0, 4000),
                authorKeywords = x.AuthorKeywords.Select(k => k.Form).ToList(),
                authors = x.Authors.OrderBy(y => y.Position).Select(y => y.Author.Name).ToList()
            }).FirstOrDefaultAsync();
        if (a == null) return NotFound();

        object keywords = Array.Empty<object>();
        object candidates = Array.Empty<object>();
        if (runId.HasValue)
        {
            keywords = await _db.ExtractedKeywords.AsNoTracking().Where(k => k.RunId == runId.Value && k.ArticleId == id)
                .OrderBy(k => k.Rank).Select(k => new { k.Form, k.Rank, k.Omega, concept = k.Concept.Label, k.ConceptId }).ToListAsync();
            candidates = await _db.CandidateScores.AsNoTracking().Where(k => k.RunId == runId.Value && k.ArticleId == id)
                .OrderByDescending(k => k.RNorm).Take(40).Select(k => new { k.Form, k.Freq, k.RNorm }).ToListAsync();
        }
        return Ok(new { article = a, keywords, candidates });
    }

    // PUT api/articles/{id} — виправити метадані статті й список авторів
    [HttpPut("articles/{id:int}")]
    public async Task<IActionResult> EditArticle(int id, [FromBody] ArticleEdit req)
    {
        var art = await _db.Articles.FirstOrDefaultAsync(x => x.Id == id);
        if (art == null) return NotFound();
        var title = (req.Title ?? "").Trim();
        if (title.Length == 0) return BadRequest(new { error = "Назва не може бути порожньою" });
        if (req.Year is { } y && (y < 1900 || y > 2100)) return BadRequest(new { error = "Рік має бути від 1900 до 2100" });

        art.Title = title.Length > 1000 ? title[..1000] : title;
        art.Year = req.Year;
        art.Doi = string.IsNullOrWhiteSpace(req.Doi) ? null : req.Doi.Trim();
        art.Url = string.IsNullOrWhiteSpace(req.Url) ? null : req.Url.Trim();
        var jname = (req.Journal ?? "").Trim();
        if (jname.Length == 0) art.JournalId = null;
        else
        {
            var j = await _db.Journals.FirstOrDefaultAsync(x => x.Name == jname);
            if (j == null) { j = new Journal { Name = jname }; _db.Journals.Add(j); await _db.SaveChangesAsync(); }
            art.JournalId = j.Id;
        }
        await _db.SaveChangesAsync();

        var names = AuthorNames.Split(req.Authors);
        await _authors.SetAuthorsAsync(id, names);
        await _authors.RemoveOrphansAsync();

        // той самий рядок — у metadata.csv папки корпусу, щоб правка не втратилась при наступному запуску
        var cname = await _db.Corpora.AsNoTracking().Where(c => c.Id == art.CorpusId).Select(c => c.Name).FirstOrDefaultAsync();
        if (cname != null)
        {
            try
            {
                _store.UpsertMetadataRow(_store.FolderFor(cname), art.FileKey, new Dictionary<string, string>
                {
                    ["title"] = art.Title, ["year"] = art.Year?.ToString() ?? "", ["journal"] = jname,
                    ["doi"] = art.Doi ?? "", ["url"] = art.Url ?? "", ["authors"] = string.Join("; ", names),
                });
            }
            catch { /* метадані в БД збережено; синхронізація файлу — додатково */ }
        }
        return NoContent();
    }

    // GET api/db/export?withText=false — усі таблиці БД у CSV (ZIP)
    [HttpGet("db/export")]
    public async Task<IActionResult> ExportAll(bool withText = false)
    {
        var dir = Path.Combine(_runner.StorageDir, "_tmp");
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, "db_" + Guid.NewGuid().ToString("N") + ".zip");
        await using (var fs = System.IO.File.Create(tmp)) await _exporter.WriteAllTablesZipAsync(withText, fs);
        var stream = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.DeleteOnClose);
        return File(stream, "application/zip", $"keywordgraph_db_{DateTime.Now:yyyyMMdd_HHmm}.zip");
    }

    // GET api/runs
    [HttpGet("runs")]
    public async Task<IActionResult> Runs() =>
        Ok(await _db.Runs.AsNoTracking().OrderByDescending(r => r.CreatedAt).Select(r => new
        {
            r.Id, r.JobId, corpus = r.Corpus.Name, r.CreatedAt, r.Extractor, r.Mode, r.Weight, r.K,
            r.ArticlesCount, r.NodesCount, r.EdgesCount, r.CommunitiesCount, r.Modularity, r.Nmi
        }).ToListAsync());

    // GET api/runs/{id}/metrics
    [HttpGet("runs/{id:int}/metrics")]
    public async Task<IActionResult> Metrics(int id) =>
        Ok(await _db.Metrics.AsNoTracking().Where(m => m.RunId == id).OrderBy(m => m.Stage).ThenBy(m => m.Name)
            .Select(m => new { m.Stage, m.Name, m.Variant, m.Precision, m.Recall, m.F1 }).ToListAsync());

    // GET api/runs/{id}/summary — повний підсумок запуску (graph_summary.json): параметри, Q, порівняння Louvain/Leiden тощо
    [HttpGet("runs/{id:int}/summary")]
    public async Task<IActionResult> RunSummary(int id)
    {
        var json = await _db.Runs.AsNoTracking().Where(r => r.Id == id).Select(r => r.SummaryJson).FirstOrDefaultAsync();
        return json == null ? NotFound() : Content(json, "application/json");
    }

    // DELETE api/runs/{id}
    [HttpDelete("runs/{id:int}")]
    public async Task<IActionResult> DeleteRun(int id)
    {
        var n = await _db.Runs.Where(r => r.Id == id).ExecuteDeleteAsync();
        return n > 0 ? NoContent() : NotFound();
    }

    // GET api/concepts?runId=&q=&lang=&page=&pageSize=
    [HttpGet("concepts")]
    public async Task<IActionResult> Concepts(int runId, string? q, string? lang, int page = 1, int pageSize = 30)
    {
        pageSize = Math.Clamp(pageSize, 1, 100);
        page = Math.Max(1, page);
        var query = _db.Concepts.AsNoTracking().Where(c => c.RunId == runId);
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c => c.Label.Contains(q) || c.Forms.Any(f => f.Form.Contains(q)));
        if (!string.IsNullOrEmpty(lang)) query = query.Where(c => c.Forms.Any(f => f.Lang == lang));
        var total = await query.CountAsync();
        var items = await query.OrderByDescending(c => c.WeightedDegree).ThenByDescending(c => c.Df)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(c => new
            {
                c.Id, c.Label, c.Df, c.Degree, c.WeightedDegree, c.Betweenness, c.Community,
                forms = c.Forms.Select(f => f.Form + " (" + f.Lang + ")").ToList()
            }).ToListAsync();
        return Ok(new { total, page, pageSize, items });
    }

    // GET api/concepts/{id}
    [HttpGet("concepts/{id:int}")]
    public async Task<IActionResult> Concept(int id)
    {
        var c = await _db.Concepts.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new
            {
                x.Id, x.RunId, x.Label, x.Df, x.Degree, x.WeightedDegree, x.Betweenness, x.Community, x.Participation,
                forms = x.Forms.Select(f => new { f.Form, f.Lang }).ToList()
            }).FirstOrDefaultAsync();
        if (c == null) return NotFound();

        var outEdges = await _db.ConceptEdges.AsNoTracking().Where(e => e.SourceId == id)
            .Select(e => new { otherId = e.TargetId, other = e.Target.Label, e.Weight, e.Count, e.Jaccard, e.Npmi, e.Cosine, e.Combined }).ToListAsync();
        var inEdges = await _db.ConceptEdges.AsNoTracking().Where(e => e.TargetId == id)
            .Select(e => new { otherId = e.SourceId, other = e.Source.Label, e.Weight, e.Count, e.Jaccard, e.Npmi, e.Cosine, e.Combined }).ToListAsync();
        var neighbours = outEdges.Concat(inEdges).OrderByDescending(e => e.Weight).Take(50).ToList();

        var articles = await _db.ExtractedKeywords.AsNoTracking().Where(k => k.ConceptId == id)
            .Select(k => new { k.ArticleId, title = k.Article.Title, lang = k.Article.Lang, k.Form, k.Omega })
            .OrderByDescending(x => x.Omega).Take(50).ToListAsync();
        return Ok(new { concept = c, neighbours, articles });
    }

    // GET api/methodology/example?runId=&a=&b=  — значення для підстановки у формули
    [HttpGet("methodology/example")]
    public async Task<IActionResult> Example(int runId, int a, int b)
    {
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId);
        var ca = await _db.Concepts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == a && c.RunId == runId);
        var cb = await _db.Concepts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == b && c.RunId == runId);
        if (run == null || ca == null || cb == null) return NotFound();

        var aArt = _db.ExtractedKeywords.Where(k => k.RunId == runId && k.ConceptId == a).Select(k => k.ArticleId);
        var bArt = _db.ExtractedKeywords.Where(k => k.RunId == runId && k.ConceptId == b).Select(k => k.ArticleId);
        var nij = await aArt.Intersect(bArt).CountAsync();

        var edge = await _db.ConceptEdges.AsNoTracking()
            .Where(e => e.RunId == runId && ((e.SourceId == a && e.TargetId == b) || (e.SourceId == b && e.TargetId == a)))
            .Select(e => new { e.Cosine, e.Combined, e.Weight }).FirstOrDefaultAsync();

        return Ok(new
        {
            n = run.ArticlesCount, a = new { ca.Id, ca.Label, df = ca.Df }, b = new { cb.Id, cb.Label, df = cb.Df },
            nij, cosine = edge?.Cosine, combined = edge?.Combined, weight = edge?.Weight
        });
    }

    // GET api/runs/{id}/graph?minWeight=&maxEdges= — повний граф запуску з БД
    [HttpGet("runs/{id:int}/graph")]
    public async Task<IActionResult> Graph(int id, double minWeight = 0, int maxEdges = 3000)
    {
        maxEdges = Math.Clamp(maxEdges, 1, 20000);
        var concepts = await _db.Concepts.AsNoTracking().Where(c => c.RunId == id)
            .Select(c => new { c.Id, c.Label, c.Df, c.Degree, c.WeightedDegree, c.Community }).ToListAsync();
        if (concepts.Count == 0) return NotFound();
        var langs = await _db.ConceptForms.AsNoTracking().Where(f => f.Concept.RunId == id)
            .Select(f => new { f.ConceptId, f.Lang }).ToListAsync();
        var langBy = langs.GroupBy(x => x.ConceptId)
            .ToDictionary(g => g.Key, g => string.Join("+", g.Select(x => x.Lang).Distinct().OrderBy(x => x)));
        var edges = await _db.ConceptEdges.AsNoTracking().Where(e => e.RunId == id && e.Weight >= minWeight)
            .OrderByDescending(e => e.Weight).Take(maxEdges)
            .Select(e => new { s = e.SourceId, t = e.TargetId, w = e.Weight }).ToListAsync();
        var nodes = concepts.Select(c => new
        {
            c.Id, c.Label, c.Df, c.Degree, c.WeightedDegree, c.Community,
            lang = langBy.TryGetValue(c.Id, out var l) ? l : ""
        });
        return Ok(new { nodes, edges });
    }

    // GET api/runs/{id}/frequency?top=&lang= — як часто поняття обирають ключовими
    [HttpGet("runs/{id:int}/frequency")]
    public async Task<IActionResult> Frequency(int id, int top = 30, string? lang = null)
    {
        top = Math.Clamp(top, 1, 500);
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
        if (run == null) return NotFound();
        var kws = await _db.ExtractedKeywords.AsNoTracking().Where(k => k.RunId == id)
            .Select(k => new { k.ConceptId, k.ArticleId, lang = k.Article.Lang }).ToListAsync();
        var stats = kws.GroupBy(k => k.ConceptId).Select(g => new
        {
            ConceptId = g.Key,
            Mentions = g.Count(),
            Articles = g.Select(x => x.ArticleId).Distinct().Count(),
            Uk = g.Where(x => x.lang == "uk").Select(x => x.ArticleId).Distinct().Count(),
            En = g.Where(x => x.lang == "en").Select(x => x.ArticleId).Distinct().Count()
        }).ToList();
        var concepts = await _db.Concepts.AsNoTracking().Where(c => c.RunId == id)
            .Select(c => new { c.Id, c.Label, c.Community, forms = c.Forms.Select(f => f.Form).ToList() }).ToListAsync();
        var byId = concepts.ToDictionary(c => c.Id);
        var rows = stats.Where(s => byId.ContainsKey(s.ConceptId))
            .Select(s => new
            {
                id = s.ConceptId, label = byId[s.ConceptId].Label, community = byId[s.ConceptId].Community,
                forms = byId[s.ConceptId].forms, articles = s.Articles, uk = s.Uk, en = s.En, mentions = s.Mentions,
                share = run.ArticlesCount > 0 ? (double)s.Articles / run.ArticlesCount : 0.0
            });
        if (lang == "uk") rows = rows.Where(r => r.uk > 0);
        else if (lang == "en") rows = rows.Where(r => r.en > 0);
        var ordered = rows.OrderByDescending(r => r.articles).ThenByDescending(r => r.mentions).ToList();
        // розподіл «скільки понять зустрічається у k статтях»
        var hist = stats.GroupBy(s => s.Articles).OrderBy(g => g.Key).Select(g => new { articles = g.Key, concepts = g.Count() }).ToList();
        return Ok(new { articlesCount = run.ArticlesCount, totalConcepts = concepts.Count, items = ordered.Take(top), histogram = hist });
    }
}
