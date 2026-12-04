"""Збір корпусу відкритих наукових статей (uk + en) у папку з metadata.csv.

Приклади:
  # англомовні статті з arXiv (комп'ютерні науки: cs.CL, cs.IR, cs.LG, cs.SI ...), 150 шт.
  python tools/harvest.py arxiv --cats cs.CL cs.IR cs.SI --max 150 --out corpus/cs

  # україномовні статті з журналу на OJS (OAI-PMH); адресу знайдіть на сайті журналу: <сайт>/oai
  python tools/harvest.py oai --base https://journal.example.ua/index.php/xxx/oai --max 150 --out corpus/cs

Результат: corpus/cs/*.pdf (+ суфікс _uk/_en) та corpus/cs/metadata.csv (file_name,title,year,journal,doi,url).
Скрипт ввічливий до серверів (пауза між запитами) і можна запускати повторно — наявні файли пропускаються.
Використовуйте лише відкриті (open access) матеріали і дотримуйтесь умов сайтів-джерел.
"""
from __future__ import annotations
import argparse, csv, re, sys, time, urllib.parse, urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path

UA = {"User-Agent": "kwgraph-harvester/1.0 (academic research; contact: your-email@example.com)"}
NS_ATOM = {"a": "http://www.w3.org/2005/Atom"}
NS_OAI = {"o": "http://www.openarchives.org/OAI/2.0/", "dc": "http://purl.org/dc/elements/1.1/",
          "d": "http://www.openarchives.org/OAI/2.0/oai_dc/"}


def get(url: str, delay: float = 3.0, binary: bool = False):
    time.sleep(delay)
    req = urllib.request.Request(url, headers=UA)
    with urllib.request.urlopen(req, timeout=60) as r:
        data = r.read()
    return data if binary else data.decode("utf-8", "ignore")


def parse_arxiv(xml_text: str) -> list[dict]:
    root = ET.fromstring(xml_text); out = []
    for e in root.findall("a:entry", NS_ATOM):
        aid = e.findtext("a:id", "", NS_ATOM).rsplit("/abs/", 1)[-1]
        pdf = next((l.get("href") for l in e.findall("a:link", NS_ATOM) if l.get("title") == "pdf"), None)
        out.append({"id": aid, "title": " ".join(e.findtext("a:title", "", NS_ATOM).split()),
                    "year": (e.findtext("a:published", "", NS_ATOM) or "")[:4], "pdf": pdf or f"https://arxiv.org/pdf/{aid}",
                    "url": f"https://arxiv.org/abs/{aid}", "doi": ""})
    return out


def parse_oai(xml_text: str) -> tuple[list[dict], str | None]:
    root = ET.fromstring(xml_text); out = []
    for rec in root.iter("{%s}record" % NS_OAI["o"]):
        md = rec.find(".//d:dc", NS_OAI)
        if md is None: continue
        g = lambda tag: [x.text.strip() for x in md.findall(f"dc:{tag}", NS_OAI) if x.text]
        ids = g("identifier"); doi = next((i for i in ids if i.startswith("10.") or "doi.org" in i), "")
        url = next((i for i in ids if i.startswith("http") and "doi.org" not in i), "")
        out.append({"title": (g("title") or [""])[0], "year": (g("date") or [""])[0][:4], "lang": (g("language") or [""])[0].lower()[:2],
                    "journal": (g("source") or [""])[0], "doi": doi, "url": url})
    tok = root.find(".//o:resumptionToken", NS_OAI)
    return out, (tok.text.strip() if tok is not None and tok.text else None)


def find_pdf_url(landing_html: str, base: str) -> str | None:
    m = re.search(r'<meta name="citation_pdf_url" content="([^"]+)"', landing_html)
    return urllib.parse.urljoin(base, m.group(1)) if m else None


def lang_of(title: str, hint: str = "") -> str:
    if hint in ("uk", "en"): return hint
    return "uk" if re.search(r"[А-Яа-яІіЇїЄєҐґ]", title) else "en"


def load_meta(path: Path) -> dict:
    if not path.exists(): return {}
    return {r["file_name"]: r for r in csv.DictReader(open(path, encoding="utf-8"))}


def save_meta(path: Path, meta: dict):
    with open(path, "w", encoding="utf-8", newline="") as f:
        w = csv.DictWriter(f, fieldnames=["file_name", "title", "year", "journal", "doi", "url"]); w.writeheader()
        for r in meta.values(): w.writerow({k: r.get(k, "") for k in w.fieldnames})


def run_arxiv(a):
    out = Path(a.out); out.mkdir(parents=True, exist_ok=True); mp = out / "metadata.csv"; meta = load_meta(mp)
    per_cat = max(1, a.max // len(a.cats))
    for cat in a.cats:
        got, start = 0, 0
        while got < per_cat:
            q = urllib.parse.urlencode({"search_query": f"cat:{cat}", "start": start, "max_results": min(50, per_cat - got),
                                        "sortBy": "submittedDate", "sortOrder": "descending"})
            items = parse_arxiv(get("http://export.arxiv.org/api/query?" + q))
            if not items: break
            for it in items:
                fn = f"arxiv_{it['id'].replace('/', '_')}_en.pdf"
                if fn not in meta:
                    try: (out / fn).write_bytes(get(it["pdf"], binary=True))
                    except Exception as ex: print("skip", it["id"], ex); continue
                    meta[fn] = {"file_name": fn, "title": it["title"], "year": it["year"], "journal": "arXiv " + cat,
                                "doi": it["doi"], "url": it["url"]}
                    print("ok", fn)
                got += 1
            start += len(items); save_meta(mp, meta)
    save_meta(mp, meta)


def run_oai(a):
    out = Path(a.out); out.mkdir(parents=True, exist_ok=True); mp = out / "metadata.csv"; meta = load_meta(mp)
    url = f"{a.base}?verb=ListRecords&metadataPrefix=oai_dc"; n = 0
    while url and n < a.max:
        recs, tok = parse_oai(get(url))
        for r in recs:
            if n >= a.max: break
            if not r["url"]: continue
            lang = lang_of(r["title"], r["lang"])
            fn = f"oai_{abs(hash(r['url'])) % 10**8}_{lang}.pdf"
            if fn in meta: n += 1; continue
            try:
                pdf = find_pdf_url(get(r["url"]), r["url"])
                if not pdf: continue
                (out / fn).write_bytes(get(pdf, binary=True))
            except Exception as ex: print("skip", r["url"], ex); continue
            meta[fn] = {"file_name": fn, **{k: r[k] for k in ("title", "year", "journal", "doi", "url")}}
            n += 1; print("ok", fn)
        save_meta(mp, meta)
        url = f"{a.base}?verb=ListRecords&resumptionToken={urllib.parse.quote(tok)}" if tok else None


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    p1 = sub.add_parser("arxiv"); p1.add_argument("--cats", nargs="+", default=["cs.CL", "cs.IR"]); p1.add_argument("--max", type=int, default=100); p1.add_argument("--out", default="corpus/cs")
    p2 = sub.add_parser("oai"); p2.add_argument("--base", required=True); p2.add_argument("--max", type=int, default=100); p2.add_argument("--out", default="corpus/cs")
    a = ap.parse_args()
    run_arxiv(a) if a.cmd == "arxiv" else run_oai(a)
