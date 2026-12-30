using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using Microsoft.Win32;

namespace SakuraClip;

public sealed class GameStat { public double Seconds { get; set; } public int Clips { get; set; } public DateTime? Last { get; set; } public string? Exe { get; set; } }

// Время в играх и число клипов. Только на этом компьютере, считается, пока программа запущена
public static class Stats
{
    sealed class Data { public DateTime Joined { get; set; } public Dictionary<string, GameStat> Games { get; set; } = []; }
    static readonly object L = new(); static Data? data; static bool fresh, dirty; static DateTime saved = DateTime.MinValue;
    static string File_ => Path.Combine(Settings.DataDir, "stats.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    static Data D
    {
        get
        {
            if (data != null) return data;
            try { data = JsonSerializer.Deserialize<Data>(File.ReadAllText(File_)); } catch (Exception e) { if (File.Exists(File_)) { Log.Write("Статистика не прочитана: " + e.Message); try { File.Copy(File_, File_ + ".bad", true); } catch { } } }
            if (data == null) { fresh = true; var s = Path.Combine(Settings.DataDir, "settings.json"); data = new() { Joined = File.Exists(s) ? File.GetCreationTime(s) : DateTime.Now }; }
            Import(data); return data;
        }
    }
    // Разовый перенос из другой программы: data\import.json прибавляется к статистике и больше не читается
    static void Import(Data d)
    {
        var f = Path.Combine(Settings.DataDir, "import.json"); if (!File.Exists(f)) return;
        try
        {
            var x = JsonSerializer.Deserialize<Data>(File.ReadAllText(f))!;
            foreach (var (n, g) in x.Games) { var key = d.Games.Keys.FirstOrDefault(k => k.Equals(n, StringComparison.OrdinalIgnoreCase)) ?? n; if (!d.Games.TryGetValue(key, out var s)) d.Games[key] = s = new(); s.Seconds += g.Seconds; s.Clips += g.Clips; if (s.Last == null || g.Last > s.Last) s.Last = g.Last; }
            File.Move(f, Path.ChangeExtension(f, ".done.json"), true); dirty = true; Log.Write($"Перенесена статистика: игр {x.Games.Count}, клипов {x.Games.Values.Sum(g => g.Clips)}, время {Time(x.Games.Values.Sum(g => g.Seconds))}"); Save();
        }
        catch (Exception e) { Log.Write("Статистика не перенесена: " + e.Message); }
    }
    static GameStat G(string name) { var key = D.Games.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)); if (key == null) D.Games[key = name] = new(); return D.Games[key]; }

    public static void Play(string name, string exe, double seconds) { lock (L) { var g = G(name); g.Seconds += seconds; g.Last = DateTime.Now; g.Exe = exe; dirty = true; } if ((DateTime.UtcNow - saved).TotalSeconds > 60) Save(); }
    public static void Clip(string name) { lock (L) { G(name).Clips++; dirty = true; } Save(); }
    public static void Save()
    {
        lock (L)
        {
            if (!dirty || data == null) return;
            try { var t = File_ + ".tmp"; File.WriteAllText(t, JsonSerializer.Serialize(data, Json)); File.Move(t, File_, true); dirty = false; saved = DateTime.UtcNow; } catch (Exception e) { Log.Write("Статистика не сохранена: " + e.Message); }
        }
    }
    // Первый запуск со статистикой: клипы, сделанные раньше, тоже идут в счёт
    public static void Seed(IEnumerable<MediaItem> items)
    {
        lock (L)
        {
            _ = D; if (!fresh) return; fresh = false; dirty = true;
            foreach (var g in items.Where(i => i.IsClip && !Regex.IsMatch(i.Path, @" (отрезок|звук)( \(\d+\))?\.mp4$")).GroupBy(i => i.Game)) { var s = G(g.Key); s.Clips = Math.Max(s.Clips, g.Count()); if (s.Last == null) s.Last = g.Max(i => i.Date); if (g.Min(i => i.Date) is var d && d < data!.Joined) data.Joined = d; }
        }
        Save();
    }
    public static DateTime Joined { get { lock (L) return D.Joined; } }
    public static int Clips { get { lock (L) return D.Games.Values.Sum(g => g.Clips); } }
    // Игры по времени; «Экран» игрой не считается
    public static List<(string Name, GameStat Stat)> Games { get { lock (L) return D.Games.Where(g => g.Key != "Экран").Select(g => (g.Key, new GameStat { Seconds = g.Value.Seconds, Clips = g.Value.Clips, Last = g.Value.Last, Exe = g.Value.Exe })).OrderByDescending(g => g.Item2.Seconds).ThenByDescending(g => g.Item2.Clips).ToList(); } }
    public static void Remove(string name) { lock (L) { D.Games.Remove(name); dirty = true; } Save(); }

    public static string Time(double sec) { int m = (int)(sec / 60); return m < 1 ? (sec > 0 ? "меньше минуты" : "0 мин") : m < 60 ? $"{m} мин" : m % 60 == 0 ? $"{m / 60} ч" : $"{m / 60} ч {m % 60} мин"; }
    public static string Plural(int n, string one, string few, string many) { int a = n % 100, b = n % 10; return $"{n} " + (a is > 10 and < 20 ? many : b == 1 ? one : b is > 1 and < 5 ? few : many); }
    public static string Ago(DateTime? d) => d is not { } t ? "ещё не запускал" : t.Date == DateTime.Today ? $"сегодня в {t:HH:mm}" : t.Date == DateTime.Today.AddDays(-1) ? $"вчера в {t:HH:mm}" : t.Year == DateTime.Today.Year ? $"{t:d MMMM}" : $"{t:d MMMM yyyy}";
}

// Название и обложка игры из файлов самого Steam на этом компьютере, без интернета
public static class SteamInfo
{
    sealed record App(string Id, string Name, string Dir);
    static readonly object L = new(); static List<App> apps = []; static DateTime read = DateTime.MinValue;
    static string? Root { get { if (Environment.GetEnvironmentVariable("SAKURACLIP_STEAM") is { } test) return test; using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"); return (k?.GetValue("SteamPath") as string)?.Replace('/', '\\'); } }
    static List<App> Apps(bool again)
    {
        lock (L)
        {
            if (apps.Count > 0 && !(again && (DateTime.UtcNow - read).TotalMinutes > 1)) return apps;
            read = DateTime.UtcNow; var r = new List<App>();
            try
            {
                if (Root is not { } root) return apps; var libs = new List<string> { root }; var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf)) libs.AddRange(Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"").Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));
                static string V(string t, string k) => Regex.Match(t, $"\"{k}\"\\s+\"([^\"]*)\"").Groups[1].Value;
                foreach (var l in libs.Distinct(StringComparer.OrdinalIgnoreCase))
                    if (Directory.Exists(Path.Combine(l, "steamapps")))
                        foreach (var f in Directory.EnumerateFiles(Path.Combine(l, "steamapps"), "appmanifest_*.acf")) { var t = File.ReadAllText(f); if (V(t, "installdir") is { Length: > 0 } d) r.Add(new(V(t, "appid"), V(t, "name"), d)); }
                apps = r;
            }
            catch (Exception e) { Log.Write("Список игр Steam не прочитан: " + e.Message); }
            return apps;
        }
    }
    static App? Find(Func<App, bool> f) => Apps(false).FirstOrDefault(f) ?? Apps(true).FirstOrDefault(f);
    // «dota 2 beta» -> «Dota 2»
    public static string? NameFor(string dir) => Find(a => a.Dir.Equals(dir, StringComparison.OrdinalIgnoreCase))?.Name is { Length: > 0 } n ? n : null;
    static string? Art(string game, params string[] names)
    {
        try
        {
            var a = Find(x => x.Dir.Equals(game, StringComparison.OrdinalIgnoreCase) || Recorder.Safe(x.Name).Equals(game, StringComparison.OrdinalIgnoreCase)); if (a == null || Root is not { } root) return null;
            var d = Path.Combine(root, "appcache", "librarycache", a.Id); if (!Directory.Exists(d)) return null;
            foreach (var n in names) if (Directory.EnumerateFiles(d, n, SearchOption.AllDirectories).FirstOrDefault() is { } f) return f;
        }
        catch { }
        return null;
    }
    public static string? StatsDir => Root is { } r ? Path.Combine(r, "appcache", "stats") : null;
    public static string? GameDir(string id)
    {
        if (Find(a => a.Id == id) is not { } a || Root is not { } root) return null; var libs = new List<string> { root }; var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf)) libs.AddRange(Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"").Select(m => m.Groups[1].Value.Replace(@"\\", @"\"))); return libs.Select(l => Path.Combine(l, "steamapps", "common", a.Dir)).FirstOrDefault(Directory.Exists);
    }
    // ---- достижения. Формат файлов Steam: дерево «тип, имя, значение»
    static Dictionary<string, object> Tree(byte[] d, ref int o)
    {
        var r = new Dictionary<string, object>();
        while (o < d.Length)
        {
            byte t = d[o++]; if (t is 8 or 11) break; string Z(ref int p) { int e = Array.IndexOf(d, (byte)0, p); var v = System.Text.Encoding.UTF8.GetString(d, p, e - p); p = e + 1; return v; }
            var k = Z(ref o); switch (t) { case 0: r[k] = Tree(d, ref o); break; case 1: r[k] = Z(ref o); break; case 2 or 4 or 6: r[k] = BitConverter.ToInt32(d, o); o += 4; break; case 3: r[k] = BitConverter.ToSingle(d, o); o += 4; break; case 7 or 10: r[k] = BitConverter.ToInt64(d, o); o += 8; break; default: return r; }
        }
        return r;
    }
    static byte[] Read(string f) { for (int i = 0; ; i++) try { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); var b = new byte[s.Length]; s.ReadExactly(b); return b; } catch (IOException) when (i < 10) { System.Threading.Thread.Sleep(80); } }
    static Dictionary<string, object>? Sub(object? o, string k) => o is Dictionary<string, object> d && d.TryGetValue(k, out var v) ? v as Dictionary<string, object> : null;
    // Внутреннее имя достижения и когда его получили
    public static List<(string Name, long At)> Unlocked(string file)
    {
        var res = new List<(string, long)>(); int o = 0; var cache = Sub(Tree(Read(file), ref o), "cache"); if (cache == null) return res;
        var schema = Path.Combine(StatsDir!, "UserGameStatsSchema_" + Path.GetFileNameWithoutExtension(file).Split('_')[^1] + ".bin"); object? stats = null; if (File.Exists(schema)) { o = 0; stats = Tree(Read(schema), ref o).Values.OfType<Dictionary<string, object>>().Select(x => Sub(x, "stats")).FirstOrDefault(x => x != null); }
        foreach (var (stat, v) in cache) if (Sub(v, "AchievementTimes") is { } times) foreach (var (bit, at) in times) if (at is int t) res.Add((Sub(Sub(Sub(stats, stat), "bits"), bit) is { } b && b.TryGetValue("name", out var n) ? (string)n : $"{stat}/{bit}", (uint)t));
        return res;
    }
    // Название и процент игроков из того, что Steam уже скачал сам
    public static (string Title, double Rate) Achievement(string app, string name)
    {
        try
        {
            if (Root is { } root && Directory.Exists(Path.Combine(root, "userdata")))
                foreach (var f in Directory.EnumerateDirectories(Path.Combine(root, "userdata")).Select(u => Path.Combine(u, "config", "librarycache", app + ".json")).Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    using var j = JsonDocument.Parse(Read(f));
                    foreach (var e in j.RootElement.EnumerateArray())
                    {
                        if (e[0].GetString() != "achievementmap") continue; using var m = JsonDocument.Parse(e[1].GetProperty("data").GetString()!);
                        foreach (var g in m.RootElement.EnumerateArray()) foreach (var a in g[1].EnumerateArray()) if (a[0].GetString() == name) return (a[1].GetProperty("strName").GetString()!, a[1].TryGetProperty("flAchieved", out var r) ? r.GetDouble() : 0);
                    }
                }
        }
        catch (Exception e) { Log.Write("Редкость достижения не прочитана: " + e.Message); }
        return (name, 0);
    }
    static string Own(string game) => Path.Combine(Settings.DataDir, "covers", game + ".png");
    public static string? Cover(string game) => File.Exists(Own(game)) ? Own(game) : Art(game, "library_600x900.jpg", "library_capsule.jpg");
    public static string? Hero(string game) => Art(game, "library_hero.jpg");
    public static void SetCover(string game, System.Windows.Media.Imaging.BitmapSource img) => Profile.SavePng(img, Own(game));
}
