"""Audit the actual portable ZIP without extracting or executing files."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import xml.etree.ElementTree as ET
from pathlib import Path
import struct
import zipfile

ROOT = Path(__file__).resolve().parents[1]
CC0 = "a2010f343487d3f7618affe54f789f5487602331c0a8d03f49e9a7c547cf0499"
REQUIRED = {
    "Yuzu.exe", "Yuzu.dll", "Yuzu.Core.dll", "yuzu_tracker.dll", "coreclr.dll",
    "PresentationCore.dll", "PresentationFramework.dll", "openvino.dll",
    "openvino_intel_cpu_plugin.dll", "openvino_intel_npu_plugin.dll",
    "openvino_tensorflow_lite_frontend.dll", "openvino_onnx_frontend.dll",
    "vcruntime140.dll", "msvcp140.dll", "tbb12.dll", "README.md", "THIRD_PARTY.md",
    "docs/BUILD.md", "docs/TONGUE.md", "docs/AVATAR.md", "docs/VERIFICATION.md", "docs/EXAMPLES.md", "docs/CC0-1.0.txt",
    "LICENSE", "NOTICE", "SOURCE.txt", "docs/START.md", "docs/CsWinRT-MIT.txt", "docs/WINDOWS-RUNTIME.md",
    "docs/ONNX-Runtime-MIT.txt", "Microsoft.Windows.SDK.NET.dll", "WinRT.Runtime.dll", "docs/Apache-2.0.txt", "docs/OpenVINO/LICENSE", "docs/NSIS.txt",
}
AVATARS = {"Characters/Mint.glb", "Characters/Orbit.glb"}


def check(ok, detail):
    if not ok:
        raise ValueError(detail)


def sample(name, raw):
    check(len(raw) < 1_000_000 and raw[:4] == b"glTF", name)
    size = struct.unpack_from("<I", raw, 12)[0]
    doc = json.loads(raw[20:20+size])
    meta = doc["asset"]["extras"]
    check(meta["title"] == Path(name).stem and meta["version"] == "1.2.0", name)
    check(meta["license"] == "https://creativecommons.org/publicdomain/zero/1.0/" and
          meta["source"].endswith("/tools/make_examples.py"), "missing provenance")
    channels = {k for m in doc["meshes"] for k in m.get("extras", {}).get("targetNames", [])}
    check({"mouthFunnel", "mouthPucker", "mouthClose"} <= channels, "missing lips")
    check({"tongueOut", "tongueLeft", "tongueRight", "tongueUp", "tongueDown"} <= channels,
          "missing tongue targets")
    fingers = {i for i, node in enumerate(doc["nodes"]) if
               re.search(r"(Thumb|Index|Middle|Ring|Little)(Metacarpal|Proximal|Intermediate|Distal)(\.[LR])?$",
                         node.get("name", ""))}
    check(len(fingers) == 30, "missing articulated fingers")
    if name.endswith("/Orbit.glb"):
        check(fingers <= set(doc["skins"][0]["joints"]), "finger joints absent from skin")
        check(doc["skins"] and {"aa", "happy", "blink.L", "blink.R", "mouthStretch.L", "mouthStretch.R"} <= channels, name)
        check(len(doc["images"]) == 1 and "bufferView" in doc["images"][0] and
              doc["images"][0]["mimeType"] == "image/png", "unexpected texture")
    else:
        check(not doc.get("images") and {"jawOpen", "mouthSmile", "eyeBlinkLeft", "eyeBlinkRight",
              "mouthStretchLeft", "mouthStretchRight"} <= channels, name)
    check(not any("uri" in v for k in ("buffers", "images") for v in doc.get(k, [])), name)
    print(f"PASS {name} {len(raw)} bytes, {len(channels)} morph names, version 1.2.0, CC0")


def verify_models(names, digest):
    source = ROOT / "src" / "Yuzu.Core"
    catalog = json.loads((source / "models.json").read_text(encoding="utf-8"))
    derived = json.loads((source / "onnx.json").read_text(encoding="utf-8"))
    models = {"models/" + k: v for key in ("face", "palm", "hand", "tongue")
              for k, v in catalog[key]["files"].items()}
    models.update({"models/amd/" + k: v for k, v in derived.items()})
    actual = {n for n in names if n.lower().startswith("models/") or
              n.lower().endswith((".pt", ".tflite", ".onnx", ".task", ".ort"))}
    check(actual == set(models), "unexpected or missing models " + str(actual ^ set(models)))
    for name, sha in models.items():
        check(digest(name) == sha, "model digest mismatch " + name)
    check(not any(n.lower().endswith(("onnxruntime.dll", "directml.dll", "vitisai.dll",
                  "microsoft.windows.ai.machinelearning.dll", ".sys", ".msix", ".nupkg")) for n in names),
          "an unbundled runtime, EP or driver was included")
    print(f"PASS {len(models)} pinned graphs, no YOLO weights or provider downloads")


def verify_stage(stage):
    names = {p.relative_to(stage).as_posix() for p in stage.rglob("*") if p.is_file()}
    verify_models(names, lambda n: hashlib.sha256((stage / n).read_bytes()).hexdigest())


def verify(path, expected=None):
    with path.open("rb") as file:
        digest = hashlib.file_digest(file, "sha256").hexdigest()
    print(f"ZIP SHA256 {digest}")
    if expected:
        check(digest == expected.lower().removeprefix("sha256:"), "ZIP digest mismatch")
    with zipfile.ZipFile(path) as archive:
        names = set(archive.namelist())
        check(len(archive.infolist()) == len({n.casefold() for n in names}), "duplicate entry")
        check(sum(i.file_size for i in archive.infolist()) < 600_000_000, "package exceeds size budget")
        check(not REQUIRED - names, sorted(REQUIRED - names))
        check(any(n.startswith("docs/microsoft.netcore.app.runtime.win-x64-LICENSE") for n in names),
              "missing .NET notice")
        check(any(n.startswith("docs/microsoft.windowsdesktop.app.runtime.win-x64-LICENSE") for n in names),
              "missing WPF notice")
        sums = archive.read("SHA256SUMS.txt").decode("utf-8-sig").splitlines()
        manifest = {s[66:].replace(chr(92), "/"): s[:64] for s in sums}
        check(len(manifest) == len(sums) and set(manifest) == names - {"SHA256SUMS.txt"}, "file list mismatch")
        check(manifest["LICENSE"] == "0d96a4ff68ad6d4b6f1f30f713b18d5184912ba8dd389f86aa7710db079abcb0",
              "missing or damaged GNU AGPL v3 text")
        for name in ("LICENSE", "NOTICE", "THIRD_PARTY.md", "docs/TONGUE.md", "docs/CsWinRT-MIT.txt", "docs/ONNX-Runtime-MIT.txt", "docs/WINDOWS-RUNTIME.md"):
            check(archive.read(name) == (ROOT/name).read_bytes(), f"notice mismatch: {name}")
        check(b"AGPL-3.0-only" in archive.read("NOTICE"), "missing AGPL notice")
        info = archive.read("SOURCE.txt").decode("utf-8").splitlines()
        version = ET.parse(ROOT/"Directory.Build.props").findtext(".//Version")
        check(info[0] == f"Yuzu {version}" and "AGPL-3.0-only" in info, "package version and license")
        revision = info[1].removeprefix("Revision ")
        if revision != "local":
            check(re.fullmatch("[a-f0-9]{40}", revision) is not None and
                  f"https://github.com/wangling-miao/Yuzu/archive/{revision}.zip" in info, "source archive")
        if os.environ.get("GITHUB_ACTIONS") == "true":
            check(revision == os.environ["GITHUB_SHA"], "different source commit")
        guide = archive.read("README.md").decode("utf-8")
        check("docs/AVATAR.md" in guide and "docs/TONGUE.md" in guide and "AGPL-3.0" in guide,
              "offline instructions")
        for link in re.findall(r"\]\(([^)]+)\)", guide):
            if not link.startswith("https://"):
                check(link.partition("#")[0] in names, f"missing offline guide target {link}")
        check(not any(n.endswith(".pdb") for n in names), "unexpected debug symbols")
        check(manifest["docs/CC0-1.0.txt"] == CC0, "missing or damaged CC0")
        check(manifest["docs/NSIS.txt"] == "388357c1215ff403c5ebde3a5ecd273e68f8b79a579996775245d1ee65442aba",
              "NSIS 3.13 license is missing or damaged")
        for name, sha in manifest.items():
            check(not name.startswith("/") and chr(92) not in name and ":" not in name
                  and ".." not in name.split("/"), name)
            with archive.open(name) as f:
                check(hashlib.file_digest(f, "sha256").hexdigest() == sha, name)
        for name in ("Yuzu.exe", "yuzu_tracker.dll", "openvino.dll", "openvino_intel_cpu_plugin.dll",
                     "openvino_intel_npu_plugin.dll"):
            with archive.open(name) as f:
                head = f.read(4096)
            start = struct.unpack_from("<I", head, 60)[0]
            check(head[:2] == b"MZ" and head[start:start+6] == bytes((80, 69, 0, 0, 100, 134)), name)
        check({n for n in names if n.lower().endswith((".glb", ".vrm")) or n.startswith("Characters/")} == AVATARS,
              "unexpected character file")
        for name in sorted(AVATARS):
            sample(name, archive.read(name))
        verify_models(names, manifest.__getitem__)
        check(not any(n.lower().endswith((".pt", ".task", ".blend", ".mp4", ".avi", ".webm",
                  ".jpeg", ".jpg", ".png", ".wav", ".bmp", ".gif", ".mkv")) for n in names),
              "unexpected media or weight")
        print(f"PASS {len(manifest)} payload digests, x64 runtime, notices, hand and face models, no pose weights")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("archive", type=Path)
    parser.add_argument("--sha256")
    parser.add_argument("--models-only", action="store_true", help="Check staged model paths and bytes before packaging")
    args = parser.parse_args()
    if args.models_only:
        verify_stage(args.archive)
    else:
        verify(args.archive, args.sha256)
