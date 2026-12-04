using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace KeywordGraph.Api.Services;

public record SaveReport(List<(string Original, string Saved)> Added, List<(string Original, string Existing)> Duplicates);
public record ImportReport(string Name, string Folder, int FilesAdded, int FilesSkipped, bool Metadata, bool Concepts, bool Pairs);

/// <summary>
/// Постійне сховище корпусів на диску: Analysis:CorpusDir/{назва корпусу}/ — оригінали статей, metadata.csv, concepts.csv, pairs.csv.
/// Завантажені статті зберігаються тут назавжди, тож до корпусу можна повернутися, додати нові статті й перерахувати.
/// </summary>
public class CorpusStore
{
    public static readonly string[] AllowedExt = { ".txt", ".pdf", ".html", ".htm" };
    public static readonly string[] MetaCols = { "file_name", "title", "lang", "year", "journal", "doi", "url", "keywords", "authors" };

    private readonly AnalysisRunner _runner;
    public CorpusStore(AnalysisRunner runner) => _runner = runner;

    public string Root => _runner.CorpusDir;
    public string JobsDir => _runner.StorageDir;

    /// <summary>Назва папки для корпусу: без символів, заборонених у Windows.</summary>
    public static string Slug(string name)
    {
        var s = Regex.Replace(name ?? "", @"[\\/:*?""<>|\x00-\x1f]+", "_").Trim(' ', '.', '_');
        if (s.Length > 80) s = s[..80].Trim(' ', '.', '_');
        return s.Length == 0 ? "corpus" : s;
    }

    public string FolderFor(string corpusName) => Path.Combine(Root, Slug(corpusName));

    public string EnsureFolder(string corpusName)
    {
        var f = FolderFor(corpusName);
        Directory.CreateDirectory(f);
        return f;
    }

    public static IEnumerable<string> ArticleFiles(string folder) =>
        Directory.Exists(folder)
            ? Directory.GetFiles(folder).Where(f => AllowedExt.Contains(Path.GetExtension(f).ToLowerInvariant())
                                                    && !Path.GetFileName(f).StartsWith('.')).OrderBy(f => f)
            : Enumerable.Empty<string>();

    public static int CountArticles(string folder) => ArticleFiles(folder).Count();

    /// <summary>Безпечне ім'я файлу з суфіксом мови (_uk/_en), унікальне в папці.</summary>
    public static string? SafeName(string original, string lang, string dir)
    {
        var ext = Path.GetExtension(original).ToLowerInvariant();
        if (!AllowedExt.Contains(ext)) return null;
        var stem = Path.GetFileNameWithoutExtension(original);
        stem = Regex.Replace(stem, @"[^\p{L}\p{N}\-\.]+", "_").Trim('_', '.');
        if (stem.Length == 0) stem = "article";
        if (stem.Length > 80) stem = stem[..80];
        if (lang is "uk" or "en")
        {
            stem = Regex.Replace(stem, @"_(uk|en)$", "", RegexOptions.IgnoreCase);
            stem += "_" + lang;
        }
        var name = stem + ext;
        int n = 2;
        while (File.Exists(Path.Combine(dir, name))) name = $"{stem}-{n++}{ext}";
        return name;
    }

    private static string Sha(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    /// <summary>Зберігає завантажені файли в папку корпусу. Файл, що вже є в папці (той самий вміст), пропускається.</summary>
    public async Task<SaveReport> SaveUploadsAsync(string folder, IReadOnlyList<IFormFile> files, IReadOnlyList<string>? langs)
    {
        Directory.CreateDirectory(folder);
        var added = new List<(string, string)>();
        var dups = new List<(string, string)>();
        var hashCache = new Dictionary<string, string>();
        for (int i = 0; i < files.Count; i++)
        {
            var lang = langs != null && i < langs.Count ? langs[i] : "auto";
            var ext = Path.GetExtension(files[i].FileName).ToLowerInvariant();
            if (!AllowedExt.Contains(ext)) throw new InvalidDataException($"Непідтримуваний формат файлу: {files[i].FileName}");
            var tmp = Path.Combine(folder, ".upload-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await using (var fs = File.Create(tmp)) await files[i].CopyToAsync(fs);
                var len = new FileInfo(tmp).Length;
                var h = Sha(tmp);
                string? same = null;
                foreach (var ex in ArticleFiles(folder))
                {
                    if (new FileInfo(ex).Length != len) continue;
                    if (!hashCache.TryGetValue(ex, out var eh)) hashCache[ex] = eh = Sha(ex);
                    if (eh == h) { same = Path.GetFileName(ex); break; }
                }
                if (same != null) { dups.Add((files[i].FileName, same)); continue; }
                var name = SafeName(files[i].FileName, lang, folder)!;
                File.Move(tmp, Path.Combine(folder, name));
                hashCache[Path.Combine(folder, name)] = h;
                added.Add((files[i].FileName, name));
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ } }
        }
        return new SaveReport(added, dups);
    }

    // ---------- metadata.csv ----------
    public static string MetaPath(string folder) => Path.Combine(folder, "metadata.csv");

    private static string Stem(string? fileName) => Path.GetFileNameWithoutExtension((fileName ?? "").Trim()).ToLowerInvariant();

    public static (List<string> Header, List<Dictionary<string, string>> Rows) ReadMeta(string folder)
    {
        var p = MetaPath(folder);
        if (!File.Exists(p)) return (new(), new());
        var (h, rows) = Csv.Read(File.ReadAllText(p, Encoding.UTF8));
        // старі файли можуть мати колонку file замість file_name
        foreach (var r in rows) if (!r.ContainsKey("file_name") && r.TryGetValue("file", out var f)) r["file_name"] = f;
        if (!h.Contains("file_name", StringComparer.OrdinalIgnoreCase)) h.Insert(0, "file_name");
        return (h, rows);
    }

    private static void WriteMeta(string folder, List<string> header, List<Dictionary<string, string>> rows)
    {
        var cols = MetaCols.Concat(header.Where(h => !MetaCols.Contains(h, StringComparer.OrdinalIgnoreCase) && !h.Equals("file", StringComparison.OrdinalIgnoreCase))).ToList();
        Directory.CreateDirectory(folder);
        var tmp = MetaPath(folder) + ".tmp";
        using (var fs = File.Create(tmp))
            Csv.Write(fs, cols, rows.Select(r => cols.Select(c => (object?)(r.TryGetValue(c, out var v) ? v : ""))));
        File.Move(tmp, MetaPath(folder), true);
    }

    /// <summary>Додає рядки завантаженого metadata.csv до metadata.csv папки (непорожні клітинки перезаписують старі).
    /// renames: початкове ім'я файлу (без розширення) → збережене ім'я, бо при збереженні імена нормалізуються.</summary>
    public void MergeMetadata(string folder, string uploadedCsv, IReadOnlyDictionary<string, string>? renames = null)
    {
        var (h0, rows) = ReadMeta(folder);
        var (h1, add) = Csv.Read(uploadedCsv);
        var header = h0.Concat(h1).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var index = new Dictionary<string, Dictionary<string, string>>();
        foreach (var r in rows) index[Stem(r.GetValueOrDefault("file_name"))] = r;
        foreach (var a in add)
        {
            var fn = a.GetValueOrDefault("file_name") ?? a.GetValueOrDefault("file") ?? "";
            var stem = Path.GetFileNameWithoutExtension(fn.Trim());
            if (stem.Length == 0) continue;
            if (renames != null && renames.TryGetValue(stem, out var saved)) { stem = saved; fn = saved; }
            if (!index.TryGetValue(stem.ToLowerInvariant(), out var row))
            {
                row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["file_name"] = fn };
                rows.Add(row); index[stem.ToLowerInvariant()] = row;
            }
            foreach (var (k, v) in a)
                if (!k.Equals("file", StringComparison.OrdinalIgnoreCase) && !k.Equals("file_name", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v))
                    row[k] = v;
        }
        WriteMeta(folder, header, rows);
    }

    /// <summary>Оновлює (або додає) рядок статті в metadata.csv папки — щоб зміни, внесені на сайті, не губилися при наступному запуску.</summary>
    public void UpsertMetadataRow(string folder, string fileKey, IReadOnlyDictionary<string, string> values)
    {
        if (!Directory.Exists(folder)) return;
        var (h, rows) = ReadMeta(folder);
        var row = rows.FirstOrDefault(r => Stem(r.GetValueOrDefault("file_name")) == fileKey.ToLowerInvariant());
        if (row == null)
        {
            var file = ArticleFiles(folder).Select(Path.GetFileName).FirstOrDefault(f => Path.GetFileNameWithoutExtension(f!).Equals(fileKey, StringComparison.OrdinalIgnoreCase));
            if (file == null) return;               // статті немає в папці — нічого синхронізувати
            row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["file_name"] = file };
            rows.Add(row);
        }
        foreach (var (k, v) in values) row[k] = v;
        WriteMeta(folder, h.Concat(values.Keys).ToList(), rows);
    }

    /// <summary>Копіює еталонний файл (concepts.csv / pairs.csv) у папку корпусу; старий зберігається як .bak.</summary>
    public async Task SaveSideFileAsync(string folder, string name, IFormFile file)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        if (File.Exists(path)) File.Copy(path, path + ".bak", true);
        await using var fs = File.Create(path);
        await file.CopyToAsync(fs);
    }

    // ---------- імпорт пакета корпусу ----------
    /// <summary>Розпаковує ZIP, створений експортом: статті → папка корпусу (наявні файли не перезаписуються), metadata/concepts/pairs.</summary>
    public ImportReport ImportZip(Stream zipStream, string? nameOverride, string fallbackName)
    {
        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read);
        long total = zip.Entries.Sum(e => e.Length);
        if (total > 3L * 1024 * 1024 * 1024) throw new InvalidDataException("Архів завеликий");

        string name = nameOverride?.Trim() ?? "";
        if (name.Length == 0)
        {
            var man = zip.GetEntry("manifest.json");
            if (man != null)
            {
                using var sr = new StreamReader(man.Open(), Encoding.UTF8);
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(sr.ReadToEnd());
                    if (doc.RootElement.TryGetProperty("corpus", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.String) name = c.GetString() ?? "";
                }
                catch { /* без маніфесту — візьмемо ім'я файлу */ }
            }
        }
        if (name.Length == 0) name = fallbackName;
        var folder = EnsureFolder(name);

        int added = 0, skipped = 0;
        var haveStems = ArticleFiles(folder).Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant()).ToHashSet();
        foreach (var e in zip.Entries)
        {
            var parts = e.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || e.Length == 0) continue;
            var dir = parts[0].ToLowerInvariant();
            var fn = Path.GetFileName(parts[^1]);               // тільки ім'я файлу: захист від шляхів на кшталт ../../
            if (fn.Length == 0 || fn.StartsWith('.')) continue;
            if (dir != "articles" || !AllowedExt.Contains(Path.GetExtension(fn).ToLowerInvariant())) continue;
            var stem = Path.GetFileNameWithoutExtension(fn).ToLowerInvariant();
            var target = Path.Combine(folder, fn);
            if (File.Exists(target) || haveStems.Contains(stem)) { skipped++; continue; }
            e.ExtractToFile(target, false);
            haveStems.Add(stem); added++;
        }

        bool meta = false, concepts = false, pairs = false;
        var me = zip.GetEntry("metadata.csv");
        if (me != null)
        {
            using var sr = new StreamReader(me.Open(), Encoding.UTF8);
            MergeMetadata(folder, sr.ReadToEnd());
            meta = true;
        }
        foreach (var side in new[] { "concepts.csv", "pairs.csv" })
        {
            var se = zip.GetEntry(side);
            var target = Path.Combine(folder, side);
            if (se == null || File.Exists(target)) continue;
            se.ExtractToFile(target, false);
            if (side == "concepts.csv") concepts = true; else pairs = true;
        }
        return new ImportReport(name, Slug(name), added, skipped, meta, concepts, pairs);
    }
}
