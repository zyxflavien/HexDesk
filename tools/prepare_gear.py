"""Generate the desktop equipment catalog from local ARAMKit and Riot data."""
import hashlib
import json
from pathlib import Path
import re
import stat
import tempfile

ROOT = Path(__file__).resolve().parents[1]
CACHE = ROOT / "cache"
TARGET = ROOT / "Desktop" / "Data" / "GearCatalog.cs"

# Source groups give caps but do not assign their members. The mappings below are
# planning rules, checked against the local recipes and named effects.
# A quest can override a normal shop restriction. This API has no held-card input.
GROUPS = (
    ("Boots", "鞋类", (1001, 1111, 3006, 3008, 3009, 3020, 3047, 3111, 3158)),
    ("GuardianItems", "守护者出门装", (2051, 3112, 3177, 3184)),
    ("LastWhisper", "百分比护甲穿透或削减", (3035, 3033, 3036, 6694, 3071, 3302)),
    ("VoidPen", "百分比法术穿透或削减", (4630, 3135, 3137, 8010, 3302)),
    ("SpellbladeItems", "咒刃", (3057, 2510, 3078, 3100, 3508, 6662)),
    ("LifelineItems", "救主灵刃，含大天使的升级形态", (2525, 3003, 3040, 3053, 3155, 3156, 6673)),
    ("SpellshieldItems", "法术护盾", (3102, 3814, 4632)),
    ("CleaveItems", "顺劈，特殊任务 2141 另判", (3077, 3074, 3748, 6631, 6698, 226668)),
    ("ImmolateItems", "献祭，特殊任务 1361 另判", (6660, 3068, 6664, 223069)),
    ("APMultiplier", "魔法乐章", (3089, 228002)),
    ("StasisAndRevive", "凝滞", (2420, 3157, 228002)),
    ("Potion", "生命药水和复用型药水", (2003, 2031)),
)
# Each evolved form shares a slot with its own base.
EVOLUTION = {2530: 2526, 3040: 3003, 3042: 3004, 3121: 3119}
REWARDS = {223069: 1361, 226668: 2141, 228002: 1156, 994403: 1154}
CONSUMABLES = {
    2003: "生命回复", 2031: "生命回复·回店补充", 2138: "生命值·韧性·移速",
    2139: "法术强度·法力回复", 2140: "攻击力·物理吸血", 2141: "帽子", 6032: "随机属性",
}
EFFECTS = ("咒刃", "救主灵刃", "顺劈", "献祭", "法力流", "废除", "魔法乐章", "时间停止")
SPECIAL_TAGS = {
    3032: "成长暴击", 3071: "削减护甲", 3302: "护甲穿透·法术穿透",
    8010: "削减魔抗", 8020: "魔法增伤", 6695: "削减护盾",
}


def effects(record):
    return {match.rstrip("：:") for match in
            re.findall(r"<(?:passive|active)>([^<]+)</", record["description"])}


def verify_groups(data, caps):
    members = {key: set(ids) for key, _, ids in GROUPS}
    for key, ids in members.items():
        check(caps.get(key) == 1 and ids <= data.keys(), f"Review group {key}")
    check({i for i, t in data.items() if "Boots" in t["tags"]} == members["Boots"], "Shoes changed")
    for key, effect, extra in (
        ("SpellbladeItems", "咒刃", set()),
        ("SpellshieldItems", "废除", set()),
        ("CleaveItems", "顺劈", {226668}),
        ("LifelineItems", "救主灵刃", {3003}),
        ("ImmolateItems", "献祭", set()),
        ("APMultiplier", "魔法乐章", set()),
        ("StasisAndRevive", "时间停止", set()),
    ):
        found = {i for i, t in data.items() if effect in effects(t)}
        check(found | extra == members[key], f"Review effects for {key}")
    for key, component, extra in (("LastWhisper", 3035, {3071, 3302}), ("VoidPen", 4630, {8010, 3302})):
        branch = {i for i, t in data.items() if str(component) in t.get("from", [])}
        check(branch | {component} | extra == members[key], f"Review recipes for {key}")


class CatalogError(ValueError):
    """A build error safe to display without echoing input text or machine paths."""


def check(condition, message):
    if not condition:
        raise CatalogError(message)


def quoted(s):
    check(isinstance(s, str) and len(s) in range(1, 120) and s.isprintable()
          and not any(c in s for c in "<>&"), "Invalid catalog text")
    return json.dumps(s, ensure_ascii=False)


def local_entry(path, directory=False):
    """Only descend through ordinary project directories and files."""
    info = path.lstat()
    valid_type = stat.S_ISDIR if directory else stat.S_ISREG
    check(valid_type(info.st_mode) and not (
        getattr(info, "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0)
    ), "Expected a local directory" if directory else "Expected a regular file")
    return info


def read_json(path):
    try:
        local_entry(path)
        limit = 16 * 1024 * 1024
        with path.open("rb") as file:
            content = file.read(limit + 1)
        check(len(content) <= limit, f"Input too large: {path.name}")
        return json.loads(content)
    except FileNotFoundError:
        raise CatalogError(f"Missing local input: {path.name}") from None
    except (UnicodeError, json.JSONDecodeError):
        raise CatalogError(f"Invalid JSON in {path.name}") from None


def indexed(rows):
    check(isinstance(rows, list) and 0 < len(rows) <= 10000, "Invalid catalog size")
    result = {}
    for row in rows:
        key = row["id"]
        check(type(key) is int and 0 < key < 2**31 and key not in result, "Invalid or duplicate ID")
        result[key] = row
    return result


def catalog():
    try:
        local_entry(CACHE, directory=True)
        updater = CACHE / "updater"
        local_entry(updater, directory=True)
        source = updater / "catalog"
        local_entry(source, directory=True)
        manifest = read_json(updater / "catalog.json")
        for name in ("items.json", "item-riot.json", "augments.json"):
            path = source / name
            check(local_entry(path).st_size <= 16_000_000 and
                  hashlib.sha256(path.read_bytes()).hexdigest() == manifest[name],
                  f"Catalog checksum mismatch: {name}")
    except FileNotFoundError:
        raise CatalogError("Run python -I -B tools/refresh.py --baseline first") from None
    items = indexed(read_json(source / "items.json"))
    riot = read_json(source / "item-riot.json")
    augs = indexed(read_json(source / "augments.json"))
    check(riot["version"] == "16.24.1" and riot["type"] == "item", "Unexpected Riot item catalog")
    data = {}
    for i, item in items.items():
        record = riot["data"][str(i)]
        check(record["name"] == item["name"] and record["maps"]["12"] is True, f"Check item {i}")
        check(isinstance(record["tags"], list) and isinstance(record["description"], str),
              f"Missing item metadata for {i}")
        gold = record["gold"]
        check(all(type(gold[k]) is int and 0 <= gold[k] < 2**31 for k in ("base", "total"))
              and gold["total"] > 0 and type(gold["purchasable"]) is bool, f"Invalid price for {i}")
        recipe = record.get("from", [])
        check(isinstance(recipe, list) and len(recipe) <= 32 and all(
            isinstance(j, str) and re.fullmatch(r"[1-9][0-9]{0,9}", j)
            and int(j) in items and int(j) != i for j in recipe
        ), f"Invalid recipe for {i}")
        data[i] = record
    caps = {g["id"]: int(g["MaxGroupOwnable"]) for g in riot["groups"]}
    verify_groups(data, caps)
    check({i for i, t in data.items() if "Consumable" in t["tags"]} == CONSUMABLES.keys(),
          "Review consumable rules for this snapshot")
    check({i: t["specialRecipe"] for i, t in data.items() if "specialRecipe" in t} == EVOLUTION,
          "Evolution links changed")
    for key, aug in REWARDS.items():
        check("奖励：获得" + data[key]["name"] in augs[aug]["description"], f"Reward {key} not confirmed")
    for i, t in data.items():
        gold = t["gold"]
        costs = [data[int(j)]["gold"]["total"] for j in t.get("from", [])]
        check(all(cost < gold["total"] for cost in costs)
              and gold["total"] == gold["base"] + sum(costs), f"Price/recipe mismatch for {i}")
    return data


def classify(data):
    ingredients = {int(j) for t in data.values() for j in t.get("from", [])}
    kinds = {}
    for i, t in data.items():
        if "Boots" in t["tags"]:
            kinds[i] = "Boot"
        elif i in EVOLUTION:
            kinds[i] = "Evolved"
        elif i in REWARDS:
            kinds[i] = "Reward"
        elif i in CONSUMABLES:
            kinds[i] = "Consumable"
        elif i in GROUPS[1][2]:
            kinds[i] = "Starter"
        elif i in ingredients:
            kinds[i] = "Part"
        elif (t.get("from") and t["gold"]["purchasable"] and t.get("inStore", True)
              and all(EVOLUTION.get(int(next_id)) == i for next_id in t.get("into", []))
              and not t.get("consumed") and not t.get("requiredChampion")):
            kinds[i] = "Finished"
        else:
            raise CatalogError(f"Unclassified item {i}")
    for end, base in EVOLUTION.items():
        check(kinds[base] == "Finished" and not data[end]["gold"]["purchasable"]
              and data[end]["gold"]["total"] == data[base]["gold"]["total"], "Unexpected upgrade")
    return kinds


def summary(i, data, kind):
    if kind == "Consumable":
        return "消耗品·" + CONSUMABLES[i]
    desc = data[i]["description"]
    block = re.search(r"<stats>(.*?)</stats>", desc, re.S)
    check(block, f"Missing attribute block for item {i}")
    stats = block[1]
    labels = []
    if i == 1111:
        labels.append("强化符文专属鞋")
    elif kind == "Boot":
        labels.append("鞋类")
    elif kind == "Starter":
        labels.append("出门装")
    elif kind == "Reward":
        labels.append("任务奖励")
    elif kind == "Evolved":
        labels.append(data[EVOLUTION[i]]["name"] + "自动升级")
    for stat in stats.split("<br>"):
        raw = re.sub("<[^>]+>", "", stat).strip()
        match = re.fullmatch(r"(\d+)%?([\u3400-\u9fff]+)", raw)
        check(match, f"Unrecognized stat for {i}")
        if int(match[1]):
            labels.append(match[2])
    if i in SPECIAL_TAGS:
        labels.extend(SPECIAL_TAGS[i].split("·"))
    if "重伤" in desc:
        labels.append("重伤")
    if "攻击特效" in desc:
        labels.append("攻击特效")
    names = effects(data[i])
    for effect in EFFECTS:
        if effect in names:
            labels.append("法术护盾" if effect == "废除" else effect)
    return "·".join(dict.fromkeys(labels))


SOURCE = """// Generated by tools/prepare_gear.py from the local cache.
// Prices are reference totals. This module does not query a live shop.
using System;
using System.Collections.Generic;

namespace HexDesk
{
    internal static class GearCatalog
    {
        private enum Kind { Part, Boot, Starter, Consumable, Finished, Evolved, Reward }

        private sealed class Item
        {
            internal readonly string Name, Tags;
            internal readonly int Cost;
            internal readonly Kind Type;
            internal readonly int[] Parts;
            internal int Groups;

            internal Item(string name, int cost, Kind type, string tags, params int[] parts)
            {
                Name = name;
                Cost = cost;
                Type = type;
                Tags = tags;
                Parts = parts;
            }
        }

        private static readonly Dictionary<int, Item> Items = new Dictionary<int, Item>
        {
@ROWS@
        };

        // Default planning constraints for two separate slots. Does not
        // decide whether a quest permits buying an otherwise excluded item.
        static GearCatalog()
        {
@GROUPS@
        }

        private static void Group(int bit, params int[] ids)
        {
            foreach (int id in ids) Items[id].Groups |= 1 << bit;
        }

        private static Item Get(int id)
        {
            Item item;
            return Items.TryGetValue(id, out item) ? item : null;
        }

        internal static string Name(int id) { return Get(id)?.Name ?? ""; }
        internal static string Tags(int id) { return Get(id)?.Tags ?? ""; }
        internal static int Cost(int id) { return Get(id)?.Cost ?? 0; }
        internal static bool Boots(int id) { return Get(id)?.Type == Kind.Boot; }

        // Eligible first purchases only. A free transformation never creates
        // another purchase and must not displace a previously confirmed item.
        internal static bool Legendary(int id) { return Get(id)?.Type == Kind.Finished; }

        internal static int[] Parts(int id)
        {
            var item = Get(id);
            if (item == null || item.Parts.Length == 0) return Array.Empty<int>();
            return (int[])item.Parts.Clone();
        }

        internal static bool Conflict(int a, int b)
        {
            var left = Get(a);
            var right = Get(b);
            if (left == null || right == null) return false;
            if (a == b)
            {
                // Repeated components and potions occur in actual recipes and starts.
                if (left.Type == Kind.Part) return a == 3070 || left.Groups != 0;
                if (left.Type == Kind.Consumable) return a != 2003 && a != 2141 && a != 6032;
                return true;
            }
            return left.Name == right.Name || (left.Groups & right.Groups) != 0;
        }
    }
}
"""


def render():
    data = catalog()
    kinds = classify(data)
    rows = []
    for i, t in sorted(data.items()):
        args = [quoted(t["name"]), str(t["gold"]["total"]), "Kind." + kinds[i],
                quoted(summary(i, data, kinds[i]))]
        args.extend(str(int(s)) for s in t.get("from", []))
        rows.append("            { %d, new Item(%s) }," % (i, ", ".join(args)))
    groups = [(label, members) for _, label, members in GROUPS]
    groups += [("同一件装备的升级前后形态", (base, end)) for end, base in EVOLUTION.items()]
    check(len(groups) <= 31, "Conflict mask overflow")
    calls = [f"            Group({n}, {', '.join(map(str, ids))}); // {note}"
             for n, (note, ids) in enumerate(groups)]
    return SOURCE.replace("@GROUPS@", "\n".join(calls)).replace("@ROWS@", "\n".join(rows))


def main():
    content = render().encode("utf-8")
    for folder in (TARGET.parent.parent, TARGET.parent):
        folder.mkdir(exist_ok=True)
        local_entry(folder, directory=True)
    try:
        current = local_entry(TARGET)
    except FileNotFoundError:
        current = None
    if current and current.st_size == len(content) and TARGET.read_bytes() == content:
        return
    # Keep the last complete catalog intact if writing or replacement fails.
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=TARGET.parent, delete=False) as file:
            temporary = Path(file.name)
            file.write(content)
        temporary.replace(TARGET)
    finally:
        if temporary is not None and temporary.exists():
            temporary.unlink()


if __name__ == "__main__":
    try:
        main()
    except CatalogError as error:
        raise SystemExit(f"Cannot prepare GearCatalog.cs. {error}") from None
    except (OSError, KeyError, TypeError, ValueError, AttributeError, RecursionError, OverflowError):
        raise SystemExit("Cannot prepare GearCatalog.cs. Check the local cache and output directory") from None
    print("Desktop/Data/GearCatalog.cs ready")
