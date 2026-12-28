"""Build a new, isolated two-segment ARAMKit database from public statistics."""
import argparse
from datetime import date
import hashlib
import json
from pathlib import Path
import re
import stat
import struct
import sys
import tempfile

ROOT = Path(__file__).resolve().parent
CATALOG = ROOT / "catalog"
sys.path.insert(0, str(ROOT))
from aknet import INDEX, KEY, LIMIT, RESOURCE, Client, Invalid, check, decode
import akbook
import akarsenal

MODES = ("all", "high")
STAGES = ("1", "2", "3", "4")
TIERS = ("S", "A", "B", "C", "D")


def positive(value):
    return type(value) is int and 0 < value < 2**31


def latest(index):
    matches = [v for v in index["versions"] if v["version"] == index["latest"]]
    check(len(matches) == 1, "ARAMKit 版本索引缺失或重复")
    return matches[0]


def current(index):
    version = latest(index)
    patch = version["version"]
    day = version["dataDate"]
    check(re.fullmatch(r"[0-9]{1,3}\.[0-9]{1,3}", patch) and
          re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}", day) and date.fromisoformat(day).isoformat() == day,
          "ARAMKit 补丁或日期无效")
    path = version["dataPath"]
    check(re.fullmatch("data/" + KEY, path) and path.startswith(f"data/{patch}-{day.replace('-', '')}-"),
          "ARAMKit 数据目录与版本不符")
    total, high = version["allMatches"], version["highMatches"]
    check(positive(total) and positive(high) and high <= total, "ARAMKit 双分段对局总数无效")
    return dict(source="ARAMKit", key=path[5:], patch=patch, date=day, allMatches=total, highMatches=high)


def regular(path, directory=False):
    info = path.lstat()
    valid = stat.S_ISDIR if directory else stat.S_ISREG
    check(valid(info.st_mode) and not (getattr(info, "st_file_attributes", 0) &
          getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0)), "目录含链接或特殊文件")
    return info


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def catalogs():
    regular(CATALOG, True)
    manifest = json.loads((ROOT / "catalog.json").read_bytes())
    for name, signature in manifest.items():
        check(re.fullmatch(r"(?:(?:augments|items|champion-riot|item-riot)\.json|(?:champion|item)[0-9]+\.png)", name),
              "静态资料路径无效")
        path = CATALOG / name
        check(regular(path).st_size <= 16_000_000 and digest(path) == signature, f"静态资料已损坏或不匹配 {name}")
    check({"augments.json","items.json","champion-riot.json","item-riot.json"} <= manifest.keys(),
          "静态资料未备齐")
    riot = decode((CATALOG / "champion-riot.json").read_bytes())
    heroes = {int(v["key"]): v for v in riot["data"].values()}
    gear = decode((CATALOG / "item-riot.json").read_bytes())
    check(riot["version"] == gear["version"] and len(heroes) == len(riot["data"]), "英雄目录版本不一致")
    items = akbook.index(json.loads((CATALOG / "items.json").read_bytes()))
    cards = akbook.index(json.loads((CATALOG / "augments.json").read_bytes()))
    for hid, row in heroes.items():
        check(positive(hid) and hid < 5000 and row["image"]["sprite"] in manifest, "英雄静态映射无效")
    for item in items:
        record = gear["data"].get(str(item))
        if record:
            check(record["image"]["sprite"] in manifest, "装备图集缺失")
    for aid, card in cards.items():
        check(aid < 65536 and card["name"] and card["rarity"] in akbook.RARITY
              and isinstance(card["description"],str), "海克斯目录无效")
    return heroes, items, cards


def compatible(client, version, catalog):
    """Keep local ID bindings and refresh descriptions when the public resource revision changes."""
    path = version["resourcePath"]
    check(re.fullmatch(RESOURCE, path) and path.startswith("resources/" + version["version"] + "-"),
          "ARAMKit 静态资源目录与版本不符")
    if path == "resources/16.24-19bc5a6bb36d":
        return
    rarity = {"silver":"kSilver", "gold":"kGold", "prismatic":"kPrismatic"}
    for kind, known in (("augment",catalog[2]), ("item",catalog[1])):
        table = decode(client.get(f"/{path}/zh-CN/resources/{kind}s.json"))
        if kind == "item" and table.get("0",{}).get("acquisition") == "synthetic":
            del table["0"]
        check(set(table) == set(map(str,known)), "海克斯或装备 ID 有变化，请更新应用")
        for key, entry in known.items():
            row = table[str(key)]
            check(row["name"].strip() == entry["name"] and
                  (kind == "item" or rarity.get(row["rarity"]) == entry["rarity"]),
                  "海克斯或装备名称、稀有度变化，请更新应用")
            lines = []
            for block in row["tooltip"]["blocks"]:
                parts = []
                for span in block["spans"]:
                    check(span["type"] in ("text","icon"), "说明格式不兼容")
                    parts.append(span["text"] if span["type"]=="text" else "（"+span["label"]+"）")
                lines.append("".join(parts).strip())
            description = "\n".join(lines).strip()
            check(0 < len(description) <= 4096 and "\0" not in description, "资料说明不完整")
            entry["description"] = description
            if kind == "item":
                entry["useCurrentDescription"] = True


def validate_builds(detail, maximum):
    # Validate upstream proportions before converting the core route denominator.
    # A few public shares are rounded first to six, then four decimal places.
    def share(row, parent, win=True):
        n, pick = row["sampleCount"], row["pickRate"]
        check(positive(n) and n <= parent and type(pick) in (float,int) and 0 <= pick <= 1
              and abs(n/parent-pick) <= .0000505001, "出装样本与选取率不符")
        if win:
            metrics(row,parent)
        return n
    singles = detail["items"]["filtered"]
    n = share(singles,maximum,False)
    for row in singles["all"]:
        share(row,n)
    builds = detail["builds"]["filtered"]
    n = share(builds,maximum,False)
    for group in builds["archetypes"]:
        group_count = share(group,n)
        for profile in group["profiles"]:
            profile_count = share(profile,group_count)
            for route in profile["routes"]:
                route_count = share(route,profile_count)
                for key in ("starters","boots","laterItems"):
                    for row in route[key]:
                        share(row,route_count)
                        if key != "starters":
                            item = row["item"]["id"]
                            check(positive(item) or (key=="boots" and type(item) is int and item==0),
                                  "装备占位符异常")


def metrics(row, maximum):
    count = row["sampleCount"]
    check(positive(count) and count <= maximum, "样本数超出范围")
    for key in ("winRate", "pickRate"):
        n = row[key]
        check(type(n) in (float,int) and 0 <= n <= 1 and round(n,4) == n, "胜率或选取率无效")
    return {k:row[k] for k in ("sampleCount","pickRate","winRate")}


def ranked(group, known, maximum):
    check(type(group) is list and 0 < len(group) <= len(known), "单卡表为空或长度异常")
    result, seen = [], set()
    for rank, row in enumerate(group,1):
        aid = row["id"]
        check(positive(aid) and aid in known, "海克斯 ID 有变化，请更新本地目录")
        check(aid not in seen and positive(row["rank"]) and row["rank"] == rank and row["tier"] in TIERS,
              "单卡排名、评级或唯一性异常")
        seen.add(aid)
        result.append(dict(id=aid, rank=rank, tier=row["tier"], **metrics(row,maximum)))
    return result


def page(detail, hid, total, catalog, convert):
    heroes, items, cards = catalog
    champ = detail["champion"]
    check(positive(champ["id"]) and champ["id"] == hid, "英雄 ID 与文件不符")
    check(positive(champ["rank"]) and champ["tier"] in TIERS, "英雄排名或评级无效")
    stats = metrics(champ["stats"], total)
    count = stats["sampleCount"]
    check(abs(count / total - stats["pickRate"]) <= .0000500001, "英雄场次与分段选取率不符")
    riot = heroes[hid]
    hero = dict(id=hid, name=riot["title"], title=riot["name"],
                rank=champ["rank"], tier=champ["tier"], **stats)
    aug = detail["augments"]
    overall = ranked(aug["all"], cards, count)
    known = {row["id"] for row in overall}
    check(set(aug["stages"]) == set(STAGES), "分轮数据不完整")
    stages = {s: ranked(aug["stages"][s],known,count) for s in STAGES}
    pairs, seen = [], set()
    combinations = detail["augmentCombinations"]
    check(type(combinations) is list and len(combinations)<=4096, "双卡表异常")
    for row in combinations:
        ids = row["augmentIds"]
        check(type(ids) is list and len(ids)==2 and all(positive(a) and a in known for a in ids),
              "未知双卡关联")
        key = tuple(sorted(ids))
        check(ids[0]!=ids[1] and key not in seen, "重复双卡关联")
        seen.add(key)
        pairs.append(dict(augmentIds=ids, **metrics(row,count)))
    validate_builds(detail,count)
    gear = convert(detail,items,cards)
    check(set(gear)=={"builds","items","itemLinks","combos"}, "出装格式不兼容")
    return dict(id=hid, hero=hero, all=overall, stages=stages, pairs=pairs, **gear)


def compile_mode(root, raw, meta, mode, catalog, convert):
    heroes, items, cards = catalog
    total = meta[mode+"Matches"]
    pages = {}
    for hid in sorted(heroes):
        try:
            src = raw / mode / f"{hid}.json"
            check(regular(src).st_size <= LIMIT, "英雄数据过大")
            pages[hid] = page(decode(src.read_bytes()),hid,total,catalog,convert)
        except Invalid as exc:
            raise Invalid(f"{mode}/{hid} {exc}") from None
        except (ValueError, KeyError, TypeError, IndexError, AttributeError, ArithmeticError):
            raise Invalid(f"{mode}/{hid} 数据结构或出装关联不兼容") from None
    roster = sorted((p["hero"] for p in pages.values()),key=lambda row:row["rank"])
    check(sum(h["sampleCount"] for h in roster) == 10*total, f"{mode} 英雄人数或样本总数变化，请更新目录")
    check(all(h["rank"]==i for i,h in enumerate(roster,1)), f"{mode} 英雄排名不完整")
    ranked_heroes = {h["id"]:h for h in roster}
    assets = root / mode / "assets"
    assets.mkdir(parents=True)
    data, counts = akbook.build(meta,CATALOG,ranked_heroes,cards,items,pages)
    check(len(data)<=32*1024*1024, "统计书过大")
    (assets/"book.bin").write_bytes(data)
    totals = akarsenal.build(meta,CATALOG,ranked_heroes,cards,items,pages,root/mode/"arsenal")
    print(mode,dict(counts),dict(totals),flush=True)
    # Keep HEXBOOK2 unchanged for older clients. Bind optional hero ranks
    # to the existing SHA-256 of this segment's book payload.
    return dict(payload=data[8:40].hex(),
                rows=[[h["id"], h["rank"], h["tier"]] for h in roster])


def publish(dest, raw, meta, catalog, convert):
    with tempfile.TemporaryDirectory(dir=dest.parent,prefix=".ak-build-") as tmp:
        stage = Path(tmp)/"data"
        ranks = {mode: compile_mode(stage,raw,meta,mode,catalog,convert) for mode in MODES}
        files = {f.relative_to(stage).as_posix():digest(f) for f in sorted(stage.rglob("*")) if f.is_file()}
        info = dict(meta,files=files,heroRanks=ranks)
        (stage/"meta.json").write_text(json.dumps(info,ensure_ascii=False,indent=2),encoding="utf-8")
        check_destination(dest)
        if dest.exists():
            dest.rmdir()  # Only an explicitly provided empty staging directory.
        stage.rename(dest)


def check_destination(dest):
    check(dest.is_absolute() and ".." not in dest.parts and dest.name and not dest.drive.startswith("\\\\"),
          "目标必须是新的本地绝对路径")
    for parent in dest.parents:
        regular(parent,True)
    try:
        regular(dest,True)
    except FileNotFoundError:
        return
    check(not any(dest.iterdir()), "目标目录非空，请使用全新目录")


def run(dest, previous):
    client = Client()
    index = decode(client.get(INDEX))
    meta = current(index)
    if meta["key"] == previous:
        print("ARAMKit up to date",meta["key"])
        return 10
    check_destination(dest)
    import akgear
    catalog = catalogs()
    compatible(client,latest(index),catalog)
    with tempfile.TemporaryDirectory(dir=dest.parent,prefix=".ak-download-") as tmp:
        raw = Path(tmp)
        for mode in MODES:
            (raw/mode).mkdir()

        def save(mode,hid,request):
            blob = request()
            check(decode(blob)["champion"]["id"] == hid, f"{mode}/{hid} 英雄 ID 异常")
            (raw/mode/f"{hid}.json").write_bytes(blob)

        client.details(meta["key"],sorted(catalog[0]),save)
        publish(dest,raw,meta,catalog,akgear.convert)
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__,allow_abbrev=False)
    parser.add_argument("--dest",type=Path,required=True)
    parser.add_argument("--current",default="")
    args = parser.parse_args()
    try:
        return run(args.dest,args.current)
    except Invalid as exc:
        print(str(exc),file=sys.stderr)
    except (OSError,ImportError):
        print("本地更新组件、目录或访问权限异常",file=sys.stderr)
    except (ValueError,TypeError,KeyError,AttributeError,IndexError,ArithmeticError,struct.error,RecursionError):
        print("ARAMKit 数据与当前版本不兼容，未切换。请更新应用或稍后重试。",file=sys.stderr)
    return 1


if __name__=="__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")
    sys.exit(main())
