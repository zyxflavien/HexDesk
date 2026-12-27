"""Build the optional HDSKILL1 data file with Python 3.10+ and the standard library.

Offline by default. Supply championFull.json and spell0.png through spell18.png
in cache/skills/16.24.1/ or pass --fetch to retrieve missing inputs from Riot.
A verified cache/skills.bin is reused without reading or fetching source files.
"""
import argparse
import hashlib
import http.client
import json
import math
from pathlib import Path
import stat
import struct
import sys
import tempfile
import time
import zlib

CACHE = Path(__file__).resolve().parents[1] / "cache"
VERSION = "16.24.1"
HOST = "ddragon.leagueoflegends.com"
META = "championFull.json"
OUTPUT_SIZE = 2_129_296
OUTPUT_SHA256 = "5c7ad4cd055b0ffc9c3cf83032de7e10803df33cd7687c199b158e8558ae46a4"

# Only these exact files are accepted, including when supplied offline.
INPUTS = {
    "championFull.json": (2244329, "2066acb17de237b49ded27069a28c526c5d0226d119527fac42a3c21f48654c2"),
    "spell0.png": (192439, "62e601aaa571d3786419cdefda9418f8c0866a97e4e70e9472883adacc900995"),
    "spell1.png": (201318, "b98997e7bdeb25c3eb15db6a6b275cc80711f53e7f28935750c6770e56a66918"),
    "spell2.png": (200925, "77c78852c732a4b969fd267c79cfd7c7b5b2e51797493a78e45d15785ed25b04"),
    "spell3.png": (208895, "2c04b072d7b939838168d719a94714938f6c823503b492a85d39c2d0fa09615c"),
    "spell4.png": (202580, "f4d59098b4036e949b3c633d81b1340c1659540c9ec5950d4885af1ea878c226"),
    "spell5.png": (204537, "225a333be84d16653bad487e305a7d80493e0f63ab447229013be1d43da7e352"),
    "spell6.png": (198211, "e0cdf0038381147a9042d26fdf70f0c8a2030f0e1849593d46b9d5a4b3a77170"),
    "spell7.png": (203815, "283215c7f42820c3218b60f2180fcd7f96531c57d147b4dfd9062f9a7fef6eb6"),
    "spell8.png": (202967, "fc2403d0ee20f6c6368e7fa0795de982bb81056df4acff339d7b062987be823e"),
    "spell9.png": (199839, "e301985b0adcebd1b841ae2f4023e508752a3073260d50bc659410ef76bec1c3"),
    "spell10.png": (207523, "5787cf4d258fd11397a71b5dc4948764567260080375546c0bbaca8596895398"),
    "spell11.png": (198227, "c67cd7b5f7c221a10b3b7a79932b800bff6735457462b3f847cd74bef89c2c89"),
    "spell12.png": (203906, "7e3b5b7622e5347e4a0f2d2643274c04c1f79c648decb41ec268875e02debdfa"),
    "spell13.png": (195958, "d2817796325ca4b630e2f0212af9c001fae39a4fa20c1adb32d6dc855d9133bb"),
    "spell14.png": (200070, "fddfa887ebe2dd7529a9188254fb48d4790c71faf294bc594ba0deb194fec366"),
    "spell15.png": (200175, "8e01b47f273973835f89c364e9886310b9d88f80dd31b1cb007538d04a85b076"),
    "spell16.png": (194721, "2e2bf9f7156af590766b37e3fdd71aa2b0066526763f059f05ad090183fda185"),
    "spell17.png": (195075, "32a650776268c5458d82c887f309c64f6c245ae3efef1f83c49afec57fc1a419"),
    "spell18.png": (30384, "c18a426477534d417c63ea3d288a1e98f8bdcc5dce2aa139d005c6a9f2f8bfd7"),
}


class SkillError(ValueError):
    pass


def require(condition, message):
    if not condition:
        raise SkillError(message)


def ordinary(path, directory=False):
    """Check each cache component without following links or Windows junctions."""
    try:
        info = path.lstat()
    except FileNotFoundError:
        return False
    expected = stat.S_ISDIR if directory else stat.S_ISREG
    require(expected(info.st_mode) and not (
        getattr(info, "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0)
    ), "Unsafe cache entry")
    return True


def matches(data, size, digest):
    return len(data) == size and hashlib.sha256(data).hexdigest() == digest


def read_limited(path, size):
    with path.open("rb") as stream:
        return stream.read(size + 1)


def download(name, deadline):
    size, _ = INPUTS[name]
    folder = "data/en_US" if name == META else "img/sprite"
    # Direct, anonymous requests. No redirect handling or user-provided URLs.
    require(time.monotonic() < deadline, "Download timed out")
    connection = http.client.HTTPSConnection(HOST, timeout=15)
    try:
        connection.request("GET", f"/cdn/{VERSION}/{folder}/{name}", headers={"Accept-Encoding": "identity"})
        with connection.getresponse() as response:
            require(response.status == 200, f"HTTP {response.status} for {name}")
            require(response.getheader("Content-Encoding", "identity").lower() == "identity",
                    f"Unexpected encoding for {name}")
            length = response.getheader("Content-Length")
            require(length is None or (length == str(size) and not response.getheader("Transfer-Encoding")),
                    f"Wrong response size for {name}")
            data = bytearray()
            while len(data) <= size:
                part = response.read1(min(65536, size + 1 - len(data)))
                require(time.monotonic() < deadline, "Download timed out")
                if not part:
                    break
                data.extend(part)
            return data
    finally:
        connection.close()


def sources(fetch):
    folder = CACHE / "skills" / VERSION
    local = ordinary(folder.parent, True) and ordinary(folder, True)
    deadline = time.monotonic() + 180
    files = {}
    for name, (size, digest) in INPUTS.items():
        path = folder / name
        if local and ordinary(path):
            data = read_limited(path, size)
        else:
            require(fetch, f"Missing {name}. Supply cache/skills/{VERSION}/ or use --fetch.")
            time.sleep(0.25)
            data = download(name, deadline)
        require(matches(data, size, digest), f"Size or SHA-256 mismatch for {name}")
        files[name] = data
    return files


def decode_png(data):
    """Decode only the verified non-interlaced RGB8 sheets, using Sub and Paeth."""
    require(data[:8] == b"\x89PNG\r\n\x1a\n" and data[12:16] == b"IHDR", "Invalid PNG header")
    width, height, depth, color, comp, filt, interlace = struct.unpack_from(">IIBBBBB", data, 16)
    require(width == 480 and height in (48, 192) and depth == 8 and color == 2 and
            comp == filt == interlace == 0, "Unsupported sheet format")
    compressed = bytearray()
    pos = 8
    while pos < len(data):
        size, tag = struct.unpack_from(">I4s", data, pos)
        end = pos + 8 + size
        require(end + 4 <= len(data) and zlib.crc32(data[pos + 4:end]) == struct.unpack_from(">I", data, end)[0],
                "Invalid PNG chunk")
        if tag == b"IDAT":
            compressed.extend(data[pos + 8:end])
        pos = end + 4
    require(tag == b"IEND" and size == 0, "Incomplete PNG")
    stride = width * 3
    expected = (stride + 1) * height
    stream = zlib.decompressobj()
    raw = stream.decompress(compressed, expected + 1)
    require(stream.eof and not stream.unused_data and len(raw) == expected, "Invalid PNG payload")
    rows = []
    previous = bytes(stride + 3)
    for start in range(0, expected, stride + 1):
        method = raw[start]
        require(method in (1, 4), "Unexpected PNG row filter")
        # A zero RGB pixel at the left edge also provides the first Paeth diagonal.
        row = bytearray(3)
        for i in range(stride):
            left = row[i]
            predictor = left
            if method == 4:
                above, corner = previous[i + 3], previous[i]
                dx, dy = above - corner, left - corner
                a, b, c = abs(dx), abs(dy), abs(dx + dy)
                if c < a and c < b:
                    predictor = corner
                elif b < a:
                    predictor = above
            row.append((raw[start + 1 + i] + predictor) & 255)
        rows.append(row[3:])
        previous = row
    return rows


# Normalized separable Lanczos-3, aligned on pixel centers. Quantize each
# signed coefficient to 22 fractional bits, rounding ties away from zero.
ONE = 1 << 22


def sinc(x):
    return math.sin(math.pi * x) / (math.pi * x) if x else 1.0


def kernel():
    result = []
    scale = 48 / 32
    for dest in range(32):
        weights = []
        for src in range(48):
            x = (src + 0.5) / scale - (dest + 0.5)
            if abs(x) < 3:
                weights.append((src, sinc(x) * sinc(x / 3)))
        total = sum(w for _, w in weights)
        result.append([(i, int(w / total * ONE + math.copysign(0.5, w))) for i, w in weights])
    return result


def clip(value):
    value >>= 22
    return 0 if value < 0 else 255 if value > 255 else value


def resample(image, offsets):
    """Round and clamp to RGB bytes after each pass, including the horizontal one."""
    out = bytearray()
    for taps in offsets:
        r = g = b = ONE // 2
        for i, coefficient in taps:
            r += image[i] * coefficient
            g += image[i + 1] * coefficient
            b += image[i + 2] * coefficient
        out.append(clip(r))
        out.append(clip(g))
        out.append(clip(b))
    return out


def build(files):
    meta = json.loads(files[META])
    require(meta["version"] == VERSION and meta["type"] == "champion" and
            len(meta["keys"]) == len(meta["data"]) == 173, "Unexpected champion roster")
    sheets = {name: decode_png(data) for name, data in files.items() if name != META}
    weights = kernel()
    horizontal = [[((y * 48 + i) * 3, w) for i, w in taps] for y in range(48) for taps in weights]
    vertical = [[((i * 32 + x) * 3, w) for i, w in taps] for taps in weights for x in range(32)]
    result = bytearray(struct.pack("<8si", b"HDSKILL1", 4 * len(meta["keys"])))
    seen = set()
    for key in sorted(meta["keys"], key=int):
        code = meta["keys"][key]
        hero = meta["data"][code]
        require(hero["key"] == key and hero["id"] == code and len(hero["spells"]) == 4, "Invalid skill roster")
        # Q, W, E, R order is defined by the array, not by skill filenames.
        for slot, spell in enumerate(hero["spells"]):
            image = spell["image"]
            name, x, y = image["sprite"], image["x"], image["y"]
            rows = sheets[name]
            require(image["group"] == "spell" and image["full"] == spell["id"] + ".png" and
                    image["w"] == image["h"] == 48 and 0 <= x <= 432 and 0 <= y <= len(rows) - 48 and
                    x % 48 == y % 48 == 0 and (name, x, y) not in seen, "Unexpected skill rectangle")
            seen.add((name, x, y))
            tile = b"".join(row[3*x:3*x+144] for row in rows[y:y+48])
            result.extend(struct.pack("<iB", int(key), slot))
            result.extend(resample(resample(tile, horizontal), vertical))
    return result


def prepare(fetch):
    target = CACHE / "skills.bin"
    if ordinary(CACHE, True) and ordinary(target):
        if matches(read_limited(target, OUTPUT_SIZE), OUTPUT_SIZE, OUTPUT_SHA256):
            print("Verified cache/skills.bin")
            return
    files = sources(fetch)
    print("Building skill icons from verified Data Dragon files...", flush=True)
    data = build(files)
    require(matches(data, OUTPUT_SIZE, OUTPUT_SHA256), "Generated skill data failed verification")
    if not ordinary(CACHE, True):
        CACHE.mkdir()
    with tempfile.TemporaryDirectory(dir=CACHE) as folder:
        staged = Path(folder) / "skills.bin"
        staged.write_bytes(data)
        require(matches(read_limited(staged, OUTPUT_SIZE), OUTPUT_SIZE, OUTPUT_SHA256), "Write verification failed")
        ordinary(target)
        staged.replace(target)
    print("Created cache/skills.bin (173 champions, 692 skills)")


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--fetch", action="store_true", help=f"Allow downloads from {HOST} for patch {VERSION}")
    args = parser.parse_args()
    try:
        prepare(args.fetch)
        return 0
    except SkillError as error:
        print(f"Skill data unavailable. {error}", file=sys.stderr)
    except (OSError, http.client.HTTPException):
        print("Skill data unavailable. Check cache permissions and HTTPS connectivity if using --fetch.", file=sys.stderr)
    except (KeyError, TypeError, ValueError, struct.error, zlib.error):
        print("Skill data unavailable. Invalid Data Dragon content.", file=sys.stderr)
    return 1


if __name__ == "__main__":
    sys.exit(main())
