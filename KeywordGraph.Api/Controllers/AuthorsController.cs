using KeywordGraph.Api.Data;
using KeywordGraph.Api.Models;
using KeywordGraph.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KeywordGraph.Api.Controllers;

/// <summary>Автори та граф співавторства: ребро між двома авторами має вагу = кількості їхніх спільних статей.</summary>
[ApiController]
[Route("api/authors")]
public class AuthorsController : ControllerBase
{
    private readonly AppDb _db;
    private readonly AuthorService _authors;
    public AuthorsController(AppDb db, AuthorService authors) { _db = db; _authors = authors; }

    // GET api/authors/graph?corpusId=&minShared=1&includeIsolated=false
    [HttpGet("graph")]
    public async Task<IActionResult> Graph(int? corpusId, int minShared = 1, bool includeIsolated = false)
    {
        var q = _db.ArticleAuthors.AsNoTracking().AsQueryable();
        if (corpusId.HasValue) q = q.Where(x => x.Article.CorpusId == corpusId.Value);
        var rows = await q.Select(x => new AuthorRow(x.ArticleId, x.Article.Title, x.Article.Year, x.Article.Lang, x.AuthorId, x.Author.Name, x.Position)).ToListAsync();
        var g = CoauthorGraph.Build(rows, Math.Clamp(minShared, 1, 100), includeIsolated);
        var aq = _db.Articles.AsNoTracking().AsQueryable();
        if (corpusId.HasValue) aq = aq.Where(a => a.CorpusId == corpusId.Value);
        var totalArticles = await aq.CountAsync();
        return Ok(new { g.Stats, g.Nodes, g.Edges, totalArticles, withoutAuthors = Math.Max(0, totalArticles - g.Stats.Articles) });
    }

    // GET api/authors/{id} — статті автора і його співавтори
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id)
    {
        var a = await _db.Authors.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (a == null) return NotFound();
        var arts = await _db.ArticleAuthors.AsNoTracking().Where(x => x.AuthorId == id)
            .Select(x => new { x.ArticleId, x.Article.Title, x.Article.Year, x.Article.Lang }).ToListAsync();
        var ids = arts.Select(x => x.ArticleId).ToList();
        var others = await _db.ArticleAuthors.AsNoTracking().Where(x => x.AuthorId != id && ids.Contains(x.ArticleId))
            .Select(x => new { x.AuthorId, x.Author.Name, x.ArticleId }).ToListAsync();
        var coauthors = others.GroupBy(o => o.AuthorId).Select(g => new { id = g.Key, name = g.First().Name, shared = g.Select(x => x.ArticleId).Distinct().Count() })
            .OrderByDescending(x => x.shared).ThenBy(x => x.name).ToList();
        return Ok(new { author = new { a.Id, a.Name }, articles = arts, coauthors });
    }

    // POST api/authors/merge — об'єднати два записи однієї людини
    [HttpPost("merge")]
    public async Task<IActionResult> Merge([FromBody] MergeAuthorsRequest req) =>
        await _authors.MergeAsync(req.FromId, req.ToId) ? NoContent() : BadRequest(new { error = "Не вдалося об'єднати авторів" });

    // PUT api/authors/{id} — виправити написання імені
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Rename(int id, [FromBody] RenameAuthorRequest req)
    {
        var name = AuthorNames.Clean(req.Name);
        if (name.Length < 2) return BadRequest(new { error = "Порожнє ім'я" });
        var a = await _db.Authors.FirstOrDefaultAsync(x => x.Id == id);
        if (a == null) return NotFound();
        var key = AuthorNames.Key(name);
        var other = await _db.Authors.AsNoTracking().FirstOrDefaultAsync(x => x.NormKey == key && x.Id != id);
        if (other != null) return Conflict(new { error = $"Автор «{other.Name}» уже є — об'єднайте записи", otherId = other.Id });
        a.Name = name; a.NormKey = key;
        await _db.SaveChangesAsync();
        return NoContent();
    }
}
