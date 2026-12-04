using KeywordGraph.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace KeywordGraph.Api.Services;

/// <summary>Збереження авторів статей: знаходить або створює запис автора за нормалізованим ключем і оновлює зв'язки.</summary>
public class AuthorService
{
    private readonly AppDb _db;
    public AuthorService(AppDb db) => _db = db;

    public async Task<Author> ResolveAsync(string name)
    {
        var clean = AuthorNames.Clean(name);
        var key = AuthorNames.Key(clean);
        var a = await _db.Authors.FirstOrDefaultAsync(x => x.NormKey == key);
        if (a == null)
        {
            a = new Author { Name = clean, NormKey = key };
            _db.Authors.Add(a);
            await _db.SaveChangesAsync();
        }
        else if (AuthorNames.Fullness(clean) > AuthorNames.Fullness(a.Name))
        {
            a.Name = clean;                    // «Іваненко І.» → «Іваненко Іван»
            await _db.SaveChangesAsync();
        }
        return a;
    }

    /// <summary>Замінює список авторів статті.</summary>
    public async Task SetAuthorsAsync(int articleId, IEnumerable<string> names)
    {
        var old = await _db.ArticleAuthors.Where(x => x.ArticleId == articleId).ToListAsync();
        if (old.Count > 0)
        {
            _db.ArticleAuthors.RemoveRange(old);
            await _db.SaveChangesAsync();
        }
        var used = new HashSet<int>();
        int pos = 0;
        foreach (var n in names)
        {
            if (AuthorNames.Clean(n).Length < 2) continue;
            var a = await ResolveAsync(n);
            if (!used.Add(a.Id)) continue;
            _db.ArticleAuthors.Add(new ArticleAuthor { ArticleId = articleId, AuthorId = a.Id, Position = pos++ });
        }
        await _db.SaveChangesAsync();
    }

    public Task<bool> HasAuthorsAsync(int articleId) => _db.ArticleAuthors.AnyAsync(x => x.ArticleId == articleId);

    /// <summary>Видаляє авторів, що не належать жодній статті.</summary>
    public Task<int> RemoveOrphansAsync() => _db.Authors.Where(a => !a.Articles.Any()).ExecuteDeleteAsync();

    /// <summary>Переносить усі статті автора from до автора to (для злиття двох записів однієї людини).</summary>
    public async Task<bool> MergeAsync(int fromId, int toId)
    {
        if (fromId == toId) return false;
        var from = await _db.Authors.FirstOrDefaultAsync(a => a.Id == fromId);
        var to = await _db.Authors.FirstOrDefaultAsync(a => a.Id == toId);
        if (from == null || to == null) return false;
        var toArticles = (await _db.ArticleAuthors.Where(x => x.AuthorId == toId).Select(x => x.ArticleId).ToListAsync()).ToHashSet();
        var links = await _db.ArticleAuthors.Where(x => x.AuthorId == fromId).ToListAsync();
        foreach (var l in links)
        {
            if (toArticles.Contains(l.ArticleId)) _db.ArticleAuthors.Remove(l);      // обидва записи в одній статті — лишається один
            else l.AuthorId = toId;
        }
        await _db.SaveChangesAsync();
        if (AuthorNames.Fullness(from.Name) > AuthorNames.Fullness(to.Name)) to.Name = from.Name;
        _db.Authors.Remove(from);
        await _db.SaveChangesAsync();
        return true;
    }
}
