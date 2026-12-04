"""Аналіз зваженого неорієнтованого графа G_C."""
from __future__ import annotations
import networkx as nx
import numpy as np
import pandas as pd


def make_graph(labels: list[str], edges: list[tuple[int, int, float]]) -> nx.Graph:
    G = nx.Graph()
    G.add_nodes_from(range(len(labels)))
    for i, j, w in edges:
        if w > 0: G.add_edge(i, j, weight=w, dist=1.0 / w)      # d_ij = 1/w_ij
    nx.set_node_attributes(G, {i: l for i, l in enumerate(labels)}, "label")
    return G


def participation(G: nx.Graph, comm: dict) -> dict:
    """P_i = 1 − Σ_c (s_{i,c}/s_i)²"""
    P = {}
    for i in G:
        s = G.degree(i, weight="weight")
        if s == 0: P[i] = 0.0; continue
        per = {}
        for j in G[i]: per[comm[j]] = per.get(comm[j], 0) + G[i][j]["weight"]
        P[i] = 1 - sum((x / s) ** 2 for x in per.values())
    return P


def _louvain(H, seed, resolution):
    import community as community_louvain
    return community_louvain.best_partition(H, weight="weight", random_state=seed, resolution=resolution)


def _leiden(H, seed, resolution):
    """Leiden (leidenalg + igraph): максимізація модулярності з гарантією зв'язних спільнот."""
    import igraph as ig, leidenalg
    names = list(H); ix = {n: i for i, n in enumerate(names)}
    g = ig.Graph(n=len(names), edges=[(ix[u], ix[v]) for u, v in H.edges()])
    g.es["weight"] = [d["weight"] for _, _, d in H.edges(data=True)]
    part = leidenalg.find_partition(g, leidenalg.RBConfigurationVertexPartition, weights="weight",
                                    resolution_parameter=resolution, seed=seed)
    return {names[i]: c for c, members in enumerate(part) for i in members}


def analyze(G: nx.Graph, seed: int = 42, resolution: float = 1.0, algorithm: str = "louvain"):
    import community as community_louvain
    H = G.subgraph([n for n in G if G.degree(n) > 0]).copy()           # ізольовані вершини не беруть участі
    res = {"nodes": G.number_of_nodes(), "nodes_nonisolated": H.number_of_nodes(), "edges": G.number_of_edges(),
           "components": nx.number_connected_components(G),
           "largest_component": max((len(c) for c in nx.connected_components(G)), default=0),
           "density": nx.density(G)}
    if H.number_of_edges() == 0:
        return res, pd.DataFrame(), {}, {}
    # обидва алгоритми — для порівняння; основним є обраний
    parts, cmp_rows = {}, []
    for name, fn in (("louvain", _louvain), ("leiden", _leiden)):
        try:
            parts[name] = fn(H, seed, resolution)
        except Exception as e:                  # немає leidenalg/igraph
            cmp_rows.append({"algorithm": name, "available": False, "note": type(e).__name__})
            continue
        cmp_rows.append({"algorithm": name, "available": True, "communities": len(set(parts[name].values())),
                         "modularity_Q": community_louvain.modularity(parts[name], H, weight="weight")})
    used = algorithm if algorithm in parts else "louvain"
    if algorithm not in parts: res["community_note"] = f"{algorithm} недоступний — використано louvain"
    comm = parts[used]
    Q = community_louvain.modularity(comm, H, weight="weight")
    bet = nx.betweenness_centrality(H, weight="dist", normalized=True)
    wdeg = dict(H.degree(weight="weight")); deg = dict(H.degree())
    P = participation(H, comm)
    df = pd.DataFrame({"node": list(H), "label": [H.nodes[n]["label"] for n in H],
                       "degree": [deg[n] for n in H], "weighted_degree": [wdeg[n] for n in H],
                       "betweenness": [bet[n] for n in H], "community": [comm[n] for n in H],
                       "participation": [P[n] for n in H]}).sort_values("weighted_degree", ascending=False)
    res.update({"communities": len(set(comm.values())), "modularity_Q": Q,
                "community_algorithm": used, "community_comparison": cmp_rows})
    # найкоротші шляхи: середня довжина в найбільшій компоненті
    big = H.subgraph(max(nx.connected_components(H), key=len))
    if big.number_of_nodes() > 1:
        res["avg_shortest_path_d=1/w"] = nx.average_shortest_path_length(big, weight="dist")
    return res, df, comm, dict(bet)


def shortest_path(G: nx.Graph, a: str, b: str):
    lab = {d["label"]: n for n, d in G.nodes(data=True)}
    if a not in lab or b not in lab: return None
    try:
        p = nx.shortest_path(G, lab[a], lab[b], weight="dist")
        return [G.nodes[n]["label"] for n in p], nx.shortest_path_length(G, lab[a], lab[b], weight="dist")
    except nx.NetworkXNoPath:
        return "немає шляху (різні компоненти)", None
