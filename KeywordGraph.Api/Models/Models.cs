namespace KeywordGraph.Api.Models;

public class AnalysisOptions
{
    /// <summary>Команда запуску Python: "python" (Windows) або "python3" (Linux/macOS), або повний шлях до venv.</summary>
    public string PythonExecutable { get; set; } = "python";
    /// <summary>Папка з Python-рушієм (містить пакет kwgraph і data/). Відносна — від папки проєкту API.</summary>
    public string EngineDir { get; set; } = "../engine";
    /// <summary>Де зберігаються завантажені статті та результати.</summary>
    public string StorageDir { get; set; } = "jobs";
    public int TimeoutMinutes { get; set; } = 60;
    /// <summary>Папка з підготовленими корпусами (підпапки з PDF/TXT і metadata.csv). Відносна — від папки проєкту API.</summary>
    public string CorpusDir { get; set; } = "corpus";
    /// <summary>Папка кешу моделей HuggingFace (SBERT, MarianMT). Має бути БЕЗ кирилиці в шляху: sentencepiece на Windows
    /// не читає файли зі шляхів з не-ASCII символами (напр. C:\Users\Администратор). Відносна — від папки проєкту API.</summary>
    public string HfHome { get; set; } = "hf_cache";
    /// <summary>Чи зберігати результати в базі даних.</summary>
    public bool UseDatabase { get; set; } = true;
}

public class AnalysisRequest
{
    public List<IFormFile>? Articles { get; set; }
    /// <summary>Мова кожного файлу (в тому ж порядку): auto | uk | en.</summary>
    public List<string>? Languages { get; set; }
    /// <summary>Необов'язковий CSV з еталонними поняттями: concept_id,uk,en,topic.</summary>
    public IFormFile? Concepts { get; set; }
    public IFormFile? Pairs { get; set; }          // експертна розмітка пар понять (pairs.csv)
    public string Community { get; set; } = "louvain";
    public bool UseDemo { get; set; }
    /// <summary>Назва корпусу в БД (наприклад, «Комп'ютерні науки»).</summary>
    public string? CorpusName { get; set; }
    /// <summary>Ім'я підпапки в Analysis:CorpusDir — імпортувати корпус звідти замість завантаження файлів.</summary>
    public string? CorpusFolder { get; set; }
    /// <summary>Необов'язковий metadata.csv (file_name,title,year,journal,doi,url) до завантажених файлів.</summary>
    public IFormFile? Metadata { get; set; }
    public int K { get; set; } = 5;
    public string Method { get; set; } = "auto";
    public string Mode { get; set; } = "auto";
    public string Weight { get; set; } = "auto";
    public string Embedder { get; set; } = "auto";
    public string Translator { get; set; } = "auto";
    public double EdgeBudget { get; set; } = 2.5;
}

public class JobInfo
{
    public string Id { get; set; } = "";
    /// <summary>Queued | Running | Done | Failed</summary>
    public string Status { get; set; } = "Queued";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedAt { get; set; }
    public int Articles { get; set; }
    public bool Demo { get; set; }
    public string Summary { get; set; } = "";
    public string? Error { get; set; }
    public string Log { get; set; } = "";
    public string CorpusName { get; set; } = "";
    public string? MetadataPath { get; set; }
    /// <summary>Id запуску в БД (після успішного імпорту).</summary>
    public int? RunId { get; set; }
    public string? ImportError { get; set; }
}

public class ArticleEdit
{
    public string? Title { get; set; }
    public int? Year { get; set; }
    public string? Journal { get; set; }
    public string? Doi { get; set; }
    public string? Url { get; set; }
    /// <summary>Автори через «;» (або кому).</summary>
    public string? Authors { get; set; }
}

public class MergeAuthorsRequest { public int FromId { get; set; } public int ToId { get; set; } }
public class RenameAuthorRequest { public string Name { get; set; } = ""; }
