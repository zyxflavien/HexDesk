"""Manually check or download a local HexDesk snapshot. Python standard library only."""
import argparse
from datetime import date
import http.client
import json
from pathlib import Path
import re
import stat
import struct
import sys
import tempfile
import time
import zlib

CACHE = Path(__file__).resolve().parents[1] / "cache"
INDEX = "/data/current.json"
STATS = "lolveyra.cn"
RIOT = "ddragon.leagueoflegends.com"
BASELINE = {
    "version": "67b51725faed457a43575b9a4e0686375016dca29206b352fcf2be88fc218f03",
    "patch": "16.24",
    "date": "2026-12-25",
}
VERSION = r"/data/versions/([a-f0-9]{64})/"
PATCH = r"[0-9]{1,3}\.[0-9]{1,3}"
ROUTES = {
    STATS: VERSION + r"(?:heroes/(?:index|[1-9][0-9]{0,3})|augments/index|items)\.json",
    RIOT: r"/cdn/" + PATCH + r"\.1/(?:data/zh_CN/(?:champion|item)\.json|"
          r"img/sprite/(?:champion|item)[0-9]{1,3}\.png)",
}
MAX_FILE = 4_000_000
MAX_TOTAL = 96 * 1024 * 1024
NOTICE = "This tool only updates the build cache. Rebuild separately. The running app stays unchanged."


class RefreshError(ValueError):
    pass


def require(ok, message="Invalid snapshot structure"):
    if not ok:
        raise RefreshError(message)


class Client:
    """Direct anonymous HTTPS GETs only. No proxy, redirects, cookies or retries."""
    def __init__(self):
        self.connection = None
        self.next_request = 0
        self.deadline = time.monotonic() + 900
        self.requests = 0
        self.remaining = MAX_TOTAL

    def close(self):
        if self.connection is not None:
            self.connection.close()
            self.connection = None

    def get(self, host, path):
        require((host == STATS and path == INDEX) or
                (host in ROUTES and re.fullmatch(ROUTES[host], path)), "Unexpected endpoint")
        self.requests += 1
        require(self.requests <= 384, "Request limit exceeded")
        time.sleep(max(0, self.next_request - time.monotonic()))
        start = time.monotonic()
        require(start < self.deadline, "Download timed out")
        self.next_request = start + 0.25
        if self.connection is None or self.connection.host != host:
            self.close()
            self.connection = http.client.HTTPSConnection(host, timeout=15)
        self.connection.request("GET", path, headers={"Accept-Encoding": "identity"})
        with self.connection.getresponse() as response:
            require(response.status == 200, f"HTTP {response.status} from {host}")
            require(response.getheader("Content-Encoding", "identity").lower() == "identity",
                    "Unexpected content encoding")
            limit = min(self.remaining, 65536 if path == INDEX else MAX_FILE)
            length = response.getheader("Content-Length")
            if length is not None:
                require(re.fullmatch(r"[0-9]{1,9}", length) and 0 < int(length) <= limit
                        and not response.getheader("Transfer-Encoding"), "Invalid response length")
            body = bytearray()
            while True:
                block = response.read1(min(65536, limit + 1 - len(body)))
                require(time.monotonic() <= min(start + 45, self.deadline), "Download timed out")
                if not block:
                    break
                body.extend(block)
                require(len(body) <= limit, "Response too large")
            require(body and (length is None or len(body) == int(length)), "Incomplete response")
            self.remaining -= len(body)
            return body


def unique_object(pairs):
    result = dict(pairs)
    require(len(result) == len(pairs), "Duplicate JSON key")
    return result


def decode(raw):
    def invalid_number(_):
        raise RefreshError("Invalid JSON number")
    return json.loads(raw.decode("utf-8"), object_pairs_hook=unique_object, parse_constant=invalid_number)


def current(client):
    meta = decode(client.get(STATS, INDEX))
    match = re.fullmatch(VERSION, meta["base"])
    patch, day = meta["patch"], meta["dataDate"]
    require(match and re.fullmatch(PATCH, patch) and date.fromisoformat(day).isoformat() == day,
            "Invalid version index")
    return {"version": match[1], "patch": patch, "date": day}


def local(path, directory=False):
    """Reject symlinks, Windows junctions and special files, including dangling links."""
    try:
        info = path.lstat()
    except FileNotFoundError:
        return False
    expected = stat.S_ISDIR if directory else stat.S_ISREG
    require(expected(info.st_mode) and not (
        getattr(info, "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0)
    ), "Unsafe cache entry")
    return True


def positive(n):
    return type(n) is int and 0 < n < 2**31


def rows(values):
    require(isinstance(values, list) and len(values) < 65536)
    return values


def label(value):
    require(isinstance(value, str) and 0 < len(value) < 128 and value.isprintable()
            and not re.search(r"[<>&]", value))


def index(values):
    result = {}
    for entry in rows(values):
        key = entry["id"]
        require(positive(key) and key not in result)
        result[key] = entry
    require(result)
    return result


def metrics(row, denominator=None, context=""):
    require(positive(row["sampleCount"]))
    for key in ("winRate", "pickRate"):
        value = row[key]
        require(type(value) in (float, int) and 0 <= value <= 1 and round(value, 4) == value)
    if denominator is not None:
        count = row["sampleCount"]
        require(count <= denominator and abs(count / denominator - row["pickRate"]) <= 0.0000500001,
                f'{context} pick rate {row["pickRate"]:.4f} disagrees with '
                f'{count}/{denominator} ({count / denominator:.4f}). Cache unchanged.')


def references(ids, catalog):
    require(all(positive(i) and i in catalog for i in rows(ids)))


def validate_hero(page, hero, augments, items):
    require(positive(page["id"]) and page["id"] == hero["id"] and
            all(page["hero"][k] == hero[k] for k in ("name", "title", "sampleCount", "winRate", "pickRate")))
    overall = index(page["all"])
    require(overall.keys() <= augments.keys() and set(page["stages"]) == {"1", "2", "3", "4"})
    for group in [page["all"], *page["stages"].values()]:
        require(index(group).keys() <= overall.keys())
        for rank, row in enumerate(group, 1):
            require(row["rank"] == rank and row["tier"] in ("S", "A", "B", "C", "D"))
            metrics(row)
    pairs = set()
    for row in rows(page["pairs"]):
        references(row["augmentIds"], overall)
        a, b = sorted(row["augmentIds"])
        require(a != b and (a, b) not in pairs)
        pairs.add((a, b))
        metrics(row)
    for row in rows(page["itemLinks"]):
        references([row["augmentId"]], overall)
        references([row["itemId"]], items)
        metrics(row)
    for style in rows(page["combos"]):
        label(style["name"])
        references(style["cores"], overall)
        references(style["synergies"], augments)
        references([item["id"] for item in rows(style["items"])], items)
    builds = page["builds"]
    require(positive(builds["sampleCount"]) and rows(builds["archetypes"]))
    for group in builds["archetypes"]:
        label(group["name"])
        metrics(group, builds["sampleCount"], f'Hero {hero["id"]} build group')
        require(rows(group["cores"]))
        for core in group["cores"]:
            metrics(core, group["sampleCount"], f'Hero {hero["id"]} core build')
            references(core["itemIds"], items)
            order = rows(core["order"])
            references(order, items)
            require(len(order) == 3 and sorted(order) == sorted(core["itemIds"]))
            for starter in rows(core["starters"]):
                metrics(starter)
                references(starter["itemIds"], items)
            for row in rows(core["boots"]) + rows(core["later"]):
                references([row["itemId"]], items)
                metrics(row)
    for row in rows(builds["items"]):
        references([row["itemId"]], items)
        metrics(row)


def validate_items(riot, items):
    require(rows(riot["groups"]))
    for group in riot["groups"]:
        require(isinstance(group["id"], str) and re.fullmatch(r"-?[0-9]+", str(group["MaxGroupOwnable"])))
    data = riot["data"]
    for key, item in items.items():
        record = data[str(key)]
        require(record["name"] == item["name"] and record["maps"]["12"] is True
                and isinstance(record["description"], str))
        require(all(isinstance(tag, str) for tag in rows(record["tags"])))
        gold = record["gold"]
        require(positive(gold["total"]) and type(gold["base"]) is int and gold["base"] >= 0
                and type(gold["purchasable"]) is bool)
        parts = rows(record.get("from", []))
        require(len(parts) <= 32 and all(re.fullmatch(r"[1-9][0-9]{0,9}", part)
                                         and int(part) in items for part in parts))
        costs = [data[part]["gold"]["total"] for part in parts]
        require(all(positive(cost) and cost < gold["total"] for cost in costs)
                and gold["base"] + sum(costs) == gold["total"])


def validate_sprite(raw, kind, height):
    """Check PNG chunk boundaries, checksums and bounded 8-bit RGB(A) scanlines."""
    require(raw[:8] == b"\x89PNG\r\n\x1a\n" and raw[8:16] == b"\x00\x00\x00\rIHDR")
    width, h, depth, color, compression, filtering, interlace = struct.unpack(">IIBBBBB", raw[16:29])
    require(width == 480 and height <= h <= 480 and (kind != "champion" or h == 144)
            and depth == 8 and color in (2, 6) and compression == filtering == interlace == 0)
    offset = 8
    compressed = bytearray()
    while offset < len(raw):
        length, tag = struct.unpack(">I4s", raw[offset:offset + 8])
        end = offset + 8 + length
        require(end + 4 <= len(raw) and zlib.crc32(raw[offset + 4:end]) ==
                int.from_bytes(raw[end:end + 4], "big"))
        if tag == b"IDAT":
            compressed.extend(raw[offset + 8:end])
        elif tag == b"IEND":
            require(length == 0 and end + 4 == len(raw))
            break
        else:
            require(tag != b"IHDR" or offset == 8)
        offset = end + 4
    else:
        raise RefreshError("Incomplete PNG")
    stride = 1 + width * (3 if color == 2 else 4)
    decoder = zlib.decompressobj()
    pixels = decoder.decompress(compressed, stride * h + 1)
    require(decoder.eof and not decoder.unused_data and len(pixels) == stride * h
            and all(f <= 4 for f in pixels[::stride]), "Invalid PNG scanlines")


def snapshot(client, folder, meta, existing):
    """Fetch into a new directory or validate an immutable cached version in place."""
    total = 0

    def load(host, path, name):
        nonlocal total
        target = folder / name
        if existing:
            require(local(target), "Incomplete existing version")
            with target.open("rb") as source:
                raw = source.read(MAX_FILE + 1)
        else:
            raw = client.get(host, path)
            with target.open("xb") as output:
                output.write(raw)
        total += len(raw)
        require(0 < len(raw) <= MAX_FILE and total <= MAX_TOTAL, "Cache size limit exceeded")
        return raw if name.endswith(".png") else decode(raw)

    base = "/data/versions/" + meta["version"] + "/"
    heroes = index(load(STATS, base + "heroes/index.json", "heroes.json"))
    require(100 < len(heroes) < 300 and max(heroes) < 5000)
    augments = index(load(STATS, base + "augments/index.json", "augments.json"))
    items = index(load(STATS, base + "items.json", "items.json"))
    require(max(augments) < 65536)
    for aug in augments.values():
        label(aug["name"])
        require(aug["rarity"] in ("kSilver", "kGold", "kPrismatic")
                and isinstance(aug["description"], str) and aug["description"].strip())
    for item in items.values():
        label(item["name"])
    for key, hero in heroes.items():
        metrics(hero)
        label(hero["name"])
        label(hero["title"])
        page = load(STATS, base + f"heroes/{key}.json", f"{key}.json")
        validate_hero(page, hero, augments, items)

    version = meta["patch"] + ".1"
    cdn = "/cdn/" + version + "/"
    for kind in ("champion", "item"):
        riot = load(RIOT, cdn + f"data/zh_CN/{kind}.json", f"{kind}-riot.json")
        data = riot["data"]
        require(riot["version"] == version and riot["type"] == kind and isinstance(data, dict))
        if kind == "champion":
            require(len(data) == len(heroes) and {v["key"] for v in data.values()} == set(map(str, heroes)))
            for record in data.values():
                label(record["id"])
        else:
            validate_items(riot, items)
        sprites = {}
        seen = set()
        for record in data.values():
            image = record["image"]
            name = image["sprite"]
            require(re.fullmatch(kind + r"[0-9]{1,3}\.png", name), "Invalid sprite name")
            x, y = image["x"], image["y"]
            require(type(x) is int and type(y) is int and 0 <= x <= 432 and 0 <= y <= 432
                    and x % 48 == y % 48 == 0 and image["w"] == image["h"] == 48)
            require((name, x, y) not in seen)
            seen.add((name, x, y))
            sprites[name] = max(sprites.get(name, 0), y + 48)
        require(0 < len(sprites) <= 32)
        for name, height in sorted(sprites.items()):
            validate_sprite(load(RIOT, cdn + "img/sprite/" + name, name), kind, height)


def install(client, meta):
    if not local(CACHE, directory=True):
        CACHE.mkdir()
    target = CACHE / meta["version"]
    pointer = CACHE / "snapshot.json"
    local(pointer)
    existing = local(target, directory=True)
    with tempfile.TemporaryDirectory(prefix=".refresh-", dir=CACHE) as temp:
        folder = target if existing else Path(temp) / meta["version"]
        if not existing:
            folder.mkdir()
        snapshot(client, folder, meta, existing)
        staged = Path(temp) / "snapshot.json"
        staged.write_text(json.dumps(meta) + "\n", encoding="utf-8")
        if not existing:
            require(not local(target, directory=True), "Concurrent cache update")
            folder.rename(target)
        staged.replace(pointer)


def main():
    parser = argparse.ArgumentParser(description=__doc__, epilog=NOTICE, allow_abbrev=False)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true", help="Read only the public current.json index")
    mode.add_argument("--download", action="store_true", help="Download and validate the current snapshot")
    mode.add_argument("--baseline", action="store_true",
                      help="Download and validate the pinned 16.24 snapshot (2026-12-25) without checking current.json")
    args = parser.parse_args()
    if not (args.check or args.download or args.baseline):
        parser.print_help()
        return 0
    client = Client()
    try:
        meta = BASELINE if args.baseline else current(client)
        print("Patch", meta["patch"], "Date", meta["date"], "Version", meta["version"], flush=True)
        if args.download or args.baseline:
            install(client, meta)
            print("Build snapshot ready.")
        print(NOTICE)
        return 0
    except RefreshError as error:
        print("Refresh failed.", error, file=sys.stderr)
    except (OSError, http.client.HTTPException):
        print("Refresh failed. Check HTTPS connectivity and cache access.", file=sys.stderr)
    except (ValueError, KeyError, TypeError, AttributeError, RecursionError, struct.error, zlib.error):
        print("Refresh failed. Invalid snapshot data.", file=sys.stderr)
    finally:
        client.close()
    return 1


if __name__ == "__main__":
    sys.exit(main())
