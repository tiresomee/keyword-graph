namespace KeywordGraph.Api.Services;

/// <summary>Один рядок «автор статті» (вхід для побудови графа співавторства).</summary>
public record AuthorRow(int ArticleId, string Title, int? Year, string Lang, int AuthorId, string Name, int Position);

public record CoArticle(int Id, string Title, int? Year);
public record CoNode(int Id, string Name, int Articles, int Coauthors, int SharedTotal, int Component, int ComponentSize);
public record CoEdge(int S, int T, int W, List<CoArticle> Articles);
public record CoStats(int Authors, int Articles, int JointArticles, int Edges, int Components, int LargestComponent, int Isolated, int MaxShared);
public record CoGraph(CoStats Stats, List<CoNode> Nodes, List<CoEdge> Edges);

/// <summary>
/// Граф співавторства: вершини — автори, ребро (a, b) існує, якщо в них є спільні статті, а його вага —
/// кількість спільних статей w(a,b) = |{p : a ∈ Авт(p) ∧ b ∈ Авт(p)}|.
/// Компоненти зв'язності — групи авторів, пов'язаних ланцюжками співавторства.
/// </summary>
public static class CoauthorGraph
{
    public static CoGraph Build(IReadOnlyList<AuthorRow> rows, int minShared = 1, bool includeIsolated = false)
    {
        var byArticle = rows.GroupBy(r => r.ArticleId).ToDictionary(g => g.Key, g => g.GroupBy(x => x.AuthorId).Select(x => x.First()).OrderBy(x => x.Position).ToList());
        var names = rows.GroupBy(r => r.AuthorId).ToDictionary(g => g.Key, g => g.First().Name);
        var articlesOf = rows.GroupBy(r => r.AuthorId).ToDictionary(g => g.Key, g => g.Select(x => x.ArticleId).Distinct().Count());

        var pairs = new Dictionary<(int, int), List<CoArticle>>();
        int joint = 0;
        foreach (var (aid, list) in byArticle)
        {
            if (list.Count < 2) continue;
            joint++;
            var ca = new CoArticle(aid, list[0].Title, list[0].Year);
            for (int i = 0; i < list.Count; i++)
                for (int j = i + 1; j < list.Count; j++)
                {
                    var a = Math.Min(list[i].AuthorId, list[j].AuthorId);
                    var b = Math.Max(list[i].AuthorId, list[j].AuthorId);
                    if (!pairs.TryGetValue((a, b), out var l)) pairs[(a, b)] = l = new();
                    l.Add(ca);
                }
        }

        var edges = pairs.Where(p => p.Value.Count >= Math.Max(1, minShared))
            .Select(p => new CoEdge(p.Key.Item1, p.Key.Item2, p.Value.Count, p.Value.OrderBy(x => x.Year).ThenBy(x => x.Title).ToList()))
            .OrderByDescending(e => e.W).ThenBy(e => names[e.S]).ThenBy(e => names[e.T]).ToList();

        // компоненти зв'язності (union-find)
        var parent = names.Keys.ToDictionary(k => k, k => k);
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        foreach (var e in edges) { var ra = Find(e.S); var rb = Find(e.T); if (ra != rb) parent[ra] = rb; }
        var degree = new Dictionary<int, int>();
        var shared = new Dictionary<int, int>();
        foreach (var e in edges)
        {
            degree[e.S] = degree.GetValueOrDefault(e.S) + 1; degree[e.T] = degree.GetValueOrDefault(e.T) + 1;
            shared[e.S] = shared.GetValueOrDefault(e.S) + e.W; shared[e.T] = shared.GetValueOrDefault(e.T) + e.W;
        }
        var comps = names.Keys.GroupBy(Find).OrderByDescending(g => g.Count()).ThenBy(g => g.Min()).ToList();
        var compIndex = new Dictionary<int, int>();
        var compSize = new Dictionary<int, int>();
        for (int i = 0; i < comps.Count; i++) foreach (var a in comps[i]) { compIndex[a] = i; compSize[a] = comps[i].Count(); }

        var nodeIds = includeIsolated ? names.Keys.ToList() : degree.Keys.ToList();
        var nodes = nodeIds.Select(id => new CoNode(id, names[id], articlesOf[id], degree.GetValueOrDefault(id), shared.GetValueOrDefault(id), compIndex[id], compSize[id]))
            .OrderByDescending(n => n.SharedTotal).ThenByDescending(n => n.Articles).ThenBy(n => n.Name).ToList();

        var stats = new CoStats(
            Authors: names.Count, Articles: byArticle.Count, JointArticles: joint, Edges: edges.Count,
            Components: comps.Count(g => g.Count() > 1), LargestComponent: comps.Count > 0 ? comps[0].Count() : 0,
            Isolated: names.Count - degree.Count, MaxShared: edges.Count > 0 ? edges[0].W : 0);
        return new CoGraph(stats, nodes, edges);
    }
}
