"""Prepare the two ARAMKit segments and the optional desktop update engine.

Use --baseline for a reproducible installation. --check only reads the public
version index. --download prepares the latest compatible release. The running
desktop application is never modified. No downloaded code is executed.
"""
import argparse
import hashlib
import http.client
import json
from pathlib import Path
import re
import shutil
import stat
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]
CACHE = ROOT / "cache"
SOURCE = ROOT / "tools" / "updater"
sys.path.insert(0, str(SOURCE))
import akgear
import aknet
import sync
from aknet import Invalid, check, decode

BASELINE = "16.24-20261225-eb63a9af5022"
RESOURCE = "resources/16.24-19bc5a6bb36d"
RIOT = "ddragon.leagueoflegends.com"
RIOT_VERSION = "16.24.1"
MODULES = ("akarsenal.py", "akbook.py", "akgear.py", "aknet.py", "sync.py")
# Canonical JSON hashes pin every file digest in the two manifests.
STATIC_SHA = "9fc0e183df02102daa6e3dc6b30691ae9513df3568905124279520d65b2aeac6"
BASE_SHA = "db1ebed25e8fb27cf173ab062e78c86d8c3933369d2693fbc8d8d76692ad532f"
# Keep complete offline installations from before hero standings readable.
LEGACY_BASE_SHA = "74a9d34f32aae8084471628adb6487dd59ee36b828331d5b5f75735d08ca9fcd"
RIOT_FILES = {
    "champion-riot.json": "data/zh_CN/champion.json",
    "item-riot.json": "data/zh_CN/item.json",
    **{f"{kind}{i}.png": f"img/sprite/{kind}{i}.png"
       for kind, count in (("champion", 6), ("item", 9)) for i in range(count)},
}
STATIC_FILES = set(RIOT_FILES) | {"augments.json", "items.json"}
DATA_FILES = {f"{mode}/{part}" for mode in sync.MODES
              for part in ("assets/book.bin", "arsenal/arsenal.dat",
                           *(f"arsenal/item{i}.png" for i in range(9) if i != 7))}
UPDATE_FILES = set(MODULES) | {"catalog.json"} | {"catalog/" + name for name in STATIC_FILES}


def signature(data):
    return hashlib.sha256(data).hexdigest()


def canonical(obj):
    return signature(json.dumps(obj, sort_keys=True, separators=(",", ":")).encode("ascii"))


def directory(path):
    path.mkdir(exist_ok=True)
    sync.regular(path, True)
    return path


def read(path, limit=aknet.LIMIT):
    check(sync.regular(path).st_size <= limit, "Local file exceeds size limit")
    with path.open("rb") as stream:
        data = stream.read(limit + 1)
    check(len(data) <= limit, "Local file exceeds size limit")
    return data


def replace_file(path, data):
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as out:
        staged = Path(out.name)
        try:
            out.write(data)
        except Exception:
            out.close()
            staged.unlink(missing_ok=True)
            raise
    try:
        staged.replace(path)
    finally:
        staged.unlink(missing_ok=True)


def cached(path, request):
    """Checkpoint completed responses. A partial write never counts as a hit."""
    marker = path.with_suffix(path.suffix + ".sha256")
    try:
        data = read(path)
        if read(marker, 64) == signature(data).encode("ascii"):
            return data
    except FileNotFoundError:
        pass
    data = request()
    if path.suffix == ".json":
        decode(data)
    else:
        check(data.startswith(b"\x89PNG\r\n\x1a\n"), "Unexpected sprite format")
    replace_file(path, data)
    replace_file(marker, signature(data).encode("ascii"))
    return data


def riot_file(client, name):
    """Anonymous HTTPS to the fixed Data Dragon release, with no redirects."""
    path = f"/cdn/{RIOT_VERSION}/" + RIOT_FILES[name]
    for attempt in range(3):
        client.wait()
        conn = http.client.HTTPSConnection(RIOT, timeout=16)
        try:
            conn.request("GET", path, headers={"Accept-Encoding": "identity"})
            with conn.getresponse() as response:
                if response.status == 429:
                    value = response.getheader("Retry-After", "")
                    delay = max(30 * 2**attempt, int(value) if re.fullmatch("[0-9]{1,8}", value) else 60)
                    check(delay <= 180 and attempt < 2, "Data Dragon rate limit. Retry later.")
                    client.start = time.monotonic() + delay
                    continue
                if 500 <= response.status <= 599:
                    raise OSError("Temporary server error")
                check(response.status == 200, f"Data Dragon HTTP {response.status}")
                check(response.getheader("Content-Encoding", "identity").lower() == "identity",
                      "Unexpected Data Dragon encoding")
                size = response.getheader("Content-Length")
                check(size is None or (re.fullmatch("[0-9]{1,8}", size) and
                      0 < int(size) <= aknet.LIMIT and not response.getheader("Transfer-Encoding")),
                      "Invalid Data Dragon size")
                body = bytearray()
                deadline = min(client.end, time.monotonic() + 45)
                while len(body) <= aknet.LIMIT:
                    block = response.read1(min(65536, aknet.LIMIT + 1 - len(body)))
                    check(time.monotonic() < deadline, "Data Dragon timeout")
                    if not block:
                        break
                    body.extend(block)
                    client.budget -= len(block)
                    check(client.budget >= 0, "Download budget exceeded")
                check(0 < len(body) <= aknet.LIMIT and (size is None or len(body) == int(size)),
                      "Incomplete Data Dragon response")
                return bytes(body)
        except (OSError, http.client.HTTPException):
            if attempt == 2:
                raise Invalid("Cannot reach Riot Data Dragon. Retry later.") from None
            time.sleep(2**(attempt+1))
        finally:
            conn.close()


def catalog_bytes(table, kind):
    records = []
    rarity = {"silver": "kSilver", "gold": "kGold", "prismatic": "kPrismatic"}
    for key, raw in table.items():
        if kind == "item" and key == "0" and raw.get("acquisition") == "synthetic":
            continue
        check(re.fullmatch(r"[1-9][0-9]{0,8}", key), "Invalid catalog ID")
        icon = raw["icon"]
        # Several augments share an icon, so the file's numeric stem can differ from its ID.
        check(re.fullmatch(rf"assets/{kind}/[1-9][0-9]*-[0-9a-f]{{12}}\.webp", icon), "Invalid icon path")
        lines = []
        for block in raw["tooltip"]["blocks"]:
            parts = []
            for span in block["spans"]:
                check(span["type"] in ("text", "icon"), "Unexpected tooltip format")
                parts.append(span["text"] if span["type"] == "text" else "（" + span["label"] + "）")
            lines.append("".join(parts).strip())
        text = "\n".join(lines).strip()
        check(0 < len(text) <= 4096 and "\0" not in text, "Invalid description")
        row = dict(id=int(key), name=raw["name"].strip(), icon=icon, description=text)
        if kind == "augment":
            row["rarity"] = rarity[raw["rarity"]]
        records.append(row)
    records.sort(key=lambda r: r["id"])
    return (json.dumps(records, ensure_ascii=False, separators=(",", ":")) + "\n").encode("utf-8")


def verify_tree(root, allowed):
    """Refuse unexpected files, symlinks, junctions or nested directories."""
    try:
        sync.regular(root, True)
    except FileNotFoundError:
        return set()
    actual = set()
    pending = [root]
    while pending:
        for path in pending.pop().iterdir():
            key = path.relative_to(root).as_posix()
            if stat.S_ISDIR(path.lstat().st_mode):
                sync.regular(path, True)
                check(any(name.startswith(key + "/") for name in allowed), "Unexpected cache directory")
                pending.append(path)
            else:
                check(key in allowed, "Unexpected file in managed cache")
                sync.regular(path)
                actual.add(key)
    return actual


def verified_catalog(root):
    try:
        manifest = decode(read(root / "catalog.json"))
        return (set(manifest) == STATIC_FILES and canonical(manifest) == STATIC_SHA and
                all(signature(read(root / "catalog" / n)) == manifest[n] for n in STATIC_FILES))
    except (ValueError, FileNotFoundError):
        return False


def verified_database(root, version):
    try:
        meta = decode(read(root / "meta.json"))
        key = version["dataPath"].split("/")[-1]
        if key == BASELINE and canonical(meta) != (BASE_SHA if "heroRanks" in meta else LEGACY_BASE_SHA):
            return False
        if "allMatches" in version:
            expected = sync.current({"latest": version["version"], "versions": [version]})
            if any(meta.get(field) != value for field, value in expected.items()):
                return False
        return (meta.get("source") == "ARAMKit" and meta.get("key") == key and
                isinstance(meta.get("files"), dict) and set(meta["files"]) == DATA_FILES and
                all(signature(read(root / n, 32_000_000)) == meta["files"][n] for n in DATA_FILES))
    except (ValueError, FileNotFoundError):
        return False


def prepare_updater(stage, client, reuse):
    folder = directory(stage / "updater")
    catalog = directory(folder / "catalog")
    if reuse:
        for name in STATIC_FILES:
            shutil.copyfile(CACHE / "updater" / "catalog" / name, catalog / name)
    else:
        inputs = directory(directory(CACHE / "downloads") / RESOURCE.split("/")[-1])
        for kind in ("augment", "item"):
            name = kind + "s.json"
            url = f"/{RESOURCE}/zh-CN/resources/{name}"
            data = cached(inputs / name, lambda: client.get(url))
            (catalog / name).write_bytes(catalog_bytes(decode(data), kind))
        for name in RIOT_FILES:
            (catalog / name).write_bytes(cached(inputs / name, lambda: riot_file(client, name)))
    manifest = {n: sync.digest(catalog / n) for n in sorted(STATIC_FILES)}
    (folder / "catalog.json").write_text(json.dumps(manifest, indent=2), encoding="ascii")
    check(verified_catalog(folder), "Static data changed. Check cache/downloads and use a compatible release.")
    for name in MODULES:
        (folder / name).write_bytes(read(SOURCE / name))
    # Execute only the modules imported from tools/updater, never copies from cache.
    sync.ROOT, sync.CATALOG = folder, catalog
    return sync.catalogs()


def prepare_data(stage, client, version, catalog):
    key = version["dataPath"].split("/")[-1]
    raw = directory(directory(CACHE / "downloads") / key)
    for mode in sync.MODES:
        directory(raw / mode)
    sync.compatible(client, version, catalog)
    counts = {mode: {} for mode in sync.MODES}

    def save(mode, hid, request):
        hero = decode(cached(raw / mode / f"{hid}.json", request))["champion"]
        check(hero["id"] == hid and sync.positive(hero["stats"]["sampleCount"]), "Invalid hero details")
        counts[mode][hid] = hero["stats"]["sampleCount"]

    client.details(key, sorted(catalog[0]), save)
    # The pinned release may have rotated out of versions.json. Each match
    # contributes ten champion observations. The final manifest is also pinned.
    if key == BASELINE:
        for mode, observations in counts.items():
            total, remainder = divmod(sum(observations.values()), 10)
            check(not remainder and version.get(mode + "Matches", total) == total,
                  "Champion observations disagree with the ARAMKit match total")
            version[mode + "Matches"] = total
    meta = sync.current({"latest": version["version"], "versions": [version]})
    sync.publish(stage / "database", raw, meta, catalog, akgear.convert)
    check(verified_database(stage / "database", version), "Database verification failed. Check cache/downloads.")


def activate(stage, names):
    # Both trees are already verified. Keep the originals until all renames succeed.
    backup = Path(tempfile.mkdtemp(dir=CACHE, prefix=".previous-"))
    moved, installed = [], []
    try:
        for name in names:
            target = CACHE / name
            if target.exists():
                target.rename(backup / name)
                moved.append(name)
            (stage / name).rename(target)
            installed.append(name)
    except BaseException:
        for name in reversed(installed):
            (CACHE / name).rename(stage / name)
        for name in moved:
            (backup / name).rename(CACHE / name)
        backup.rmdir()
        raise
    shutil.rmtree(backup, ignore_errors=True)


def prepare(client, version):
    directory(CACHE)
    updater = CACHE / "updater"
    database = CACHE / "database"
    paths = verify_tree(updater, UPDATE_FILES)
    data_paths = verify_tree(database, DATA_FILES | {"meta.json"})
    key = version["dataPath"].split("/")[-1]
    static_ok = {n for n in UPDATE_FILES if not n.endswith(".py")} <= paths and verified_catalog(updater)
    scripts_ok = paths == UPDATE_FILES and all(read(updater / n) == read(SOURCE / n) for n in MODULES)
    db_ok = data_paths == DATA_FILES | {"meta.json"} and verified_database(database, version)
    if static_ok and scripts_ok and db_ok:
        print("Verified local ARAMKit cache", key)
        return
    with tempfile.TemporaryDirectory(dir=CACHE, prefix=".prepare-") as folder:
        stage = Path(folder)
        catalog = prepare_updater(stage, client, static_ok)
        if not db_ok:
            prepare_data(stage, client, version, catalog)
        activate(stage, ["updater"] if db_ok else ["updater", "database"])
    print("Prepared cache/database and cache/updater", key)


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--baseline", action="store_true", help="Prepare ARAMKit 16.24 and Data Dragon 16.24.1")
    mode.add_argument("--check", action="store_true", help="Check the latest ARAMKit version only")
    mode.add_argument("--download", action="store_true", help="Prepare the latest compatible ARAMKit release")
    args = parser.parse_args()
    if not any(vars(args).values()):
        parser.print_help()
        return 0
    client = aknet.Client()
    try:
        if args.baseline:
            patch, day, _ = BASELINE.split("-")
            version = dict(version=patch, dataDate=f"{day[:4]}-{day[4:6]}-{day[6:]}",
                           dataPath="data/" + BASELINE, resourcePath=RESOURCE)
        else:
            index = decode(client.get(aknet.INDEX))
            meta = sync.current(index)
            print("ARAMKit", meta["key"], meta["date"])
            if args.check:
                return 0
            version = sync.latest(index)
        prepare(client, version)
        return 0
    except Invalid as error:
        print("Cannot prepare ARAMKit.", error, file=sys.stderr)
    except (OSError, http.client.HTTPException):
        print("Check HTTPS access and local cache permissions. Retry to resume.", file=sys.stderr)
    except (ValueError, KeyError, TypeError, IndexError, AttributeError, ArithmeticError, RecursionError):
        print("Incomplete or incompatible ARAMKit data. Check cache/downloads and retry.", file=sys.stderr)
    return 1


if __name__ == "__main__":
    sys.exit(main())
