using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using System.Threading.Tasks;
using System.Windows.Media;

namespace SakuraClip;

// Кусок монтажа: часть клипа, видео из материалов или картинка. Сам файл не меняется, запоминаются только границы
public sealed class Piece : INotifyPropertyChanged
{
    public string Path { get; set; } = ""; public string Name { get; set; } = "";
    public bool Image { get; set; } public bool Asset { get; set; }   // картинка; из материалов, а не из клипов
    public double From { get; set; } public double To { get; set; } public double Length { get; set; } public double Volume { get; set; } = 1;
    public int Lines { get; set; }   // высота картинки в файле, 0 = ещё не узнали
    [JsonIgnore] public double Span => Math.Max(0, To - From);
    [JsonIgnore] public int N { get; set; }
    [JsonIgnore] public bool Chosen { get; set; }
    [JsonIgnore] public bool Missing { get; set; }
    [JsonIgnore] public string Time => Span < 9.95 ? $"{Span:0.0} с" : Montage.T(Span);
    [JsonIgnore] public string Label => Missing ? "Файл не найден" : Name;
    [JsonIgnore] public ImageSource? Thumb { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Raise() => PropertyChanged?.Invoke(this, new(null));
    public Piece Copy() => (Piece)MemberwiseClone();
}
// Файл из галереи материалов: переходы, заставки, картинки
public sealed class AssetInfo { public long Size { get; set; } public double Length { get; set; } }
public sealed class Asset
{
    public required string Path { get; init; } public required bool Image { get; init; } public double Length { get; init; } public ImageSource? Thumb { get; init; }
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path); public string Time => Image ? "фото" : Length < 10 ? $"{Length:0.0} с" : Montage.T(Length);
}
// Готовое видео и клипы, из которых оно собрано
public sealed class Film
{
    public string File { get; set; } = ""; public DateTime Date { get; set; } public double Length { get; set; } public List<string> Clips { get; set; } = []; public bool Asked { get; set; }
    [JsonIgnore] public string Path => System.IO.Path.Combine(Montage.FilmDir, File);
    [JsonIgnore] public string Name => System.IO.Path.GetFileNameWithoutExtension(File);
    [JsonIgnore] public long Size { get { try { return new FileInfo(Path).Length; } catch { return 0; } } }
    [JsonIgnore] public string Time => Montage.T(Length);
    [JsonIgnore] public string Info => $"{Date:d MMMM}  ·  {Library.Bytes(Size)}";
    [JsonIgnore] public ImageSource? Thumb => Library.Thumb(Montage.ThumbOf(Path));
}

public static class Montage
{
    sealed class State { public List<Piece> Pieces { get; set; } = []; public int Height { get; set; } = 1080; public double PickWidth { get; set; } = 314; public int Mbit { get; set; } = 14; public List<Film> Films { get; set; } = []; public Dictionary<string, AssetInfo> Assets { get; set; } = []; }
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    static string FilePath => Path.Combine(Settings.DataDir, "montage.json");
    static State? state;
    static State S { get { if (state != null) return state; try { state = JsonSerializer.Deserialize<State>(File.ReadAllText(FilePath)); } catch (Exception e) { if (File.Exists(FilePath)) { Log.Write("Монтаж не прочитан: " + e.Message); try { File.Copy(FilePath, FilePath + ".bad", true); } catch { } } } return state ??= new(); } }
    public static void Save() { try { var t = FilePath + ".tmp"; File.WriteAllText(t, JsonSerializer.Serialize(S, Json)); File.Move(t, FilePath, true); } catch (Exception e) { Log.Write("Монтаж не сохранён: " + e.Message); } }

    public static List<Piece> Pieces { get => S.Pieces; set => S.Pieces = value; }
    public static int Height { get => S.Height; set => S.Height = value; }
    public static int Mbit { get => S.Mbit; set => S.Mbit = value; }
    public static double PickWidth { get => S.PickWidth; set => S.PickWidth = value; }
    public const int Fps = 60;
    public static string FilmDir => Path.Combine(App.Current.Settings.Folder, "Компиляция клипов");
    public static string AssetDir => Path.Combine(App.Current.Settings.Folder, "Материалы");
    public static string ThumbOf(string path) => Library.ThumbFor(string.Join('\\', path.Split('\\')[^2..]).ToLowerInvariant());
    public static string T(double sec) => sec >= 3600 ? $"{(int)sec / 3600}:{(int)sec / 60 % 60:00}:{(int)sec % 60:00}" : $"{(int)sec / 60}:{(int)sec % 60:00}";
    static readonly string[] Pics = [".png", ".jpg", ".jpeg", ".bmp", ".webp", ".gif"], Vids = [".mp4", ".mov", ".m4v", ".mkv", ".webm", ".avi", ".wmv", ".3gp"];
    public static bool IsPic(string p) => Pics.Contains(Path.GetExtension(p).ToLowerInvariant());
    public static bool Fits(string p) => IsPic(p) || Vids.Contains(Path.GetExtension(p).ToLowerInvariant());
    public static string Filter => "Видео и картинки|" + string.Join(";", Vids.Concat(Pics).Select(e => "*" + e));

    // Битрейт задан для 1080p; для других размеров столько же на глаз
    static int Rate(int height, int mbit) => (int)(mbit * 1000 * (height <= 720 ? 0.55 : height >= 1440 ? 1.7 : 1));
    public static int Kbps => Rate(Height, Mbit);
    public static long Size(double sec, int height, int mbit) => (long)(sec * (Rate(height, mbit) + 200) * 1000 / 8);
    public static long Estimate => Size(Pieces.Sum(p => p.Span), Height, Mbit);
    public const long ChatLimit = 2000L << 20;   // больше не принимают многие мессенджеры
    public static int Lines(string path) => Engine.EngineProbe(path, IsPic(path) ? 1 : 0, null, out _, out int h, out _, out _) < 0 ? 0 : h;

    // ---- материалы: копии лежат в папке с записями, поэтому не пропадут, если удалить исходный файл
    public static List<Asset> Assets()
    {
        if (!Directory.Exists(AssetDir)) return []; var r = new List<Asset>(); bool changed = false;
        foreach (var f in new DirectoryInfo(AssetDir).EnumerateFiles().Where(f => Fits(f.Name) && !f.Name.Contains(".part.")).OrderByDescending(f => f.CreationTime).ToList())
        {
            var th = ThumbOf(f.FullName); if (!S.Assets.TryGetValue(f.Name, out var i) || i.Size != f.Length || !File.Exists(th)) { if (Probe(f.FullName, th) is not { } len) continue; lock (Json) S.Assets[f.Name] = i = new() { Size = f.Length, Length = len }; changed = true; }
            r.Add(new() { Path = f.FullName, Image = IsPic(f.Name), Length = i.Length, Thumb = Library.Thumb(th, 260) });
        }
        if (changed) lock (Json) Save(); return r;
    }
    // Длина файла в секундах или null, если открыть его нечем
    static double? Probe(string path, string? thumb) { if (thumb != null) Directory.CreateDirectory(Path.GetDirectoryName(thumb)!); int hr = Engine.EngineProbe(path, IsPic(path) ? 1 : 0, thumb, out _, out _, out long d, out _); if (hr < 0) { Log.Write($"Файл не подошёл для монтажа: {path}, 0x{hr:X8}"); return null; } return d / 1e7; }
    public static string? Import(string file, out string? put)   // ошибка или null; put: где теперь лежит копия
    {
        put = null; var name = Path.GetFileName(file); if (!Fits(file)) return $"{name}: такой вид файлов не подходит"; Directory.CreateDirectory(AssetDir); if (Path.GetDirectoryName(Path.GetFullPath(file))!.Equals(Path.GetFullPath(AssetDir), StringComparison.OrdinalIgnoreCase)) { put = file; return null; }
        if (Probe(file, null) == null) return $"{name}: Windows не может открыть этот файл"; long size = new FileInfo(file).Length; if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(AssetDir))!).AvailableFreeSpace < size + 50_000_000) return $"{name}: на диске мало места";
        var to = Recorder.Unique(AssetDir, Path.GetFileNameWithoutExtension(file), Path.GetExtension(file).ToLowerInvariant()); var part = Path.ChangeExtension(to, ".part" + Path.GetExtension(to));
        try { File.Copy(file, part); File.SetCreationTime(part, DateTime.Now); File.Move(part, to); put = to; return null; } catch (Exception e) { try { File.Delete(part); } catch { } Log.Write("Материал не скопирован: " + e.Message); return $"{name}: {e.Message}"; }
    }

    // ---- готовые видео
    public static List<Film> Films { get { S.Films.RemoveAll(f => !File.Exists(f.Path) && Directory.Exists(FilmDir)); return S.Films.OrderByDescending(f => f.Date).ToList(); } }
    public static void Drop(Film f) { S.Films.Remove(f); try { File.Delete(ThumbOf(f.Path)); } catch { } Save(); }
    public static string? Rename(Film f, string name)
    {
        name = Clean(name); if (name == f.Name) return null; var to = Path.Combine(FilmDir, name + ".mp4"); if (File.Exists(to) && !name.Equals(f.Name, StringComparison.OrdinalIgnoreCase)) return "Видео с таким именем уже есть";
        try { var old = ThumbOf(f.Path); File.Move(f.Path, to); f.File = name + ".mp4"; if (File.Exists(old)) File.Move(old, ThumbOf(to), true); Save(); return null; } catch (Exception e) { Log.Write("Видео не переименовано: " + e.Message); return "Не получилось переименовать"; }
    }
    public static string Clean(string name) => string.Join(" ", Recorder.Safe(name).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    public static void Clean() { try { if (Directory.Exists(FilmDir)) foreach (var f in Directory.GetFiles(FilmDir, "*.part*.mp4")) File.Delete(f); } catch { } }   // остатки прерванной сборки

    // Какие дорожки слышны: у клипов с отдельными дорожками первая уже общая
    public static float[] Gains(Piece p, MediaItem? clip)
    {
        var g = new float[8]; g[0] = 1; if (clip is { Tracks: null } && Library.CountAudio(p.Path) == 2) g[1] = 1; for (int i = 0; i < 8; i++) g[i] *= (float)p.Volume; return g;
    }

    public static bool Busy { get; private set; }
    // Собирает видео. Возвращает готовое или причину, почему не вышло; null и null = отменили
    public static async Task<(Film? Film, string? Error)> Build(IReadOnlyList<MediaItem> clips)
    {
        if (Busy) return (null, "Другое видео ещё собирается"); Busy = true; var list = Pieces.Select(p => p.Copy()).ToList(); int height = Height, kbps = Kbps; long need = Estimate; double want = list.Sum(p => p.Span);
        try
        {
            return await Task.Run<(Film?, string?)>(() =>
            {
                Directory.CreateDirectory(FilmDir); if (list.FirstOrDefault(p => !File.Exists(p.Path)) is { } no) return (null, $"не найден файл «{no.Name}»");
                if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(FilmDir))!).AvailableFreeSpace < need * 2.6 + 200_000_000) return (null, "на диске мало места");   // битрейт может быть выше среднего, и в конце файл переписывается
                var path = Recorder.Unique(FilmDir, $"Компиляция {DateTime.Now:yyyy-MM-dd}", ".mp4"); var part = path[..^4] + ".part.mp4"; var part2 = path[..^4] + ".part2.mp4"; var thumb = ThumbOf(path); Directory.CreateDirectory(Path.GetDirectoryName(thumb)!); var t = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var ps = list.Select(p => new MontagePiece { Path = p.Path, From = (long)(p.From * 1e7), To = (long)(p.To * 1e7), Image = p.Image ? 1 : 0, Gains = Gains(p, clips.FirstOrDefault(c => c.Path.Equals(p.Path, StringComparison.OrdinalIgnoreCase))) }).ToArray();
                    var cfg = new MontageConfig { Width = (height * 16 / 9 + 1) & ~1, Height = height, Fps = Fps, BitrateKbps = kbps, Codec = 1 }; int hr = Engine.EngineMontage(ps, ps.Length, ref cfg, part, "");
                    if ((uint)hr == 0x80004004) { Log.Write("Монтаж отменён"); return (null, null); }
                    if (hr < 0) { Engine.EngineMontageState(out _, out _, out int at); Log.Write($"Монтаж не собрался: 0x{hr:X8}, кусок {at + 1}"); return (null, at < list.Count ? $"не получилось на куске {at + 1}, «{list[at].Name}»" : Recorder.Reason(hr)); }
                    bool front = FastStart.Make(part, part2); if (front) File.Delete(part);
                    var ready = front ? part2 : part; if (Probe(ready, thumb) is not { } len || Math.Abs(len - want) > 1 + list.Count * 0.02) { Log.Write("Монтаж: длина готового файла не сошлась"); return (null, "готовый файл получился неполным"); }
                    File.Move(ready, path); var f = new Film { File = Path.GetFileName(path), Date = DateTime.Now, Length = len, Clips = list.Where(p => !p.Asset && clips.Any(c => c.Path.Equals(p.Path, StringComparison.OrdinalIgnoreCase))).Select(p => p.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList() };
                    Log.Write($"Монтаж готов: {path}, кусков {list.Count}, {T(len)}, {Library.Bytes(f.Size)}, собирался {t.Elapsed.TotalSeconds:0} с, оглавление в начале {front}"); return (f, null);
                }
                finally { foreach (var x in new[] { part, part2 }) try { File.Delete(x); } catch { } }
            });
        }
        catch (Exception e) { Log.Write("Монтаж не собрался: " + e); return (null, e.Message); }
        finally { Busy = false; }
    }
    public static void Add(Film f) { S.Films.Add(f); Save(); }
}

// Переносит оглавление MP4 в начало файла: так видео в мессенджере и в браузере играет сразу, не скачавшись целиком
public static class FastStart
{
    static long BE(byte[] b, int i) => ((long)b[i] << 24) | ((long)b[i + 1] << 16) | ((long)b[i + 2] << 8) | b[i + 3];
    static void Put(byte[] b, int i, uint v) { b[i] = (byte)(v >> 24); b[i + 1] = (byte)(v >> 16); b[i + 2] = (byte)(v >> 8); b[i + 3] = (byte)v; }
    public static bool Make(string from, string to)   // false: файл остаётся как был
    {
        try
        {
            using var f = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20); var boxes = new List<(string T, long At, long N)>(); var h = new byte[16];
            for (long o = 0; o + 8 <= f.Length;) { f.Position = o; int got = f.Read(h, 0, 16); long n = BE(h, 0); if (n == 1 && got == 16) n = (BE(h, 8) << 32) | BE(h, 12); if (n == 0) n = f.Length - o; if (n < 8 || o + n > f.Length) return false; boxes.Add((Encoding.ASCII.GetString(h, 4, 4), o, n)); o += n; }
            int m = boxes.FindIndex(b => b.T == "moov"), d = boxes.FindIndex(b => b.T == "mdat"); if (m < 0 || d < 0 || m < d || boxes[m].N > 200_000_000) return false;
            var moov = new byte[boxes[m].N]; f.Position = boxes[m].At; f.ReadExactly(moov); if (!Shift(moov, 8, moov.Length, moov.Length, boxes[m].At)) return false;
            using var w = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20); var buf = new byte[4 << 20];
            void Copy((string T, long At, long N) b) { f.Position = b.At; for (long left = b.N; left > 0;) { int k = f.Read(buf, 0, (int)Math.Min(left, buf.Length)); if (k <= 0) throw new EndOfStreamException(); w.Write(buf, 0, k); left -= k; } }
            for (int i = 0; i < boxes.Count; i++) { if (i == d) w.Write(moov); if (i != m) Copy(boxes[i]); }
            return true;
        }
        catch (Exception e) { Log.Write("Оглавление осталось в конце файла: " + e.Message); try { File.Delete(to); } catch { } return false; }
    }
    // Данные сдвигаются на размер оглавления, поэтому сдвигаются и все места кусков. Всё, что лежало после оглавления, места не меняет
    static bool Shift(byte[] b, int a, int z, long by, long end)
    {
        while (a + 8 <= z)
        {
            long n = BE(b, a); if (n < 8 || a + n > z) return false; var t = Encoding.ASCII.GetString(b, a + 4, 4);
            if (t is "trak" or "mdia" or "minf" or "stbl") { if (!Shift(b, a + 8, (int)(a + n), by, end)) return false; }
            else if (t == "stco") for (int i = 0, c = (int)BE(b, a + 12); i < c; i++) { int p = a + 16 + 4 * i; long v = BE(b, p); if (v < end) v += by; if (v > uint.MaxValue) return false; Put(b, p, (uint)v); }
            else if (t == "co64") for (int i = 0, c = (int)BE(b, a + 12); i < c; i++) { int p = a + 16 + 8 * i; long v = (BE(b, p) << 32) | BE(b, p + 4); if (v < end) v += by; Put(b, p, (uint)(v >> 32)); Put(b, p + 4, (uint)v); }
            a += (int)n;
        }
        return true;
    }
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct MontagePiece
{
    [MarshalAs(UnmanagedType.LPWStr)] public string Path; public long From, To; public int Image;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public float[] Gains;
}
[StructLayout(LayoutKind.Sequential)] struct MontageConfig { public int Width, Height, Fps, BitrateKbps, Codec; }
