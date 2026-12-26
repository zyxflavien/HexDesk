"""Build the portable Arsenal bundle using only the project's local snapshot."""
import json
import re
import struct
from collections import Counter
from pathlib import Path

HERE = Path(__file__).resolve().parent
CACHE = HERE.parents[1] / "cache"
OUTPUT = HERE / "assets"


def check(ok, context):
    if not ok:
        raise ValueError(context)


def number(n):
    check(type(n) is int and 0 < n <= 2147483647, f"invalid ID or count {n!r}")
    return n


def text(s):
    check(isinstance(s, str) and len(s) <= 4096 and "\0" not in s, "invalid text")
    return s.strip()


def stats(row, **values):
    for k in ("pickRate", "winRate"):
        check(type(row[k]) in (float, int) and 0 <= row[k] <= 1, k)
    return dict(values, Count=number(row["sampleCount"]), Win=row["winRate"], Pick=row["pickRate"])


def page(source, gear, cards):
    def ids(values, known=gear):
        check(isinstance(values, list) and all(number(i) in known for i in values),
              f"unknown reference {values}")
        return values  # Preserve duplicates, including multiple potions.

    def single(row):
        return stats(row, Items=ids([row["itemId"]]))

    build = source["builds"]
    groups = []
    for group in build["archetypes"]:
        cores = []
        for core in group["cores"]:
            order = core["order"] or core["itemIds"]
            check(order and sorted(order) == sorted(core["itemIds"]), "incorrect core order")
            starters = [stats(s, Items=ids(s["itemIds"])) for s in core["starters"]]
            cores.append(stats(core, Items=ids(order), Ordered=bool(core["order"]),
                               Starts=starters, Boots=list(map(single, core["boots"])),
                               Later=list(map(single, core["later"]))))
        groups.append(stats(group, Name=text(group["name"]), Routes=cores))
    links = [stats(e, Cards=ids([e["augmentId"]], cards), Items=ids([e["itemId"]]))
             for e in source["itemLinks"]]
    styles = []
    for c in source["combos"]:
        check(all(type(i["core"]) is bool for i in c["items"]), "invalid item role")
        styles.append(dict(Name=text(c["name"]), Badge=text(c["badge"] or ""),
                           Core=ids(c["cores"], cards), Extra=ids(c["synergies"], cards),
                           Main=ids([i["id"] for i in c["items"] if i["core"]]),
                           Other=ids([i["id"] for i in c["items"] if not i["core"]]),
                           Summary=text(c["summary"] or ""), Tips=text(c.get("tips") or ""),
                           Anvils=text(c["anvils"] or "")))
    return dict(Id=number(source["id"]), Groups=groups, Popular=list(map(single, build["items"])),
                Links=links, Styles=styles)


def compact(obj):
    return json.dumps(obj, ensure_ascii=False, separators=(",", ":"), allow_nan=False)


def build(output=OUTPUT):
    meta = json.loads((CACHE / "snapshot.json").read_bytes())
    check(re.fullmatch("[0-9a-f]{64}", meta["version"]), "invalid version")
    root = CACHE / meta["version"]

    def read(name):
        return json.loads((root / (str(name) + ".json")).read_bytes())

    riot = read("item-riot")
    sheets, gear, cards = {}, {}, {}
    for e in read("items"):
        key, name = number(e["id"]), text(e["name"])
        check(key not in gear, "duplicate gear")
        record = dict(Id=key, Name=name, Sprite=-1, X=0, Y=0, Description="")
        item = riot["data"].get(str(key))
        if item and item["name"] == name:
            clean = re.sub("<br */?>", "\n", item["description"], flags=re.I)
            clean = re.sub("<[^>]+>", "", clean)
            record["Description"] = text(re.sub(r"\n{3,}", "\n\n", clean))
            image = item["image"]
            sprite = image["sprite"]
            check(re.fullmatch(r"item\d{1,2}\.png", sprite), "invalid image file")
            if (root / sprite).is_file():
                if sprite not in sheets:
                    sheets[sprite] = (root / sprite).read_bytes()
                raw = sheets[sprite]
                check(raw.startswith(b"\x89PNG\r\n\x1a\n"), sprite)
                width, height = struct.unpack(">II", raw[16:24])
                x, y = image["x"], image["y"]
                check(image["w"] == image["h"] == 48 and 0 <= x <= width - 48
                      and 0 <= y <= height - 48, "sprite bounds")
                record.update(Sprite=int(sprite[4:-4]), X=x, Y=y)
        gear[key] = record

    for a in read("augments"):
        key = number(a["id"])
        check(key not in cards, "duplicate augment")
        cards[key] = dict(Id=key, Description=text(a["description"]))
    catalog = dict(Patch=text(meta["patch"]), Date=text(meta["date"]), Riot=text(riot["version"]),
                   Equipment=list(gear.values()), Effects=list(cards.values()))
    lines, totals, seen = [compact(catalog)], Counter(), set()
    for h in read("heroes"):
        hero = number(h["id"])
        data = read(hero)
        check(data["id"] == hero and hero not in seen, "inconsistent hero")
        seen.add(hero)
        p = page(data, gear, cards)
        lines.append(str(hero) + "\t" + compact(p))
        totals.update({k: len(p[k]) for k in ("Groups", "Popular", "Links", "Styles")})
        for group in p["Groups"]:
            totals["Routes"] += len(group["Routes"])
            for c in group["Routes"]:
                totals.update({k: len(c[k]) for k in ("Starts", "Boots", "Later")})
    check(seen and gear and cards, "empty bundle")
    output.mkdir(exist_ok=True)
    for name, raw in sheets.items():
        (output / name).write_bytes(raw)
    (output / "arsenal.dat").write_bytes(("\n".join(lines) + "\n").encode("utf-8"))
    print("Arsenal", meta["patch"], meta["date"], len(seen), "heroes", len(cards), "effects",
          len(gear), "items", sum(v["Sprite"] >= 0 for v in gear.values()), "icons", dict(totals))


if __name__ == "__main__":
    build()
