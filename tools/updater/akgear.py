"""ARAMKit champion detail -> HexDesk equipment page. No I/O or cross-tier state."""

_GROUP = {"ap": "AP", "ad": "AD", "tank": "坦克", "bruiser": "战士", "crit": "暴击",
          "on_hit": "特效", "lethality": "穿甲", "utility": "功能", "hybrid": "混合"}


def _count(row):
    n = row["sampleCount"]
    if type(n) is not int or not 0 < n <= 2147483647:
        raise ValueError("ARAMKit invalid equipment sample count")
    return n


def _rate(value):
    if type(value) not in (int, float) or not 0 <= value <= 1:
        raise ValueError("ARAMKit invalid equipment rate")
    return round(value, 4)


def _metrics(row, denominator=None):
    n = _count(row)
    pick = _rate(row["pickRate"])
    if denominator is not None:
        # HEXBOOK2 stores the fraction of the archetype, not of the profile.
        pick = _rate(n / denominator)
    return dict(sampleCount=n, pickRate=pick, winRate=_rate(row["winRate"]))


def _id(obj, catalog):
    key = obj["id"]
    if type(key) is not int or key <= 0 or key not in catalog:
        raise ValueError(f"Unknown ARAMKit item {key!r}")
    return key


# Only suggest mechanics when the named card is listed for this champion
# and the matching item really occurs in a filtered route at this tier.
_HIT = {3153, 3115, 3091, 3124, 3302, 2510, 6672, 3748}
_BURN = {2503, 6653, 3118, 3068, 6664}
_DAMAGE = _BURN | _HIT | {3087, 6655, 3074, 6698, 2502, 4646}
_RULES = {
    "虚幻武器": (_HIT, "技能可施加攻击特效，注意同一目标的触发间隔。"),
    "易损": (_DAMAGE, "装备效果或持续伤害可暴击，具体触发以局内为准。"),
    "炼狱导管": (_BURN, "灼烧对英雄造成伤害时可缩短基础技能冷却。"),
    "大师铸就": (_DAMAGE, "优先考虑能直接造成伤害的装备。"),
    "钢化你心": ({3084}, "任务需要心之钢，留意叠层进度。"),
    "升级：中娅": ({3157}, "中娅沙漏的凝滞得到强化。"),
    "升级：献祭": ({3068, 6664}, "献祭影响目标时可提供金币。"),
    "升级：耀光": ({2510, 3078, 3100, 3508, 6662}, "强化咒刃的伤害和回复。"),
    "沃格勒特的巫师帽": ({3089, 3157}, "任务需同时持有灭世者的死亡之帽和中娅沙漏。"),
}


def _styles(detail, groups, items, augments):
    """Mechanics suggestions only. Never assign a pair or route rate to a style."""
    owned = {a["id"]: augments[a["id"]]["name"] for a in detail["augments"]["all"]
             if a["id"] in augments}
    routes = [(g["name"], r) for g in groups for r in g["cores"] if r["sampleCount"] >= 1000]
    pairs = sorted(detail.get("augmentCombinations", []), key=_count, reverse=True)
    styles = []
    for aid, name in owned.items():
        if name in _RULES:
            targets, reason = _RULES[name]
        elif name.startswith("升级："):
            targets = {i for i, obj in items.items() if obj["name"] == name[3:]}
            reason = "卡片直接强化同名装备。"
        else:
            continue
        choices = [(group, row) for group, row in routes if targets.intersection(row["itemIds"])]
        if not choices:
            continue
        group, row = max(choices, key=lambda x: (len(targets.intersection(x[1]["itemIds"])),
                                                  x[1]["sampleCount"]))
        extra = []
        for pair in pairs:
            ids = pair["augmentIds"]
            if len(ids) == 2 and aid in ids and _count(pair) >= 1000:
                other = ids[1] if ids[0] == aid else ids[0]
                if other in owned and other != aid and other not in extra:
                    extra.append(other)
        style = dict(name=f"推导·{name} / {group}", badge="", cores=[aid], synergies=extra[:2],
                     items=[dict(id=i, core=i in targets) for i in row["order"] or row["itemIds"]],
                     summary=reason + "装备来自本英雄同分段的核心路线，没有卡装联合胜率。",
                     tips="可搭配卡取自独立的双卡记录，未统计整套效果。" if extra else "",
                     anvils="")
        styles.append((bool(extra), row["sampleCount"], style))
    styles.sort(key=lambda t: t[:2], reverse=True)
    return [s for _, _, s in styles[:6]]


def convert(detail, items, augments):
    """Convert one raw all OR high detail. Catalogues are indexed by integer IDs."""
    builds = detail["builds"]["filtered"]
    singles = detail["items"]["filtered"]

    def single(entry):
        return dict(itemId=_id(entry, items), **_metrics(entry))

    def children(rows):
        # ID zero represents no boots, not an item. Keep the original denominator.
        return [dict(itemId=_id(r["item"], items), **_metrics(r))
                for r in rows if r["item"]["id"] != 0]

    groups = []
    for group in builds["archetypes"]:
        cores = []
        for profile in group["profiles"]:
            ids = [_id(i, items) for i in profile["itemSet"]]
            if len(ids) != 3:
                raise ValueError("ARAMKit core must contain three items")
            if not profile["routes"]:
                cores.append(dict(itemIds=ids, order=[], starters=[], boots=[], later=[],
                                  **_metrics(profile, _count(group))))
            for r in profile["routes"]:
                order = [_id(i, items) for i in r["purchaseOrder"]]
                if sorted(order) != sorted(ids):
                    raise ValueError("ARAMKit purchase order differs from item set")
                starters = [dict(itemIds=[_id(i, items) for i in s["items"]], **_metrics(s))
                            for s in r["starters"] if s["items"]]
                cores.append(dict(itemIds=ids, order=order, starters=starters,
                                  boots=children(r["boots"]), later=children(r["laterItems"]),
                                  **_metrics(r, _count(group))))
        if not cores:
            raise ValueError("ARAMKit archetype lacks equipment profiles")
        groups.append(dict(name=_GROUP[group["key"]], cores=cores, **_metrics(group, _count(builds))))
    if not groups:
        raise ValueError("ARAMKit filtered builds missing")
    popular = [single(i) for i in singles["all"]]
    slots = {k: [single(i) for i in rows] for k, rows in singles["slots"].items()}
    # No card x item observations in ARAMKit 16.24 champion-details.
    return dict(builds=dict(sampleCount=_count(builds), pickRate=_rate(builds["pickRate"]),
                            archetypes=groups, items=popular),
                items=dict(sampleCount=_count(singles), pickRate=_rate(singles["pickRate"]),
                           all=popular, slots=slots),
                itemLinks=[], combos=_styles(detail, groups, items, augments))
