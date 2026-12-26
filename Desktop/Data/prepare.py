"""Build the offline desktop book from the local HexDesk snapshot. Python stdlib only."""
from collections import Counter
from datetime import date
from hashlib import sha256
from io import BytesIO
import json
from pathlib import Path
import re
import struct
import tempfile
import unicodedata

ROOT = Path(__file__).resolve().parent
CACHE = ROOT.parents[1] / "cache"
ASSETS = ROOT / "assets"
MAGIC = b"HEXBOOK3"
RARITY = {"kSilver": 1, "kGold": 2, "kPrismatic": 3}

# Local search vocabulary only. Do not use aliases to infer a statistical match.
ALIASES = {
    2: "奥拉夫 狂战", 4: "卡牌", 6: "螃蟹", 7: "妖姬", 8: "吸血鬼", 9: "稻草人",
    10: "天使", 11: "剑圣", 12: "牛头", 13: "流浪", 14: "塞恩 老司机", 15: "轮子妈",
    16: "奶妈", 17: "提莫 tm", 18: "小炮", 19: "狼人", 20: "雪人", 21: "女枪 mf",
    22: "寒冰", 23: "蛮王", 24: "武器", 26: "时光", 27: "炼金", 28: "寡妇",
    29: "老鼠", 30: "死歌", 31: "大虫子", 32: "木木", 33: "龙龟", 34: "冰鸟",
    35: "小丑", 36: "蒙多", 37: "琴女", 38: "卡萨", 39: "刀妹", 40: "风女",
    41: "船长", 42: "飞机", 44: "宝石", 45: "小法", 48: "巨魔", 50: "乌鸦",
    51: "女警", 53: "机器人", 54: "石头人", 55: "卡特", 56: "梦魇", 57: "大树",
    58: "鳄鱼", 59: "皇子", 60: "蜘蛛", 61: "发条", 62: "猴子", 63: "火男",
    64: "盲僧 瞎子", 67: "vn", 69: "蛇女", 72: "蝎子", 74: "大头", 75: "狗头",
    76: "豹女", 79: "酒桶", 81: "ez 小黄毛", 82: "铁男", 83: "掘墓", 86: "德玛",
    89: "日女 女坦", 90: "蚂蚱", 91: "男刀", 92: "瑞文", 96: "大嘴", 98: "腰子",
    99: "光辉", 102: "龙女", 103: "狐狸", 104: "男枪", 105: "小鱼人", 106: "狗熊",
    107: "狮子狗", 110: "维鲁斯", 111: "泰坦", 112: "三只手", 113: "猪妹", 114: "剑姬",
    115: "炸弹人", 117: "露露", 120: "人马", 121: "螳螂", 122: "诺手", 127: "冰女",
    131: "皎月", 134: "球女", 136: "龙王", 143: "植物", 145: "kaisa", 154: "扎克",
    157: "托儿索 风男", 161: "大眼", 163: "岩雀", 164: "青钢影", 202: "瘸子",
    222: "金克斯 jks", 223: "蛤蟆", 234: "破败王", 235: "塞纳", 236: "卢仙 奥巴马",
    254: "拳女", 266: "剑魔", 268: "沙皇", 350: "猫咪",
    360: "沙弥拉", 420: "触手妈", 421: "挖掘机", 429: "滑板鞋",
    516: "羊", 523: "月男", 777: "永恩", 887: "剪刀妹", 901: "小火龙",
}


def require(ok, detail):
    if not ok:
        raise ValueError(f"Invalid snapshot: {detail}")


def read(path):
    return json.loads(path.read_bytes())


def positive(value):
    require(type(value) is int and 0 < value <= 2147483647, value)
    return value


def index(rows):
    by_id = {positive(row["id"]): row for row in rows}
    require(by_id and len(by_id) == len(rows), "empty or duplicate ids")
    return by_id


def rate(v):
    require(type(v) in (float, int) and 0 <= v <= 1 and round(v, 4) == v, v)
    return round(v * 10000)


class Writer(BytesIO):
    """Little endian. Each string or collection starts with a UInt16 length."""
    def num(self, n):
        self.write(struct.pack("<H", n))

    def string(self, value):
        require(isinstance(value, str) and 0 < len(value) < 128 and
                value.isprintable() and not re.search(r"[<>&]", value), value)
        data = value.encode("utf-8")
        self.num(len(data))
        self.write(data)

    def metrics(self, row, denominator=None):
        count = positive(row["sampleCount"])
        win, pick = rate(row["winRate"]), rate(row["pickRate"])
        if denominator:
            require(count <= denominator and abs(count / denominator - pick / 10000)
                    <= 0.0000500001, f"build pick rate {count}/{denominator}")
        self.write(struct.pack("<iHH", count, win, pick))

    def ids(self, values, catalog):
        self.num(len(values))
        for value in values:
            require(positive(value) in catalog, f"missing id {value}")
            self.num(value)


def card_features(augs):
    """Derive uncommon two-character cues and icon groups from local data only."""
    ignore = set("""
        你的 你会 你在 你有 为你 使你 你对 你所 当你 你将 一个 一名 一次 每次 获得 提供
        造成 伤害 魔法 物理 增加 提升 持续 时间 生命 命值 护甲 攻击 速度 技能 急速 额外 敌人 敌方 英雄
        目标 友方 队友 敌军 己方 减少 法术 冷却 期间 当前 数值 对局 任务 奖励 进度 层数 层时
        最高 如果 触发 效果 这个 该效 所有 每秒 可以 并且 并对 同时 以及 其中 这些 变为 成为
    """.split())
    cues, groups, counts = {}, {}, Counter()
    for key in sorted(augs):
        card = augs[key]
        icon = card.get("icon") or key
        groups.setdefault(icon, key)
        title = unicodedata.normalize("NFKC", card["name"])
        text = unicodedata.normalize("NFKC", card["description"] or "").replace(title, " ")
        text = re.sub("当前对局数值|当前任务进度|所选技能|随等级变化", " ", text)
        cues[key] = {run[i:i+2] for run in re.findall(r"[\u3400-\u9fff]+", text)
                     for i in range(len(run)-1)} - ignore
        counts.update(cues[key])
    for key, card in augs.items():
        pairs = "".join(sorted(t for t in cues[key] if counts[t] <= 8)).encode("utf-8")
        require(len(pairs) <= 8192, "card terms")
        yield key, (groups[card.get("icon") or key], pairs)


def build(cache=CACHE):
    meta = read(cache / "snapshot.json")
    require(re.fullmatch(r"[a-f0-9]{64}", meta["version"]), "version")
    require(re.fullmatch(r"\d+\.\d+(?:\.\d+)?", meta["patch"]), "patch")
    require(date.fromisoformat(meta["date"]).isoformat() == meta["date"], "date")
    src = cache / meta["version"]
    heroes = index(read(src / "heroes.json"))
    augs = index(read(src / "augments.json"))
    items = index(read(src / "items.json"))
    riot = {int(v["key"]): v for v in read(src / "champion-riot.json")["data"].values()}
    require(set(heroes) == set(riot), "hero and portrait lists differ")

    book = Writer()
    counts = Counter(heroes=len(heroes), augments=len(augs))
    book.string(meta["patch"])
    book.string(meta["date"])
    sprites = sorted({v["image"]["sprite"] for v in riot.values()})
    book.num(len(sprites))
    for name in sprites:
        require(re.fullmatch(r"champion[0-9]+\.png", name), "sprite path")
        png = (src / name).read_bytes()
        require(png[:8] == b"\x89PNG\r\n\x1a\n" and len(png) <= 4000000 and
                struct.unpack(">II", png[16:24]) == (480, 144), name)
        book.write(struct.pack("<i", len(png)))
        book.write(png)

    book.num(len(augs))
    features = dict(card_features(augs))
    for aid, aug in augs.items():
        book.num(aid)
        book.string(aug["name"])
        book.num(RARITY[aug["rarity"]])
        group, pairs = features[aid]
        book.num(group)
        book.num(len(pairs))
        book.write(pairs)

    book.num(len(heroes))
    seen = set()
    for hid, hero in heroes.items():
        detail = read(src / f"{hid}.json")
        require(detail["id"] == hid and all(detail["hero"][k] == hero[k]
                for k in ("name", "title", "sampleCount", "winRate", "pickRate")), hid)
        book.num(hid)
        book.string(hero["name"])
        book.string(hero["title"])
        book.string((riot[hid]["id"] + " " + ALIASES.get(hid, "")).strip())
        book.metrics(hero)
        pic = riot[hid]["image"]
        x, y = pic["x"], pic["y"]
        rect = (sprites.index(pic["sprite"]), x, y)
        require(pic["w"] == pic["h"] == 48 and 0 <= x <= 432 and 0 <= y <= 96 and
                x % 48 == y % 48 == 0 and rect not in seen, f"portrait {hid}")
        seen.add(rect)
        book.write(struct.pack("<HHH", *rect))

        stages = detail["stages"]
        require(set(stages) == {"1", "2", "3", "4"}, f"stages {hid}")
        overall = index(detail["all"])
        require(overall.keys() <= augs.keys(), f"augment {hid}")
        for n, rows in enumerate([detail["all"]] + [stages[str(i)] for i in range(1, 5)]):
            require(index(rows).keys() <= overall.keys(), f"stage {hid}/{n}")
            counts[f"round{n}"] += len(rows)
            book.num(len(rows))
            for rank, row in enumerate(rows, 1):
                require(row["rank"] == rank and row["tier"] in ("S", "A", "B", "C", "D"),
                        f"rank/tier {hid}/{n}")
                book.num(row["id"])
                book.write(row["tier"].encode("ascii"))
                book.metrics(row)

        pairs = set()
        book.num(len(detail["pairs"]))
        for row in detail["pairs"]:
            a, b = map(positive, row["augmentIds"])
            pair = tuple(sorted((a, b)))
            require(a != b and a in overall and b in overall and pair not in pairs, pair)
            pairs.add(pair)
            book.write(struct.pack("<HH", a, b))
            book.metrics(row)
        counts["pairs"] += len(pairs)

        links = detail["itemLinks"]
        book.num(len(links))
        for row in links:
            aid = positive(row["augmentId"])
            require(aid in overall, f"item link {aid}")
            book.num(aid)
            book.string(items[positive(row["itemId"])]["name"])
            book.metrics(row)
        counts["links"] += len(links)

        builds = detail["builds"]
        groups = builds["archetypes"]
        triples = []
        require(groups, f"missing builds {hid}")
        book.num(len(groups))
        for group in groups:
            book.string(group["name"])
            book.metrics(group, positive(builds["sampleCount"]))
            require(group["cores"], f"cores {hid}")
            book.num(len(group["cores"]))
            for row in group["cores"]:
                order = row.get("order") or row["itemIds"]
                require(len(order) == 3 and sorted(order) == sorted(row["itemIds"]),
                        f"build order {hid}")
                book.string(" → ".join(items[positive(i)]["name"] for i in order))
                book.metrics(row, group["sampleCount"])
                triples.append(Counter(order))
                counts["builds"] += 1
        counts["groups"] += len(groups)

        # These suggestions have no associated win rate or sample size.
        styles = detail["combos"]
        book.num(len(styles))
        for row in styles:
            book.string(row["name"])
            book.ids(row["cores"], overall)
            book.ids(row["synergies"], augs)
            book.num(len(row["items"]))
            for item in row["items"]:
                book.string(items[positive(item["id"])]["name"])
            # Compare actual item IDs, including multiplicity. This is a match
            # against a list of suggestions, never a conditional win rate.
            inventory = Counter(item["id"] for item in row["items"])
            matches = [i for i, triple in enumerate(triples) if not triple - inventory]
            book.num(len(matches))
            for i in matches:
                book.num(i)
        counts["styles"] += len(styles)
        counts["heroes_with_styles"] += bool(styles)

    data = book.getvalue()
    return MAGIC + sha256(data).digest() + data, counts


def main(output=ASSETS):
    data, counts = build()
    output.mkdir(exist_ok=True)
    target = output / "book.bin"
    if not target.exists() or target.read_bytes() != data:
        with tempfile.NamedTemporaryFile(dir=output, delete=False) as temp:
            temp.write(data)
        try:
            Path(temp.name).replace(target)
        finally:
            Path(temp.name).unlink(missing_ok=True)
    print("assets/book.bin", len(data), "bytes", sha256(data).hexdigest())
    print(dict(counts))


if __name__ == "__main__":
    main()
