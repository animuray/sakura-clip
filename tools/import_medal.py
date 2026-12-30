# Перенос клипов и скриншотов из Medal в Sakura Clip.
#   import_medal.py plan  <база Medal> <data программы> <папка записей>   показать, что будет сделано
#   import_medal.py move  <база Medal> <data программы> <папка записей>   перенести
#   import_medal.py undo  <data программы>                               вернуть файлы на прежние места
# Файлы не копируются, а переименовываются в пределах диска. Программы Medal и Sakura Clip должны быть закрыты.
import collections, datetime, hashlib, json, os, re, shutil, sqlite3, sys

GAMES = {"Valorant": "VALORANT", "DOTA 2": "Dota 2", "Screen Recording": "Экран"}   # как эти игры называет Sakura Clip

def load(p, default):
    try:
        with open(p, encoding="utf-8-sig") as f: return json.load(f)
    except FileNotFoundError: return default

def save(p, x):
    with open(p + ".tmp", "w", encoding="utf-8") as f: json.dump(x, f, ensure_ascii=False, indent=1)
    os.replace(p + ".tmp", p)

def undo(data):
    a = os.path.join(data, "medal-archive.json"); rows = load(a, []); lib = load(os.path.join(data, "library.json"), {}); n = 0
    for r in rows:
        if os.path.exists(r["new"]) and not os.path.exists(r["old"]):
            os.makedirs(os.path.dirname(r["old"]), exist_ok=True); os.rename(r["new"], r["old"]); lib.pop(r["key"], None); n += 1
    save(os.path.join(data, "library.json"), lib); print("returned", n, "of", len(rows))

def plan(db, folder):
    c = sqlite3.connect(db); rows = []; taken = set(); cats = collections.defaultdict(collections.Counter)
    src = [(r[0], r[1], r[2] or "", r[3] or "", r[4] or "", r[5], json.loads(r[6])) for r in c.execute(
        "select created_at,cast(category_id as text),cast(video_path as text),cast(image_path as text),cast(thumbnail_path as text),cast(remote_content_id as text),json(metadata) from contents order by created_at")]
    game_of = lambda p: os.path.normpath(p).split(os.sep)[-2]
    for _, cat, v, i, *_ in src:
        p = v or i
        if p and os.sep + "Edits" + os.sep not in os.path.normpath(p): cats[cat][game_of(p)] += 1
    for t, cat, v, i, th, remote, m in src:
        old = os.path.normpath(v or i) if (v or i) else ""
        if not old: continue
        edit = os.sep + "Edits" + os.sep in old; g = cats[cat].most_common(1)[0][0] if edit and cats[cat] else game_of(old); g = GAMES.get(g, g)
        kind = "Клипы" if v else "Скриншоты"; ext = os.path.splitext(old)[1].lower()
        base = f"{g} {datetime.datetime.fromtimestamp(t):%Y-%m-%d %H-%M-%S}" + (" отрезок" if edit else ""); name = base + ext; k = 2
        while (new := os.path.join(folder, kind, g, name)).lower() in taken or os.path.exists(new): name = f"{base} ({k}){ext}"; k += 1
        taken.add(new.lower()); title = re.sub(r"^\s*-\s*", "", m.get("title") or "").strip()
        if title.lower() == "untitled" or re.fullmatch(r".* Trimmed Clip \d+", title): title = ""
        names = [a.get("title") for a in m.get("audioStreams", [])]
        rows.append({"old": old, "new": new, "key": "\\".join([kind, g, name]).lower(), "created": t, "game": g, "video": bool(v), "size": os.path.getsize(old), "title": title, "fav": bool(m.get("isFavorited")),
                     "tracks": [15, 7, 8] if len(names) == 3 else [15], "thumb": th, "collections": [x["name"] for x in m.get("collections", [])], "tags": m.get("tags"), "bookmarks": m.get("bookmarks"), "medalId": remote})
    return rows

def main():
    if sys.argv[1] == "undo": return undo(sys.argv[2])
    db, data, folder = sys.argv[2:5]; rows = plan(db, folder)
    by = collections.Counter((os.path.dirname(r["new"])[len(folder) + 1:]) for r in rows)
    print("files", len(rows), "GB", round(sum(r["size"] for r in rows) / 2**30, 2), dict(by))
    print("titled", sum(bool(r["title"]) for r in rows), "fav", sum(r["fav"] for r in rows), "3 tracks", sum(r["tracks"] == [15, 7, 8] for r in rows), "in collections", collections.Counter(x for r in rows for x in r["collections"]))
    print("same disk:", all(os.path.splitdrive(r["old"])[0].lower() == os.path.splitdrive(folder)[0].lower() for r in rows), "ext", collections.Counter(os.path.splitext(r["new"])[1] for r in rows)); print("examples:", *[r["old"][-52:] + "  ->  " + r["new"][-62:] for r in rows[::60]], sep="\n  ")
    if sys.argv[1] != "move": return
    arch = os.path.join(data, "medal-archive.json"); assert not os.path.exists(arch), "already imported"
    save(arch, rows)   # сначала список для отката, потом файлы
    lib = load(os.path.join(data, "library.json"), {}); os.makedirs(os.path.join(data, "thumbs"), exist_ok=True); n = 0
    for r in rows:
        os.makedirs(os.path.dirname(r["new"]), exist_ok=True); os.rename(r["old"], r["new"]); n += 1
        if r["video"] or r["fav"]: lib[r["key"]] = {"Fav": r["fav"], "Ms": 0, "Size": 0, "Tracks": r["tracks"] if r["video"] else None, "Title": r["title"] or None}
        if r["video"] and r["thumb"] and os.path.exists(r["thumb"]): shutil.copyfile(r["thumb"], os.path.join(data, "thumbs", hashlib.sha1(r["key"].encode("utf-8")).hexdigest().upper()[:20] + ".jpg"))
    save(os.path.join(data, "library.json"), lib)
    albums = load(os.path.join(data, "albums.json"), [])
    for name in sorted({x for r in rows for x in r["collections"]}):   # альбомы Medal: локальные клипы из них
        keys = [r["key"] for r in rows if name in r["collections"]]
        if keys and not any(a["Name"] == name for a in albums): albums.append({"Id": hashlib.md5(name.encode()).hexdigest(), "Name": name, "Items": keys})
    save(os.path.join(data, "albums.json"), albums); print("moved", n)

main()
