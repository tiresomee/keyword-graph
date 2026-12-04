using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using KeywordGraph.Api.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KeywordGraph.Api.Services;

/// <summary>
/// Зберігає завдання на диску (jobs/{id}/raw, jobs/{id}/out, jobs/{id}/status.json)
/// і по черзі запускає Python-рушій: python -m kwgraph.run ...
/// </summary>
public class AnalysisRunner
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly AnalysisOptions _opt;
    private readonly ILogger<AnalysisRunner> _log;
    private readonly IServiceScopeFactory _scopes;
    private readonly ConcurrentDictionary<string, JobInfo> _jobs = new();
    private readonly SemaphoreSlim _gate = new(1, 1);   // один аналіз одночасно (важкі моделі)

    public string EngineDir { get; }
    public string StorageDir { get; }
    public string CorpusDir { get; }
    public string HfHome { get; }

    public AnalysisRunner(IOptions<AnalysisOptions> opt, IHostEnvironment env, ILogger<AnalysisRunner> log, IServiceScopeFactory scopes)
    {
        _opt = opt.Value;
        _log = log;
        _scopes = scopes;
        CorpusDir = Path.GetFullPath(Path.IsPathRooted(_opt.CorpusDir) ? _opt.CorpusDir : Path.Combine(env.ContentRootPath, _opt.CorpusDir));
        HfHome = string.IsNullOrWhiteSpace(_opt.HfHome) ? "" : Path.GetFullPath(Path.IsPathRooted(_opt.HfHome) ? _opt.HfHome : Path.Combine(env.ContentRootPath, _opt.HfHome));
        EngineDir = Path.GetFullPath(Path.IsPathRooted(_opt.EngineDir) ? _opt.EngineDir : Path.Combine(env.ContentRootPath, _opt.EngineDir));
        StorageDir = Path.GetFullPath(Path.IsPathRooted(_opt.StorageDir) ? _opt.StorageDir : Path.Combine(env.ContentRootPath, _opt.StorageDir));
        Directory.CreateDirectory(StorageDir);

        foreach (var dir in Directory.GetDirectories(StorageDir))
        {
            var f = Path.Combine(dir, "status.json");
            if (!File.Exists(f)) continue;
            try
            {
                var job = JsonSerializer.Deserialize<JobInfo>(File.ReadAllText(f));
                if (job == null) continue;
                if (job.Status is "Queued" or "Running") { job.Status = "Failed"; job.Error = "Перервано перезапуском сервера"; }
                _jobs[job.Id] = job;
            }
            catch (Exception ex) { _log.LogWarning(ex, "Не вдалося прочитати {File}", f); }
        }
    }

    public string JobDir(string id) => Path.Combine(StorageDir, id);
    public string RawDir(string id) => Path.Combine(JobDir(id), "raw");
    public string OutDir(string id) => Path.Combine(JobDir(id), "out");

    public JobInfo? Get(string id) => _jobs.TryGetValue(id, out var j) ? j : null;
    public IEnumerable<JobInfo> List() => _jobs.Values.OrderByDescending(j => j.CreatedAt);

    public JobInfo Create(int articles, bool demo)
    {
        var job = new JobInfo { Id = Guid.NewGuid().ToString("N"), Articles = articles, Demo = demo };
        Directory.CreateDirectory(RawDir(job.Id));
        Directory.CreateDirectory(OutDir(job.Id));
        _jobs[job.Id] = job;
        Save(job);
        return job;
    }

    public bool Delete(string id)
    {
        if (!_jobs.TryGetValue(id, out var job) || job.Status == "Running") return false;
        _jobs.TryRemove(id, out _);
        try { Directory.Delete(JobDir(id), true); } catch (Exception ex) { _log.LogWarning(ex, "delete {Id}", id); }
        return true;
    }

    private void Save(JobInfo job)
    {
        try { File.WriteAllText(Path.Combine(JobDir(job.Id), "status.json"), JsonSerializer.Serialize(job, JsonOpts)); }
        catch (Exception ex) { _log.LogWarning(ex, "save {Id}", job.Id); }
    }

    private static void Append(JobInfo job, string line)
    {
        lock (job)
        {
            job.Log += line + "\n";
            if (job.Log.Length > 20000) job.Log = job.Log[^20000..];
        }
    }

    /// <summary>Ставить завдання в чергу й повертається одразу.</summary>
    public void Start(JobInfo job, IReadOnlyList<string> pyArgs)
    {
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync();
            try { await RunAsync(job, pyArgs); }
            finally { _gate.Release(); }
        });
    }

    private async Task RunAsync(JobInfo job, IReadOnlyList<string> pyArgs)
    {
        job.Status = "Running";
        Save(job);
        try
        {
            var psi = NewPsi("kwgraph.run", pyArgs);

            using var proc = new Process { StartInfo = psi };
            proc.OutputDataReceived += (_, e) => { if (e.Data != null) Append(job, e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null && !e.Data.Contains("Warning")) Append(job, e.Data); };
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(_opt.TimeoutMinutes));
            try { await proc.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { proc.Kill(true); } catch { /* ignore */ }
                throw new TimeoutException($"Перевищено ліміт часу ({_opt.TimeoutMinutes} хв)");
            }

            var resultFile = Path.Combine(OutDir(job.Id), "result.json");
            if (proc.ExitCode == 0 && File.Exists(resultFile))
            {
                job.Status = "Done";
                job.Summary = ReadSummary(resultFile);
                if (_opt.UseDatabase) await ImportToDbAsync(job, resultFile);
            }
            else
            {
                job.Status = "Failed";
                job.Error = $"Python завершився з кодом {proc.ExitCode}. Див. журнал.";
            }
        }
        catch (Exception ex)
        {
            job.Status = "Failed";
            job.Error = ex.Message;
            Append(job, "ПОМИЛКА: " + ex.Message);
        }
        finally
        {
            job.FinishedAt = DateTime.UtcNow;
            Save(job);
        }
    }

    /// <summary>Параметри запуску Python-модуля рушія: python -m {module} {args}.</summary>
    private ProcessStartInfo NewPsi(string module, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ResolvePython(),
            WorkingDirectory = EngineDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-m");
        psi.ArgumentList.Add(module);
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONWARNINGS"] = "ignore";
        if (HfHome.Length > 0)
        {
            Directory.CreateDirectory(HfHome);
            psi.Environment["HF_HOME"] = HfHome;                 // кеш моделей — у папці з ASCII-шляхом
            psi.Environment["HF_HUB_DISABLE_SYMLINKS_WARNING"] = "1";
        }
        return psi;
    }

    /// <summary>Коротка допоміжна задача рушія (без черги аналізів): повертає код виходу й вивід.</summary>
    public async Task<(int ExitCode, string Output)> RunEngineAsync(string module, IEnumerable<string> args, TimeSpan timeout)
    {
        using var proc = new Process { StartInfo = NewPsi(module, args) };
        var sb = new StringBuilder();
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null && !e.Data.Contains("Warning")) lock (sb) sb.AppendLine(e.Data); };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        using var cts = new CancellationTokenSource(timeout);
        try { await proc.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { proc.Kill(true); } catch { /* ignore */ }
            throw new TimeoutException("Перевищено ліміт часу");
        }
        return (proc.ExitCode, sb.ToString());
    }

    /// <summary>Додає рядок у журнал завдання (видно на сторінці результатів).</summary>
    public static void Log(JobInfo job, string line) => Append(job, line);

    private async Task ImportToDbAsync(JobInfo job, string resultFile)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var importer = scope.ServiceProvider.GetRequiredService<ResultImporter>();
            job.RunId = await importer.ImportAsync(job, resultFile, job.CorpusName, job.MetadataPath);
            Append(job, $"Результат збережено в БД (запуск №{job.RunId})");
        }
        catch (Exception ex)
        {
            job.ImportError = ex.Message;
            _log.LogError(ex, "Імпорт у БД не вдався");
            Append(job, "ПОПЕРЕДЖЕННЯ: результат не збережено в БД: " + ex.Message);
        }
    }

    private static string ReadSummary(string resultFile)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(resultFile));
            var s = doc.RootElement.GetProperty("summary");
            int nodes = s.TryGetProperty("nodes", out var n) ? n.GetInt32() : 0;
            int edges = s.TryGetProperty("edges", out var e) ? e.GetInt32() : 0;
            string comm = s.TryGetProperty("communities", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32().ToString() : "—";
            return $"{nodes} вершин, {edges} ребер, спільнот: {comm}";
        }
        catch { return ""; }
    }

    /// <summary>Якщо в налаштуваннях просто "python", а в папці рушія є .venv — беремо Python із нього
    /// (тоді не треба вказувати повний шлях і він не збивається після оновлення архіву).</summary>
    private string ResolvePython()
    {
        var p = _opt.PythonExecutable;
        if (string.IsNullOrWhiteSpace(p) || p == "python" || p == "python3")
        {
            var win = Path.Combine(EngineDir, ".venv", "Scripts", "python.exe");
            var nix = Path.Combine(EngineDir, ".venv", "bin", "python");
            if (File.Exists(win)) return win;
            if (File.Exists(nix)) return nix;
        }
        return p;
    }
}
