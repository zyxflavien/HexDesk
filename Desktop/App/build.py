"""Build the portable Windows client from local sources and data."""
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys

DESKTOP = Path(__file__).resolve().parents[1]
ROOT = DESKTOP.parent
OUT = DESKTOP / "out"
EXE = "海斗助手.exe"
MODULES = ("App", "Capture", "Data", "Review", "Vision", "Arsenal", "Tools", "Portrait")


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
               "/win32manifest:App/app.manifest", "/out:" + str(output / EXE)]
    command.extend("/r:" + lib + ".dll" for lib in refs.split())
    for module in MODULES:
        sources = sorted((DESKTOP / module).glob("*.cs"))
        if not sources:
            raise SystemExit(f"Missing sources for {module}")
        command.extend(p.relative_to(DESKTOP) for p in sources)
    subprocess.run(command, cwd=DESKTOP, check=True)
    shutil.copyfile(DESKTOP / "App/desktop.config", output / (EXE + ".config"))
    shutil.copyfile(DESKTOP / "README.md", output / "README.md")


def main():
    if not (ROOT / "cache/snapshot.json").is_file():
        raise SystemExit("Missing cache/snapshot.json. See Desktop/README.md for the local data requirements.")
    if not os.environ.get("VSINSTALLDIR") or not os.environ.get("VCToolsInstallDir"):
        raise SystemExit("Run Desktop/build.cmd with Visual Studio C++ Build Tools installed.")
    subprocess.run([sys.executable, "-I", "-B", ROOT / "tools/prepare_gear.py"], cwd=ROOT, check=True)
    work = DESKTOP / "obj"
    work.mkdir(exist_ok=True)
    OUT.mkdir(exist_ok=True)
    os.environ["TEMP"] = os.environ["TMP"] = str(work)
    runpy.run_path(str(DESKTOP / "Data/prepare.py"))["main"](OUT / "assets")
    runpy.run_path(str(DESKTOP / "Arsenal/prepare.py"))["build"](OUT / "arsenal")
    build_capture(OUT, work)
    build_client(OUT)
    result = subprocess.run([OUT / EXE, "--check-install"], cwd=work, timeout=60)
    if result.returncode:
        raise SystemExit(f"Installation check failed ({result.returncode}). See Desktop/README.md.")
    print("Built Desktop/out (Windows x64).")


if __name__ == "__main__":
    main()
