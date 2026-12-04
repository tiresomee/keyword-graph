using System.IO.Compression;
using KeywordGraph.Api.Models;
using KeywordGraph.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace KeywordGraph.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AnalysisController : ControllerBase
{
    private static readonly string[] Methods = { "auto", "tfidf", "yake", "rake", "keybert" };
    private static readonly string[] Modes = { "auto", "off", "translate", "embed", "combined" };
    private static readonly string[] Weights = { "auto", "count", "jaccard", "npmi", "cosine", "combined" };
    private static readonly string[] Embedders = { "auto", "sbert", "cllsi" };
    private static readonly string[] Translators = { "auto", "marian", "glossary" };

    private readonly AnalysisRunner _runner;
    private readonly CorpusStore _store;
    public AnalysisController(AnalysisRunner runner, CorpusStore store) { _runner = runner; _store = store; }

    private static bool ValidId(string id) => Guid.TryParseExact(id, "N", out _);

    // GET api/analysis — список запусків
    [HttpGet]
    public IActionResult List() => Ok(_runner.List().Select(Brief));

    // GET api/analysis/{id}
    [HttpGet("{id}")]
    public IActionResult Status(string id)
    {
        if (!ValidId(id)) return BadRequest();
        var job = _runner.Get(id);
        if (job == null) return NotFound();
        lock (job) return Ok(job);
    }

    // POST api/analysis — зберегти статті в постійну папку корпусу й запустити аналіз усього корпусу
    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(524288000)]
    public async Task<IActionResult> Create([FromForm] AnalysisRequest req)
    {
        if (!Methods.Contains(req.Method) || !Modes.Contains(req.Mode) || !Weights.Contains(req.Weight) ||
            !Embedders.Contains(req.Embedder) || !Translators.Contains(req.Translator) ||
            (req.Community != "louvain" && req.Community != "leiden"))
            return BadRequest(new { error = "Недопустиме значення параметра" });
        if (req.K < 1 || req.K > 50) return BadRequest(new { error = "K має бути від 1 до 50" });
        if (req.EdgeBudget < 0 || req.EdgeBudget > 50) return BadRequest(new { error = "Недопустимий бюджет ребер" });
        if (req.UseDemo) return BadRequest(new { error = "Демо-дані вилучено: завантажте власні статті" });

        var files = req.Articles ?? new List<IFormFile>();
        var corpusName = !string.IsNullOrWhiteSpace(req.CorpusName) ? req.CorpusName.Trim() : "Комп'ютерні науки";

        string folder;
        if (!string.IsNullOrWhiteSpace(req.CorpusFolder))
        {
            var fname = Path.GetFileName(req.CorpusFolder.Trim());
            folder = Path.Combine(_runner.CorpusDir, fname);
            if (fname.Length == 0 || !Directory.Exists(folder))
                return BadRequest(new { error = $"Папку корпусу «{req.CorpusFolder}» не знайдено в {_runner.CorpusDir}" });
        }
        else folder = _store.FolderFor(corpusName);

        // Усе завантажене зберігається в папці корпусу назавжди: до корпусу можна повернутися, додати статті й перерахувати
        SaveReport? report = null;
        try
        {
            if (files.Count > 0)
                report = await _store.SaveUploadsAsync(folder, files, req.Languages);
            var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (report != null)
            {
                foreach (var (orig, saved) in report.Added) renames[Path.GetFileNameWithoutExtension(orig)] = Path.GetFileNameWithoutExtension(saved);
                foreach (var (orig, existing) in report.Duplicates) renames[Path.GetFileNameWithoutExtension(orig)] = Path.GetFileNameWithoutExtension(existing);
            }
            if (req.Metadata != null && req.Metadata.Length > 0)
            {
                using var sr = new StreamReader(req.Metadata.OpenReadStream(), System.Text.Encoding.UTF8);
                _store.MergeMetadata(folder, await sr.ReadToEndAsync(), renames);
            }
            if (req.Pairs != null && req.Pairs.Length > 0) await _store.SaveSideFileAsync(folder, "pairs.csv", req.Pairs);
            if (req.Concepts != null && req.Concepts.Length > 0) await _store.SaveSideFileAsync(folder, "concepts.csv", req.Concepts);
        }
        catch (InvalidDataException ex) { return BadRequest(new { error = ex.Message }); }

        var total = CorpusStore.CountArticles(folder);
        if (total < 2)
            return BadRequest(new { error = "Потрібно щонайменше 2 статті (PDF, HTML або TXT) у корпусі" });

        var job = _runner.Create(total, false);
        job.CorpusName = corpusName;
        if (report != null)
            AnalysisRunner.Log(job, $"Корпус «{corpusName}» ({Path.GetFileName(folder)}): додано нових файлів {report.Added.Count}, " +
                                    $"вже були в корпусі {report.Duplicates.Count}, усього статей у корпусі {total}");
        else
            AnalysisRunner.Log(job, $"Корпус «{corpusName}» ({Path.GetFileName(folder)}): статей у корпусі {total}");

        var args = new List<string>();
        var meta = CorpusStore.MetaPath(folder);
        if (System.IO.File.Exists(meta)) { job.MetadataPath = meta; args.AddRange(new[] { "--metadata", meta }); }
        var pairsF = Path.Combine(folder, "pairs.csv");
        if (System.IO.File.Exists(pairsF)) args.AddRange(new[] { "--pairs", pairsF });
        var gold = Path.Combine(folder, "concepts.csv");
        if (System.IO.File.Exists(gold)) args.AddRange(new[] { "--gold", gold });
        args.AddRange(new[]
        {
            "--raw", folder, "--out", _runner.OutDir(job.Id), "--glossary", Path.Combine(_runner.EngineDir, "data", "glossary_uk_en.csv"),
            "--K", req.K.ToString(), "--edge-budget", req.EdgeBudget.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--method", req.Method, "--mode", req.Mode, "--weight", req.Weight,
            "--embedder", req.Embedder, "--translator", req.Translator, "--community", req.Community,
        });
        _runner.Start(job, args);
        return Accepted(new { id = job.Id });
    }

    // GET api/analysis/{id}/result — result.json
    [HttpGet("{id}/result")]
    public IActionResult Result(string id)
    {
        if (!ValidId(id)) return BadRequest();
        var path = Path.Combine(_runner.OutDir(id), "result.json");
        if (!System.IO.File.Exists(path)) return NotFound();
        return PhysicalFile(path, "application/json");
    }

    // GET api/analysis/{id}/files/{name}
    [HttpGet("{id}/files/{name}")]
    public IActionResult DownloadFile(string id, string name)
    {
        if (!ValidId(id)) return BadRequest();
        name = Path.GetFileName(name);
        var path = Path.Combine(_runner.OutDir(id), name);
        if (!System.IO.File.Exists(path)) return NotFound();
        var ct = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".csv" => "text/csv", ".json" => "application/json", ".md" => "text/markdown",
            ".png" => "image/png", ".graphml" => "application/xml", _ => "application/octet-stream"
        };
        return PhysicalFile(path, ct, name);
    }

    // GET api/analysis/{id}/zip — усі результати архівом
    [HttpGet("{id}/zip")]
    public IActionResult Zip(string id)
    {
        if (!ValidId(id)) return BadRequest();
        var dir = _runner.OutDir(id);
        if (!Directory.Exists(dir)) return NotFound();
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var f in Directory.GetFiles(dir)) zip.CreateEntryFromFile(f, Path.GetFileName(f));
        ms.Position = 0;
        return File(ms, "application/zip", $"keyword-graph-{id[..8]}.zip");
    }

    // DELETE api/analysis/{id}
    [HttpDelete("{id}")]
    public IActionResult Delete(string id)
    {
        if (!ValidId(id)) return BadRequest();
        return _runner.Delete(id) ? NoContent() : NotFound();
    }

    private static object Brief(JobInfo j) => new
    {
        j.Id, j.Status, j.CreatedAt, j.FinishedAt, j.Articles, j.Demo, j.Summary, j.RunId, j.CorpusName
    };

    // GET api/analysis/corpus-folders — готові корпуси в Analysis:CorpusDir
    [HttpGet("corpus-folders")]
    public IActionResult CorpusFolders()
    {
        if (!Directory.Exists(_runner.CorpusDir)) return Ok(Array.Empty<object>());
        var list = Directory.GetDirectories(_runner.CorpusDir).Select(d => new
        {
            name = Path.GetFileName(d),
            files = Directory.GetFiles(d).Count(f => CorpusStore.AllowedExt.Contains(Path.GetExtension(f).ToLowerInvariant())),
            hasMetadata = System.IO.File.Exists(Path.Combine(d, "metadata.csv")),
            hasConcepts = System.IO.File.Exists(Path.Combine(d, "concepts.csv")),
            hasPairs = System.IO.File.Exists(Path.Combine(d, "pairs.csv")),
        }).OrderBy(x => x.name).ToList();
        return Ok(list);
    }
}
