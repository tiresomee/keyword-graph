"""Графіки та автоматичний звіт (Markdown)."""
from __future__ import annotations
import datetime
import numpy as np, pandas as pd
import matplotlib; matplotlib.use("Agg")
import matplotlib.pyplot as plt
import networkx as nx

COL = ["#4C78A8", "#F58518", "#54A24B", "#E45756", "#72B7B2", "#B279A2"]


def md(df: pd.DataFrame, digits=3) -> str:
    d = df.copy()
    for c in d.columns:
        if d[c].dtype.kind == "f": d[c] = d[c].map(lambda x: "" if pd.isna(x) else f"{x:.{digits}f}")
    d = d.fillna("")
    head = "| " + " | ".join(map(str, d.columns)) + " |\n|" + "---|" * len(d.columns) + "\n"
    return head + "\n".join("| " + " | ".join(map(str, r)) + " |" for r in d.values) + "\n"


def make_plots(out, s1, s2a, s2b, G, comm, K, mode):
    if len(s1) and len(s2a) and len(s2b): _eval_plots(out, s1, s2a, s2b, K, mode)
    _graph_plot(out, G, comm)


def _eval_plots(out, s1, s2a, s2b, K, mode):
    fig, ax = plt.subplots(1, 2, figsize=(11, 4))
    for k, match in enumerate(["strict", "lenient"]):
        t = s1[(s1.K == K) & (s1.match == match) & (s1.lang == "all")].set_index("method")[["P@K", "R@K", "F1@K"]]
        t.plot.bar(ax=ax[k], color=COL[:3], rot=0); ax[k].set_ylim(0, 1); ax[k].set_title(f"Виділення КС, K={K} ({'точний' if match=='strict' else 'частковий'} збіг)")
        ax[k].spines[["top", "right"]].set_visible(False)
    plt.tight_layout(); plt.savefig(out / "fig1_extraction.png", dpi=150); plt.close()

    fig, ax = plt.subplots(1, 2, figsize=(11, 4))
    s2a.set_index("mode")[["test_P", "test_R", "test_F1"]].plot.bar(ax=ax[0], color=COL[:3], rot=0)
    ax[0].set_title("Зіставлення uk↔en (тестова частина D_bi)"); ax[0].set_ylim(0, 1.05)
    t = s2b[s2b["mode"] == mode].set_index("weight")[["test_P", "test_R", "test_F1"]]
    t.plot.bar(ax=ax[1], color=COL[:3], rot=0); ax[1].set_title(f"Способи ваг ребер (режим «{mode}», тест)"); ax[1].set_ylim(0, 1.05)
    for a in ax: a.spines[["top", "right"]].set_visible(False)
    plt.tight_layout(); plt.savefig(out / "fig2_matching_and_weights.png", dpi=150); plt.close()


def _graph_plot(out, G, comm):
    H = G.subgraph([n for n in G if G.degree(n) > 0])
    if H.number_of_edges():
        fig, ax = plt.subplots(figsize=(13, 9))
        pos = {}                                   # окремий розклад для кожної компоненти зв'язності
        comps = sorted(nx.connected_components(H), key=len, reverse=True)
        for ci, comp in enumerate(comps):
            sub = H.subgraph(comp)
            sc = 0.25 + 0.75 * (len(comp) / len(comps[0])) ** 0.5
            p = nx.spring_layout(sub, weight="weight", seed=7, scale=sc, k=2.2 / np.sqrt(len(comp)), iterations=300) if len(comp) > 1 else {next(iter(comp)): np.zeros(2)}
            ang = 2 * np.pi * ci / max(1, len(comps) - 1)
            off = np.zeros(2) if ci == 0 else 1.7 * np.array([np.cos(ang), np.sin(ang)])
            for n, xy in p.items(): pos[n] = np.asarray(xy) + off
        cs = [COL[comm.get(n, 0) % len(COL)] for n in H]
        sz = [30 + 45 * H.degree(n, weight="weight") for n in H]
        nx.draw_networkx_edges(H, pos, ax=ax, width=[0.3 + 1.5 * H[u][v]["weight"] for u, v in H.edges], alpha=0.3)
        nx.draw_networkx_nodes(H, pos, ax=ax, node_color=cs, node_size=sz, alpha=0.9)
        top = set(sorted(H, key=lambda n: -H.degree(n, weight="weight"))[:45])     # підписуємо найважливіші вершини
        nx.draw_networkx_labels(H, pos, labels={n: H.nodes[n]["label"] for n in top}, font_size=7, ax=ax)
        ax.set_title("Граф ключових слів: колір — спільнота (Louvain), розмір — зважений степінь"); ax.axis("off")
        plt.tight_layout(); plt.savefig(out / "fig3_graph.png", dpi=150); plt.close()


def make_report(out, docs, s1, s2a, s2b, res, table, a, best_method, best_mode, best_w, e2e):
    K = a.K
    t1 = s1[(s1.K == K) & (s1.lang == "all")].pivot_table(index="method", columns="match", values=["P@K", "R@K", "F1@K"])
    t1.columns = [f"{x}/{y}" for x, y in t1.columns]; t1 = t1.reset_index()
    comm_txt = ""
    if len(table):
        for cid, g in table.groupby("community"):
            comm_txt += f"- спільнота {cid}: " + ", ".join(g.sort_values("weighted_degree", ascending=False)["label"].head(8)) + "\n"
    s2b_sel = s2b[s2b["mode"] == best_mode].drop(columns=["mode"])
    txt = f"""# Звіт експерименту: двомовний граф ключових слів

Згенеровано автоматично {datetime.date.today()} · статей: {len(docs)} (uk={sum(d.lang=='uk' for d in docs)}, en={sum(d.lang=='en' for d in docs)}) · K={K} · embeddings: `{res['embedder']}` · перекладач: `{res['translator']}`

> ⚠️ Якщо корпус — демонстраційний (`data/raw`, 24 короткі тексти), цифри нижче показують лише, що пайплайн працює.
> Для висновків у роботі запустіть його на реальному двомовному корпусі (див. README).

## Етап 1. Виділення ключових слів (еталон — авторські ключові слова)
{md(t1)}
Найкращий метод за F1@{K} (точний збіг): **{best_method}**. Повні таблиці для K=3/5/8 і за мовами: `stage1_extraction.csv`.
![](fig1_extraction.png)

## Етап 2a. Багатомовне зіставлення (D_bi)
{md(s2a[['mode','beta','tau','val_F1','test_P','test_R','test_F1','all_F1','pairs','positives']])}
Обрано режим: **{best_mode}** (за F1 на валідаційній частині; поріг τ і β підбираються на валідації).

## Етап 2b. Способи зважування ребер (режим «{best_mode}»)
{md(s2b_sel)}
Обрано: **{best_w}**. Порівняння режимів «наскрізно» (скільки вершин, скільки об'єднано між мовами): `stage2_end_to_end_by_mode.csv`.
{md(e2e)}
![](fig2_matching_and_weights.png)

## Етап 3. Аналіз графа
- вершин: {res['nodes']} (з ребрами: {res['nodes_nonisolated']}), ребер: {res['edges']}, компонент зв'язності: {res['components']}, найбільша: {res['largest_component']}
- спільнот (Louvain): {res.get('communities','—')}, модулярність Q = {res.get('modularity_Q', float('nan')):.3f}
- NMI(спільноти, еталонні підтеми) = {res.get('NMI(communities, gold topics)', float('nan')):.3f}

Топ-вершини за зваженим степенем:
{md(table.head(10)[['label','degree','weighted_degree','betweenness','community','participation']]) if len(table) else ''}
Склад спільнот:
{comm_txt}
![](fig3_graph.png)

## Обмеження
- Еталон для виділення — авторські ключові слова (неповні); для ребер і зіставлення — розмітка `data/gold/concepts.csv`
  (у демо — створена автором проєкту, а не незалежними експертами).
- Метрики на малих вибірках нестабільні: значення на тесті можуть різко змінюватися від розбиття.
"""
    (out / "report.md").write_text(txt, encoding="utf-8")
