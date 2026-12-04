"""Виділення ключових слів: TF-IDF, YAKE, RAKE, KeyBERT. Єдиний вихід: r(p,k) → r_norm(p,k) → Top-K."""
from __future__ import annotations
import math, re
from collections import Counter, defaultdict
import numpy as np
from .text import (author_name_set, extra_phrase_ok, Doc, Normalizer, TOKEN_RE, STOP_UK, STOP_EN, clean_token, split_sentences,
                   candidates_for_doc, is_content, CONNECT)

METHODS = ["tfidf", "yake", "rake", "keybert"]


# ---------- мін-макс нормалізація за всіма кандидатами статті ----------
def minmax_norm(scores: dict[str, float], lower_is_better: bool = False) -> dict[str, float]:
    if not scores: return {}
    v = np.array(list(scores.values()), float)
    lo, hi = v.min(), v.max()
    if hi == lo: return {k: 1.0 for k in scores}
    out = {}
    for k, r in scores.items():
        x = (r - lo) / (hi - lo)
        out[k] = 1 - x if lower_is_better else x
    return out


def phrase_ok(w, lang: str, nz: Normalizer) -> bool:
    """Ті самі мовні правила, що й для спільних кандидатів (для YAKE/RAKE — фільтр результатів)."""
    if not w or len(w) > 3: return False
    if not (is_content(w[0].text, lang) and is_content(w[-1].text, lang)): return False
    if nz.is_generic_tok(w[0], lang) or nz.is_generic_tok(w[-1], lang): return False
    if w[-1].kind != "N": return False
    body = [t for t in w[:-1] if t.kind != "C"]
    if any(t.kind not in ("N", "A") for t in body): return False
    if sum(t.kind == "C" for t in w) > 1: return False
    if lang == "en" and "NA" in "".join(t.kind for t in body): return False
    if any(re.fullmatch(r"[\d\-]+", t.low) for t in w): return False
    return True


def _merge_best(raw: list[tuple[str, float]], lower_is_better: bool) -> dict[str, float]:
    out: dict[str, float] = {}
    for k, r in raw:
        if k not in out or (r < out[k] if lower_is_better else r > out[k]): out[k] = r
    return out


# ---------- TF-IDF ----------
def run_tfidf(docs, cands: dict[str, Counter]):
    N = len(docs)
    df = Counter(k for c in cands.values() for k in c)
    res = {}
    for d in docs:
        res[d.pid] = {k: (1 + math.log(f)) * math.log(N / df[k]) for k, f in cands[d.pid].items()}
    return res, False


# ---------- YAKE ----------
def run_yake(docs, nz, top=300):
    import yake
    res = {}
    for d in docs:
        ex = yake.KeywordExtractor(lan=d.lang, n=3, top=top, dedupLim=0.9)
        raw = []
        names = author_name_set(d)
        for phrase, sc in ex.extract_keywords(d.body):
            w = nz.annotate(phrase, d.lang)
            if phrase_ok(w, d.lang, nz):
                ph = nz.phrase(w, d.lang)
                if extra_phrase_ok(w, ph, d, names): raw.append((ph, float(sc)))
        res[d.pid] = _merge_best(raw, lower_is_better=True)
    return res, True


# ---------- RAKE (власна реалізація: розбиття за стоп-словами/пунктуацією, score = deg/freq) ----------
def run_rake(docs, nz, max_words=3):
    res = {}
    for d in docs:
        stop = STOP_UK if d.lang == "uk" else STOP_EN
        names = author_name_set(d)
        phrases = []
        for sent in split_sentences(d.body):
            cur = []
            for m in re.finditer(r"[^\W_]+(?:[-'’ʼ][^\W_]+)*|[^\w\s]", sent):
                t = m.group()
                if not TOKEN_RE.fullmatch(t) or clean_token(t) in stop or t.isdigit() or (
                        t in ("," , ".", ";", ":") ):
                    if cur: phrases.append(cur); cur = []
                else:
                    cur.append(t)
            if cur: phrases.append(cur)
        freq, deg = Counter(), Counter()
        for p in phrases:
            for w in p:
                lw = clean_token(w); freq[lw] += 1; deg[lw] += len(p)
        raw = []
        for p in phrases:
            sc = sum(deg[clean_token(w)] / freq[clean_token(w)] for w in p)
            # довгі RAKE-фрази розбиваємо на підфрази ≤ max_words, оцінка успадковується
            for L in range(1, min(max_words, len(p)) + 1):
                for i in range(len(p) - L + 1):
                    sub = " ".join(p[i:i + L])
                    w = nz.annotate(sub, d.lang)
                    if phrase_ok(w, d.lang, nz):
                        s = sum(deg[clean_token(x)] / freq[clean_token(x)] for x in p[i:i + L])
                        ph = nz.phrase(w, d.lang)
                        if extra_phrase_ok(w, ph, d, names): raw.append((ph, s))
        res[d.pid] = _merge_best(raw, lower_is_better=False)
    return res, False


# ---------- KeyBERT (ядро алгоритму: cos(e_doc, e_кандидата); документ — середнє за фрагментами) ----------
def chunk_text(text: str, max_words: int = 200) -> list[str]:
    chunks, cur, n = [], [], 0
    for s in split_sentences(text):
        w = len(s.split())
        if cur and n + w > max_words: chunks.append(" ".join(cur)); cur, n = [], 0
        cur.append(s); n += w
    if cur: chunks.append(" ".join(cur))
    return chunks


def run_keybert(docs, cands, emb, max_words=200):
    res = {}
    for n, d in enumerate(docs, 1):
        print(f"   KeyBERT: стаття {n} з {len(docs)} ({len(cands[d.pid])} кандидатів)", flush=True)
        ch = chunk_text(d.body, max_words)
        E = emb.encode(ch, [d.lang] * len(ch))
        w = np.array([len(c.split()) for c in ch], float)
        ep = (E * w[:, None]).sum(0); ep = ep / (np.linalg.norm(ep) or 1)
        ks = list(cands[d.pid])
        Ek = emb.encode(ks, [d.lang] * len(ks))
        res[d.pid] = {k: float(Ek[i] @ ep) for i, k in enumerate(ks)}
    return res, False


_RAW_CACHE: dict = {}


def run_method(method, docs, nz, cands, emb):
    """Первинні оцінки r(p,k) не залежать від K, тому рахуються один раз для методу (кеш у межах запуску)."""
    key = (method, tuple(d.pid for d in docs), id(cands))
    if key not in _RAW_CACHE:
        print(f"   метод {method}: обчислення оцінок кандидатів…", flush=True)
        _RAW_CACHE[key] = _run_method(method, docs, nz, cands, emb)
    return _RAW_CACHE[key]


def _run_method(method, docs, nz, cands, emb):
    if method == "tfidf": return run_tfidf(docs, cands)
    if method == "yake": return run_yake(docs, nz)
    if method == "rake": return run_rake(docs, nz)
    if method == "keybert": return run_keybert(docs, cands, emb)
    raise ValueError(method)


def extract(method, docs, nz, cands, emb, K: int):
    """повертає {pid: {кандидат: ω(p,c)}} — Top-K з r_norm > 0, та повні нормалізовані оцінки."""
    raw, lower = run_method(method, docs, nz, cands, emb)
    sel, full = {}, {}
    for d in docs:
        rn = minmax_norm(raw[d.pid], lower)
        full[d.pid] = rn
        freq = cands[d.pid]
        ranked = sorted(rn.items(), key=lambda kv: (-kv[1], -freq.get(kv[0], 0), kv[0]))
        sel[d.pid] = {k: v for k, v in ranked[:K] if v > 0}
    return sel, full
