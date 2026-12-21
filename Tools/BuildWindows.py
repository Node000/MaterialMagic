"""Build a clean Windows x64 client without distributing Tap packages or local credentials."""
import json
import shutil
import subprocess
import sys
from pathlib import Path
from tempfile import mkdtemp
from zipfile import ZipFile, ZIP_DEFLATED

root = Path(__file__).resolve().parents[1]
unity = Path(sys.argv[1]).resolve(strict=True)
output = (root / sys.argv[2]).resolve()
if not output.is_relative_to(root / "Builds") or output.exists():
    raise SystemExit("Choose a new path under Builds/")
tmp = root / "Library/Locus/tmp"
tmp.mkdir(parents=True, exist_ok=True)
stage = Path(mkdtemp(prefix="win-offline-", dir=tmp))
print(stage, flush=True)
shutil.copytree(root / "Assets", stage / "Assets", ignore=shutil.ignore_patterns(
    "Docs", "Docs.meta", "LocalSafe", "LocalSafe.meta", "LocalSettings", "LocalSettings.meta", "TapSDK", "TapSDK.meta"))
shutil.copytree(root / "ProjectSettings", stage / "ProjectSettings")
(stage / "Packages").mkdir()
for name in ("manifest.json", "packages-lock.json"):
    src = root / "Packages" / name
    data = json.loads(src.read_text(encoding="utf-8-sig"))
    data["dependencies"] = {k:v for k,v in data["dependencies"].items() if not k.startswith("com.taptap.")}
    (stage / "Packages" / name).write_text(json.dumps(data,indent=2),encoding="utf8")
asm = stage / "Assets/Scripts/MaterialMagic.Presentation.asmdef"
data = json.loads(asm.read_text(encoding="utf-8-sig"))
data["references"] = [r for r in data["references"] if not r.startswith("TapSDK.")]
asm.write_text(json.dumps(data,indent=2), encoding="utf8")
with (stage / "Assets/csc.rsp").open("a", encoding="utf8") as rsp:
    rsp.write("\n-define:OXY_NO_TAP\n")
shutil.copy2(root / "Tools/OfflineWindowsBuild.cs", stage / "Assets/Editor")
client = output / "Windows-x64"
client.mkdir(parents=True)
subprocess.run([unity, "-batchmode", "-quit", "-projectPath", stage, "-buildTarget", "Win64",
                "-executeMethod", "OfflineWindowsBuild.Build", "-packageOutput", client / "OxyDungeon.exe",
                "-logFile", stage / "build.log"],check=True,creationflags=subprocess.CREATE_NO_WINDOW)
files = [p for p in client.rglob("*") if p.is_file() and "DoNotShip" not in str(p)]
if not (client / "OxyDungeon.exe").is_file() or any("tapsdk" in p.name.lower() or "taptap" in p.name.lower() for p in files):
    raise SystemExit("Player missing or Tap binaries found")
dll = (client / "OxyDungeon_Data/Managed/MaterialMagic.Presentation.dll").read_bytes()
if b"TapSDK.Core" in dll or b"TapSDK.Login" in dll or b"TapTapAuthService" in dll:
    raise SystemExit("Unexpected SDK reference")
archive = output / (output.name + "-Windows-x64.zip")
with ZipFile(archive,"x",ZIP_DEFLATED,compresslevel=4) as z:
    for p in files:
        z.write(p,p.relative_to(client))
with ZipFile(archive) as z:
    if z.testzip() is not None:
        raise SystemExit("ZIP verification failed")
print(archive,archive.stat().st_size,len(files),flush=True)
