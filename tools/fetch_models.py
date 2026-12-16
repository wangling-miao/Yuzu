"""Download the exact public upstream artifacts. Nothing from a camera is used."""
import argparse
import hashlib
import io
import json
from pathlib import Path
import time
import urllib.request
import zipfile

root = Path(__file__).resolve().parents[1]
manifest = json.loads((root / "src/Yuzu.Core/models.json").read_text(encoding="utf8"))


def checked(data, sha):
    if hashlib.sha256(data).hexdigest() != sha:
        raise ValueError("Model SHA-256 does not match the pinned upstream artifact")
    return data


def fetch(package):
    if package is manifest["tongue"]:
        name = next(iter(package["files"]))
        return checked((root / "assets" / name).read_bytes(), package["sha256"])
    for attempt in range(3):
        try:
            with urllib.request.urlopen(package["url"], timeout=90) as response:
                return checked(response.read(package["maxBytes"] + 1), package["sha256"])
        except OSError:
            if attempt == 2:
                raise
            time.sleep(2)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("directory", type=Path)
    parser.add_argument("--test-pose", action="store_true",
                        help="Also fetch Ultralytics AGPL-3.0 weights for local tests, never packaging")
    args = parser.parse_args()
    args.directory.mkdir(parents=True, exist_ok=True)
    for name in ["face", "palm", "hand", "tongue"] + (["pose"] if args.test_pose else []):
        package = manifest[name]
        for filename, sha in package["files"].items():
            path = args.directory / filename
            if not path.is_file() or hashlib.sha256(path.read_bytes()).hexdigest() != sha:
                break
        else:
            print(name, "already verified")
            continue
        data = fetch(package)
        if name in ("face", "hand"):
            with zipfile.ZipFile(io.BytesIO(data)) as archive:
                for filename, sha in package["files"].items():
                    (args.directory / filename).write_bytes(checked(archive.read(filename), sha))
        else:
            (args.directory / next(iter(package["files"]))).write_bytes(data)
        print(name, "verified", package["sha256"])


if __name__ == "__main__":
    main()
