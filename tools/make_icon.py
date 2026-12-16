"""Rasterize the original two-path Yuzu SVG. Standard library, no installed fonts."""
from __future__ import annotations
import argparse
import math
from pathlib import Path
import re
import struct
import xml.etree.ElementTree as ET
import zlib

ROOT = Path(__file__).resolve().parents[1] / "assets"
SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)


def boundaries(d):
    # The source uses only absolute moves and cubic Bezier contours.
    tokens = iter(d.split())
    for op in tokens:
        if op == "M":
            first = last = (float(next(tokens)), float(next(tokens)))
        elif op == "C":
            start = last
            a, b, end = [(float(next(tokens)), float(next(tokens))) for _ in range(3)]
            for i in range(1, 65):
                t = i / 64
                u = 1-t
                q = tuple(u**3*p+3*u*u*t*w+3*u*t*t*y+t**3*z for p,w,y,z in zip(start,a,b,end))
                yield last, q
                last = q
        elif op == "Z":
            yield last, first
        else:
            raise ValueError(f"Unexpected SVG instruction {op}")


def paths():
    root = ET.parse(ROOT / "yuzu.svg").getroot()
    assert root.attrib == {"viewBox": "0 0 64 64", "fill-rule": "evenodd"}
    for p in root.findall("{http://www.w3.org/2000/svg}path"):
        assert re.fullmatch(r"#[a-fA-F0-9]{6}", p.get("fill"))
        yield bytes.fromhex(p.get("fill")[1:]), list(boundaries(p.get("d")))


def raster(size):
    # Coverage on an 8 x 8 sub-pixel grid, RGB is straight (not pre-multiplied).
    ss = 8
    n = size*ss
    grid = bytearray(n*n)
    colors = [bytes(3)]
    for index, (rgb, edges) in enumerate(paths(), start=1):
        colors.append(rgb)
        for row in range(n):
            y = (row+.5)*64/n
            crossings = sorted(x1+(x2-x1)*(y-y1)/(y2-y1) for (x1,y1),(x2,y2) in edges
                               if (y1<=y<y2) or (y2<=y<y1))
            assert len(crossings)%2 == 0
            for start, stop in zip(crossings[::2], crossings[1::2]):
                i = row*n+math.ceil(start*n/64-.5)
                j = row*n+math.ceil(stop*n/64-.5)
                grid[i:j] = bytes([index])*(j-i)
    result = bytearray()
    for y in range(0,n,ss):
        for x in range(0,n,ss):
            samples = b"".join(grid[i*n+x:i*n+x+ss] for i in range(y,y+ss))
            count = ss*ss-samples.count(0)
            if not count:
                result.extend(bytes(4))
                continue
            cnt = [samples.count(i) for i in range(len(colors))]
            result.extend(round(sum(freq*rgb[c] for freq,rgb in zip(cnt,colors))/count) for c in range(3))
            result.append(round(count*255/(ss*ss)))
    return result


def png(size):
    def chunk(kind,data):
        return struct.pack(">I",len(data))+kind+data+struct.pack(">I",zlib.crc32(kind+data))
    px = raster(size)
    buf = b"".join(b"\0"+px[i:i+4*size] for i in range(0,len(px),4*size))
    data = zlib.compress(buf,9)
    return (b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR",struct.pack(">IIBBBBB",size,size,8,6,0,0,0))
            +chunk(b"IDAT",data)+chunk(b"IEND",b""))


def same_image(saved, expected):
    # zlib versions can choose different encodings of the same pixel rows.
    def unpack(raw):
        assert raw[37:41]==b"IDAT"
        size = int.from_bytes(raw[33:37],"big")
        assert int.from_bytes(raw[41+size:45+size],"big") == zlib.crc32(raw[37:41+size])
        return raw[:33], zlib.decompress(raw[41:41+size]), raw[45+size:]
    return unpack(saved)==unpack(expected)


def assets(update=False):
    header = bytearray(struct.pack("<HHH",0,1,len(SIZES)))
    images = bytearray()
    for n in SIZES:
        data = png(n)
        name = f"yuzu-{n}.png"
        if not update:
            saved = (ROOT / name).read_bytes()
            if same_image(saved,data):
                data = saved
        yield name, data
        header.extend(struct.pack("<BBBBHHII",n%256,n%256,0,0,1,32,len(data),6+16*len(SIZES)+len(images)))
        images.extend(data)
    yield "yuzu.ico", header+images


if __name__ == "__main__":
    cli = argparse.ArgumentParser()
    cli.add_argument("output", type=Path, nargs="?")
    cli.add_argument("--write", action="store_true", help="Update the checked-in PNG and ICO files from the SVG.")
    args = cli.parse_args()
    for name, data in assets(args.write):
        path = ROOT / name
        if args.write:
            path.write_bytes(data)
        elif not path.is_file() or data!=path.read_bytes():
            raise ValueError(f"Run python tools/make_icon.py --write to regenerate {name}")
        if args.output and name=="yuzu.ico":
            args.output.parent.mkdir(parents=True, exist_ok=True)
            args.output.write_bytes(data)
    print("PASS SVG, PNG and ICO ("+", ".join(map(str,SIZES))+" px)")
