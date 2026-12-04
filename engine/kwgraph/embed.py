"""Векторні представлення слів і словосполучень.
 * SBERTEmbedder — багатомовна sentence-transformers модель (основний варіант для реального експерименту).
 * CLLSIEmbedder — офлайн-запасний варіант: крос-мовний латентний семантичний аналіз (CL-LSI) на паралельних
   парах статей + двомовному глосарії. Потрібен лише там, де немає доступу до HuggingFace."""
from __future__ import annotations
import math, re
import numpy as np
from .text import TOKEN_RE, clean_token, STOP_UK, STOP_EN, CYR_RE


def _norm(M: np.ndarray) -> np.ndarray:
    n = np.linalg.norm(M, axis=1, keepdims=True); n[n == 0] = 1
    return M / n


class SBERTEmbedder:
    name = "sbert"
    def __init__(self, model="paraphrase-multilingual-MiniLM-L12-v2"):
        from sentence_transformers import SentenceTransformer
        self.model = SentenceTransformer(model)
        self.model_name = model
        self.name = f"sbert:{model}"
    def encode(self, texts: list[str], langs: list[str] | None = None) -> np.ndarray:
        return _norm(np.asarray(self.model.encode(list(texts), show_progress_bar=False)))


class CLLSIEmbedder:
    name = "cllsi"
    def __init__(self, nz, dim: int = 24, glossary_weight: int = 3):
        self.nz, self.dim, self.gw = nz, dim, glossary_weight
        self.index: dict[str, int] = {}; self.W = None

    def lemmas(self, text: str, lang: str) -> list[str]:
        stop = STOP_UK if lang == "uk" else STOP_EN
        out = []
        if lang == "uk":
            for t in TOKEN_RE.findall(text):
                low = clean_token(t)
                if low in stop or low.isdigit(): continue
                if CYR_RE.search(low):
                    b = self.nz._best(low, ("NOUN", "ADJF", "PRTF", "VERB", "INFN", "ADVB"))
                    low = b.normal_form if b else low
                out.append(low)
        else:
            for tk in self.nz.annotate(text, "en"):
                if tk.low in stop or tk.low.isdigit(): continue
                out.append(tk.lemma if tk.kind == "N" else tk.low)
        return out

    def fit(self, docs, glossary: list[tuple[str, str]]):
        """docs — список Doc; паралельні пари (однаковий Doc.pair) зливаються в один псевдодокумент."""
        groups: dict[str, list] = {}
        for d in docs:
            key = d.pair if d.pair and sum(1 for x in docs if x.pair == d.pair) > 1 else d.pid
            groups.setdefault(key, []).append(d)
        pseudo: list[list[str]] = []
        for g in groups.values():
            pseudo.append([w for d in g for w in self.lemmas(d.title + ". " + d.body, d.lang)])
        for uk, en in glossary:
            toks = self.lemmas(uk, "uk") + self.lemmas(en, "en")
            pseudo.extend([toks] * self.gw)
        vocab = sorted({w for p in pseudo for w in p})
        self.index = {w: i for i, w in enumerate(vocab)}
        X = np.zeros((len(vocab), len(pseudo)))
        for j, p in enumerate(pseudo):
            for w in p: X[self.index[w], j] += 1
        df = (X > 0).sum(1)
        X = np.log1p(X) * np.log((1 + len(pseudo)) / (1 + df))[:, None]
        U, S, _ = np.linalg.svd(X, full_matrices=False)
        k = min(self.dim, len(S))
        self.W = _norm(U[:, :k] * S[:k])
        self.name = f"cllsi(dim={k}, vocab={len(vocab)}, pseudo-docs={len(pseudo)})"
        return self

    def encode(self, texts: list[str], langs: list[str] | None = None) -> np.ndarray:
        langs = langs or [("uk" if CYR_RE.search(t) else "en") for t in texts]
        out = np.zeros((len(texts), self.W.shape[1]))
        for i, (t, l) in enumerate(zip(texts, langs)):
            ids = [self.index[w] for w in self.lemmas(t, l) if w in self.index]
            if ids: out[i] = self.W[ids].mean(0)
        return _norm(out)


def get_embedder(kind: str, nz, docs, glossary, sbert_model: str):
    if kind in ("auto", "sbert"):
        try:
            emb = SBERTEmbedder(sbert_model); print(f"[embed] використано {emb.name}"); return emb
        except Exception as e:
            if kind == "sbert": raise
            print(f"[embed] SBERT недоступний ({type(e).__name__}) → офлайн CL-LSI")
    emb = CLLSIEmbedder(nz).fit(docs, glossary); print(f"[embed] використано {emb.name}"); return emb
