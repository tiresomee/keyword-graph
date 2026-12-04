using System.Text.Json;
using KeywordGraph.Api.Data;
using KeywordGraph.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KeywordGraph.Api.Controllers;

/// <summary>Збереження корпусу: вивантаження в ZIP, імпорт назад, видалення, витяг авторів зі статей.</summary>
[ApiController]
[Route("api/corpora")]
public class CorporaController : ControllerBase
{
    private readonly AppDb _db;
    private readonly CorpusStore _store;
    private readonly CorpusExporter _exporter;
    private readonly AnalysisRunner _runner;
    private readonly AuthorService _authors;
    private readonly ILogger<CorporaController> _log;

    public CorporaController(AppDb db, CorpusStore store, CorpusExporter exporter, AnalysisRunner runner, AuthorService authors, ILogger<CorporaController> log)
    {
        _db = db; _store = store; _exporter = exporter; _runner = runner; _authors = authors; _log = log;
    }

    /// <summary>Тимчасова папка поряд із завданнями (а не системний TEMP на диску C:, який часто переповнений).</summary>
    private string TmpDir()
    {
        var d = Path.Combine(_runner.StorageDir, "_tmp");
        Directory.CreateDirectory(d);
        foreach (var f in Directory.GetFiles(d))
            try { if (System.IO.File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) System.IO.File.Delete(f); } catch { /* ignore */ }
        return d;
    }

    // GET api/corpora/{id}/export?allRuns=false — пакет корпусу: статті, metadata.csv, таблиці, результати
    [HttpGet("{id:int}/export")]
    public async Task<IActionResult> Export(int id, bool allRuns = false)
    {
        var c = await _db.Corpora.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return NotFound();
        var tmp = Path.Combine(TmpDir(), "export_" + Guid.NewGuid().ToString("N") + ".zip");
        await using (var fs = System.IO.File.Create(tmp)) await _exporter.WriteCorpusZipAsync(c, allRuns, fs);
        var stream = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.DeleteOnClose);
        return File(stream, "application/zip", $"{CorpusStore.Slug(c.Name)}_{DateTime.Now:yyyyMMdd_HHmm}.zip");
    }

    // POST api/corpora/import — відновити корпус із пакета (ZIP з експорту)
    [HttpPost("import")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(524288000)]
    public async Task<IActionResult> Import(IFormFile file, [FromForm] string? name)
    {
        if (file == null || file.Length == 0) return BadRequest(new { error = "Файл не передано" });
        var tmp = Path.Combine(TmpDir(), "import_" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await using (var fs = System.IO.File.Create(tmp)) await file.CopyToAsync(fs);
            await using var zs = System.IO.File.OpenRead(tmp);
            var report = _store.ImportZip(zs, name, Path.GetFileNameWithoutExtension(file.FileName));
            return Ok(report);
        }
        catch (InvalidDataException ex) { return BadRequest(new { error = "Це не пакет корпусу (ZIP): " + ex.Message }); }
        finally { try { System.IO.File.Delete(tmp); } catch { /* ignore */ } }
    }

    // DELETE api/corpora/{id}?deleteFiles=false — прибрати корпус із бази (разом із запусками); файли в папці — за бажанням
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, bool deleteFiles = false)
    {
        var c = await _db.Corpora.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return NotFound();
        await _db.Runs.Where(r => r.CorpusId == id).ExecuteDeleteAsync();
        await _db.Corpora.Where(x => x.Id == id).ExecuteDeleteAsync();
        await _authors.RemoveOrphansAsync();
        if (deleteFiles)
        {
            var folder = _store.FolderFor(c.Name);
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (Exception ex) { _log.LogWarning(ex, "Не вдалося видалити {Folder}", folder); }
        }
        return NoContent();
    }

    // POST api/corpora/{id}/extract-authors?overwrite=false — витягнути авторів із файлів статей без повного перерахунку
    [HttpPost("{id:int}/extract-authors")]
    public async Task<IActionResult> ExtractAuthors(int id, bool overwrite = false)
    {
        var c = await _db.Corpora.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return NotFound();
        var arts = await _db.Articles.AsNoTracking().Where(a => a.CorpusId == id).Select(a => new { a.Id, a.FileKey }).ToListAsync();
        var runs = await _db.Runs.AsNoTracking().Where(r => r.CorpusId == id).OrderByDescending(r => r.CreatedAt).Select(r => r.JobId).ToListAsync();

        var dirs = new List<string>();
        var folder = _store.FolderFor(c.Name);
        if (CorpusStore.CountArticles(folder) > 0) dirs.Add(folder);
        foreach (var j in runs)
        {
            var raw = Path.Combine(_store.JobsDir, j, "raw");
            if (CorpusStore.CountArticles(raw) > 0) dirs.Add(raw);
        }
        if (dirs.Count == 0)
            return BadRequest(new { error = "Оригінальних файлів цього корпусу не знайдено на диску. Додайте статті знову (кнопка «Новий аналіз») або впишіть авторів вручну на сторінці «Статті»." });

        var outJson = Path.Combine(TmpDir(), "authors_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var args = new List<string> { "--raw" };
            args.AddRange(dirs);
            args.AddRange(new[] { "--out", outJson });
            var meta = CorpusStore.MetaPath(folder);
            if (System.IO.File.Exists(meta)) args.AddRange(new[] { "--metadata", meta });
            var (code, output) = await _runner.RunEngineAsync("kwgraph.authors", args, TimeSpan.FromMinutes(20));
            if (code != 0 || !System.IO.File.Exists(outJson))
                return StatusCode(500, new { error = "Python не зміг витягнути авторів: " + (output.Length > 600 ? output[^600..] : output) });

            var found = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(await System.IO.File.ReadAllTextAsync(outJson)) ?? new();
            var byKey = new Dictionary<string, List<string>>(found, StringComparer.OrdinalIgnoreCase);
            int updated = 0, none = 0, kept = 0;
            foreach (var a in arts)
            {
                if (!byKey.TryGetValue(a.FileKey, out var names) || names.Count == 0) { none++; continue; }
                if (!overwrite && await _authors.HasAuthorsAsync(a.Id)) { kept++; continue; }
                await _authors.SetAuthorsAsync(a.Id, names);
                updated++;
            }
            if (overwrite) await _authors.RemoveOrphansAsync();
            return Ok(new { articles = arts.Count, updated, keptExisting = kept, noAuthorsFound = none });
        }
        finally { try { System.IO.File.Delete(outJson); } catch { /* ignore */ } }
    }
}
