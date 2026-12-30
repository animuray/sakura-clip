# Проверяет, что изображение в кадрах вырезанного клипа побайтно совпадает с исходным (H.265).
# Служебные заголовки VPS/SPS/PPS не сравниваются: Windows повторяет их перед опорными кадрами
import struct, sys
def frames(p):
    d = open(p, "rb").read()
    def boxes(a, b):
        while a + 8 <= b:
            n, t = struct.unpack(">I4s", d[a:a + 8]); h = 8
            if n == 1: n = struct.unpack(">Q", d[a + 8:a + 16])[0]; h = 16
            if n < 8: break
            yield t.decode("latin1"), a + h, a + n
            a += n
    def find(a, b, path):
        for t, x, y in boxes(a, b):
            if t == path[0]:
                if len(path) == 1: yield x, y
                else: yield from find(x, y, path[1:])
    u = lambda o: struct.unpack(">I", d[o:o + 4])[0]
    for a, b in find(0, len(d), ["moov", "trak"]):
        if d[next(find(a, b, ["mdia", "hdlr"]))[0] + 8:][:4] != b"vide": continue
        st = ["mdia", "minf", "stbl"]; z = next(find(a, b, st + ["stsz"]))[0]; n = u(z + 8); size = [u(z + 12 + 4 * i) for i in range(n)]
        co = list(find(a, b, st + ["stco"])); c64 = not co; c = (co or list(find(a, b, st + ["co64"])))[0][0]
        off = [struct.unpack(">Q", d[c + 8 + 8 * i:c + 16 + 8 * i])[0] if c64 else u(c + 8 + 4 * i) for i in range(u(c + 4))]
        s = next(find(a, b, st + ["stsc"]))[0]; e = [(u(s + 8 + 12 * i), u(s + 12 + 12 * i)) for i in range(u(s + 4))]
        k = 0; out = []
        for i, o in enumerate(off):
            per = [x[1] for x in e if x[0] <= i + 1][-1]
            for _ in range(per):
                if k < n: out.append(d[o:o + size[k]]); o += size[k]; k += 1
        ss = list(find(a, b, st + ["stss"]))
        keys = [u(ss[0][0] + 8 + 4 * i) for i in range(u(ss[0][0] + 4))] if ss else None
        return out, keys
def picture(x):
    r = []; o = 0
    while o + 5 <= len(x):
        n = struct.unpack(">I", x[o:o + 4])[0]
        if (x[o + 4] >> 1 & 63) < 32: r.append(x[o + 4:o + 4 + n])
        o += 4 + n
    return r
A, ka = frames(sys.argv[1]); B, kb = frames(sys.argv[2]); A = [picture(x) for x in A]; B = [picture(x) for x in B]
i = next((i for i in range(len(A)) if A[i:i + len(B)] == B), None)
print("source frames", len(A), "cut frames", len(B), "->", f"identical, starts at source frame {i}" if i is not None else "DIFFERENT")
