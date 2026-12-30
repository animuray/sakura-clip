# Проверка склейки: python montage.py <куда.mp4> <высота> <к/с> <Мбит/с> <файл[@с-по][*громкость]> ...
import ctypes as C, os, sys, threading, time
E = C.WinDLL(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "engine", "out", "sakura_clip_engine.dll"))
class Piece(C.Structure): _fields_ = [("path", C.c_wchar_p), ("a", C.c_int64), ("b", C.c_int64), ("image", C.c_int32), ("gains", C.c_float * 8)]
class Cfg(C.Structure): _fields_ = [(n, C.c_int32) for n in ("w", "h", "fps", "kbps", "codec")]
IMG = (".png", ".jpg", ".jpeg", ".bmp", ".webp")
def probe(p, jpg=None):
    w, h, a, d = C.c_int32(), C.c_int32(), C.c_int32(), C.c_int64()
    hr = E.EngineProbe(p, int(p.lower().endswith(IMG)), jpg, C.byref(w), C.byref(h), C.byref(d), C.byref(a))
    return hr & 0xffffffff, w.value, h.value, d.value / 1e7, a.value
if __name__ == "__main__":
    dst, h, fps, mbit = sys.argv[1], int(sys.argv[2]), int(sys.argv[3]), float(sys.argv[4]); ps = []
    for s in sys.argv[5:]:
        s, _, vol = s.partition("*"); s, _, cut = s.partition("@"); image = s.lower().endswith(IMG)
        a, b = (map(float, cut.split("-")) if cut else (0, 3 if image else probe(s)[3]))
        ps.append(Piece(s, int(a * 1e7), int(b * 1e7), image, (C.c_float * 8)(float(vol or 1)))); print(os.path.basename(s), "hr %08X %dx%d %.2f с, звук %d" % probe(s), f"кусок {a:.2f}-{b:.2f}")
    r = {}; c = Cfg(h * 16 // 9, h, fps, int(mbit * 1000), 1); t0 = time.time()
    th = threading.Thread(target=lambda: r.update(hr=E.EngineMontage((Piece * len(ps))(*ps), len(ps), C.byref(c), dst, dst + ".jpg") & 0xffffffff)); th.start()
    while th.is_alive(): th.join(.5)
    want = sum(p.b - p.a for p in ps) / 1e7; print("итог hr %08X %dx%d %.2f с, звук %d" % probe(dst), "ждали %.2f с, hr склейки %08X, за %.1f с, %.0f МБ" % (want, r["hr"], time.time() - t0, os.path.getsize(dst) / 1e6 if os.path.exists(dst) else 0))
