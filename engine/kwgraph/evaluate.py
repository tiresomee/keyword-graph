"""Метрики та допоміжні функції оцінювання."""
from __future__ import annotations
import numpy as np


def prf(y, pred):
    y = np.asarray(y, bool); pred = np.asarray(pred, bool)
    tp = int((y & pred).sum()); fp = int((~y & pred).sum()); fn = int((y & ~pred).sum())
    p = tp / (tp + fp) if tp + fp else 0.0
    r = tp / (tp + fn) if tp + fn else 0.0
    f = 2 * p * r / (p + r) if p + r else 0.0
    return {"P": p, "R": r, "F1": f, "TP": tp, "FP": fp, "FN": fn}


def best_threshold(scores, y, extra_grid=()):
    """θ, що максимізує F1 на валідаційній частині (при рівності — більший θ)."""
    s = np.asarray(scores, float); grid = sorted(set(s[s > 0].tolist()) | set(extra_grid))
    best = (-1, 0.0)
    for th in grid:
        f = prf(y, s >= th)["F1"]
        if f > best[0] or (f == best[0] and th > best[1]): best = (f, th)
    return best[1] if best[0] >= 0 else 1.0, max(best[0], 0.0)


def stratified_split(y, seed=42, frac=0.5):
    rng = np.random.default_rng(seed); y = np.asarray(y, bool)
    val = np.zeros(len(y), bool)
    for c in (True, False):
        idx = np.where(y == c)[0]; rng.shuffle(idx)
        val[idx[:int(round(len(idx) * frac))]] = True
    return val


def _words(s): return s.split()


def kw_match(pred: str, gold: str, lenient: bool) -> bool:
    if pred == gold: return True
    if not lenient: return False
    a, b = _words(pred), _words(gold)
    def contig(x, y): return any(y[i:i + len(x)] == x for i in range(len(y) - len(x) + 1))
    return contig(a, b) or contig(b, a)


def keyword_prf_at_k(selected: list[str], gold: list[str], K: int, lenient=False):
    hits = sum(any(kw_match(p, g, lenient) for g in gold) for p in selected[:K])
    found = sum(any(kw_match(p, g, lenient) for p in selected[:K]) for g in gold)
    P = hits / K if K else 0.0
    R = found / len(gold) if gold else 0.0
    F = 2 * P * R / (P + R) if P + R else 0.0
    return P, R, F
