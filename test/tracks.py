# Показывает дорожки MP4 в том порядке, в котором они записаны в файле
import struct, sys

d = open(sys.argv[1], "rb").read()

def boxes(a, b):
    while a + 8 <= b:
        n, t = struct.unpack(">I4s", d[a:a + 8]); h = 8
        if n == 1:
            n = struct.unpack(">Q", d[a + 8:a + 16])[0]; h = 16
        if n < 8:
            break
        yield t.decode("latin1"), a + h, a + n
        a += n

def find(a, b, path):
    for t, x, y in boxes(a, b):
        if t == path[0]:
            if len(path) == 1:
                yield x, y
            else:
                yield from find(x, y, path[1:])

print("boxes:", [t for t, _, _ in boxes(0, len(d))])
for a, b in find(0, len(d), ["moov", "trak"]):
    kh = next(find(a, b, ["tkhd"]))[0]
    hd = next(find(a, b, ["mdia", "hdlr"]))[0]
    sz = next(find(a, b, ["mdia", "minf", "stbl", "stsz"]))
    sd = next(find(a, b, ["mdia", "minf", "stbl", "stsd"]))[0]
    n = struct.unpack(">I", d[sz[0] + 8:sz[0] + 12])[0]
    sizes = struct.unpack(f">{n}I", d[sz[0] + 12:sz[0] + 12 + 4 * n]) if struct.unpack(">I", d[sz[0] + 4:sz[0] + 8])[0] == 0 else [0]
    print(d[hd + 8:hd + 12].decode(), d[sd + 12:sd + 16].decode(), "id", struct.unpack(">I", d[kh + (12 if d[kh] == 0 else 20):][:4])[0], "tkhd dur", struct.unpack(">I", d[kh + 20:kh + 24])[0] if d[kh] == 0 else struct.unpack(">Q", d[kh + 28:kh + 36])[0], "elst", len(list(find(a, b, ["edts", "elst"]))), "flags", d[kh + 3], "samples", n, "avg bytes", sum(sizes) // max(1, len(sizes)))
    tt = next(find(a, b, ["mdia", "minf", "stbl", "stts"]))[0]; k = struct.unpack(">I", d[tt + 4:tt + 8])[0]
    e = [struct.unpack(">II", d[tt + 8 + 8 * i:tt + 16 + 8 * i]) for i in range(k)]; print("   time runs", e[:4], "..." if k > 4 else "")
