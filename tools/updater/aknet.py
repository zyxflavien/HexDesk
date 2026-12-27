"""Version-pinned public ARAMKit data. No redirects, executable content or credentials."""
import http.client
import json
import re
import threading
import time
from concurrent.futures import ThreadPoolExecutor

HOST = "data.aramkit.cn"
INDEX = "/data/versions.json"
KEY = r"[0-9]{1,3}\.[0-9]{1,3}-[0-9]{8}-[a-f0-9]{12}"
ROUTE = rf"/data/{KEY}/stats/(all|high)/champion-details/[1-9][0-9]{{0,3}}\.json"
RESOURCE = r"resources/[0-9]{1,3}\.[0-9]{1,3}-[0-9a-f]{12}"
CATALOG = rf"/{RESOURCE}/zh-CN/resources/(?:augments|items)\.json"
LIMIT = 4_000_000


class Invalid(ValueError):
    pass


def check(ok, message):
    if not ok:
        raise Invalid(message)


def unique(pairs):
    result = dict(pairs)
    check(len(result) == len(pairs), "Duplicate JSON fields")
    return result


def decode(blob):
    def invalid(_):
        raise Invalid("Invalid JSON number")
    obj = json.loads(blob.decode("utf-8"), object_pairs_hook=unique, parse_constant=invalid)
    check(isinstance(obj, dict), "Unexpected JSON type")
    return obj


class Client:
    def __init__(self):
        self.lock = threading.Lock()
        self.start = 0
        self.end = time.monotonic() + 1200
        self.failed = False
        self.budget = 384 * 1024 * 1024

    def wait(self):
        while True:
            with self.lock:
                now = time.monotonic()
                check(not self.failed and now < self.end, "Update cancelled or timed out")
                if now >= self.start:
                    self.start = now + .35
                    return
                delay = self.start - now
            time.sleep(min(delay, 1))

    def get(self, path):
        check(path == INDEX or re.fullmatch(ROUTE, path) or re.fullmatch(CATALOG, path), "Invalid ARAMKit URL")
        limit = 1000000 if path == INDEX else LIMIT
        for attempt in range(3):
            self.wait()
            conn = http.client.HTTPSConnection(HOST, timeout=16)
            try:
                conn.request("GET", path, headers={"Accept-Encoding": "identity"})
                with conn.getresponse() as r:
                    if r.status == 429:
                        retry = r.getheader("Retry-After", "")
                        delay = max(30 * 2**attempt, int(retry) if re.fullmatch("[0-9]{1,8}", retry) else 60)
                        with self.lock:
                            self.start = max(self.start, time.monotonic() + delay)
                        check(delay <= 180 and attempt < 2, "ARAMKit 请求过于频繁，请稍后再试")
                        continue
                    if 500 <= r.status <= 599:
                        raise OSError("Temporary server error")
                    check(r.status == 200, f"ARAMKit HTTP {r.status}")
                    check(r.getheader("Content-Encoding", "identity").lower() == "identity", "Unexpected encoding")
                    size = r.getheader("Content-Length")
                    check(size is None or (re.fullmatch("[0-9]{1,8}", size) and 0 < int(size) <= limit and
                          not r.getheader("Transfer-Encoding")), "Invalid size")
                    data = bytearray()
                    deadline = min(self.end, time.monotonic() + 45)
                    while len(data) <= limit:
                        chunk = r.read1(min(65536, limit + 1 - len(data)))
                        check(time.monotonic() < deadline, "Read timeout")
                        if not chunk:
                            break
                        data.extend(chunk)
                        with self.lock:
                            self.budget -= len(chunk)
                            check(self.budget >= 0, "Download budget exceeded")
                    check(0 < len(data) <= limit and (size is None or int(size) == len(data)), "Incomplete data")
                    return bytes(data)
            except (OSError, http.client.HTTPException):
                if attempt == 2:
                    raise Invalid("暂时无法访问 ARAMKit，请稍后再试") from None
                time.sleep(2**(attempt+1))
            finally:
                conn.close()

    def details(self, key, ids, consume):
        check(re.fullmatch(KEY, key), "Invalid version")
        def one(task):
            mode, hid = task
            path = f"/data/{key}/stats/{mode}/champion-details/{hid}.json"
            try:
                consume(mode, hid, lambda: self.get(path))
            except Exception:
                self.failed = True
                raise
        tasks = [(mode, hid) for hid in ids for mode in ("all", "high")]
        with ThreadPoolExecutor(max_workers=2) as pool:
            jobs = [pool.submit(one, task) for task in tasks]
            try:
                for i, job in enumerate(jobs, 1):
                    job.result()
                    if i == 2 or i % 40 == 0 or i == len(tasks):
                        print(f"ARAMKit {i}/{len(tasks)}", flush=True)
            finally:
                for job in jobs:
                    job.cancel()
