"""Fetch just the MIT API headers used to compile the optional ONNX backend.

No vendor EP, Windows ML binaries, GPU runtime or driver is part of the build.
"""
import argparse
import hashlib
from pathlib import Path
from time import sleep
import urllib.request

VERSION = "1.26.0"
ROOT = f"https://raw.githubusercontent.com/microsoft/onnxruntime/v{VERSION}/include/onnxruntime/core/session/"
HASHES = {
    "onnxruntime_c_api.h": "f09c0d8584aae94dced9bb05cff8579f4f6c5c4a2271413ea8ab27bd0bbf46aa",
    "onnxruntime_cxx_api.h": "c5daea4dd89d269db7aadf0c3cb39479bca9135c6375af233e11d1f5fc3af473",
    "onnxruntime_cxx_inline.h": "4e302a451d78063c881103b360dd91a3a7c916efe0905836ea518b994dc0df89",
    "onnxruntime_ep_c_api.h": "27538eefe8c720ed2034fe778316e32e72f225daf8b659efe252af4f47e015ed",
    "onnxruntime_float16.h": "88b242845d25981633a0bbd1c148e273cf8bfb016ea3f57c4af41a06530f72b0",
}


def get(directory):
    directory.mkdir(parents=True, exist_ok=True)
    license_text = (Path(__file__).resolve().parents[1] / "docs" / "ONNX-Runtime-MIT.txt").read_bytes()
    if hashlib.sha256(license_text.replace(b"\r\n", b"\n")).hexdigest() != \
            "2f07c72751aed99790b8a4869cf2311df85a860b22ded05fa22803587a48922c":
        raise ValueError("Missing ONNX Runtime notice")
    for name, digest in HASHES.items():
        file = directory / name
        if file.is_file() and hashlib.sha256(file.read_bytes()).hexdigest() == digest:
            continue
        for attempt in range(3):
            try:
                with urllib.request.urlopen(ROOT + name, timeout=45) as response:
                    data = response.read(1024 * 1024)
                break
            except OSError:
                if attempt == 2:
                    raise
                sleep(2)
        if hashlib.sha256(data).hexdigest() != digest:
            raise ValueError("Unexpected ONNX Runtime header " + name)
        file.write_bytes(data)
    print("Verified MIT ONNX Runtime headers", VERSION)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("directory", type=Path)
    get(parser.parse_args().directory)
