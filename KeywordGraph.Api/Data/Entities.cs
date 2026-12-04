namespace KeywordGraph.Api.Data;

/// <summary>Корпус статей однієї предметної галузі (наприклад, «Комп'ютерні науки»).</summary>
public class Corpus
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Domain { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<Article> Articles { get; set; } = new();
}

public class Journal
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<Article> Articles { get; set; } = new();
}

public class Article
{
    public int Id { get; set; }
    public int CorpusId { get; set; }
    public Corpus Corpus { get; set; } = null!;
    public int? JournalId { get; set; }
    public Journal? Journal { get; set; }

    public string Title { get; set; } = "";
    /// <summary>uk | en</summary>
    public string Lang { get; set; } = "en";
    public int? Year { get; set; }
    public string? Doi { get; set; }
    public string? Url { get; set; }
    /// <summary>Ім'я вихідного файлу без розширення (ідентифікатор у рушії).</summary>
    public string FileKey { get; set; } = "";
    /// <summary>SHA-256 очищеного тексту — захист від дублів у межах корпусу.</summary>
    public string ContentHash { get; set; } = "";
    public string Text { get; set; } = "";
    public int WordCount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<AuthorKeyword> AuthorKeywords { get; set; } = new();
    public List<ArticleAuthor> Authors { get; set; } = new();
}

/// <summary>Автор (людина). NormKey — ключ для об'єднання варіантів запису імені: «прізвище|перша літера імені».</summary>
public class Author
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string NormKey { get; set; } = "";
    public List<ArticleAuthor> Articles { get; set; } = new();
}

/// <summary>Зв'язок «стаття — автор» (багато до багатьох); Position — порядок у списку авторів.</summary>
public class ArticleAuthor
{
    public int Id { get; set; }
    public int ArticleId { get; set; }
    public Article Article { get; set; } = null!;
    public int AuthorId { get; set; }
    public Author Author { get; set; } = null!;
    public int Position { get; set; }
}

/// <summary>Авторські ключові слова — еталон для оцінювання (алгоритмам не подаються).</summary>
public class AuthorKeyword
{
    public int Id { get; set; }
    public int ArticleId { get; set; }
    public Article Article { get; set; } = null!;
    public string Form { get; set; } = "";
}

/// <summary>Один запуск експерименту над корпусом.</summary>
public class Run
{
    public int Id { get; set; }
    public string JobId { get; set; } = "";
    public int CorpusId { get; set; }
    public Corpus Corpus { get; set; } = null!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string Extractor { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Weight { get; set; } = "";
    public int K { get; set; }
    public string Embedder { get; set; } = "";
    public string Translator { get; set; } = "";
    public int ArticlesCount { get; set; }
    public int NodesCount { get; set; }
    public int EdgesCount { get; set; }
    public int CommunitiesCount { get; set; }
    public double? Modularity { get; set; }
    public double? Nmi { get; set; }
    public string SummaryJson { get; set; } = "{}";

    public List<Concept> Concepts { get; set; } = new();
}

/// <summary>Канонічне ключове слово (вершина графа G_C) у межах запуску.</summary>
public class Concept
{
    public int Id { get; set; }
    public int RunId { get; set; }
    public Run Run { get; set; } = null!;
    public int LocalIndex { get; set; }
    public string Label { get; set; } = "";
    /// <summary>df_sel — у скількох статтях відібрано.</summary>
    public int Df { get; set; }
    public int Degree { get; set; }
    public double WeightedDegree { get; set; }
    public double Betweenness { get; set; }
    public int Community { get; set; }
    public double Participation { get; set; }
    public List<ConceptForm> Forms { get; set; } = new();
}

/// <summary>Мовна форма поняття (відображення κ: F → C).</summary>
public class ConceptForm
{
    public int Id { get; set; }
    public int ConceptId { get; set; }
    public Concept Concept { get; set; } = null!;
    public string Form { get; set; } = "";
    public string Lang { get; set; } = "";
}

/// <summary>Ребро двочасткового графа B: ключове слово c відібране зі статті p з вагою ω(p,c).</summary>
public class ExtractedKeyword
{
    public int Id { get; set; }
    public int RunId { get; set; }
    public Run Run { get; set; } = null!;
    public int ArticleId { get; set; }
    public Article Article { get; set; } = null!;
    public int ConceptId { get; set; }
    public Concept Concept { get; set; } = null!;
    public string Form { get; set; } = "";
    public int Rank { get; set; }
    public double Omega { get; set; }
}

/// <summary>Кандидат у ключові слова: f_pc та нормалізована оцінка r_norm.</summary>
public class CandidateScore
{
    public int Id { get; set; }
    public int RunId { get; set; }
    public Run Run { get; set; } = null!;
    public int ArticleId { get; set; }
    public Article Article { get; set; } = null!;
    public string Form { get; set; } = "";
    public int Freq { get; set; }
    public double RNorm { get; set; }
}

/// <summary>Ребро графа ключових слів з усіма способами ваг.</summary>
public class ConceptEdge
{
    public int Id { get; set; }
    public int RunId { get; set; }
    public Run Run { get; set; } = null!;
    public int SourceId { get; set; }
    public Concept Source { get; set; } = null!;
    public int TargetId { get; set; }
    public Concept Target { get; set; } = null!;
    public double Weight { get; set; }
    public double Count { get; set; }
    public double Jaccard { get; set; }
    public double Npmi { get; set; }
    public double Cosine { get; set; }
    public double Combined { get; set; }
}

/// <summary>Метрики експерименту (виділення / зіставлення / ребра).</summary>
public class MetricRow
{
    public int Id { get; set; }
    public int RunId { get; set; }
    public Run Run { get; set; } = null!;
    /// <summary>extraction | matching | edges</summary>
    public string Stage { get; set; } = "";
    public string Name { get; set; } = "";
    public string Variant { get; set; } = "";
    public double? Precision { get; set; }
    public double? Recall { get; set; }
    public double? F1 { get; set; }
    public string ExtraJson { get; set; } = "{}";
}
