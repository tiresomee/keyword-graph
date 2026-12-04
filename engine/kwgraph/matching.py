"""Багатомовне зіставлення ключових слів (uk↔en): 4 режими.
 off       — кожна мовна форма окрема вершина (базова лінія)
 translate — переклад uk→en (глосарій або MarianMT) + лематизація + збіг рядків
 embed     — косинус у спільному багатомовному просторі
 combined  — s(f,g) = β·(1 − lev/max(|f|,|g|)) + (1−β)·max(cos,0) на нормалізованих (перекладених) формах"""
from __future__ import annotations
import csv
from pathlib import Path
import numpy as np
from .text import Normalizer, TOKEN_RE, clean_token, STOP_EN, CYR_RE

MODES = ["off", "translate", "embed", "combined"]


def levenshtein(a: str, b: str) -> int:
    if a == b: return 0
    prev = list(range(len(b) + 1))
    for i, ca in enumerate(a, 1):
        cur = [i]
        for j, cb in enumerate(b, 1):
            cur.append(min(prev[j] + 1, cur[j - 1] + 1, prev[j - 1] + (ca != cb)))
        prev = cur
    return prev[-1]


def lev_sim(a: str, b: str) -> float:
    m = max(len(a), len(b))
    return 1.0 if m == 0 else 1 - levenshtein(a, b) / m


def load_glossary(path: Path) -> list[tuple[str, str]]:
    return [(r["uk"].strip(), r["en"].strip()) for r in csv.DictReader(open(path, encoding="utf-8"))]


class GlossaryTranslator:
    """Офлайн-«перекладач»: найдовший збіг фраз глосарія за лемами; невідоме слово не змінюється.
    Порядок слів: залежні члени після головного іменника («теорія графів») переносяться вперед
    («graph theory»). У реальному експерименті замінюється на MarianMT (MarianTranslator)."""
    def __init__(self, nz: Normalizer, glossary):
        self.nz = nz
        self.map = {" ".join(self.lemma_words(uk)): en for uk, en in glossary}
        self.name = "glossary"

    def lemma_words(self, s: str) -> list[str]:
        out = []
        for t in TOKEN_RE.findall(s):
            low = clean_token(t)
            b = self.nz._best(low, ("NOUN", "ADJF", "PRTF", "VERB", "ADVB")) if CYR_RE.search(low) else None
            out.append(b.normal_form if b else low)
        return out

    def _chunk(self, words: list[str]) -> str:
        res, i = [], 0
        while i < len(words):
            for L in (3, 2, 1):
                key = " ".join(words[i:i + L])
                if i + L <= len(words) and key in self.map:
                    res.append(self.map[key]); i += L; break
            else:
                res.append(words[i]); i += 1
        return " ".join(res)

    def translate(self, uk_form: str) -> str:
        toks = self.nz.annotate(uk_form, "uk"); words = self.lemma_words(uk_form)
        head = next((i for i, t in enumerate(toks) if t.kind == "N" and CYR_RE.search(t.text)), None)
        if head is None or head == len(toks) - 1 or any(t.kind == "C" for t in toks):
            return self._chunk(words)
        return self._chunk(words[head + 1:]) + " " + self._chunk(words[:head + 1])


class MarianTranslator:
    def __init__(self, model="Helsinki-NLP/opus-mt-uk-en"):
        from transformers import MarianMTModel, MarianTokenizer
        self.tok = MarianTokenizer.from_pretrained(model); self.m = MarianMTModel.from_pretrained(model)
        self.name = model
    def translate(self, s: str) -> str:
        b = self.tok([s], return_tensors="pt", padding=True)
        return self.tok.decode(self.m.generate(**b, max_new_tokens=32)[0], skip_special_tokens=True)


def get_translator(kind, nz, glossary):
    if kind in ("auto", "marian"):
        try:
            t = MarianTranslator(); print("[translate] MarianMT"); return t
        except Exception as e:
            if kind == "marian": raise
            print(f"[translate] MarianMT недоступний ({type(e).__name__}: {str(e)[:400]}) → глосарій")
    return GlossaryTranslator(nz, glossary)


class Matcher:
    """Обчислює s(f,g) для пар (uk-форма, en-форма) залежно від режиму."""
    def __init__(self, mode: str, nz: Normalizer, emb, translator, beta: float = 0.5):
        self.mode, self.nz, self.emb, self.tr, self.beta = mode, nz, emb, translator, beta
        self._tr_cache: dict[str, str] = {}
        self.exact_lev = True

    def translated(self, uk: str) -> str:
        if uk not in self._tr_cache:
            self._tr_cache[uk] = self.nz.norm_string(self.tr.translate(uk), "en")
        return self._tr_cache[uk]

    def score_matrix(self, uk_forms: list[str], en_forms: list[str]) -> np.ndarray:
        U, E = len(uk_forms), len(en_forms)
        S = np.zeros((U, E))
        if U == 0 or E == 0: return S
        if self.mode == "off":
            for i, u in enumerate(uk_forms):
                for j, e in enumerate(en_forms): S[i, j] = float(u == e)       # лише ідентичні рядки (TF-IDF, KeyBERT)
            return S
        if self.mode in ("translate", "combined"):
            tu = [self.translated(u) for u in uk_forms]
        if self.mode == "translate":
            for i, a in enumerate(tu):
                for j, b in enumerate(en_forms): S[i, j] = float(a == b)
            return S
        if self.mode == "embed":
            Eu = self.emb.encode(uk_forms, ["uk"] * U); Ee = self.emb.encode(en_forms, ["en"] * E)
            return np.maximum(Eu @ Ee.T, 0)
        # combined: s(f,g) = β·(1 − lev/max) + (1−β)·max(cos,0) — для ВСІХ пар (rapidfuzz, C++);
        # без rapidfuzz — наближення: lev лише для 30 найближчих за косинусом і точних збігів перекладу
        Eu = self.emb.encode(uk_forms, ["uk"] * U); Ee = self.emb.encode(en_forms, ["en"] * E)
        C = np.maximum(Eu @ Ee.T, 0)
        try:
            from rapidfuzz.process import cdist
            from rapidfuzz.distance import Levenshtein
            L = cdist(tu, en_forms, scorer=Levenshtein.normalized_similarity, dtype=np.float32, workers=-1)
            self.exact_lev = True
            return self.beta * L + (1 - self.beta) * C
        except ImportError:
            self.exact_lev = False
        S = (1 - self.beta) * C
        en_index: dict[str, list[int]] = {}
        for j, e in enumerate(en_forms): en_index.setdefault(e, []).append(j)
        for i, a in enumerate(tu):
            cand = set(np.argsort(-C[i])[:30].tolist()) | set(en_index.get(a, []))
            for j in cand:
                S[i, j] = self.beta * lev_sim(a, en_forms[j]) + (1 - self.beta) * C[i, j]
        return S


def mutual_best_pairs(S: np.ndarray, tau: float) -> list[tuple[int, int, float]]:
    """Однозначне (взаємно найкраще) зіставлення з порогом τ."""
    if S.size == 0: return []
    bi = S.argmax(1); bj = S.argmax(0)
    return [(i, int(bi[i]), float(S[i, bi[i]])) for i in range(S.shape[0])
            if bj[bi[i]] == i and S[i, bi[i]] >= tau and S[i, bi[i]] > 0]


def build_canonical(forms_by_lang: dict[str, list[str]], counts: dict[tuple[str, str], int],
                    S: np.ndarray, tau: float):
    """κ: (форма, мова) → canonical id. Повертає map і підписи вершин."""
    uk, en = forms_by_lang["uk"], forms_by_lang["en"]
    pairs = mutual_best_pairs(S, tau)
    kappa, labels, nid = {}, {}, 0
    matched_uk = {i: j for i, j, _ in pairs}
    used_en = set(matched_uk.values())
    for j, e in enumerate(en):
        kappa[(e, "en")] = nid; labels[nid] = e; nid += 1
    en_id = {j: kappa[(e, "en")] for j, e in enumerate(en)}
    for i, u in enumerate(uk):
        if i in matched_uk:
            cid = en_id[matched_uk[i]]
        else:
            cid = nid; labels[nid] = u; nid += 1
        kappa[(u, "uk")] = cid
    return kappa, labels
