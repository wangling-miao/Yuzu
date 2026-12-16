"""Copy notices from the exact runtime packs listed in the published app."""
from hashlib import file_digest
import json
from pathlib import Path
import re
from shutil import copyfile
import sys

PACKAGES = ("microsoft.netcore.app.runtime.win-x64", "microsoft.windowsdesktop.app.runtime.win-x64",
            "microsoft.windows.sdk.net.ref")


def digest(path):
    with path.open("rb") as f:
        return file_digest(f, "sha256").hexdigest()


def prepare(stage, packages):
    spec = json.loads((stage / "Yuzu.deps.json").read_text(encoding="utf-8-sig"))
    target = spec["targets"][spec["runtimeTarget"]["name"]]
    (app,) = [entry for name, entry in target.items() if name.startswith("Yuzu/")]
    versions = {name.lower(): value for name, value in app["dependencies"].items()}
    dest = stage / "docs"
    dest.mkdir(exist_ok=True)
    for package in PACKAGES:
        version = versions[f"runtimepack.{package}"]
        if not re.fullmatch(r"\d+(?:\.\d+){2,3}", version):
            raise ValueError(f"Unexpected version for {package}")
        root = packages / package / version
        if not root.is_dir():
            raise FileNotFoundError(root)
        print(f"Checking original runtime {package} {version}")
        if package == "microsoft.windows.sdk.net.ref":
            for filename in ("Microsoft.Windows.SDK.NET.dll", "WinRT.Runtime.dll"):
                if digest(stage / filename) not in {digest(original) for original in (root / "lib").rglob(filename)}:
                    raise ValueError(f"Windows SDK file changed: {filename}")
        for notice in root.iterdir():
            if notice.is_file() and re.match(r"^(LICENSE|THIRD.?PARTY)", notice.name, re.I):
                copyfile(notice, dest / f"{package}-{notice.name}.txt")


if __name__ == "__main__":
    prepare(Path(sys.argv[1]), Path(sys.argv[2]))
