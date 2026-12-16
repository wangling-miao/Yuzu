"""Build the original Yuzu citrus application icon at standard shell sizes."""
import math
from pathlib import Path
import struct
import sys
import zlib


def color(x,y):
    # Rounded tile, fruit, stem, leaf, eyes and smile in a 64-unit viewbox.
    if math.hypot(max(0,abs(x-32)-18),max(0,abs(y-32)-18))>13.8:
        return None
    ink=(26,66,59)
    fill=(9,109,99)
    if ((x-32)/21)**2+((y-36)/19)**2<1:
        fill=(255,191,66) if y>42 else (255,210,91)
    if ((x-21)/4)**2+((y-25)/2.1)**2<1:
        fill=(255,246,189)
    if ((x-24)/2.2)**2+((y-35)/3.5)**2<1 or ((x-40)/2.2)**2+((y-35)/3.5)**2<1:
        fill=ink
    if abs(x-32)<6 and abs(y-43+.09*(x-32)**2)<1.4:
        fill=ink
    if abs(x-31)<1.7 and 12<y<21:
        fill=ink
    u,v=x-39,y-12
    if ((u*.92-v*.39)/10)**2+((u*.39+v*.92)/4.7)**2<1:
        fill=(163,250,196)
    return fill


def png(size):
    def chunk(kind,data):
        return struct.pack(">I",len(data))+kind+data+struct.pack(">I",zlib.crc32(kind+data))
    buf=bytearray()
    for y in range(size):
        buf.append(0)
        for x in range(size):
            samples=[color((x+(i+.5)/3)*64/size,(y+(j+.5)/3)*64/size) for i in range(3) for j in range(3)]
            visible=[c for c in samples if c]
            if not visible:
                buf.extend([0]*4)
            else:
                buf.extend(round(sum(ch)/len(ch)) for ch in zip(*visible))
                buf.append(round(255*len(visible)/9))
    return b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR",struct.pack(">IIBBBBB",size,size,8,6,0,0,0))+chunk(b"IDAT",zlib.compress(buf))+chunk(b"IEND",b"")


if __name__=="__main__":
    sizes=[16,20,24,32,48,64,128]
    header=bytearray(struct.pack("<HHH",0,1,len(sizes)))
    images=bytearray()
    for n in sizes:
        data=png(n)
        header.extend(struct.pack("<BBBBHHII",n,n,0,0,1,32,len(data),6+16*len(sizes)+len(images)))
        images.extend(data)
    out=Path(sys.argv[1])
    out.parent.mkdir(parents=True,exist_ok=True)
    out.write_bytes(header+images)
