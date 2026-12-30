# Переносит отметки моментов из архива Medal в библиотеку Sakura Clip. Программа должна быть закрыта.
import json, os, sys
data = sys.argv[1]; arch = json.load(open(os.path.join(data, "medal-archive.json"), encoding="utf-8")); p = os.path.join(data, "library.json")
lib = json.load(open(p, encoding="utf-8-sig")); clips = marks = 0
for r in arch:
    e = lib.get(r["key"]); b = r.get("bookmarks") or []
    if not e or not b or e.get("Marks"): continue
    end = (e.get("Ms") or 0) / 1000 or 1e9
    m = sorted(({"T": round(x["time"], 2), "N": x["name"], "K": ""} for x in b if 0 <= x.get("time", -1) <= end + 0.5 and x.get("name")), key=lambda x: x["T"])
    if m: e["Marks"] = m; clips += 1; marks += len(m)
json.dump(lib, open(p + ".tmp", "w", encoding="utf-8"), ensure_ascii=False); os.replace(p + ".tmp", p); print("clips", clips, "marks", marks)
