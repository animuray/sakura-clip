# Проверка вырезания середины: python cut.py <исходный.mp4> <куда.mp4> <с-по,с-по> [громкости 1,0,0.5 или все]
# Сверяет каждый кадр результата с тем кадром исходного, который должен быть на этом месте
import ctypes as C, os, subprocess, sys
import cv2, numpy as np
D = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "engine", "out"); E = C.WinDLL(os.path.join(D, "sakura_clip_engine.dll")); PROBE = os.path.abspath(os.path.join(D, "probe.exe"))
packets = lambda f: [tuple(map(int, l.split())) for l in subprocess.run([PROBE, "packets", f], capture_output=True, text=True).stdout.splitlines() if l[:1].isdigit()]
def frames(f):
    c = cv2.VideoCapture(f); r = []
    while True:
        ok, x = c.read()
        if not ok: return np.array(r, dtype=np.int16)
        r.append(cv2.resize(x, (96, 54), interpolation=cv2.INTER_AREA))
def pcm(f, i):
    subprocess.run([PROBE, "pcm", f, f + ".raw", str(i)])
    if not os.path.exists(f + ".raw"): return []
    x = np.fromfile(f + ".raw", "<i2").reshape(-1, 2).mean(1); os.remove(f + ".raw"); return x
src, dst = sys.argv[1:3]; cuts = [tuple(map(float, r.split("-"))) for r in sys.argv[3].split(",")]; g = None if len(sys.argv) < 5 or sys.argv[4] == "все" else [float(x) for x in sys.argv[4].split(",")]
a = (C.c_int64 * (2 * len(cuts)))(*[int(x * 1e7) for r in cuts for x in r]); hr = E.EngineCut(C.c_wchar_p(src), C.c_wchar_p(dst), a, len(cuts), (C.c_float * 8)(*g) if g else None, 8 if g else -1, C.c_wchar_p(""))
ps, po = packets(src), packets(dst); ts, to = sorted(p[0] for p in ps), sorted(p[0] for p in po); keys = sorted(p[0] for p in ps if p[2]); want, starts, at = [], [], to[0]
for n, (x, y) in enumerate(cuts):
    k = max([q for q in keys if q <= x * 1e7 + (1200000 if n else 10000)] or [keys[0]]); starts.append((at, k)); order = []
    for p in (p for p in ps[[q[0] for q in ps].index(k):]):
        if p[0] >= y * 1e7: break
        if p[0] >= k: order.append(p[0])
    want += sorted(order); at += max(order) - k + (ts[1] - ts[0])
print(f"{os.path.basename(src)}: hr {hr & 0xffffffff:08X}, кадров {len(to)}, ждали {len(want)}, длина {to[-1] / 1e7:.2f} с, самый большой шаг {max(b - a for a, b in zip(to, to[1:])) / 1e4:.0f} мс (в исходном {max(b - a for a, b in zip(ts, ts[1:])) / 1e4:.0f}), куски начались с {[round(k / 1e7, 3) for _, k in starts]}")
fs, fo = frames(src), frames(dst); idx = {t: i for i, t in enumerate(ts)}; m = min(len(fo), len(want)); d = [float(np.abs(fo[i] - fs[idx[want[i]]]).mean()) for i in range(m)]
print(f"  раскодировано {len(fo)} из {len(to)}; отличие кадров от исходных: среднее {np.mean(d):.3f}, худшее {max(d):.3f}")
for i in range(3 if g is None else 1):
    x = pcm(dst, i) if os.path.exists(dst) else []
    if not len(x): break
    if g and sum(v > 0 for v in g) > 1: print(f"  звук сложен, длина {len(x) / 48000:.2f} с"); break
    s = pcm(src, i if g is None else 0); r = []
    for (o, k), (c0, c1) in zip(starts, cuts):
        A = x[int(o * 48e-4) + 12000:][:48000 * 3]; b0 = max(0, int(k * 48e-4)); B = s[b0:b0 + 48000 * 4]
        if len(A) < 9600 or np.abs(A).max() < 30: r.append("тишина"); continue
        n = len(A) + len(B); q = np.fft.irfft(np.fft.rfft(B, n) * np.conj(np.fft.rfft(A, n)), n); r.append(f"{(12000 - int(np.argmax(q[:len(B)]))) / 48:.1f} мс")
    print(f"  дорожка {i}: длина {len(x) / 48000:.2f} с, сдвиг звука по кускам {r}")
