"""Повний експеримент: python -m kwgraph.run --raw data/raw --out outputs"""
from __future__ import annotations
import argparse, csv, json, random
from pathlib import Path
import numpy as np, pandas as pd
import networkx as nx

from .text import load_corpus, load_metadata, Normalizer, candidates_for_doc, min_freq_for
from .embed import get_embedder
from .extractors import METHODS, extract
from .matching import MODES, Matcher, get_translator, load_glossary, build_canonical
from .graph import WEIGHTS, build_bipartite, pair_scores, edges_from
from .analysis import make_graph, analyze, shortest_path
from .evaluate import prf, best_threshold, stratified_split, keyword_prf_at_k


def log(*a): print(*a, flush=True)


def load_concepts(path, nz):
    rows = list(csv.DictReader(open(path, encoding="utf-8-sig")))
    for r in rows:
        r["uk_n"] = nz.norm_string(r["uk"], "uk"); r["en_n"] = nz.norm_string(r["en"], "en")
    return rows


REL_YES = {"semantic", "thematic", "contextual", "1", "yes", "так", "true", "семантичний", "тематичний", "контекстний"}
REL_NO = {"none", "0", "no", "ні", "false", "немає", ""}


def load_pair_labels(path):
    """pairs.csv: concept_a,concept_b,relation — relation: semantic | thematic | contextual | none (або 1/0).
    Повертає {frozenset({a,b}): (related: bool, relation: str)} — експертна розмітка пар."""
    out = {}
    for r in csv.DictReader(open(path, encoding="utf-8-sig")):
        a, b = (r.get("concept_a") or "").strip(), (r.get("concept_b") or "").strip()
        rel = (r.get("relation") or "").strip().lower()
        if not a or not b or a == b: continue
        if rel in REL_YES: out[frozenset((a, b))] = (True, rel if rel in ("semantic", "thematic", "contextual") else "related")
        elif rel in REL_NO: out[frozenset((a, b))] = (False, "none")
    return out


# ---------------- Етап 1: виділення ----------------
def stage1(docs, nz, cands, emb, K_list, K_main, gold_by_doc):
    rows, sel_main = [], {}
    for m in METHODS:
        for K in K_list:
            sel, _ = extract(m, docs, nz, cands, emb, K)
            if K == K_main: sel_main[m] = sel
            for lenient in (False, True):
                vals = {"uk": [], "en": []}
                for d in docs:
                    ranked = list(sel[d.pid]); g = gold_by_doc[d.pid]
                    vals[d.lang].append(keyword_prf_at_k(ranked, g, K, lenient))
                allv = vals["uk"] + vals["en"]
                for lang, v in (("all", allv), ("uk", vals["uk"]), ("en", vals["en"])):
                    a = np.mean(v, axis=0)
                    rows.append({"method": m, "K": K, "match": "lenient" if lenient else "strict", "lang": lang,
                                 "P@K": a[0], "R@K": a[1], "F1@K": a[2]})
    return pd.DataFrame(rows), sel_main


# ---------------- Етап 2a: зіставлення мов ----------------
def make_dbi(concepts, seed):
    rng = random.Random(seed); pairs = []
    for r in concepts:
        pairs.append((r["uk_n"], r["en_n"], 1, r["concept_id"]))
    for r in concepts:
        same = [x for x in concepts if x["topic"] == r["topic"] and x["concept_id"] != r["concept_id"]]
        diff = [x for x in concepts if x["topic"] != r["topic"]]
        for x in rng.sample(same, min(2, len(same))) + rng.sample(diff, 1):   # «тематично близькі, але різні»
            pairs.append((r["uk_n"], x["en_n"], 0, r["concept_id"]))
    return pairs


def pair_scores_for(matcher, pairs):
    U = sorted({p[0] for p in pairs}); E = sorted({p[1] for p in pairs})
    S = matcher.score_matrix(U, E); iu = {u: i for i, u in enumerate(U)}; ie = {e: j for j, e in enumerate(E)}
    return np.array([S[iu[u], ie[e]] for u, e, *_ in pairs])


def stage2a(concepts, nz, emb, translator, seed):
    pairs = make_dbi(concepts, seed)
    y = np.array([p[2] for p in pairs], bool)
    # розбиття за концептами (щоб пари одного поняття не потрапили в обидві частини)
    cids = sorted({p[3] for p in pairs}); rng = random.Random(seed); rng.shuffle(cids)
    val_c = set(cids[:len(cids) // 2]); val = np.array([p[3] in val_c for p in pairs])
    rows, cfg = [], {}
    for mode in MODES:
        betas = [0.25, 0.5, 0.75] if mode == "combined" else [0.5]
        best = None
        for beta in betas:
            s = pair_scores_for(Matcher(mode, nz, emb, translator, beta), pairs)
            if mode in ("off", "translate"): tau = 0.5
            else: tau, _ = best_threshold(s[val], y[val])
            fv = prf(y[val], s[val] >= tau)["F1"]
            if best is None or fv > best[0]: best = (fv, beta, tau, s)
        fv, beta, tau, s = best
        pt = prf(y[~val], s[~val] >= tau); pa = prf(y, s >= tau)
        rows.append({"mode": mode, "beta": beta if mode == "combined" else None, "tau": tau,
                     "val_F1": fv, "test_P": pt["P"], "test_R": pt["R"], "test_F1": pt["F1"],
                     "all_P": pa["P"], "all_R": pa["R"], "all_F1": pa["F1"], "pairs": len(pairs), "positives": int(y.sum())})
        cfg[mode] = {"beta": beta, "tau": tau}
    return pd.DataFrame(rows), cfg


# ---------------- канонізація й граф ----------------
def canonicalize(docs, sel, mode, cfg, nz, emb, translator):
    forms = {"uk": sorted({k for d in docs if d.lang == "uk" for k in sel[d.pid]}),
             "en": sorted({k for d in docs if d.lang == "en" for k in sel[d.pid]})}
    m = Matcher(mode, nz, emb, translator, cfg[mode]["beta"])
    S = m.score_matrix(forms["uk"], forms["en"])
    kappa, labels = build_canonical(forms, {}, S, cfg[mode]["tau"])
    return kappa, labels


def node_vectors(kappa, labels, emb):
    items = list(kappa.items()); V = emb.encode([k[0] for k, _ in items], [k[1] for k, _ in items])
    ids = sorted(labels); acc = {i: [] for i in ids}
    for (k, c), v in zip(items, V): acc[c].append(v)
    M = np.array([np.mean(acc[i], 0) for i in ids]); n = np.linalg.norm(M, axis=1, keepdims=True); n[n == 0] = 1
    return ids, M / n


def gold_map(kappa, concepts):
    """canonical id → concept_id (через збіг нормалізованих форм)."""
    by_form = {}
    for r in concepts: by_form[(r["uk_n"], "uk")] = r["concept_id"]; by_form[(r["en_n"], "en")] = r["concept_id"]
    res = {}
    for (k, l), c in kappa.items():
        if (k, l) in by_form: res.setdefault(c, by_form[(k, l)])
    return res


# ---------------- Етап 2b: ваги ребер ----------------
def stage2b(A, nodevecs, cid_list, gmap, topic_of, seed, pair_labels=None):
    """Пари вершин із золотою розміткою.
    Якщо є експертна розмітка пар (pairs.csv) — позитив: експерт позначив пару як семантично/тематично/контекстно
    пов'язану; інакше — спрощення: позитив — поняття з однієї підтеми."""
    idx = [i for i, c in enumerate(cid_list) if c in gmap]
    rel_of: dict[tuple[int, int], str] = {}
    if pair_labels:
        by_concept: dict[str, list[int]] = {}
        for i in idx: by_concept.setdefault(gmap[cid_list[i]], []).append(i)
        lab = {}
        for key, (yes, rel) in pair_labels.items():
            ca, cb = tuple(key)
            for a in by_concept.get(ca, []):
                for b in by_concept.get(cb, []):
                    if a != b: lab[(min(a, b), max(a, b))] = (yes, rel)
        pairs = sorted(lab)
        y = np.array([lab[p][0] for p in pairs], bool)
        rel_of = {p: lab[p][1] for p in pairs}
        if len(pairs) < 10 or y.sum() == 0 or y.all():
            pairs = []                      # замало розмітки — повертаємося до розмітки за підтемами
    if not pair_labels or not pairs:
        pairs = [(a, b) for ai, a in enumerate(idx) for b in idx[ai + 1:]]
        if len(pairs) < 10: return pd.DataFrame(), None, pairs
        y = np.array([topic_of[gmap[cid_list[a]]] == topic_of[gmap[cid_list[b]]] for a, b in pairs])
        rel_of = {}
    val = stratified_split(y, seed)
    rows = []; best_cfg = {}
    for w in WEIGHTS:
        alphas = [0.0, 0.25, 0.5, 0.75, 1.0] if w == "combined" else [0.5]
        best = None
        for al in alphas:
            sc = pair_scores(A, nodevecs, al); S = sc[w]; M = sc["_n"]
            s = np.array([S[a, b] for a, b in pairs]); n = np.array([M[a, b] for a, b in pairs])
            stat = w in ("count", "jaccard", "npmi")
            for nmin in ([1, 2] if stat else [1]):
                s2 = np.where(n >= nmin, s, 0.0) if stat else s
                th, fv = best_threshold(s2[val], y[val])
                if best is None or fv > best[0]: best = (fv, al, nmin, th, s2)
        fv, al, nmin, th, s2 = best
        pt = prf(y[~val], s2[~val] >= th); pa = prf(y, s2 >= th)
        # однакова кількість ребер: top-M, M = число позитивних пар
        M_ = int(y.sum()); order = sorted(range(len(pairs)), key=lambda i: (-s2[i], i))[:M_]
        pm = float(np.mean([y[i] for i in order if s2[i] > 0])) if any(s2[i] > 0 for i in order) else 0.0
        rows.append({"weight": w, "alpha": al if w == "combined" else None, "n_min": nmin if w in ("count", "jaccard", "npmi") else None,
                     "theta": th, "val_F1": fv, "test_P": pt["P"], "test_R": pt["R"], "test_F1": pt["F1"],
                     "all_P": pa["P"], "all_R": pa["R"], "all_F1": pa["F1"], "P@M": pm, "M": M_,
                     "predicted_edges": int((s2 >= th).sum()), "gold_pairs": len(pairs), "gold_positive": M_,
                     "gold_source": "expert_pairs" if rel_of else "topics"})
        for rel in ("semantic", "thematic", "contextual"):        # повнота за типом зв'язку
            ix = [i for i, p in enumerate(pairs) if rel_of.get(p) == rel]
            if ix: rows[-1][f"R_{rel}"] = float((s2[ix] >= th).mean())
        best_cfg[w] = {"alpha": al, "n_min": nmin, "theta": th}
    return pd.DataFrame(rows), best_cfg, pairs


# ---------------- експорт результату для веб-інтерфейсу ----------------
def _clean(o):
    import math
    if isinstance(o, dict): return {str(k): _clean(v) for k, v in o.items()}
    if isinstance(o, (list, tuple)): return [_clean(v) for v in o]
    if isinstance(o, (np.floating, float)): return None if (math.isnan(o) or math.isinf(o)) else float(o)
    if isinstance(o, (np.integer,)): return int(o)
    if isinstance(o, np.bool_): return bool(o)
    return o


def _records(df):
    return _clean(df.to_dict("records")) if df is not None and len(df) else []


# ---------------- основний сценарій ----------------
def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--raw", default="data/raw"); ap.add_argument("--gold", default="",
                    help="CSV з еталонними поняттями (concept_id,uk,en,topic); порожньо/відсутній файл — без оцінювання")
    ap.add_argument("--pairs", default="", help="CSV з експертною розміткою пар понять (concept_a,concept_b,relation)")
    ap.add_argument("--metadata", default="", help="metadata.csv (file,title,...,keywords): ключові слова авторів, якщо їх немає в тексті")
    ap.add_argument("--community", default="louvain", choices=["louvain", "leiden"], help="алгоритм виділення спільнот")
    ap.add_argument("--glossary", default="data/glossary_uk_en.csv"); ap.add_argument("--out", default="outputs")
    ap.add_argument("--K", type=int, default=5)
    ap.add_argument("--edge-budget", type=float, default=2.5,
                    help="макс. ребер у фінальному графі на одну вершину (найвагоміші ребра понад θ); 0 — без обмеження")
    ap.add_argument("--seed", type=int, default=42)
    ap.add_argument("--embedder", default="auto", choices=["auto", "sbert", "cllsi"])
    ap.add_argument("--translator", default="auto", choices=["auto", "marian", "glossary"])
    ap.add_argument("--sbert-model", default="paraphrase-multilingual-MiniLM-L12-v2")
    ap.add_argument("--method", default="auto", choices=["auto"] + METHODS, help="метод виділення (auto — найкращий за F1@K)")
    ap.add_argument("--mode", default="auto", choices=["auto"] + MODES, help="режим зіставлення мов")
    ap.add_argument("--weight", default="auto", choices=["auto"] + WEIGHTS, help="спосіб зважування ребер")
    a = ap.parse_args(argv)
    out = Path(a.out); out.mkdir(parents=True, exist_ok=True)

    log("== 0. Завантаження і підготовка")
    docs = load_corpus(Path(a.raw), load_metadata(a.metadata) if a.metadata else None)
    if len(docs) < 2: raise SystemExit("Потрібно щонайменше 2 статті")
    nz = Normalizer(); nz.fit([d.body for d in docs])
    glossary = load_glossary(Path(a.glossary)) if a.glossary and Path(a.glossary).exists() else []
    emb = get_embedder(a.embedder, nz, docs, glossary, a.sbert_model)
    translator = get_translator(a.translator, nz, glossary)
    have_gold = bool(a.gold) and Path(a.gold).exists()
    concepts = load_concepts(a.gold, nz) if have_gold else []
    topic_of = {r["concept_id"]: r["topic"] for r in concepts}
    have_author = any(d.author_kw for d in docs)
    kw_src = {k: sum(d.kw_source == k for d in docs) for k in ("text", "metadata", "none")}
    pair_labels = load_pair_labels(a.pairs) if a.pairs and Path(a.pairs).exists() else {}
    cands = {}
    for d in docs:
        c = candidates_for_doc(d, nz)
        mf = min_freq_for(d)
        cands[d.pid] = type(c)({k: v for k, v in c.items() if v >= mf}) if mf > 1 else c
    gold_by_doc = {d.pid: [nz.norm_string(k, d.lang) for k in d.author_kw] for d in docs}
    log(f"   авторів знайдено у {sum(bool(d.authors) for d in docs)} із {len(docs)} статей; "
        f"спільних робіт (≥2 авторів): {sum(len(d.authors) >= 2 for d in docs)}")
    log(f"   статей: {len(docs)} (uk={sum(d.lang=='uk' for d in docs)}, en={sum(d.lang=='en' for d in docs)}); "
        f"кандидатів/статтю ≈ {np.mean([len(c) for c in cands.values()]):.1f}; еталон ключових слів: {have_author} {kw_src}; еталон понять: {have_gold}; експертних пар: {len(pair_labels)}")

    log("== 1. Виділення ключових слів")
    if have_author:
        s1, sel_main = stage1(docs, nz, cands, emb, sorted({3, 5, 8, a.K}), a.K, gold_by_doc)
        s1.to_csv(out / "stage1_extraction.csv", index=False)
        main1 = s1[(s1.K == a.K) & (s1.match == "strict") & (s1.lang == "all")].set_index("method")
        log(main1[["P@K", "R@K", "F1@K"]].round(3).to_string())
        auto_method = main1["F1@K"].idxmax()
    else:     # без еталону: усі методи все одно виділяються, найкращий не обирається за метрикою
        s1 = pd.DataFrame()
        sel_main = {m: extract(m, docs, nz, cands, emb, a.K)[0] for m in METHODS}
        auto_method = "keybert" if emb.name.startswith("sbert") else "yake"
    best_method = auto_method if a.method == "auto" else a.method
    log(f"   → метод: {best_method}")
    sel, full = extract(best_method, docs, nz, cands, emb, a.K)
    json.dump({d.pid: sel[d.pid] for d in docs}, open(out / "selected_keywords.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)

    log("== 2a. Зіставлення мов")
    if have_gold:
        s2a, cfg = stage2a(concepts, nz, emb, translator, a.seed)
        s2a.to_csv(out / "stage2a_matching.csv", index=False); log(s2a.round(3).to_string(index=False))
        auto_mode = s2a.sort_values(["val_F1", "mode"], ascending=[False, True]).iloc[0]["mode"]
    else:
        s2a = pd.DataFrame()
        cfg = {"off": {"beta": .5, "tau": .5}, "translate": {"beta": .5, "tau": .5},
               "embed": {"beta": .5, "tau": .6}, "combined": {"beta": .5, "tau": .55}}
        auto_mode = "combined"
    best_mode = auto_mode if a.mode == "auto" else a.mode
    log(f"   → режим: {best_mode}")

    log("== 2b. Ваги ребер")
    per_mode, tables, e2e = {}, [], []
    for mode in (MODES if have_gold else [best_mode]):
        kappa, labels = canonicalize(docs, sel, mode, cfg, nz, emb, translator)
        A, X, cids = build_bipartite(docs, sel, kappa)
        ids, V = node_vectors(kappa, labels, emb); vec = {i: V[k] for k, i in enumerate(ids)}
        nodevecs = np.array([vec[c] for c in cids]); gm = gold_map(kappa, concepts) if have_gold else {}
        bc, pairs, t = None, [], pd.DataFrame()
        if have_gold:
            t, bc, pairs = stage2b(A, nodevecs, cids, gm, topic_of, a.seed, pair_labels)
        per_mode[mode] = (kappa, labels, A, X, cids, nodevecs, gm, bc, pairs)
        if len(t):
            t.insert(0, "mode", mode); tables.append(t)
            e2e.append({"mode": mode, "nodes": len(cids), "cross-language merged nodes":
                        sum(1 for c in cids if len({l for (k, l), cc in kappa.items() if cc == c}) > 1),
                        "gold-mapped nodes": len(gm), "best_test_F1": t["test_F1"].max(),
                        "best_weight": t.loc[t["test_F1"].idxmax(), "weight"]})
    s2b = pd.concat(tables) if tables else pd.DataFrame()
    if len(s2b):
        s2b.to_csv(out / "stage2b_edge_weights.csv", index=False)
        pd.DataFrame(e2e).to_csv(out / "stage2_end_to_end_by_mode.csv", index=False)
        sel_rows = s2b[s2b["mode"] == best_mode]
        log(sel_rows[["weight", "alpha", "n_min", "theta", "val_F1", "test_P", "test_R", "test_F1"]].round(3).to_string(index=False))
        auto_w = sel_rows.sort_values(["val_F1", "all_F1"], ascending=False).iloc[0]["weight"]
    else:
        auto_w = "combined"
    best_w = auto_w if a.weight == "auto" else a.weight
    log(f"   → ваги: {best_w}")

    log("== 3. Фінальний граф і його аналіз")
    kappa, labels, A, X, cids, nodevecs, gm, bc, pairs = per_mode[best_mode]
    if bc and best_w in bc: c = bc[best_w]
    else: c = {"alpha": 0.5, "n_min": 1, "theta": 0.0}
    sc = pair_scores(A, nodevecs, c["alpha"])
    stat = best_w in ("count", "jaccard", "npmi")
    nlabels = [labels[i] for i in cids]
    edges = edges_from(sc[best_w], c["theta"], sc["_n"], c["n_min"], stat)
    if a.edge_budget > 0:                      # однакова кількість найвагоміших ребер
        edges = sorted(edges, key=lambda e: -e[2])[:int(a.edge_budget * len(cids))]
    G = make_graph(nlabels, edges)
    res, table, comm, bet = analyze(G, a.seed, algorithm=a.community)
    if comm and gm:
        from sklearn.metrics import normalized_mutual_info_score as nmi
        ns = [i for i in comm if cids[i] in gm]
        if len(ns) > 2:
            res["NMI(communities, gold topics)"] = nmi([topic_of[gm[cids[i]]] for i in ns], [comm[i] for i in ns])
    res.update({"mode": best_mode, "weight": best_w, "params": c, "extractor": best_method, "K": a.K, "embedder": emb.name,
                "translator": translator.name, "articles": len(docs), "gold_used": have_gold,
                "keyword_gold_sources": kw_src, "edge_gold": "expert_pairs" if pair_labels else "topics",
                "exact_levenshtein": __import__("importlib.util").util.find_spec("rapidfuzz") is not None})
    json.dump(res, open(out / "graph_summary.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1, default=float)
    table.to_csv(out / "graph_nodes_analysis.csv", index=False)
    pd.DataFrame([(nlabels[i], nlabels[j], w) for i, j, w in edges], columns=["keyword_i", "keyword_j", "weight"]).to_csv(out / "graph_edges.csv", index=False)
    nx.write_graphml(G, out / "graph.graphml")
    log(json.dumps(res, ensure_ascii=False, indent=1, default=float))

    # ----- result.json для веб-інтерфейсу і для імпорту в БД -----
    forms = {}
    for (k, l), cid in kappa.items(): forms.setdefault(cid, []).append({"form": k, "lang": l})
    tdict = {int(r["node"]): r for r in table.to_dict("records")} if len(table) else {}
    nodes = []
    for i, cid in enumerate(cids):
        r = tdict.get(i, {})
        langs = sorted({f["lang"] for f in forms[cid]})
        nodes.append({"id": i, "label": nlabels[i], "forms": forms[cid], "langs": langs,
                      "degree": r.get("degree", 0), "weighted_degree": r.get("weighted_degree", 0.0),
                      "betweenness": r.get("betweenness", 0.0), "community": r.get("community", -1),
                      "participation": r.get("participation", 0.0), "df": int(A[:, i].sum())})
    cid_index = {cid: i for i, cid in enumerate(cids)}
    articles = []
    for d in docs:
        kws = []
        for rank, (k, w) in enumerate(sel[d.pid].items(), 1):
            kws.append({"keyword": k, "weight": w, "rank": rank, "concept": cid_index[kappa[(k, d.lang)]]})
        top = sorted(full[d.pid].items(), key=lambda kv: -kv[1])[:40]      # найкращі кандидати: f_pc і r_norm
        cand = [{"form": k, "freq": int(cands[d.pid].get(k, 0)), "r_norm": v} for k, v in top]
        articles.append({"id": d.pid, "lang": d.lang, "title": d.title, "text": d.body,
                         "author_keywords": d.author_kw, "authors": d.authors, "author_source": d.author_source,
                         "keywords": kws, "candidates": cand})
    edge_rows = []
    for i, j, w in edges:
        edge_rows.append({"source": i, "target": j, "weight": w, "count": float(sc["count"][i, j]),
                          "jaccard": float(sc["jaccard"][i, j]), "npmi": float(sc["npmi"][i, j]),
                          "cosine": float(sc["cosine"][i, j]), "combined": float(sc["combined"][i, j])})
    result = {
        "summary": res, "n_articles": len(docs),
        "articles": articles, "nodes": nodes, "edges": edge_rows,
        "stage1": _records(s1), "stage2a": _records(s2a), "stage2b": _records(s2b), "end_to_end": e2e,
        "methods_compared": METHODS,
    }
    json.dump(_clean(result), open(out / "result.json", "w", encoding="utf-8"), ensure_ascii=False)

    from .report import make_plots, make_report
    make_plots(out, s1, s2a, s2b, G, comm, a.K, best_mode)
    if have_gold and have_author and len(s2b):
        make_report(out, docs, s1, s2a, s2b, res, table, a, best_method, best_mode, best_w, pd.DataFrame(e2e))
    elif have_gold:
        log("УВАГА: Markdown-звіт не створено — замало вершин, що збігаються з еталонними поняттями (concepts.csv), щоб оцінити ваги ребер "
            "(потрібно ≥ 5 таких вершин). Спробуйте інший метод виділення (tfidf, yake) або приведіть форми в concepts.csv до тих, що видно у вкладці «Вершини».")
    log(f"Готово → {out}/")


if __name__ == "__main__":
    main()
