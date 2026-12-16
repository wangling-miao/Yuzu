"""Prepare the pinned NSIS toolchain and translate the checked ZIP file list to NSIS."""
import argparse
import hashlib
from pathlib import Path, PurePosixPath
import re
import struct
import urllib.request
import zipfile

from make_icon import raster

VERSION = "3.13"
DIGEST = "ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8"
COPYING = "388357c1215ff403c5ebde3a5ecd273e68f8b79a579996775245d1ee65442aba"
SOURCE = f"project/nsis/NSIS%203/{VERSION}/nsis-{VERSION}.zip"


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def prepare(build, stage):
    archive = build / f"nsis-{VERSION}.zip"
    if not archive.exists():
        failures = []
        for mirror in ["downloads", "netix.dl", "phoenixnap.dl", "master.dl"]:
            try:
                with urllib.request.urlopen(f"https://{mirror}.sourceforge.net/{SOURCE}", timeout=32) as r:
                    raw = r.read(4_000_001)
                    if not r.geturl().startswith("https://") or hashlib.sha256(raw).hexdigest() != DIGEST:
                        raise ValueError("unexpected NSIS archive or redirect")
                archive.write_bytes(raw)
                break
            except (OSError, ValueError) as ex:
                failures.append(f"{mirror}: {ex}")
        else:
            raise RuntimeError("NSIS download failed. " + " | ".join(failures))
    if sha(archive) != DIGEST:
        raise ValueError("NSIS archive mismatch")
    with zipfile.ZipFile(archive) as z:
        z.extractall(build)
    nsis = build / f"nsis-{VERSION}"
    if sha(nsis / "COPYING") != COPYING or not (nsis / "makensis.exe").is_file():
        raise ValueError("NSIS installation or license missing")
    (stage / "docs").mkdir(parents=True, exist_ok=True)
    (stage / "docs" / "NSIS.txt").write_bytes((nsis / "COPYING").read_bytes())
    print(f"PASS NSIS {VERSION} official SHA256 {DIGEST}, license {COPYING}")


def artwork(path):
    # A matching 24-bit BMP for Modern UI generated from our own citrus icon.
    w, h = 164, 314
    citrus = raster(192)

    def pixel(x, y):
        t = y / h
        base = (round(16+18*t), round(54+55*t), round(65+30*t))
        if (x-82)**2+(y-153)**2 < 64**2:
            base = (235, 253, 239)
        for cx, cy, radius in [(36, 76, 8), (125, 63, 4), (134, 212, 7), (44, 235, 4)]:
            if (abs(x-cx)**.62+abs(y-cy)**.62) < radius**.62:
                return (255, 217, 137)
        if 34 <= x < 130 and 105 <= y < 201:
            i = 4*(int((y-105)*2)*192+int((x-34)*2))
            alpha = citrus[i+3]/255
            return tuple(round(alpha*fg+(1-alpha)*bg) for fg,bg in zip(citrus[i:i+3],base))
        return base

    pixels = bytearray()
    for line in reversed(range(h)):
        for column in range(w):
            samples = [pixel(column+i, line+j) for i in (.25, .75) for j in (.25, .75)]
            pixels.extend(round(sum(channel)/4) for channel in reversed(list(zip(*samples))))
    header = struct.pack("<2sIHHIIiiHHIIiiII", b"BM", 54+len(pixels), 0, 0, 54, 40, w, h,
                         1, 24, 0, len(pixels), 3780, 3780, 0, 0)
    path.write_bytes(header+pixels)


def generate(build, stage):
    # Only the audited portable payload may be embedded. Never interpolate an
    # unconstrained filename or rely on a runtime manifest during uninstall.
    manifest = stage / "SHA256SUMS.txt"
    files = {"SHA256SUMS.txt": sha(manifest)}
    for line in manifest.read_text(encoding="utf-8-sig").splitlines():
        digest, name = line.split("  ", 1)
        name = name.replace("\\", "/")
        if (name in files or not re.fullmatch(r"[A-Za-z0-9_+. -]+(?:/[A-Za-z0-9_+. -]+)*", name)
                or any(part.startswith(".") or part.endswith((".", " ")) for part in name.split("/"))
                or name.lower() in {"uninstall.exe", "installation.ini"}):
            raise ValueError(f"Invalid package path {name}")
        files[name] = digest
    actual = {p.relative_to(stage).as_posix() for p in stage.rglob("*") if p.is_file()}
    if actual != files.keys() or len(actual) != len({p.casefold() for p in actual}):
        raise ValueError("Payload changed after verification")
    if files.get("docs/NSIS.txt") != COPYING or not {"Yuzu.exe", "Characters/Mint.glb", "Characters/Orbit.glb"} <= actual:
        raise ValueError("Missing installer license or application")
    directories = set()
    size = 0
    for name, digest in files.items():
        p = stage / name
        if sha(p) != digest:
            raise ValueError(f"Digest mismatch {name}")
        size += p.stat().st_size
        directories.update(str(d).replace("/", "\\") for d in PurePosixPath(name).parents if str(d) != ".")
    ordered = sorted(directories, key=lambda s: (s.count("\\"), s))
    inc = [f"!define PAYLOAD_KB {(size+1023)//1024}"]
    for title, names in [("Directories", ordered), ("DeepestFirst", reversed(ordered)),
                         ("Files", [n.replace("/", "\\") for n in sorted(files)]+["installation.ini", "Uninstall.exe"])]:
        inc += [f"!macro Each{title} op"]
        for name in names:
            inc.append('  !insertmacro $'+'{op} "' + name + '"')
        inc.append("!macroend")
    inc.append("!macro StageFiles")
    for directory in [""] + ordered:
        sub = directory.replace("\\", "/")
        inc.append('  SetOutPath "$Txn\\new' + ("\\"+directory if directory else "") + '"')
        for name in sorted(files):
            if name.rpartition("/")[0] == sub:
                inc.append('  File "$'+'{STAGE}\\' + name.replace("/", "\\") + '"')
    inc.append("!macroend")
    (build / "payload.nsh").write_text("\n".join(inc)+"\n", encoding="utf-8-sig")
    artwork(build / "citrus.bmp")
    print(f"PASS generated exact install and removal lists for {len(files)} portable files, {size} bytes")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=["prepare", "generate"])
    parser.add_argument("build", type=Path)
    parser.add_argument("stage", type=Path)
    args = parser.parse_args()
    (prepare if args.command == "prepare" else generate)(args.build, args.stage)
