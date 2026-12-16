"""Bundle license texts from the exact packages selected during publish."""
import json
import os
import shutil
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

rid = sys.argv[1]
app = Path("out") / rid / "Everleaf"
target = app / "licenses"
target.mkdir(exist_ok=True)
shutil.copyfile("app/LICENSE", target / "LICENSE")
shutil.copyfile("app/third_party/fractional-indexing/LICENSE", target / "fractional-indexing-CC0.txt")
shutil.copyfile("/usr/share/common-licenses/Apache-2.0", target / "Apache-2.0.txt")
cache = Path(os.environ.get("NUGET_PACKAGES") or Path.home() / ".nuget/packages")
deps = json.loads((app / "Everleaf.Avalonia.deps.json").read_text())["libraries"]
runtime = json.loads((app / "Everleaf.Avalonia.runtimeconfig.json").read_text())
version = runtime["runtimeOptions"]["includedFrameworks"][0]["version"]
packages = {name for name, data in deps.items() if data["type"] == "package"}
packages.add(f"microsoft.netcore.app.runtime.{rid}/{version}")
lines = []
for package in sorted(packages):
    name, ver = package.split("/")
    path = cache / name.lower() / ver
    if not path.is_dir():
        # A preinstalled SDK may keep the runtime pack outside the package cache.
        path = Path(os.environ["DOTNET_ROOT"]) / "packs" / f"Microsoft.NETCore.App.Runtime.{rid}" / ver
    if not path.is_dir():
        raise FileNotFoundError(package)
    meta = next(path.glob("*.nuspec"), None)
    fields = []
    if meta:
        root = ET.parse(meta)
        fields = [root.findtext(".//{*}" + key) or "" for key in ("license", "copyright")]
    lines.append(" | ".join([package, *fields, "https://www.nuget.org/packages/" + package]))
    for f in path.iterdir():
        if f.is_file() and f.name.lower().startswith(("license", "third-party-notices", "notice")):
            shutil.copyfile(f, target / (name + "-" + f.name))
mit = Path("app/LICENSE").read_text()
(target / "NuGet.txt").write_text("\n".join(lines) + "\n\nMIT\n\n" + mit[mit.index("Permission is hereby"):])
