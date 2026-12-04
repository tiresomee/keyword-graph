using System.Text.Json.Serialization;

namespace KeywordGraph.Web.Models;

public class TableStat { public string Table { get; set; } = ""; public string Description { get; set; } = ""; public int Rows { get; set; } }
public class CorpusDto { public int Id { get; set; } public string Name { get; set; } = ""; public int Articles { get; set; } public int Files { get; set; } }
public class LangCount { public string Lang { get; set; } = ""; public int Count { get; set; } }
public class YearCount { public int? Year { get; set; } public int Count { get; set; } }
public class StatsDto
{
    public List<TableStat> Tables { get; set; } = new();
    public List<CorpusDto> Corpora { get; set; } = new();
    public List<LangCount> ByLang { get; set; } = new();
    public List<YearCount> ByYear { get; set; } = new();
}

public class JournalDto { public int Id { get; set; } public string Name { get; set; } = ""; public int Articles { get; set; } }

public class Paged<T>
{
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public List<T> Items { get; set; } = new();
    public int Pages => PageSize <= 0 ? 1 : Math.Max(1, (Total + PageSize - 1) / PageSize);
}

public class ArticleRow
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Lang { get; set; } = "";
    public int? Year { get; set; }
    public string? Journal { get; set; }
    public string? Doi { get; set; }
    public string? Url { get; set; }
    public int WordCount { get; set; }
    public int AuthorKeywords { get; set; }
    public List<string> Authors { get; set; } = new();
}

public class KwRow { public string Form { get; set; } = ""; public int Rank { get; set; } public double Omega { get; set; } public string Concept { get; set; } = ""; public int ConceptId { get; set; } }
public class CandRow { public string Form { get; set; } = ""; public int Freq { get; set; } public double RNorm { get; set; } }

public class ArticleDetail
{
    public ArticleDetailInfo Article { get; set; } = new();
    public List<KwRow> Keywords { get; set; } = new();
    public List<CandRow> Candidates { get; set; } = new();
}

public class ArticleDetailInfo
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Lang { get; set; } = "";
    public int? Year { get; set; }
    public string? Journal { get; set; }
    public string? Doi { get; set; }
    public string? Url { get; set; }
    public int WordCount { get; set; }
    public string FileKey { get; set; } = "";
    public string Excerpt { get; set; } = "";
    public List<string> AuthorKeywords { get; set; } = new();
    public List<string> Authors { get; set; } = new();
}

public class RunRow
{
    public int Id { get; set; }
    public string JobId { get; set; } = "";
    public string Corpus { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public string Extractor { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Weight { get; set; } = "";
    public int K { get; set; }
    public int ArticlesCount { get; set; }
    public int NodesCount { get; set; }
    public int EdgesCount { get; set; }
    public int CommunitiesCount { get; set; }
    public double? Modularity { get; set; }
    public double? Nmi { get; set; }
}

public class ConceptRow
{
    public int Id { get; set; }
    public string Label { get; set; } = "";
    public int Df { get; set; }
    public int Degree { get; set; }
    public double WeightedDegree { get; set; }
    public double Betweenness { get; set; }
    public int Community { get; set; }
    public List<string> Forms { get; set; } = new();
}

public class ConceptInfo
{
    public int Id { get; set; }
    public int RunId { get; set; }
    public string Label { get; set; } = "";
    public int Df { get; set; }
    public int Degree { get; set; }
    public double WeightedDegree { get; set; }
    public double Betweenness { get; set; }
    public int Community { get; set; }
    public double Participation { get; set; }
    public List<FormDto> Forms { get; set; } = new();
}

public class NeighbourRow
{
    public int OtherId { get; set; }
    public string Other { get; set; } = "";
    public double Weight { get; set; }
    public double Count { get; set; }
    public double Jaccard { get; set; }
    public double Npmi { get; set; }
    public double Cosine { get; set; }
    public double Combined { get; set; }
}

public class ConceptArticle { public int ArticleId { get; set; } public string Title { get; set; } = ""; public string Lang { get; set; } = ""; public string Form { get; set; } = ""; public double Omega { get; set; } }

public class ConceptDetail
{
    public ConceptInfo Concept { get; set; } = new();
    public List<NeighbourRow> Neighbours { get; set; } = new();
    public List<ConceptArticle> Articles { get; set; } = new();
}

public class ConceptRef { public int Id { get; set; } public string Label { get; set; } = ""; public int Df { get; set; } }

public class ExampleDto
{
    public int N { get; set; }
    public ConceptRef A { get; set; } = new();
    public ConceptRef B { get; set; } = new();
    public int Nij { get; set; }
    public double? Cosine { get; set; }
    public double? Combined { get; set; }
    public double? Weight { get; set; }
}

public class CorpusFolder { public string Name { get; set; } = ""; public int Files { get; set; } public bool HasMetadata { get; set; } public bool HasConcepts { get; set; } public bool HasPairs { get; set; } }

public class GraphNodeDb { public int Id { get; set; } public string Label { get; set; } = ""; public int Df { get; set; } public int Degree { get; set; } public double WeightedDegree { get; set; } public int Community { get; set; } public string Lang { get; set; } = ""; }
public class GraphEdgeDb { public int S { get; set; } public int T { get; set; } public double W { get; set; } }
public class GraphDb { public List<GraphNodeDb> Nodes { get; set; } = new(); public List<GraphEdgeDb> Edges { get; set; } = new(); }

public class FreqRow
{
    public int Id { get; set; }
    public string Label { get; set; } = "";
    public int Community { get; set; }
    public List<string> Forms { get; set; } = new();
    public int Articles { get; set; }
    public int Uk { get; set; }
    public int En { get; set; }
    public int Mentions { get; set; }
    public double Share { get; set; }
}
public class HistBin { public int Articles { get; set; } public int Concepts { get; set; } }
public class FreqDto { public int ArticlesCount { get; set; } public int TotalConcepts { get; set; } public List<FreqRow> Items { get; set; } = new(); public List<HistBin> Histogram { get; set; } = new(); }

public class MetricDb { public string Stage { get; set; } = ""; public string Name { get; set; } = ""; public string Variant { get; set; } = ""; public double? Precision { get; set; } public double? Recall { get; set; } public double? F1 { get; set; } }

// ---- автори й граф співавторства ----
public class CoArticleDto { public int Id { get; set; } public string Title { get; set; } = ""; public int? Year { get; set; } }
public class CoNodeDto { public int Id { get; set; } public string Name { get; set; } = ""; public int Articles { get; set; } public int Coauthors { get; set; } public int SharedTotal { get; set; } public int Component { get; set; } public int ComponentSize { get; set; } }
public class CoEdgeDto { public int S { get; set; } public int T { get; set; } public int W { get; set; } public List<CoArticleDto> Articles { get; set; } = new(); }
public class CoStatsDto { public int Authors { get; set; } public int Articles { get; set; } public int JointArticles { get; set; } public int Edges { get; set; } public int Components { get; set; } public int LargestComponent { get; set; } public int Isolated { get; set; } public int MaxShared { get; set; } }
public class CoGraphDto
{
    public CoStatsDto Stats { get; set; } = new();
    public List<CoNodeDto> Nodes { get; set; } = new();
    public List<CoEdgeDto> Edges { get; set; } = new();
    public int TotalArticles { get; set; }
    public int WithoutAuthors { get; set; }
}
public class AuthorArticleDto { public int ArticleId { get; set; } public string Title { get; set; } = ""; public int? Year { get; set; } public string Lang { get; set; } = ""; }
public class AuthorCoDto { public int Id { get; set; } public string Name { get; set; } = ""; public int Shared { get; set; } }
public class AuthorRef { public int Id { get; set; } public string Name { get; set; } = ""; }
public class AuthorDetailDto { public AuthorRef Author { get; set; } = new(); public List<AuthorArticleDto> Articles { get; set; } = new(); public List<AuthorCoDto> Coauthors { get; set; } = new(); }
public class ExtractAuthorsResult { public int Articles { get; set; } public int Updated { get; set; } public int KeptExisting { get; set; } public int NoAuthorsFound { get; set; } }
public class ImportResultDto { public string Name { get; set; } = ""; public string Folder { get; set; } = ""; public int FilesAdded { get; set; } public int FilesSkipped { get; set; } public bool Metadata { get; set; } public bool Concepts { get; set; } public bool Pairs { get; set; } }
public class ArticleEditDto { public string? Title { get; set; } public int? Year { get; set; } public string? Journal { get; set; } public string? Doi { get; set; } public string? Url { get; set; } public string? Authors { get; set; } }
