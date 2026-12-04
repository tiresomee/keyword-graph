"""Завантаження корпусу, очищення тексту, нормалізація, формування кандидатів."""
from __future__ import annotations
import hashlib
import re, math, html, unicodedata
from dataclasses import dataclass, field
from html.parser import HTMLParser
from pathlib import Path
from collections import Counter

# ---------- словники ----------
STOP_UK = set("""і й та а але або чи що щоб як так це той ця ці ті цей його її їх їхній наш ваш мій
в у на з із зі до від по за при про для без між над під перед через після із-за
не ні також ще вже лише тільки навіть коли тоді якщо оскільки тому бо хоча де там тут
є був була було були буде будуть може можуть можна потрібно потрібне слід має мають мати
який яка яке які якого якій яких яким якими кожен кожна кожне кожні весь вся все всі всього
один одна одне одні два дві три кілька багато більше менше інший інша інше інші різні різних
цього цій цим цих тим того тих себе собі ним нею ними нього неї них вони вона воно він ми ви
ж би бути стає стали стане
добре швидко широко тісно часто просто разом краще гірше дуже зараз завжди зокрема
""".split())
STOP_EN = set("""a an the and or but nor of in on at to for from by with without into onto over under between
among about as is are was were be been being am do does did done has have had having will would can could
may might must shall should it its this that these those there here which who whom whose what when where
why how not no if then than so such also only even very more most less many much several some any each
every all both other another their them they we our us you your he she his her i my me one two three four five six seven eight nine ten first second third
different separate important large small simple formal low high good new full whole same various several general
well quickly widely closely often together better worse always currently
because since while whether however therefore thus per via within across during before after up down out
off again further once same own too just""".split())
# загальні академічні слова — не повинні домінувати (за інструкцією)
GENERIC_UK = set("""дослідження результат результати метод методи робота роботи підхід підходи застосування
аналіз кількість якість приклад частина набір крок кроки основа основі випадок тема статті
текст тексти значення вплив спосіб способи параметр складова складових порівняння""".split()) - {"аналіз"}
GENERIC_EN = set("""study studies result results method methods work approach approaches application
number quality example part set step steps basis case way ways parameter component comparison
paper article articles text texts value effect""".split()) - {"article", "articles", "text", "texts"}
GENERIC_UK -= {"тексти", "текст", "статті"}  # «наукова стаття», «повний текст» залишаються змістовними


# ---------- токенізація ----------
TOKEN_RE = re.compile(r"[A-Za-zА-Яа-яІіЇїЄєҐґ0-9]+(?:[-'’ʼ][A-Za-zА-Яа-яІіЇїЄєҐґ0-9]+)*")
CYR_RE = re.compile(r"[А-Яа-яІіЇїЄєҐґ]")


def detect_lang(text: str) -> str:
    cyr = len(CYR_RE.findall(text)); lat = len(re.findall(r"[A-Za-z]", text))
    return "uk" if cyr > lat else "en"


def clean_token(t: str) -> str:
    return t.lower().replace("’", "'").replace("ʼ", "'")


def split_sentences(text: str) -> list[str]:
    # межі фраз: кінець речення, кома/двокрапка/дужки/тире — n-грами не повинні перетинати розділові знаки
    return [s.strip() for s in re.split(r"(?<=[.!?;])\s+|\n+|,\s+|:\s+|[()\[\]{}«»\"“”]|\s[—–-]\s", text) if s and s.strip()]


# ---------- завантаження ----------
class _HTMLText(HTMLParser):
    def __init__(self):
        super().__init__(); self.parts = []; self.skip = 0
    def handle_starttag(self, tag, attrs):
        if tag in ("script", "style", "nav", "footer", "header"): self.skip += 1
        if tag in ("p", "br", "div", "h1", "h2", "h3", "li"): self.parts.append("\n")
    def handle_endtag(self, tag):
        if tag in ("script", "style", "nav", "footer", "header"): self.skip = max(0, self.skip - 1)
    def handle_data(self, d):
        if not self.skip: self.parts.append(d)


def _read_pdf_pages(path: Path) -> list[str]:
    """Текст сторінок PDF. Основний спосіб — аналіз макета pdfminer (правильний порядок для двох колонок,
    блоки тексту читаються цілком); запасний — pdfplumber (рядок за рядком, колонки можуть змішуватися)."""
    try:
        from pdfminer.high_level import extract_pages
        from pdfminer.layout import LAParams, LTTextContainer
        pages = []
        for layout in extract_pages(str(path), laparams=LAParams(boxes_flow=0.5, line_margin=0.4, word_margin=0.1)):
            boxes = [b.get_text().strip() for b in layout if isinstance(b, LTTextContainer)]
            pages.append("\n".join(x for x in boxes if x))
        if pages and sum(len(p) for p in pages) >= 300 * len(pages):     # порожній текст від pdfminer (дивне кодування шрифтів) → запасний pdfplumber
            return pages
    except Exception:
        pass
    import pdfplumber
    with pdfplumber.open(path) as pdf:
        return [(pg.extract_text(x_tolerance=1.5) or "") for pg in pdf.pages]


def read_file_head(path: Path, pages: int = 2) -> str:
    """Початок документа (для швидкого витягу авторів): перші сторінки PDF або весь текстовий файл."""
    if path.suffix.lower() != ".pdf": return read_file(path)
    try:
        from pdfminer.high_level import extract_pages
        from pdfminer.layout import LAParams, LTTextContainer
        out = []
        for layout in extract_pages(str(path), maxpages=pages, laparams=LAParams(boxes_flow=0.5, line_margin=0.4, word_margin=0.1)):
            out.append("\n".join(b.get_text().strip() for b in layout if isinstance(b, LTTextContainer)))
        if sum(len(x) for x in out) > 300 * max(1, len(out)): return "\n".join(out)
    except Exception:
        pass
    import pdfplumber
    with pdfplumber.open(path) as pdf:
        return "\n".join((pg.extract_text(x_tolerance=1.5) or "") for pg in pdf.pages[:pages])


_CYR = "А-Яа-яЄєІіЇїҐґ"
_LAT_I = re.compile(rf"(?<=[{_CYR}])i|i(?=[{_CYR}])")
_LAT_II = re.compile(rf"(?<=[{_CYR}])I|I(?=[{_CYR}])")


def fix_mixed_i(t: str) -> str:
    """У деяких PDF (LaTeX із T2A) українська «і» закодована латинською «i» поруч із кирилицею:
    «технологiї», «Лiтература». Замінюємо лише там, де латинська i межує з кириличною літерою."""
    for _ in range(2):
        t = _LAT_I.sub("і", t)
        t = _LAT_II.sub("І", t)
    return t


def read_file(path: Path) -> str:
    suf = path.suffix.lower()
    if suf == ".pdf":
        pages = [fix_mixed_i(p) for p in _read_pdf_pages(path)]
        # колонтитули: рядки, що повторюються на ≥3 сторінках
        cnt = Counter(l.strip() for p in pages for l in set(p.splitlines()) if l.strip())
        rep = {l for l, c in cnt.items() if c >= 3 and len(pages) >= 3}
        return "\n".join("\n".join(l for l in p.splitlines() if l.strip() not in rep) for p in pages)
    raw = path.read_text(encoding="utf-8", errors="ignore")
    if suf in (".html", ".htm"):
        p = _HTMLText(); p.feed(raw); return html.unescape("".join(p.parts))
    return raw


REF_RE = re.compile(r"^\s*(список\s+літератури|література|літературa|references|bibliography)\s*:?\s*$", re.I | re.M)
KW_START = re.compile(r"^\s*(ключові\s+слова|key\s*words?|keywords?|index\s+terms)\s*[:\-—–]\s*(.+)$", re.I | re.M)
HDR_RE = re.compile(r"^\s*(анотація|abstract|резюме|summary)\s*:?\s*$", re.I | re.M)

# ---------- чищення математики (формули з PDF) ----------
MATH_CHARS = set("∑∏∫∂∇√∞≈≠≤≥±×÷∈∉⊂⊆⊃⊇∪∩∧∨¬→←↔⇒⇔∀∃∝∼≡⟨⟩ℝℕℤ"
                 "αβγδεζηθικλμνξπρστυφχψωΓΔΘΛΞΠΣΦΨΩ")
OPS = set("= + * × · / ^ < > ≤ ≥ ≈ ≠ ← → ⇒ ⇔ ∈ ∑ ∏ ∫ −".split())
LATEX_RE = re.compile(r"\$\$.*?\$\$|\$[^$\n]+\$|\\\(.*?\\\)|\\\[.*?\\\]|\\begin\{(\w+)\*?\}.*?\\end\{\1\*?\}", re.S)


def strip_math(raw: str) -> str:
    """Вилучає формули: LaTeX-вставки; вирази навколо знаків = + * / ^ < > …; токени з математичними
    символами та індексами (w_ij, x^2, \\alpha); рядки, що майже не містять літер (номери формул, таблиці чисел)."""
    raw = LATEX_RE.sub(" ", raw)
    out = []
    for line in raw.splitlines():
        toks = line.split()
        if not toks:
            out.append(""); continue
        bad = [False] * len(toks)
        for i, t in enumerate(toks):
            if any(c in MATH_CHARS for c in t) or "\\" in t or re.search(r"[A-Za-z]_[A-Za-z0-9{]|\^[\dA-Za-z{]", t):
                bad[i] = True
            if t in OPS or (len(t) <= 3 and set(t) <= OPS | set("()[]{}.,0123456789") and any(c in OPS for c in t)):
                for j in range(max(0, i - 1), min(len(toks), i + 2)): bad[j] = True
        kept = " ".join(t for t, b in zip(toks, bad) if not b)
        letters = sum(c.isalpha() for c in kept)
        if kept and letters / max(1, len(kept)) < 0.5 and len(kept) > 3:      # залишки формул/таблиць
            kept = ""
        if re.fullmatch(r"[\(\[]?\d{1,3}[\)\]]?", kept.strip()): kept = ""   # (1), [12] — номери формул
        out.append(kept)
    return "\n".join(out)


def extract_author_kw(raw: str) -> tuple[list[str], str]:
    """Авторські ключові слова: рядок «Ключові слова: …» + до двох рядків-продовжень (список із , або ;)."""
    m = KW_START.search(raw)
    if not m: return [], raw
    text, end = m.group(2).strip(), m.end()
    lines = raw[end:].split("\n")[1:] if raw[end:].startswith("\n") else []
    used = 0
    for nxt in lines[:2]:
        nl = nxt.strip()
        dangling = bool(re.search(r"(,|;|\b(та|і|й|and|or|of|for|на|з|у|в|для|до|with))\s*$", text, re.I))   # список обірвано переносом рядка
        if dangling and nl and len(nl) <= 160 and used == 0:
            text += " " + nl.rstrip("."); used += 1; end += len(nxt) + 1
            if nl.endswith("."): break
            continue
        if not nl or text.endswith(".") or len(nl) > 160 or not re.search(r"[,;]", nl) or nl.endswith("."): break
        text += ", " + nl; used += 1; end += len(nxt) + 1
    kws = [x.strip(" .;,") for x in re.split(r"[;,•·]", text) if x.strip(" .;,")]
    return kws, raw[:m.start()] + raw[end:]


@dataclass
class Doc:
    pid: str
    lang: str
    title: str
    body: str                      # очищений текст без авторських ключових слів
    author_kw: list[str] = field(default_factory=list)  # еталон (НЕ подається алгоритмам)
    pair: str = ""                 # ідентифікатор паралельної пари (для CL-LSI), якщо є
    kw_source: str = "text"        # звідки еталонні ключові слова: text | metadata | none
    authors: list[str] = field(default_factory=list)    # автори статті (із шапки статті або metadata.csv)
    author_source: str = "none"    # звідки автори: text | metadata | none


def reflow(lines: list[str]) -> list[str]:
    """Склеює рядки, розірвані перенесенням у PDF, в абзаци. Заголовком (лишається окремо) вважається короткий рядок
    без розділового знака на кінці, після якого починається нове речення (наступний рядок з великої літери)."""
    out, buf = [], []
    def flush():
        if buf: out.append(" ".join(buf)); buf.clear()
    for i, l in enumerate(lines):
        w = l.split()
        prev_end = not buf or buf[-1].endswith((".", "!", "?", ":"))
        nxt = lines[i + 1].lstrip() if i + 1 < len(lines) else ""
        nxt_new = (not nxt) or nxt[0].isupper() or nxt[0].isdigit()
        numbered = bool(re.match(r"^\d+(\.\d+)*\.?\s+\S", l)) and len(w) <= 10
        if prev_end and not l.endswith((".", "!", "?", ";", ",", ":")) and nxt_new and (len(w) <= 6 or numbered):
            flush(); out.append(l)                    # заголовок / назва
        else:
            buf.append(l)
    flush()
    return out



# ---------- заголовок статті ----------
_AUTH_INIT = re.compile(r"(?:[A-ZА-ЯІЇЄҐ]\.\s?){1,3}\s?[A-ZА-ЯІЇЄҐ][a-zа-яіїєґ'’-]+|[A-ZА-ЯІЇЄҐ][a-zа-яіїєґ'’-]+\s(?:[A-ZА-ЯІЇЄҐ]\.\s?){1,3}")
_AFFIL = re.compile(r"universit|institute|department|faculty|laborator|@|університет|інститут|кафедра|факультет|академ|лабораторі|\bUSA\b|\bUK\b|україн", re.I)
_SKIP_HEAD = re.compile(r"^(удк|doi|arxiv|issn|isbn|©|copyright|preprint|received|accepted|published|article|стаття|вісник|journal|proceedings|https?:|volume\s*\d|vol\.|library philosophy|review$|systematic review$|communication$|letter$|editorial$|perspective$|research article$|original article$|survey$|abstract$|keywords?$|наукова стаття$|оригінальна стаття$)", re.I)


_REGALIA = re.compile(r"доцент|професор|викладач|аспірант|к\.\s?[а-яіїє]{1,2}\.\s?н|д\.\s?[а-яіїє]{1,2}\.\s?н|\bph\.?\s?d|\bprof\.|\bdr\.", re.I)


def _is_author_line(l: str) -> bool:
    if _AFFIL.search(l) or _REGALIA.search(l): return True
    w = l.split()
    if 2 <= len(w) <= 3 and len(l) <= 40 and not re.search(r"\d", l):        # «ПРОКОФ'ЄВ Ігор», «KOVALOVA Anna»
        caps = [x for x in w if x.isupper() and len(x) >= 4]
        rest = [x for x in w if x not in caps]
        if caps and rest and all(x[:1].isupper() and x[1:].islower() for x in rest): return True
    if len(_AUTH_INIT.findall(l)) >= 1 and len(l) < 120 and not re.search(r"[a-zа-яіїєґ]{4,}\s+[a-zа-яіїєґ]{4,}\s+[a-zа-яіїєґ]{4,}", l): return True
    parts = [p.strip() for p in re.split(r",|\band\b|\bта\b|\bі\b|∗|\*|†", l) if p.strip()]
    if len(parts) >= 2:      # «Xiang Li, Siyu Lu, Federica Sarro»: 2–3 слова з великої літери в кожній частині
        ok = sum(1 for p in parts if 1 <= len(p.split()) <= 3 and all(w[:1].isupper() for w in p.split()))
        if ok == len(parts): return True
    return False


def _is_junk_head(l: str) -> bool:
    if _SKIP_HEAD.match(l) or len(l) < 4: return True
    if re.fullmatch(r"[\W\d_]+", l): return True
    if l.isupper() and len(l.split()) == 1 and len(l) <= 10: return True      # колонтитул-абревіатура («ТІДС»)
    if l.isupper() and len(l.split()) <= 3 and len(l) <= 32: return True      # «КОМП'ЮТЕРНІ НАУКИ», «КОГУЧ ОКСАНА» — колонтитул чи прізвище
    toks = l.split()
    if len(toks) >= 3 and sum(1 for t in toks if len(t) == 1) >= len(toks) / 2: return True   # вертикальний штамп arXiv: «J ] E S . c [ . :»
    if l.strip().lower() in ("core", "provided by", "brought to you by core"): return True
    return False


def extract_title(lines: list[str]) -> tuple[str, set]:
    """Заголовок із перших рядків: пропускає УДК/DOI/колонтитули/авторів, склеює перенесений заголовок (до 3 рядків)."""
    head = lines[:25]
    i = 0
    while i < len(head) and (_is_junk_head(head[i]) or _is_author_line(head[i])): i += 1
    if i >= len(head): return (lines[0][:200] if lines else ""), {0}
    parts = [head[i]]
    j = i + 1
    while j < len(head) and len(parts) < 4:
        nxt, prev = head[j], parts[-1]
        if _is_author_line(nxt) or _SKIP_HEAD.match(nxt) or HDR_RE.match(nxt) or re.match(r"^(abstract|анотація|ключові|keywords)", nxt, re.I): break
        if prev.rstrip().endswith((".", ":", "?", "!")): break
        nw = nxt.split()
        namelike = 2 <= len(nw) <= 3 and all(x[:1].isupper() for x in nw) and not re.search(r"\d|[:,]", nxt)   # «Jalaj Pachouly» чи «Deep Learning»?
        dangling = prev.rstrip().lower().split()[-1] in {"and", "or", "of", "for", "the", "a", "an", "using", "with", "in", "on", "to", "by", "via", "from", "та", "і", "й", "для", "з", "у", "в", "на", "до", "за", "при", "про"}
        if namelike and not dangling and not prev.isupper(): break
        if nxt[:1].islower() or (len(prev) >= 35 and len(nxt) <= 90 and not nxt.rstrip().endswith(".")) or (prev.isupper() and nxt.isupper() and len(prev) >= 30):
            parts.append(nxt); j += 1
        else: break
    title = " ".join(parts)
    used = set(range(i, i + len(parts)))
    if len(title) > 200: title = title[:200].rsplit(" ", 1)[0]
    # заголовок, склеєний із авторами/анотацією в один рядок: різати на «Abstract»/«Анотація»
    title = re.split(r"\s(?:Abstract|Анотація|Резюме)\b", title)[0].strip()
    return title, used


def clean_text(raw: str) -> tuple[str, str, list[str]]:
    """повертає (title, body, author_kw): вилучає літературу, колонтитули, формули, авторські КС."""
    raw = unicodedata.normalize("NFKC", raw)                                  # лігатури ﬁ→fi, нерозривні пробіли
    raw = re.sub(r"(?<=[a-zа-яіїєґ])-\n(?=[a-zа-яіїєґ])", "", raw)               # перенесення слів у PDF
    m = REF_RE.search(raw)
    if m: raw = raw[:m.start()]
    kws, raw = extract_author_kw(raw)
    raw = strip_math(raw)
    lines = [l.strip() for l in raw.splitlines() if l.strip()]
    # колонтитули: короткі рядки, що повторюються, або рядки-номери сторінок
    cnt = Counter(lines)
    lines = [l for l in lines if cnt[l] < 3 and not re.fullmatch(r"\d{1,4}", l)]   # колонтитул повторюється ≥3 разів; випадковий збіг двох рядків — не колонтитул
    lines = [l for l in lines if not re.search(r"\(демо-корпус\)|\(demo corpus\)", l)]
    # бібліографія без заголовка (дві колонки перемішано): рядки з «Access mode / Режим доступу» і URL — не зміст статті
    lines = [l for l in lines if not re.search(r"\b(access\s+mode|режим\s+доступу)\s*:|https?://\S*$", l, re.I)]
    title, used = extract_title(lines)
    # з початку статті прибираємо заголовок, авторів, афіліації й колонтитули — вони не є змістом
    lines = [l for k, l in enumerate(lines) if not (k < 25 and (k in used or _is_author_line(l) or _is_junk_head(l)))]
    lines = reflow(lines)
    body = "\n".join(lines)
    body = HDR_RE.sub("", body)
    return title, body.strip(), kws


# ---------- автори ----------
_NW = r"[A-ZА-ЯІЇЄҐ][A-Za-zА-Яа-яІіЇїЄєҐґ'’ʼ\-]+"
_INIT = re.compile(r"^[A-ZА-ЯІЇЄҐ]\.$")
_PARTICLES = {"van", "von", "de", "der", "den", "di", "da", "del", "la", "le", "bin", "al", "el", "dos", "du", "ter"}
_NOT_NAME = re.compile(
    r"universit|institut|department|faculty|school|laborator|college|academy|centre|center|research|science|computer|engineering|"
    r"software|systems?|technolog|national|state|technical|journal|review|abstract|keywords?|introduction|deep|learning|neural|"
    r"defect|vulnerab|detection|prediction|analysis|approach|method|model|data|code|"
    r"університет|інститут|кафедр|факультет|академ|лабораторі|центр|науков|національн|державн|технічн|журнал|анотац|ключов|вступ|"
    r"ukraine|україна|україни|kyiv|київ|lviv|львів|kharkiv|харків|odesa|одеса|dnipro|дніпро|usa|germany|china|india|poland|"
    r"italy|france|canada|australia|spain|brazil|japan|korea|singapore|england|london|beijing", re.I)


def _split_name_line(line: str) -> list[str]:
    s = unicodedata.normalize("NFKC", line)
    s = re.sub(r"\S+@\S+", " ", s)                                   # e-mail
    s = re.sub(r"\([^)]*\)|\[[^\]]*\]", " ", s)                       # (ORCID), [1]
    s = re.sub(r"[*†‡§¶#⁎∗✉]+|\d+", " ", s)                           # виноски й номери афіліацій
    s = _REGALIA.sub(" ", s)
    s = re.sub(r"\b(?:доцент|професор|доктор|кандидат|асистент|аспірант|студент|магістрант)\w*", " ", s, flags=re.I)
    s = re.sub(r"\.(?=[^\s.,;])", ". ", s)                            # «І.І.» → «І. І.»
    parts = re.split(r"\s*(?:,|;|&|·|\band\b|\bта\b|\bі\b|\bй\b|\bwith\b)\s*", s)
    out = []
    for p in parts:
        p = re.sub(r"\s+", " ", p or "").strip(" -–—")
        if p.endswith(".") and not re.search(r"(?:^|\s)[A-ZА-ЯІЇЄҐ]\.$", p): p = p.rstrip(". ")      # крапка в кінці речення, але не «І.»
        if p.strip(". "): out.append(p)
    return out


def _is_person_name(p: str) -> bool:
    toks = p.split()
    if not 2 <= len(toks) <= 5 or len(p) > 48 or _NOT_NAME.search(p): return False
    inits = [t for t in toks if _INIT.match(t)]
    words = [t for t in toks if t not in inits and re.fullmatch(_NW + r"(?:-" + _NW + ")*", t)]
    parts = [t for t in toks if t.lower() in _PARTICLES]
    if len(inits) + len(words) + len(parts) != len(toks): return False
    if inits: return bool(words)                                       # «Іваненко І. І.», «I. Kovalenko»
    return len(words) >= 2                                             # «Ihor Prokopiev», «ПРОКОФ'ЄВ Ігор»


def parse_author_line(line: str) -> list[str] | None:
    """Імена людей у рядку або None, якщо рядок не складається суто з імен."""
    if len(line) > 160 or _AFFIL.search(line) or re.search(r"[.!?]\s+[A-ZА-Я][a-zа-я]{3,}\s+[a-zа-я]{3,}", line): return None
    parts = _split_name_line(line)
    if not parts or not all(_is_person_name(p) for p in parts): return None
    return parts


def split_meta_authors(s: str) -> list[str]:
    """Колонка authors у metadata.csv: імена через «;» (надійно) або через кому."""
    s = (s or "").strip()
    if not s: return []
    if ";" in s or "|" in s: items = re.split(r"[;|]", s)
    elif "," in s or re.search(r"\s(?:and|та)\s", s): items = re.split(r",\s*|\s+and\s+|\s+та\s+", s)
    else: items = [s]
    items = [re.sub(r"\s+", " ", x).strip() for x in items if x.strip()]
    if len(items) >= 2 and len(items) % 2 == 0 and all(" " not in x for x in items) and not any(re.fullmatch(r"(?:[A-ZА-ЯІЇЄҐ]\.)+", x) for x in items):
        items = [f"{items[i + 1]} {items[i]}" for i in range(0, len(items), 2)]       # «Petrenko, Ivan» → «Ivan Petrenko»
    out, seen = [], set()
    for x in items:
        if x.endswith(".") and not re.search(r"(?:^|[\s.])[A-ZА-ЯІЇЄҐ]\.$", x): x = x.rstrip(". ")
        if x and x.lower() not in seen: seen.add(x.lower()); out.append(x)
    return out[:40]


def header_authors(raw: str, max_authors: int = 30) -> list[str]:
    """Автори зі «шапки» статті: рядки між назвою та анотацією/ключовими словами, що складаються лише з імен.
    Евристика: на нестандартних шапках може помилятися — тоді авторів задають у metadata.csv (колонка authors) або вручну на сайті."""
    raw = unicodedata.normalize("NFKC", raw)
    raw = re.sub(r"(?<=[a-zа-яіїєґ])-\n(?=[a-zа-яіїєґ])", "", raw)
    lines = [l.strip() for l in raw.splitlines()[:140] if l.strip()]
    lines = [l for l in lines if not re.fullmatch(r"\d{1,4}", l)]
    if not lines: return []
    try:
        _, used = extract_title(lines[:40])
    except Exception:
        return []
    start = (max(used) + 1) if used else 0
    out, seen, misses = [], set(), 0
    for l in lines[start:start + 18]:
        if HDR_RE.match(l) or re.match(r"^\s*(abstract|анотація|резюме|ключові\s+слова|key\s*words?|keywords?|introduction|вступ|1[.\s]+introduction)\b", l, re.I): break
        names = parse_author_line(l)
        if names is None:
            misses += 1
            if misses >= 8 and not out: break        # авторів у шапці не видно
            continue
        for n in names:
            if n.lower() not in seen: seen.add(n.lower()); out.append(n)
        if len(out) >= max_authors: break
    return out[:max_authors]


def load_metadata(path) -> dict[str, dict]:
    """metadata.csv (file,title,journal,year,doi,url,keywords) → {stem: рядок}; ключ — ім'я файлу без розширення."""
    import csv
    meta = {}
    if not path or not Path(path).exists(): return meta
    for r in csv.DictReader(open(path, encoding="utf-8-sig")):
        f = (r.get("file") or r.get("file_name") or "").strip()
        if f: meta[Path(f).stem.lower()] = r
    return meta


def keep_language_lines(body: str, lang: str) -> str:
    """Відкидає рядки, де переважає інше письмо: англійська анотація/ключові слова в українській статті,
    українська анотація в англійській. Інакше англійські терміни потрапили б у «українські» вершини."""
    out = []
    for ln in body.split("\n"):
        cyr = len(CYR_RE.findall(ln)); lat = len(re.findall(r"[A-Za-z]", ln))
        if lang == "uk" and lat > 2 * cyr and lat > 12: continue
        if lang == "en" and cyr > lat and cyr > 12: continue
        out.append(ln)
    return "\n".join(out)


def load_corpus(raw_dir: Path, meta: dict | None = None) -> list[Doc]:
    docs = []
    seen: dict = {}
    meta = meta or {}
    for p in sorted(Path(raw_dir).glob("*")):
        if p.suffix.lower() not in (".txt", ".pdf", ".html", ".htm"): continue
        raw = read_file(p)
        title, body, kws = clean_text(raw)
        h = hashlib.sha256(re.sub(r"\W+", " ", body.lower()).strip().encode("utf-8")).hexdigest()
        if h in seen:                                   # той самий текст під іншим ім'ям файлу
            print(f"УВАГА: «{p.name}» дублює «{seen[h]}» — пропущено"); continue
        seen[h] = p.name
        src = "text" if kws else "none"
        row = meta.get(p.stem.lower())
        if row:
            if (row.get("title") or "").strip(): title = row["title"].strip()
            mk = [x.strip() for x in re.split(r"[;,]", row.get("keywords") or "") if x.strip()]
            if not kws and mk: kws, src = mk, "metadata"
        authors, asrc = header_authors(raw), "text"
        if row and (row.get("authors") or "").strip(): authors, asrc = split_meta_authors(row["authors"]), "metadata"
        if not authors: asrc = "none"
        lang = p.stem.rsplit("_", 1)[-1] if p.stem.rsplit("_", 1)[-1] in ("uk", "en") else detect_lang(body)
        body = keep_language_lines(body, lang)          # англ. анотація в укр. статті (і навпаки) — не змістовий текст цієї мови
        pair = p.stem.rsplit("_", 1)[0] if "_" in p.stem else ""
        docs.append(Doc(pid=p.stem, lang=lang, title=title, body=body, author_kw=kws, pair=pair, kw_source=src, authors=authors, author_source=asrc))
    return docs



# ---------- уніфікація написання (англ.) ----------
_BRIT = {"colour": "color", "behaviour": "behavior", "neighbour": "neighbor", "centre": "center", "favour": "favor",
         "modelling": "modeling", "labelling": "labeling", "labelled": "labeled", "catalogue": "catalog",
         "analyse": "analyze", "licence": "license", "defence": "defense", "grey": "gray", "programme": "program",
         "learnt": "learned", "judgement": "judgment", "fulfil": "fulfill", "travelling": "traveling"}
_PREFIX_JOIN = re.compile(r"\b(co|multi|bi|inter|intra|pre|post|sub|semi|non|re|meta|cross)-(?=[a-z]{3,})")
_ISE_KEEP = {"exercise", "enterprise", "precise", "otherwise", "promise", "premise", "advertise", "revise", "supervise",
             "expertise", "noise", "raise", "rise", "wise", "likewise", "compromise", "surprise", "disguise", "franchise"}


def unify_en(s: str) -> str:
    """Британське/американське написання, дефісні префікси (co-occurrence = cooccurrence), -isation → -ization."""
    s = _PREFIX_JOIN.sub(lambda m: m.group(1), s)
    out = []
    for w in s.split():
        lw = w
        for b, a in _BRIT.items():
            if lw.startswith(b): lw = a + lw[len(b):]; break
        if lw not in _ISE_KEEP:
            lw = re.sub(r"isation(s?)$", r"ization\1", lw)
            lw = re.sub(r"(?<=[a-z]{3})is(ed|ing|er|ers|es|e)$", lambda m: "iz" + m.group(1), lw) if False else lw
        out.append(lw)
    return " ".join(out)

# ---------- нормалізація (лематизація, уніфікація написання) ----------
@dataclass
class Tok:
    text: str       # поверхнева форма
    low: str        # нижній регістр
    kind: str       # 'N' іменник/абревіатура, 'A' означення, 'C' сполучник, 'O' інше
    lemma: str = ""  # лема (англ.), для укр. обчислюється у фразі


class Normalizer:
    """Нормалізація за мовою.
    uk: pymorphy3 (граматично узгоджена лема фрази; низька впевненість розбору → форма не змінюється);
    en: spaCy en_core_web_sm (POS + лема іменників)."""
    def __init__(self, min_score: float = 0.5):
        import pymorphy3, spacy
        self.morph = pymorphy3.MorphAnalyzer(lang="uk")
        self.nlp = spacy.load("en_core_web_sm", disable=["ner", "parser"])
        self.min_score = min_score
        self._cache: dict[str, list] = {}
        self.votes: Counter = Counter()
        self.numvotes: Counter = Counter()      # (лема, число) → частота: для уніфікації залежних іменників
        self.en_vocab: set = set()              # усі англ. словоформи корпусу: для зведення множини до однини

    def fit(self, texts: list[str]):
        """Частоти лем у корпусі — для розв'язання омонімії форм (граф/графа тощо)."""
        for tx in texts:
            for t in TOKEN_RE.findall(tx):
                low = clean_token(t)
                if not CYR_RE.search(low):
                    self.en_vocab.add(low); continue
                ps = self.parses(low)
                top = max(p.score for p in ps)
                for lem in {p.normal_form for p in ps if p.score >= top - 1e-9}:
                    self.votes[lem] += 1
                bp = max(ps, key=lambda p: p.score)
                if bp.tag.POS == "NOUN" and bp.tag.number: self.numvotes[(bp.normal_form, bp.tag.number)] += 1

    def is_generic_tok(self, t: "Tok", lang: str) -> bool:
        if lang == "uk":
            return any(p.normal_form in GENERIC_UK for p in self.parses(t.low))
        return t.lemma in GENERIC_EN or t.low in GENERIC_EN

    # ---- анотація ----
    def parses(self, w: str):
        if w not in self._cache: self._cache[w] = self.morph.parse(w)
        return self._cache[w]

    def annotate(self, sent: str, lang: str) -> list[Tok]:
        ms = list(TOKEN_RE.finditer(sent))
        if lang == "uk":
            out = []
            for m in ms:
                t = m.group(); low = clean_token(t)
                if low in CONNECT: kind = "C"
                elif not CYR_RE.search(t): kind = "N"                       # латиниця / абревіатури
                elif any(p.tag.POS == "NOUN" for p in self.parses(low)): kind = "N"
                elif any(p.tag.POS in ("ADJF", "PRTF") for p in self.parses(low)): kind = "A"
                else: kind = "O"
                out.append(Tok(t, low, kind))
            return out
        doc = self.nlp(sent)
        by_start = {tk.idx: tk for tk in doc}
        out = []
        for m in ms:
            t = m.group(); low = clean_token(t)
            tk = by_start.get(m.start())
            if low in CONNECT: kind, lem = "C", low
            elif "-" in t or t.isupper() and len(t) > 1: kind, lem = "N", low   # TF-IDF, YAKE, co-occurrence
            elif tk is None: kind, lem = "O", low
            elif tk.pos_ in ("NOUN", "PROPN"): kind, lem = "N", tk.lemma_.lower()
            elif tk.pos_ == "ADJ" or tk.tag_ == "VBN": kind, lem = "A", low
            else: kind, lem = "O", low
            out.append(Tok(t, low, kind, lem))
        return out

    # ---- нормалізація ----
    def _best(self, w: str, pos=("NOUN",)):
        ps = [p for p in self.parses(w) if p.tag.POS in pos]
        if not ps: return None
        top = max(p.score for p in ps)
        cand = [p for p in ps if p.score >= top - 1e-9]
        # омонімія: лема з найбільшою підтримкою в корпусі, далі — форма, що вже є лемою
        return max(cand, key=lambda p: (self.votes[p.normal_form], p.normal_form == w))

    def uk_phrase(self, toks: list[Tok]) -> str:
        """Узгоджені означення → називний відмінок, рід головного іменника;
        головний іменник → лема; залежні члени («теорія ГРАФІВ») лишаються без змін."""
        words = [t.low for t in toks]
        head = next((i for i, t in enumerate(toks) if t.kind == "N" and CYR_RE.search(t.text)), None)
        if head is None:
            return " ".join(words)
        hp = self._best(words[head])
        if hp is None or hp.score < self.min_score:     # неоднозначно — не об'єднуємо автоматично
            return " ".join(words)
        hl = hp.normal_form
        lp = [q for q in self.morph.parse(hl) if q.tag.POS == "NOUN" and q.normal_form == hl and q.tag.case == "nomn"]
        gender = lp[0].tag.gender if lp else None            # рід — з називного відмінка леми, а не з першого розбору («практика» ≠ «практик»)
        plural = bool(lp) and lp[0].tag.number == "plur"       # «дані»: тільки множина
        out = []
        for i, (t, w) in enumerate(zip(toks, words)):
            if i == head: out.append(hl)
            elif i < head and t.kind == "A":
                ap = self._best(w, ("ADJF", "PRTF"))
                if ap is None: out.append(w); continue
                base = self.morph.parse(ap.normal_form)[0]
                f = base.inflect({"nomn"} | ({gender} if gender else set()) | ({"plur"} if plural else set()))
                out.append(f.word if f else ap.normal_form)
            elif i > head and t.kind == "N" and CYR_RE.search(t.text):
                out.append(self._gent(w))
            else:
                out.append(w)
        return " ".join(out)

    def _gent(self, w: str) -> str:
        """Залежний іменник у родовому відмінку → одна форма (число — те, що частіше в корпусі):
        «помилок»/«помилки» → «помилок»; інші відмінки не чіпаємо."""
        ps = [p for p in self.parses(w) if p.tag.POS == "NOUN" and p.tag.case == "gent"]
        if not ps: return w
        p = max(ps, key=lambda q: (q.score, self.votes[q.normal_form]))
        if p.score < self.min_score: return w
        lem = p.normal_form
        sg, pl = self.numvotes[(lem, "sing")], self.numvotes[(lem, "plur")]
        num = "plur" if pl > sg else "sing"
        f = self.morph.parse(lem)[0].inflect({"gent", num})
        return f.word if f else w

    def phrase(self, toks: list[Tok], lang: str) -> str:
        if lang == "uk": return self.uk_phrase(toks)
        return unify_en(" ".join(self._sing(t) if t.kind == "N" else t.low for t in toks))

    _KEEP_S = ("ss", "us", "is", "ics", "news", "series", "species")

    def _sing(self, t: "Tok") -> str:
        """spaCy не лематизує частину іменників (PROPN, дефісні): «specifications» → «specification»,
        якщо однина зустрічається в корпусі."""
        w = t.lemma
        if "-" in w and not w.endswith("s"): return w
        if w.endswith(self._KEEP_S) or not w.endswith("s") or len(w) < 5: return w
        if w.endswith("ies") and (w[:-3] + "y") in self.en_vocab: return w[:-3] + "y"
        if w[:-1] in self.en_vocab: return w[:-1]
        return w

    def norm_string(self, s: str, lang: str) -> str:
        toks = self.annotate(s, lang)
        if lang == "uk":
            # окреме слово/фраза поза контекстом: перший іменник — головний
            return self.uk_phrase(toks)
        return self.phrase(toks, lang)


# ---------- кандидати ----------
CONNECT = {"і", "та", "and"}      # сполучник усередині тризначних термінів («точність і повнота»)


def is_content(tok: str, lang: str) -> bool:
    t = clean_token(tok)
    if t.isdigit() or len(t) < 2: return False
    if lang == "uk" and not CYR_RE.search(t) and t in STOP_EN: return False      # «the software development» в укр. тексті
    return t not in (STOP_UK if lang == "uk" else STOP_EN)


def is_generic(tok: str, lang: str) -> bool:
    return clean_token(tok) in (GENERIC_UK if lang == "uk" else GENERIC_EN)


_HEAD_WORDS = {"вступ", "анотація", "ключовий", "висновок", "abstract", "introduction", "keyword", "keywords", "conclusion"}


def author_name_set(doc: "Doc") -> set:
    """Імена авторів цієї статті (лише з metadata.csv / ручних правок: евристика шапки може помилитись) — не терміни."""
    if doc.author_source != "metadata": return set()
    return {x for a in doc.authors for x in re.findall(r"[^\W\d_]{3,}", a.lower())}


def is_author_token(t, doc: "Doc", names: set) -> bool:
    if not names or t.kind == "C": return False
    if t.low in names: return True
    if len(t.low) >= 6 and any(len(n) >= 6 and n in t.low for n in names): return True      # «malfadel» (з e-mail), «alfadelm»
    return doc.lang == "uk" and len(t.low) >= 6 and any(len(n) >= 5 and t.low.startswith(n[:-1]) for n in names)


def extra_phrase_ok(w, ph: str, doc: "Doc", names: set) -> bool:
    """Додаткові відсіви для фраз, знайдених сторонніми методами (YAKE/RAKE): прізвища авторів, початки розділів."""
    if any(is_author_token(t, doc, names) for t in w): return False
    first = ph.split()[0] if ph.split() else ""
    return first not in _HEAD_WORDS


def candidates_for_doc(doc: Doc, nz: Normalizer, max_len: int = 3) -> Counter:
    """Cand(p): лічильник нормалізованих кандидатів (f_pc).
    Правила: n-грами 1..max_len у межах речення; на краях лише змістові слова; без стоп-слів
    і загальних академічних слів на краях; шаблон (ADJ|NOUN)* NOUN [з можливим «і/and» посередині];
    окреме слово має бути іменником чи абревіатурою."""
    cnt: Counter = Counter()
    names = author_name_set(doc)

    def _is_name(t) -> bool: return is_author_token(t, doc, names)

    for sent in split_sentences(doc.body):
        tk = nz.annotate(sent, doc.lang)
        n = len(tk)
        for i in range(n):
            for L in range(1, max_len + 1):
                if i + L > n: break
                w = tk[i:i + L]
                if not (is_content(w[0].text, doc.lang) and is_content(w[-1].text, doc.lang)): continue
                if nz.is_generic_tok(w[0], doc.lang) or nz.is_generic_tok(w[-1], doc.lang): continue
                if w[-1].kind != "N" or w[0].kind == "C": continue
                inner = w[1:-1]
                conn = [t for t in inner if t.kind == "C"]
                if conn and (L != 3 or len(conn) != 1): continue
                body = [t for t in w[:-1] if t.kind != "C"]
                if any(t.kind not in ("N", "A") for t in body): continue
                if doc.lang == "en":      # в англ. термінах означення стоять лише перед іменниками
                    ks = "".join(t.kind for t in body)
                    if "NA" in ks: continue
                if any(re.fullmatch(r"[\d\-]+", t.low) for t in w): continue
                # технічне сміття: «7b», «gemma4», «q2» (цифри в рядкових ідентифікаторах); довгі дефісні назви «graphscent-bench-repro»
                if any(re.search(r"\d", t.low) and not any(c.isupper() for c in t.text) for t in w if t.kind != "C"): continue
                if any(t.low.count("-") >= 2 and not set(t.low.split("-")[1:-1]) & {"of", "to", "in", "on", "and", "for", "the", "by", "a", "as"}
                       for t in w): continue
                if any(not is_content(t.text, doc.lang) for t in w if t.kind != "C"): continue
                if names and any(_is_name(t) for t in w if t.kind != "C"): continue
                ph = nz.phrase(w, doc.lang)
                words = ph.split()
                stop = STOP_UK if doc.lang == "uk" else STOP_EN
                # після лематизації: без однолітерних слів і без стоп-слів на краях («of technological», «c»)
                if not words or any(len(x) < 2 for x in words) or words[0] in stop or words[-1] in stop: continue
                if words[0] in _HEAD_WORDS: continue           # «вступ автоматизовані систем», «abstract …»: початок розділу, а не термін
                cnt[ph] += 1
    return cnt


def min_freq_for(doc: "Doc") -> int:
    """Для довгих текстів кандидати, що трапилися в статті лише раз (hapax), здебільшого сміття: прізвища, ідентифікатори,
    випадкові збіги. Тому для статей ≥1500 слів потрібно f_pc ≥ 2; для коротких (демо, анотації) поріг 1."""
    return 2 if len(doc.body.split()) >= 1500 else 1
