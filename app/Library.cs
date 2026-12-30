using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SakuraClip;

public sealed class Day { public required string Title { get; init; } public string Games { get; set; } = ""; }

public sealed class MediaItem : INotifyPropertyChanged
{
    public required string Path { get; init; }
    public required string Game { get; init; }
    public required bool IsClip { get; init; }
    public DateTime Date { get; init; }
    public long Size { get; init; }
    public int Ms { get; set; }
    public int[]? Tracks { get; init; }   // из чего состоит каждая звуковая дорожка
    public string Title { get; init; } = "";   // название момента, если есть
    public List<Mark> Marks { get; init; } = [];
    public string Heading => Title.Length > 0 ? Title : Game;
    public string CardInfo => Title.Length > 0 ? $"{Game}  ·  {Info}" : Info;
    public string Key => Library.Key(Path);
    public Day? Day { get; set; }
    bool fav; public bool Fav { get => fav; set { fav = value; Raise(nameof(Fav)); } }
    ImageSource? image; bool asked;
    static readonly SemaphoreSlim gate = new(3), make = new(1);
    // Картинка грузится только когда карточка появилась на экране
    public ImageSource? Image { get { if (!asked) { asked = true; Load(); } return image; } }
    async void Load()
    {
        if (IsClip && (Ms == 0 || !File.Exists(Library.ThumbPath(Path))))   // у видео из других папок картинки ещё нет, а у записей OBS в заголовке нет и длины
        {
            await make.WaitAsync(); try { int ms = await Task.Run(() => Library.MakeThumb(Path)); if (Ms == 0 && ms > 0) { Ms = ms; Library.SetMs(this); Raise(nameof(Length)); Raise(nameof(HasLength)); } } finally { make.Release(); }
        }
        await gate.WaitAsync();
        try { image = await Task.Run(() => Library.Thumb(IsClip ? Library.ThumbPath(Path) : Path)); } finally { gate.Release(); }
        Raise(nameof(Image));
    }
    public string Time => Date.ToString("HH:mm");
    public string Length => IsClip && Ms > 0 ? $"{Ms / 60000}:{Ms / 1000 % 60:00}" : "";
    public bool HasLength => Length.Length > 0;
    public string SizeText => Library.Bytes(Size);
    public string Info => $"{Time}  ·  {SizeText}";
    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new(n));
}

public static class Library
{
    sealed class Meta { public bool Fav { get; set; } public int Ms { get; set; } public long Size { get; set; } public int[]? Tracks { get; set; } public string? Title { get; set; } public List<Mark>? Marks { get; set; } }
    static readonly object L = new(); static Dictionary<string, Meta>? meta;
    static string MetaPath => Path.Combine(Settings.DataDir, "library.json");
    static Dictionary<string, Meta> M { get { if (meta != null) return meta; try { meta = JsonSerializer.Deserialize<Dictionary<string, Meta>>(File.ReadAllText(MetaPath)); } catch { } return meta ??= []; } }
    static void SaveMeta() { try { var t = MetaPath + ".tmp"; File.WriteAllText(t, JsonSerializer.Serialize(M)); File.Move(t, MetaPath, true); } catch (Exception e) { Log.Write("Библиотека не сохранена: " + e.Message); } }

    // Ключ не зависит от того, где лежит папка с записями: «Клипы\Игра\файл»
    public static string Key(string p) => string.Join('\\', p.Split('\\').TakeLast(3)).ToLowerInvariant();
    public static string ThumbFor(string key) => Path.Combine(Settings.DataDir, "thumbs", Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..20] + ".jpg");
    public static string ThumbPath(string clip) => ThumbFor(Key(clip));
    public static string IconPath(string game) => Path.Combine(Settings.DataDir, "icons", game + ".png");
    public static void SetMs(MediaItem i) { lock (L) { if (M.TryGetValue(i.Key, out var m)) { m.Ms = i.Ms; SaveMeta(); } } }
    public static int MakeThumb(string clip)   // заодно длина видео
    {
        var to = ThumbPath(clip); var tmp = to + ".new.jpg"; long d = 0; try { Directory.CreateDirectory(Path.GetDirectoryName(to)!); if (Engine.EngineProbe(clip, 0, tmp, out _, out _, out d, out _) >= 0 && File.Exists(tmp)) File.Move(tmp, to, true); } catch (Exception e) { Log.Write("Картинка клипа не сделана: " + e.Message); } return (int)(d / 10000);
    }
    public static void SetFav(MediaItem i, bool v) { lock (L) { if (!M.TryGetValue(Key(i.Path), out var m)) M[Key(i.Path)] = m = new() { Ms = i.Ms, Size = i.Size }; m.Fav = v; SaveMeta(); } i.Fav = v; }
    public static void SetTracks(string path, string layout, string title = "", List<Mark>? marks = null)
    {
        var t = layout.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray(); if (t.Length == 0 && title.Length == 0 && marks is not { Count: > 0 }) return;
        lock (L) { M[Key(path)] = new() { Tracks = t.Length > 0 ? t : null, Title = title.Length > 0 ? title : null, Marks = marks is { Count: > 0 } ? marks : null }; SaveMeta(); }   // размер и длину допишет библиотека
    }
    // Обрезанный файл встаёт на место прежнего. Прежний сначала переименовывается, чтобы в корзине было понятно, что это, и чтобы его можно было вернуть рядом с новым
    public static void Replace(MediaItem i, string part, string thumb, int[]? tracks, List<Mark> marks)
    {
        var f = new FileInfo(i.Path); DateTime made = f.CreationTimeUtc, wrote = f.LastWriteTimeUtc; var old = Recorder.Unique(Path.GetDirectoryName(i.Path)!, Path.GetFileNameWithoutExtension(i.Path) + " до обрезки", ".mp4");
        for (int k = 0; ; k++) try { File.Move(i.Path, old); break; } catch (IOException) when (k < 20) { Thread.Sleep(100); }   // просмотр ещё отпускает файл
        try { File.Move(part, i.Path); } catch { File.Move(old, i.Path); throw; }
        lock (L) { M.TryGetValue(i.Key, out var m); M[i.Key] = new() { Fav = m?.Fav ?? i.Fav, Title = m?.Title, Tracks = tracks, Marks = marks.Count > 0 ? marks : null }; SaveMeta(); }
        // по дате клип стоит в списке, поэтому она остаётся прежней
        try { File.SetCreationTimeUtc(i.Path, made); File.SetLastWriteTimeUtc(i.Path, wrote); } catch (Exception e) { Log.Write("Дата клипа не сохранилась: " + e.Message); }
        try { if (File.Exists(thumb)) File.Move(thumb, ThumbPath(i.Path), true); } catch { }
        try { Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(old, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); } catch (Exception e) { Log.Write("Прежний файл остался на диске: " + old + ". " + e.Message); }
    }
    public static void Forget(MediaItem i) { Albums.Drop(i.Key); lock (L) { M.Remove(Key(i.Path)); SaveMeta(); } try { if (i.IsClip) File.Delete(ThumbPath(i.Path)); } catch { } }
    public static string Bytes(long s) => s >= 1L << 30 ? $"{s / (double)(1 << 30):0.0} ГБ" : s >= 1 << 20 ? $"{s >> 20} МБ" : $"{Math.Max(1, s >> 10)} КБ";

    public static List<MediaItem> Load(string folder)
    {
        var r = new List<MediaItem>(); bool changed = false;
        lock (L)
        {
            foreach (bool clips in new[] { true, false })
            {
                var root = Path.Combine(folder, clips ? "Клипы" : "Скриншоты"); if (!Directory.Exists(root)) continue;
                foreach (var d in new DirectoryInfo(root).EnumerateDirectories())
                    foreach (var f in d.EnumerateFiles(clips ? "*.mp4" : "*.png"))
                    {
                        if (f.Name.EndsWith(".part.mp4", StringComparison.OrdinalIgnoreCase)) continue;
                        M.TryGetValue(Key(f.FullName), out var m);
                        if (clips && (m == null || m.Size != f.Length)) { m = new() { Fav = m?.Fav ?? false, Tracks = m?.Tracks, Title = m?.Title, Marks = m?.Marks, Size = f.Length, Ms = Duration(f.FullName) }; M[Key(f.FullName)] = m; changed = true; }
                        r.Add(new() { Path = f.FullName, Game = d.Name, IsClip = clips, Date = f.CreationTime, Size = f.Length, Ms = m?.Ms ?? 0, Fav = m?.Fav ?? false, Tracks = m?.Tracks, Title = m?.Title ?? "", Marks = m?.Marks ?? [] });
                    }
            }
            // видео из других папок
            var known = r.Select(i => i.Game).Distinct().ToList();
            foreach (var f in Folders.Files(folder))
            {
                bool clip = f.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase); if (f.Name.EndsWith(".part.mp4", StringComparison.OrdinalIgnoreCase)) continue; var key = Key(f.FullName); M.TryGetValue(key, out var m);
                if (clip && (m == null || m.Size != f.Length)) { m = new() { Fav = m?.Fav ?? false, Tracks = m?.Tracks, Title = m?.Title, Marks = m?.Marks, Size = f.Length, Ms = Duration(f.FullName) }; M[key] = m; changed = true; }
                var game = Folders.Game(f, known); if (!known.Contains(game)) known.Add(game);
                r.Add(new() { Path = f.FullName, Game = game, IsClip = clip, Date = f.CreationTime, Size = f.Length, Ms = m?.Ms ?? 0, Fav = m?.Fav ?? false, Tracks = m?.Tracks, Title = m?.Title ?? "", Marks = m?.Marks ?? [] });
            }
            if (changed) SaveMeta();
        }
        r.Sort((a, b) => b.Date.CompareTo(a.Date));
        return r;
    }
    public static void GroupByDay(List<MediaItem> items)
    {
        foreach (var g in items.GroupBy(i => i.Date.Date))
        {
            var t = g.Key == DateTime.Today ? "Сегодня" : g.Key == DateTime.Today.AddDays(-1) ? "Вчера" : g.Key.Year == DateTime.Today.Year ? g.Key.ToString("d MMMM") : g.Key.ToString("d MMMM yyyy");
            var d = new Day { Title = t, Games = string.Join(", ", g.Select(i => i.Game).Distinct().Take(4)) }; foreach (var i in g) i.Day = d;
        }
    }
    // Длительность из заголовка MP4, без декодирования
    static int Duration(string p)
    {
        try
        {
            using var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); var h = new byte[16]; long o = 0;
            static long U32(byte[] b, int i) => ((long)b[i] << 24) | ((long)b[i + 1] << 16) | ((long)b[i + 2] << 8) | b[i + 3];
            while (o + 16 <= f.Length)
            {
                f.Position = o; f.ReadExactly(h); long n = U32(h, 0); int hd = 8; if (n == 1) { n = (U32(h, 8) << 32) | U32(h, 12); hd = 16; }
                if (n < 8) break;
                if (h[4] == 'm' && h[5] == 'o' && h[6] == 'o' && h[7] == 'v')
                {
                    var b = new byte[48]; f.Position = o + hd; f.ReadExactly(b);
                    if (b[4] != 'm' || b[5] != 'v') return 0;
                    return b[8] == 0 ? (int)(U32(b, 24) * 1000 / Math.Max(1, U32(b, 20))) : (int)(((U32(b, 32) << 32) | U32(b, 36)) * 1000 / Math.Max(1, U32(b, 28)));
                }
                o += n;
            }
        }
        catch { }
        return 0;
    }
    // Сколько звуковых дорожек в файле: для клипов, записанных до появления отдельных дорожек
    public static int CountAudio(string p) { try { int n = 0; var d = Moov(p); if (d != null) for (int i = 0; i + 4 <= d.Length; i++) if (d[i] == 's' && d[i + 1] == 'o' && d[i + 2] == 'u' && d[i + 3] == 'n' && i > 12 && d[i - 12] == 'h' && d[i - 11] == 'd' && d[i - 10] == 'l' && d[i - 9] == 'r') n++; return n; } catch { return 0; } }
    static long BE(byte[] b, int i) => ((long)b[i] << 24) | ((long)b[i + 1] << 16) | ((long)b[i + 2] << 8) | b[i + 3];
    static byte[]? Moov(string p)
    {
        using var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); var h = new byte[16]; long o = 0;
        while (o + 16 <= f.Length)
        {
            f.Position = o; f.ReadExactly(h); long n = BE(h, 0); int hd = 8; if (n == 1) { n = (BE(h, 8) << 32) | BE(h, 12); hd = 16; }
            if (n < 8) break;
            if (Encoding.ASCII.GetString(h, 4, 4) == "moov") { var d = new byte[n - hd]; f.Position = o + hd; f.ReadExactly(d); return d; }
            o += n;
        }
        return null;
    }
    // Секунды опорных кадров: только с них можно начать отрезок без пережатия
    public static double[] Keyframes(string p)
    {
        try
        {
            var d = Moov(p); if (d == null) return [];
            IEnumerable<(int, int)> Find(int a, int b, params string[] path)
            {
                while (a + 8 <= b)
                {
                    int n = (int)BE(d, a); if (n < 8 || a + n > b) yield break;
                    if (Encoding.ASCII.GetString(d, a + 4, 4) == path[0]) { if (path.Length == 1) yield return (a + 8, a + n); else foreach (var x in Find(a + 8, a + n, path[1..])) yield return x; }
                    a += n;
                }
            }
            foreach (var (a, b) in Find(0, d.Length, "trak"))
            {
                if (Encoding.ASCII.GetString(d, Find(a, b, "mdia", "hdlr").First().Item1 + 8, 4) != "vide") continue;
                int m = Find(a, b, "mdia", "mdhd").First().Item1; double scale = BE(d, m + (d[m] == 0 ? 12 : 20));
                var ss = Find(a, b, "mdia", "minf", "stbl", "stss").ToList(); if (ss.Count == 0 || BE(d, ss[0].Item1 + 4) == 0) { var h = Find(a, b, "tkhd").First().Item1; return Fragments(p, (int)BE(d, h + (d[h] == 0 ? 12 : 20)), scale); }
                int s = ss[0].Item1, tt = Find(a, b, "mdia", "minf", "stbl", "stts").First().Item1; var want = Enumerable.Range(0, (int)BE(d, s + 4)).Select(i => BE(d, s + 8 + 4 * i) - 1).ToArray();
                var r = new List<double>(); long sample = 0, time = 0; int k = 0;
                for (int i = 0, n = (int)BE(d, tt + 4); i < n && k < want.Length; i++)
                {
                    long c = BE(d, tt + 8 + 8 * i), dt = BE(d, tt + 12 + 8 * i);
                    while (k < want.Length && want[k] < sample + c) r.Add((time + (want[k++] - sample) * dt) / scale);
                    sample += c; time += c * dt;
                }
                return [.. r];
            }
        }
        catch (Exception e) { Log.Write("Опорные кадры не прочитаны: " + e.Message); }
        return [];
    }
    // Записи OBS бывают из отдельных кусков: каждый начинается с опорного кадра, а время записано в его заголовке
    static double[] Fragments(string p, int track, double scale)
    {
        using var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096); var h = new byte[16]; long o = 0; var r = new List<double>();
        while (o + 16 <= f.Length)
        {
            f.Position = o; f.ReadExactly(h); long n = BE(h, 0); int hd = 8; if (n == 1) { n = (BE(h, 8) << 32) | BE(h, 12); hd = 16; } if (n < 8) break;
            if (Encoding.ASCII.GetString(h, 4, 4) == "moof" && n < 50_000_000)
            {
                var d = new byte[n - hd]; f.Position = o + hd; f.ReadExactly(d);
                for (int a = 0; a + 8 <= d.Length;)
                {
                    int k = (int)BE(d, a); if (k < 8) break; if (Encoding.ASCII.GetString(d, a + 4, 4) != "traf") { a += k; continue; } bool mine = false; long at = -1, shift = 0; bool seen = false;
                    for (int b = a + 8; b + 8 <= a + k;)
                    {
                        int q = (int)BE(d, b); if (q < 8) break; var t = Encoding.ASCII.GetString(d, b + 4, 4); int x = b + 8;
                        if (t == "tfhd") mine = BE(d, x + 4) == track; else if (t == "tfdt") at = d[x] == 0 ? BE(d, x + 4) : (BE(d, x + 4) << 32) | BE(d, x + 8);
                        else if (t == "trun" && !seen && BE(d, x + 4) > 0) { seen = true; int fl = (int)BE(d, x) & 0xFFFFFF, y = x + 8 + ((fl & 1) != 0 ? 4 : 0) + ((fl & 4) != 0 ? 4 : 0) + ((fl & 0x100) != 0 ? 4 : 0) + ((fl & 0x200) != 0 ? 4 : 0) + ((fl & 0x400) != 0 ? 4 : 0); if ((fl & 0x800) != 0) shift = (int)BE(d, y); }
                        b += q;
                    }
                    if (mine && at >= 0) r.Add((at + shift) / scale); a += k;
                }
            }
            o += n;
        }
        if (r.Count > 0 && r[0] is > 0 and < 0.2) { double z = r[0]; for (int i = 0; i < r.Count; i++) r[i] -= z; }   // запись начинается с нуля
        return [.. r];
    }
    public static ImageSource? Thumb(string p, int width = 440)
    {
        try
        {
            if (!File.Exists(p)) return null;
            var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.IgnoreImageCache;
            if (width > 0) b.DecodePixelWidth = width; b.UriSource = new Uri(p); b.EndInit(); b.Freeze(); return b;
        }
        catch { return null; }
    }
    public static void SaveIcon(string game, string exe)
    {
        try
        {
            var p = IconPath(game); if (File.Exists(p)) return; Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            using var i = System.Drawing.Icon.ExtractIcon(exe, 0, 48) ?? System.Drawing.Icon.ExtractAssociatedIcon(exe); if (i == null) return;
            using var b = i.ToBitmap(); b.Save(p, System.Drawing.Imaging.ImageFormat.Png);
        }
        catch (Exception e) { Log.Write("Значок игры не получен: " + e.Message); }
    }
}
