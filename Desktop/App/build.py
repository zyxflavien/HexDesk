"""Build the portable Windows client from local sources and data."""
import hashlib
import os
import stat
import tempfile
from pathlib import Path
import shutil
import subprocess
import sys

DESKTOP = Path(__file__).resolve().parents[1]
ROOT = DESKTOP.parent
OUT = DESKTOP / "out"
EXE = "海斗助手.exe"
MODULES = ("App", "Capture", "Data", "Review", "Vision", "Arsenal", "Tools", "Portrait")


SKILL_SHA256 = "5C7AD4CD055B0FFC9C3CF83032DE7E10803DF33CD7687C199B158E8558AE46A4"
SKILL_SIZE = 12 + 692 * (5 + 32 * 32 * 3)


def install_skills():
    """Only publish the pinned skill icons. An offline rebuild must not reuse stale output."""
    source = ROOT / "cache/skills.bin"
    target = OUT / "assets/skills.bin"
    for folder in (OUT, target.parent):
        if folder.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise SystemExit("请在普通本地文件夹中构建，输出目录不能是链接。")

    data = b""
    try:
        info = source.lstat()
        unsafe = stat.FILE_ATTRIBUTE_REPARSE_POINT | stat.FILE_ATTRIBUTE_OFFLINE
        if stat.S_ISREG(info.st_mode) and not info.st_file_attributes & unsafe and info.st_size == SKILL_SIZE:
            with source.open("rb") as stream:
                data = stream.read(SKILL_SIZE + 1)
    except OSError:
        pass
    if hashlib.sha256(data).hexdigest().upper() != SKILL_SHA256:
        target.unlink(missing_ok=True)
        try:
            print("未找到可用的技能模板，仍可使用头像识别和手选英雄。")
        except UnicodeEncodeError:
            print("Skill templates not found; portrait recognition and manual hero selection remain available.")
        return

    pending = None
    try:
        with tempfile.NamedTemporaryFile(dir=target.parent, delete=False) as stream:
            pending = Path(stream.name)
            stream.write(data)
        pending.replace(target)
    finally:
        if pending is not None:
            pending.unlink(missing_ok=True)


def build_capture(output, work):
    compiler = Path(os.environ["VCToolsInstallDir"]) / "bin/Hostx64/x64/cl.exe"
    subprocess.run([
        compiler, "/nologo", "/std:c++17", "/EHsc", "/permissive-", "/utf-8", "/O2",
        "/MT", "/W4", "/LD", "/DUNICODE", "/D_UNICODE", DESKTOP / "Capture/HexCapture.cpp",
        "/link", "/OUT:" + str(output / "HexCapture.dll"), "/IMPLIB:HexCapture.lib",
        "/MACHINE:X64", "/DYNAMICBASE", "/NXCOMPAT", "windowsapp.lib", "d3d11.lib",
        "dwmapi.lib", "user32.lib", "ole32.lib", "windowscodecs.lib"
    ], check=True, cwd=work)


def build_client(output):
    compiler = Path(os.environ["VSINSTALLDIR"]) / "MSBuild/Current/Bin/Roslyn/csc.exe"
    refs = ("System System.Core System.Drawing System.Windows.Forms System.Web.Extensions "
            "System.Runtime.Serialization System.Xml System.Xml.Linq System.Data "
            "System.IO.Compression System.IO.Compression.FileSystem")
    command = [compiler, "/nologo", "/target:winexe", "/main:HexDesk.Program", "/platform:x64",
               "/langversion:7.3", "/codepage:65001", "/optimize+", "/deterministic+",
               "/win32manifest:App/app.manifest", "/resource:obj/updater.sha,HexDesk.Updater",
               "/out:" + str(output / EXE)]
    command.extend("/r:" + lib + ".dll" for lib in refs.split())
    for module in MODULES:
        sources = sorted((DESKTOP / module).glob("*.cs"))
        if not sources:
            raise SystemExit(f"Missing sources for {module}")
        command.extend(p.relative_to(DESKTOP) for p in sources)
    subprocess.run(command, cwd=DESKTOP, check=True)
    shutil.copyfile(DESKTOP / "App/desktop.config", output / (EXE + ".config"))
    shutil.copyfile(DESKTOP / "README.md", output / "README.md")


def install_database():
    # Import the checked-in validators only. No path in the cache is on sys.path.
    sys.path.insert(0, str(ROOT / "tools"))
    import refresh

    cache = ROOT / "cache"
    database = cache / "database"
    updater = cache / "updater"
    data_names = refresh.DATA_FILES | {"meta.json"}
    modules = {"akarsenal.py", "akbook.py", "akgear.py", "aknet.py", "sync.py"}
    static_names = {"catalog.json"} | {"catalog/" + name for name in refresh.STATIC_FILES}
    refresh.sync.regular(cache, True)
    if refresh.verify_tree(database, data_names) != data_names or not static_names <= refresh.verify_tree(
            updater, static_names | modules):
        raise SystemExit("Missing ARAMKit data. Run tools/refresh.py --baseline first.")

    # Use an explicit allowlist in both directions. The cached copies of Python
    # files are never executed or distributed, even on a fully offline build.
    refresh.verify_tree(OUT / "database", data_names)
    refresh.verify_tree(OUT / "updater", static_names | modules)
    refresh.sync.regular(refresh.SOURCE, True)
    payload = {}
    for name in modules:
        data = refresh.read(refresh.SOURCE / name, 1_000_000)
        if not data.strip():
            raise SystemExit(f"Empty updater module: {name}")
        compile(data, name, "exec")
        payload["updater/" + name] = data
    for name in data_names:
        payload["database/" + name] = refresh.read(database / name, 32_000_000)
    for name in static_names:
        payload["updater/" + name] = refresh.read(updater / name)

    # Revalidate the exact bytes about to be installed before touching output.
    with tempfile.TemporaryDirectory(dir=DESKTOP / "obj") as staging:
        stage = Path(staging)
        for name, data in payload.items():
            path = stage / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
        meta = refresh.decode(payload["database/meta.json"])
        version = dict(version=meta["patch"], dataDate=meta["date"], dataPath="data/" + meta["key"],
                       allMatches=meta["allMatches"], highMatches=meta["highMatches"])
        if not refresh.verified_catalog(stage / "updater") or not refresh.verified_database(stage / "database", version):
            raise SystemExit("Invalid ARAMKit database or catalog. Run tools/refresh.py --baseline.")
    # Bind this build to the distributed updater scripts and its catalog manifest.
    names = sorted(modules) + ["catalog.json"]
    signature = b"".join(hashlib.sha256(payload["updater/" + name]).digest() for name in names)
    refresh.replace_file(DESKTOP / "obj/updater.sha", signature)
    for name, data in payload.items():
        path = OUT / name
        path.parent.mkdir(parents=True, exist_ok=True)
        refresh.replace_file(path, data)


def main():
    if not os.environ.get("VSINSTALLDIR") or not os.environ.get("VCToolsInstallDir"):
        raise SystemExit("Run Desktop/build.cmd with Visual Studio C++ Build Tools installed.")
    work = DESKTOP / "obj"
    for folder in (work, OUT, OUT / "assets"):
        folder.mkdir(exist_ok=True)
        if folder.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise SystemExit("Build directories cannot be links.")
    os.environ["TEMP"] = os.environ["TMP"] = str(work)
    try:
        install_database()
    except (OSError, ValueError, TypeError, KeyError, AttributeError, SyntaxError) as error:
        raise SystemExit("Data or updater validation failed. Run tools/refresh.py --baseline.") from error
    subprocess.run([sys.executable, "-I", "-B", ROOT / "tools/prepare_gear.py"], cwd=ROOT, check=True)
    install_skills()
    build_capture(OUT, work)
    build_client(OUT)
    result = subprocess.run([OUT / EXE, "--check-install"], cwd=work, timeout=60)
    if result.returncode:
        raise SystemExit(f"Installation check failed ({result.returncode}). See Desktop/README.md.")
    print("Built Desktop/out (Windows x64).")


if __name__ == "__main__":
    main()
