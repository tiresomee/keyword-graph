"""Двочастковий граф B, матриця A, співпояви n_ij та ваги ребер графа G_C."""
from __future__ import annotations
import math
import numpy as np
from .text import Doc

WEIGHTS = ["count", "jaccard", "npmi", "cosine", "combined"]


def build_bipartite(docs: list[Doc], selected: dict[str, dict[str, float]], kappa: dict):
    """Повертає (A, X, ids): A_pc ∈ {0,1}, X_pc = ω(p,c) (максимум при збігу кількох форм)."""
    cids = sorted({kappa[(k, d.lang)] for d in docs for k in selected[d.pid]})
    col = {c: j for j, c in enumerate(cids)}
    A = np.zeros((len(docs), len(cids))); X = np.zeros_like(A)
    for p, d in enumerate(docs):
        for k, w in selected[d.pid].items():
            j = col[kappa[(k, d.lang)]]
            A[p, j] = 1; X[p, j] = max(X[p, j], w)
    return A, X, cids


def cooccurrence_stats(A: np.ndarray):
    """M = AᵀA; df_sel = diag(M); N = число статей."""
    M = A.T @ A
    return M, np.diag(M).copy(), A.shape[0]


def pair_scores(A, node_vecs: np.ndarray, alpha: float = 0.5) -> dict[str, np.ndarray]:
    """Матриці оцінок для всіх пар вершин за п'ятьма способами."""
    M, df, N = cooccurrence_stats(A)
    q = len(df)
    with np.errstate(divide="ignore", invalid="ignore"):
        jac = M / (df[:, None] + df[None, :] - M)
        pmi = np.log(N * M / (df[:, None] * df[None, :]))
        npmi = pmi / (-np.log(M / N))
    npmi = np.where(M > 0, npmi, 0.0); jac = np.where(M > 0, jac, 0.0)
    npmi = np.nan_to_num(npmi, nan=0.0, posinf=1.0, neginf=0.0)   # n_ij = N → NPMI = 1 за означенням
    npmi[(M == N) & (M > 0)] = 1.0
    cos = node_vecs @ node_vecs.T
    out = {"count": M.copy(), "jaccard": jac, "npmi": npmi, "cosine": cos}
    out["combined"] = alpha * np.maximum(npmi, 0) + (1 - alpha) * np.maximum(cos, 0)
    for k in out: np.fill_diagonal(out[k], 0.0)
    out["_n"] = M
    return out


def edges_from(score: np.ndarray, theta: float, M: np.ndarray | None = None, n_min: int = 1,
               stat: bool = False) -> list[tuple[int, int, float]]:
    """Ребра з вагою ≥ θ (і додатною). Для статистичних способів додатково n_ij ≥ n_min."""
    iu, ju = np.triu_indices(score.shape[0], k=1)
    w = score[iu, ju]
    ok = (w > 0) & (w >= theta)
    if stat and M is not None: ok &= M[iu, ju] >= n_min
    return [(int(i), int(j), float(x)) for i, j, x in zip(iu[ok], ju[ok], w[ok])]
