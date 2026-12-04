"""Шаблон для експертів: пари понять, які треба розмітити (concept_a, concept_b, relation).

Приклад:
  python tools/make_annotation_sheet.py --concepts data/gold/concepts.csv --out pairs_to_label.csv --n 300

Експерт заповнює колонку relation: semantic | thematic | contextual | none
  semantic   — поняття семантично близькі (синонім, вужче/ширше поняття)
  thematic   — належать до однієї теми/підгалузі
  contextual — не схожі, але зазвичай згадуються разом у контексті
  none       — не пов'язані
Результат (pairs.csv) передається рушію: --pairs pairs.csv (або завантажується на сайті).
Пари перемішані й не містять підказок про тему, щоб розмітка була незалежною від алгоритмів.
"""
import argparse, csv, random

ap = argparse.ArgumentParser()
ap.add_argument("--concepts", required=True, help="concepts.csv (concept_id,uk,en,topic)")
ap.add_argument("--out", default="pairs_to_label.csv")
ap.add_argument("--n", type=int, default=300, help="скільки пар вивести")
ap.add_argument("--seed", type=int, default=42)
a = ap.parse_args()

rows = list(csv.DictReader(open(a.concepts, encoding="utf-8-sig")))
pairs = [(x, y) for i, x in enumerate(rows) for y in rows[i + 1:]]
random.Random(a.seed).shuffle(pairs)
pairs = pairs[:a.n]
with open(a.out, "w", newline="", encoding="utf-8-sig") as f:
    w = csv.writer(f)
    w.writerow(["concept_a", "concept_b", "relation", "label_a", "label_b"])
    for x, y in pairs:
        w.writerow([x["concept_id"], y["concept_id"], "", f'{x["uk"]} / {x["en"]}', f'{y["uk"]} / {y["en"]}'])
print(f"Записано {len(pairs)} пар → {a.out}. Заповніть колонку relation.")
