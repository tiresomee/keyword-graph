"""Швидкий витяг авторів зі статей без запуску важких моделей.

    python -m kwgraph.authors --raw <папка> [<папка> ...] --out authors.json [--metadata metadata.csv]

Результат — JSON {ім'я файлу без розширення: [автори]}. Використовується сайтом для кнопки
«Витягнути авторів» (щоб не перезапускати весь аналіз). Якщо в metadata.csv є колонка authors, вона головніша за шапку статті."""
from __future__ import annotations
import argparse, json
from pathlib import Path
from .text import header_authors, load_metadata, read_file_head, split_meta_authors

EXT = (".txt", ".pdf", ".html", ".htm")


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--raw", nargs="+", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--metadata", default="")
    a = ap.parse_args(argv)
    meta = load_metadata(a.metadata) if a.metadata else {}
    res: dict[str, list[str]] = {}
    for d in a.raw:
        for p in sorted(Path(d).glob("*")):
            if p.suffix.lower() not in EXT or p.stem in res: continue
            row = meta.get(p.stem.lower())
            if row and (row.get("authors") or "").strip():
                res[p.stem] = split_meta_authors(row["authors"]); continue
            try:
                res[p.stem] = header_authors(read_file_head(p))
            except Exception as ex:          # пошкоджений PDF не повинен зупиняти решту
                print(f"УВАГА: {p.name}: {type(ex).__name__}", flush=True); res[p.stem] = []
    json.dump(res, open(a.out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print(f"Готово: {sum(1 for v in res.values() if v)} із {len(res)} статей мають авторів", flush=True)


if __name__ == "__main__":
    main()
