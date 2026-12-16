"""Only the RGB crops from Murga's CC0 corpus. Run outside the repository.
Fetch from https://doi.org/10.5683/SP2/5T2RD9, file 73732. No auto-download.
"""
import argparse
import hashlib
from pathlib import Path
import zipfile
import re
import cv2
import numpy as np

ARCHIVE_SHA = "7ce643ec603146901c36b00b6d84593432ff9f6e63b55caf801f8c7ad2a7851f"
LABELS = ("mouth_closed", "mouth_open", "tongue_middle", "tongue_left",
          "tongue_right", "tongue_up", "tongue_down")
TRAIN = (1, 2, 3, 5, 6, 8, 10, 11, 12, 13, 15, 17)
VALID = (4, 14)
TEST = (7, 9, 16)
SIDE = 80


def square(rgb):
    h, w = rgb.shape[:2]
    side = max(h, w)
    y, x = (side-h)//2, (side-w)//2
    box = cv2.copyMakeBorder(rgb, y, side-h-y, x, side-w-x, cv2.BORDER_REPLICATE)
    return cv2.resize(box, (SIDE, SIDE), interpolation=cv2.INTER_AREA)


def prepare(source, work):
    work = work.resolve()
    if work.is_relative_to(Path(__file__).resolve().parents[2]):
        raise ValueError("Choose a temporary working directory outside the repository.")
    with source.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != ARCHIVE_SHA:
            raise ValueError("Unexpected data archive. Use the documented CC0 release.")
    work.mkdir(mode=0o700, parents=True, exist_ok=True)
    with zipfile.ZipFile(source) as z:
        pairs = {}
        for row in z.read("annotations.txt").decode().splitlines():
            rgb, _, label = row.strip().split(",")
            match = re.fullmatch(r"(\w+)/(\d+)_(\d+)_rgb\.png", rgb)
            if not match or match[1] != label or rgb in pairs:
                raise ValueError("Invalid source annotations")
            pairs[rgb] = (int(match[2]), LABELS.index(label), int(match[3]))
        assert len(pairs) == 30231
        entries = sorted(pairs, key=pairs.get)
        keys = np.array([pairs[p] for p in entries], dtype=np.int32)
        assert set(keys[:, 0]) == set(TRAIN + VALID + TEST)
        images = np.lib.format.open_memmap(work / "rgb.npy", mode="w+", dtype=np.uint8,
                                           shape=(len(entries), SIDE, SIDE, 3))
        for i, name in enumerate(entries):
            img = cv2.imdecode(np.frombuffer(z.read(name), np.uint8), cv2.IMREAD_COLOR)
            images[i] = square(img[:, :, ::-1])
        images.flush()
        np.save(work / "groups.npy", keys, allow_pickle=False)
        for ids in (TRAIN, VALID, TEST):
            print(len(ids), "participants,", int(np.isin(keys[:, 0], ids).sum()), "cropped images")


if __name__ == "__main__":
    args = argparse.ArgumentParser()
    args.add_argument("zip", type=Path)
    args.add_argument("cache", type=Path)
    opts = args.parse_args()
    prepare(opts.zip, opts.cache)
