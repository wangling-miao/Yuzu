"""Make an independent glTF test card. Only generated inside the disposable test directory."""
import json
import struct
import sys
import zlib
from pathlib import Path


def png(bright):
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))

    rows = bytearray()
    for y in range(256):
        rows.append(0)
        for x in range(256):
            # Only a small lower-right swatch is colored. Normalizing UVs to
            # the mesh bounds or flipping V must fail the color assertions.
            colors = [(bright, 28, 32), (20, bright, 46), (38, 57, bright), (bright, bright, 24)]
            region = (x >= 185) + 2 * (y >= 204)
            rows.extend(colors[region] if 155 <= x < 216 and 179 <= y < 230 else (255, 255, 255))
    header = struct.pack(">IIBBBBB", 256, 256, 8, 2, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")


def create(path):
    data = bytearray()
    views, accessors = [], []

    def view(payload):
        data.extend(bytes((-len(data)) % 4))
        views.append(dict(buffer=0, byteOffset=len(data), byteLength=len(payload)))
        data.extend(payload)
        return len(views) - 1

    def stream(items, width=3):
        fmt = "H" if width == 1 else "f"
        payload = struct.pack("<" + fmt * len(items), *items)
        desc = dict(bufferView=view(payload), count=len(items) // width, componentType=5123 if width == 1 else 5126,
                    type={1: "SCALAR", 2: "VEC2", 3: "VEC3"}[width])
        if width == 3:
            desc.update(min=[min(items[i::3]) for i in range(3)], max=[max(items[i::3]) for i in range(3)])
        accessors.append(desc)
        return len(accessors) - 1

    indices = stream([0, 1, 2, 0, 2, 3], 1)
    morph = stream([0, 0, 0, 0, 0, 0, 0, -.18, 0, 0, -.18, 0])
    neutral = stream([0] * 12)
    nodes = [dict(name="head", mesh=0, translation=[0, .63, 0])]
    for side, sign in [("left", 1), ("right", -1)]:
        for n, bone in enumerate(["UpperArm", "LowerArm", "Hand"]):
            nodes.append(dict(name=side + bone, translation=[sign * .6, -.34 * n, 0]))
    primitives, materials, images = [], [], []
    for i, color in enumerate([236, 228]):
        x0, x1 = (-.56, -.03) if i == 0 else (.03, .56)
        images.append(dict(mimeType="image/png", bufferView=view(png(color))))
        pbr = dict(baseColorTexture=dict(index=i))
        if i:
            pbr["baseColorFactor"] = [1, 1, 1, 1]
        materials.append(dict(pbrMetallicRoughness=pbr, doubleSided=True, extensions={"KHR_materials_unlit": {}}))
        for row in range(2):
            y0 = -.99 + row * .55
            y1 = y0 + .50
            u, v = .665 + .12 * i, .85 - .10 * row
            uv = stream([u-.024, v+.021, u+.024, v+.021, u+.024, v-.021, u-.024, v-.021], 2)
            position = stream([x0, y0, 0, x1, y0, 0, x1, y1, 0, x0, y1, 0])
            targets = [dict(POSITION=morph if j == (1-i if row else 2) else neutral) for j in range(3)]
            primitives.append(dict(attributes=dict(POSITION=position, TEXCOORD_0=uv), material=i,
                                   targets=targets, indices=indices))
    mesh = dict(primitives=primitives, extras=dict(targetNames=["blinkLeft", "blinkRight", "jawOpen"]))
    obj = dict(asset=dict(version="2.0", generator="Yuzu test card"), scene=0,
               scenes=[dict(nodes=list(range(len(nodes))))], nodes=nodes, meshes=[mesh], materials=materials,
               extensionsUsed=["KHR_materials_unlit"], textures=[dict(source=i) for i in range(2)],
               images=images, accessors=accessors, bufferViews=views, buffers=[dict(byteLength=len(data))])
    header = json.dumps(obj, separators=(",", ":")).encode()
    header += b" " * (-len(header) % 4)
    data.extend(bytes((-len(data)) % 4))
    glb = struct.pack("<4sIIII", b"glTF", 2, 28 + len(header) + len(data), len(header), 0x4e4f534a)
    path.write_bytes(glb + header + struct.pack("<II", len(data), 0x004e4942) + data)


if __name__ == "__main__":
    create(Path(sys.argv[1]))
