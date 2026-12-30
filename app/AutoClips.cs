using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace SakuraClip;

// Момент игры: у клипа T = секунда от начала
public sealed class Mark { public double T { get; set; } public string N { get; set; } = ""; public string K { get; set; } = ""; }

// Слушает события игр, ставит отметки и сам сохраняет клипы. В игры не вмешивается:
// Dota 2 сама присылает события (Game State Integration от Valve), достижения Steam записывает в файл
public sealed class AutoClips : IDisposable
{
    public const int Port = 23417; const double After = 8, Chain = 18;   // сколько ждать после момента; за сколько секунд в Dota складывается серия убийств
    sealed class Moment(DateTime at, string name, string kind) { public readonly DateTime At = at; public string Name = name, Kind = kind; }
    sealed class Plan { public DateTime First, Last, Due; public string Title = ""; public int Rank; }
    readonly Recorder rec; readonly object L = new(); readonly List<Moment> moments = []; Plan? plan; volatile bool quit; TcpListener? tcp; FileSystemWatcher? files; readonly HashSet<string> seen = [];
    volatile Settings s;
    public AutoClips(Recorder r, Settings st) { rec = r; s = st.Clone(); r.Stopping += () => Flush(true); r.MarksFor = Between; eyes = new(r, this) { On = s.ValorantAuto }; }
    readonly ValorantEyes eyes;
    public void Apply(Settings st) { s = st.Clone(); eyes.On = s.ValorantAuto; DotaConfig.Sync(st); }
    public void Start()
    {
        DotaConfig.Sync(s);
        try { tcp = new TcpListener(IPAddress.Loopback, Port); tcp.Start(); new Thread(Listen) { IsBackground = true, Name = "GameEvents" }.Start(); } catch (Exception e) { Log.Write("События Dota 2 недоступны, порт занят: " + e.Message); }
        try
        {
            if (SteamInfo.StatsDir is { } d && Directory.Exists(d)) { files = new FileSystemWatcher(d, "UserGameStats_*.bin") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size }; files.Changed += (_, e) => Achieved(e.FullPath); files.Created += (_, e) => Achieved(e.FullPath); files.Renamed += (_, e) => Achieved(e.FullPath); files.EnableRaisingEvents = true; }
        }
        catch (Exception e) { Log.Write("Достижения Steam недоступны: " + e.Message); }
        new Thread(() => { while (!quit) { Thread.Sleep(500); Flush(false); } }) { IsBackground = true, Name = "AutoClips" }.Start();
        eyes.Start();
    }
    public void Dispose() { quit = true; eyes.Dispose(); try { tcp?.Stop(); } catch { } files?.Dispose(); }

    // ---- моменты и клипы
    // wait = сколько подождать продолжения, прежде чем сохранять
    void Add(string name, string kind, int rank, bool clip, string title, DateTime? first = null, double wait = After, Moment? known = null)
    {
        var now = known?.At ?? DateTime.UtcNow; bool on = rec.State.Recording && rec.State.IsGame;
        lock (L)
        {
            if (known == null) moments.Add(new(now, name, kind)); else { known.Name = name; known.Kind = kind; } moments.RemoveAll(m => (now - m.At).TotalMinutes > 15);
            if (!clip || !on || !s.Auto) return;
            var from = first ?? now;
            if (plan == null) plan = new() { First = from, Last = now, Title = title, Rank = rank };
            else { if (rank >= plan.Rank) { plan.Rank = rank; plan.Title = title; } if (from < plan.First) plan.First = from; }   // близкие моменты попадают в один клип
            plan.Due = now.AddSeconds(Math.Max(wait, After)); if (plan.Last < now) plan.Last = now;
        }
        Log.Write($"Момент: {title}, сохраню клип");
    }
    void Flush(bool force)
    {
        Plan p; lock (L) { if (plan == null || (!force && DateTime.UtcNow < plan.Due)) return; p = plan; plan = null; }
        double ago = (DateTime.UtcNow - p.Last).TotalSeconds, tail = Math.Min(ago, After), length = Math.Clamp(Math.Max(s.AutoSeconds, (p.Last - p.First).TotalSeconds + 16 + tail), 10, 170);
        rec.SaveAuto(p.Title, (int)Math.Ceiling(length), Math.Max(0, ago - tail), force);
    }
    List<Mark> Between(DateTime from, double seconds) { lock (L) return moments.Where(m => m.At >= from && (m.At - from).TotalSeconds <= seconds).Select(m => new Mark { T = Math.Round((m.At - from).TotalSeconds, 2), N = m.Name, K = m.Kind }).ToList(); }

    // ---- Dota 2
    void Listen()
    {
        while (!quit)
            try
            {
                using var c = tcp!.AcceptTcpClient(); c.ReceiveTimeout = 2000; using var n = c.GetStream(); var body = ReadHttp(n);
                n.Write("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8); if (body != null) Dota(body);
            }
            catch (SocketException) when (quit) { return; }
            catch (Exception e) { if (!quit) { Log.Write("Событие игры не разобрано: " + e.Message); Thread.Sleep(200); } }
    }
    static string? ReadHttp(NetworkStream n)
    {
        var b = new List<byte>(8192); var buf = new byte[8192]; int head = -1, need = 0;
        while (b.Count < 1 << 20)
        {
            int k = n.Read(buf, 0, buf.Length); if (k <= 0) break; b.AddRange(buf.AsSpan(0, k).ToArray());
            if (head < 0)
            {
                var t = Encoding.ASCII.GetString(b.ToArray()); int h = t.IndexOf("\r\n\r\n", StringComparison.Ordinal); if (h < 0) continue; head = h + 4;
                foreach (var l in t[..h].Split("\r\n")) if (l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(l[15..].Trim(), out need);
            }
            if (b.Count >= head + need) return Encoding.UTF8.GetString(b.ToArray(), head, need);
        }
        return null;
    }
    string match = ""; int kills = -1, deaths, assists, chain; bool aegis; DateTime lastKill, chainStart; readonly HashSet<string> events = [];
    static readonly string[] Series = ["", "Kill", "Double Kill", "TRIPLE Kill", "ULTRA KILL!", "RAMPAGE!!!"];
    void Dota(string json)
    {
        using var d = JsonDocument.Parse(json); var r = d.RootElement;
        static JsonElement? P(JsonElement? e, string n) => e is { ValueKind: JsonValueKind.Object } x && x.TryGetProperty(n, out var v) ? v : null;
        static int I(JsonElement? e, int or = 0) => e is { ValueKind: JsonValueKind.Number } x ? x.GetInt32() : or; static string S(JsonElement? e) => e is { ValueKind: JsonValueKind.String } x ? x.GetString()! : "";
        if (S(P(P(r, "auth"), "token")) != s.GameToken) return;   // чужие запросы не принимаем
        var pl = P(r, "player"); if (S(P(pl, "activity")) != "playing" || P(pl, "kills") == null) { kills = -1; return; }   // меню или просмотр чужой игры
        var id = S(P(P(r, "map"), "matchid")); int k = I(P(pl, "kills")), de = I(P(pl, "deaths")), a = I(P(pl, "assists"));
        bool has = P(r, "items") is { ValueKind: JsonValueKind.Object } it && it.EnumerateObject().Any(x => S(P(x.Value, "name")) == "item_aegis");
        if (kills < 0 || id != match || k < kills) { match = id; kills = k; deaths = de; assists = a; aegis = has; chain = 0; events.Clear(); return; }   // первое сообщение матча только запоминаем
        var hero = Hero(S(P(P(r, "hero"), "name"))); string T(string n) => hero.Length > 0 ? $"{n} - {hero}" : n; bool on = s.DotaAuto; bool W(string e) => on && s.DotaEvents.Contains(e); var now = DateTime.UtcNow;
        for (int i = kills; i < k; i++)
        {
            if (chain > 0 && (now - lastKill).TotalSeconds <= Chain) chain++; else { chain = 1; chainStart = now; }
            lastKill = now; int n = Math.Min(chain, 5); Add(Series[n], n > 1 ? "multi" : "kill", n * 10, W(Series[n]), T(Series[n]), chainStart, n < 5 ? Chain + 1 : After);
        }
        if (de > deaths) { Add("Death", "death", 5, W("Death"), T("Death")); chain = 0; }
        if (a > assists) Add("Assist", "assist", 4, W("Assist"), T("Assist"));
        bool snatched = false; if (P(r, "events") is { ValueKind: JsonValueKind.Array } ev) foreach (var e in ev.EnumerateArray()) if (S(P(e, "event_type")) == "aegis_picked_up" && P(e, "snatched") is { ValueKind: JsonValueKind.True } && events.Add($"{I(P(e, "game_time"))}")) snatched = true;
        if (has && !aegis) { bool sn = snatched || (now - snatchAt).TotalSeconds < 3; var n = sn ? "Aegis Snatched" : "Aegis"; Add(n, "aegis", sn ? 35 : 15, W(n), T(n)); }
        if (snatched) snatchAt = now;
        kills = k; deaths = de; assists = a; aegis = has;
    }
    DateTime snatchAt = DateTime.MinValue;
    static string Hero(string n) { n = n.Replace("npc_dota_hero_", ""); if (n.Length == 0) return ""; n = n switch { "nevermore" => "shadow_fiend", "windrunner" => "windranger", "zuus" => "zeus", "skeleton_king" => "wraith_king", "furion" => "natures_prophet", "necrolyte" => "necrophos", "obsidian_destroyer" => "outworld_destroyer", "wisp" => "io", "life_stealer" => "lifestealer", "doom_bringer" => "doom", "rattletrap" => "clockwerk", "shredder" => "timbersaw", "magnataur" => "magnus", "treant" => "treant_protector", "abyssal_underlord" => "underlord", "queenofpain" => "queen_of_pain", "vengefulspirit" => "vengeful_spirit", "centaur" => "centaur_warrunner", "antimage" => "anti-mage", _ => n }; return string.Join(' ', n.Split('_').Select(w => w.Length == 0 ? w : w is "of" ? w : char.ToUpperInvariant(w[0]) + w[1..])); }

    // ---- Valorant: события приходят с небольшим опозданием, когда номер убийства уже виден
    static readonly string[] Frags = ["", "Kill", "2K", "3K", "4K", "Ace"];
    internal void Watch(ValorantReader v, DateTime t0)
    {
        Moment? cur = null; DateTime round = default, last = default;
        Moment At(double t, string n, string k) { var m = new Moment(t0.AddSeconds(t), n, k); lock (L) moments.Add(m); return m; }
        v.Started = t => cur = At(t, "Kill", "kill");
        v.Killed = (t, n) =>
        {
            var m = cur ?? At(t, "Kill", "kill"); cur = null; if (n == 1 || (m.At - last).TotalSeconds > 60) round = m.At; last = m.At;
            Add(Frags[n], n == 5 ? "star" : n > 1 ? "multi" : "kill", n * 10, s.ValorantEvents.Contains(Frags[n]), Frags[n], round, n < 5 ? 20 : After, m);   // после 3K ждём: вдруг будет 4K
        };
        v.Died = t => { var m = At(t, "Death", "death"); Add("Death", "death", 5, s.ValorantEvents.Contains("Death"), "Death", null, After, m); };
    }

    // ---- достижения Steam
    void Achieved(string file)
    {
        try
        {
            var app = Path.GetFileNameWithoutExtension(file).Split('_')[^1]; Thread.Sleep(150);   // Steam ещё дописывает файл
            foreach (var (name, unlocked) in SteamInfo.Unlocked(file))
            {
                if (Math.Abs((DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(unlocked)).TotalSeconds) > 60) continue; lock (seen) if (!seen.Add($"{app}/{name}/{unlocked}")) continue;
                var (title, rate) = SteamInfo.Achievement(app, name); bool want = s.SteamAuto && (s.SteamRarity >= 100 || (rate > 0 && rate <= s.SteamRarity));
                Add("Достижение: " + title + (rate > 0 ? $" ({rate:0.#}% игроков)" : ""), "trophy", 30, want, title);
            }
        }
        catch (Exception e) { Log.Write("Достижения не прочитаны: " + e.Message); }
    }
}

// Небольшой файл настроек, по которому Dota 2 присылает события этой программе. Появляется и исчезает вместе с переключателем
static class DotaConfig
{
    static string? File_ => SteamInfo.GameDir("570") is { } d && Directory.Exists(Path.Combine(d, "game", "dota", "cfg")) ? Path.Combine(d, "game", "dota", "cfg", "gamestate_integration", "gamestate_integration_sakuraclip.cfg") : null;
    public static bool Found => File_ != null;
    public static void Sync(Settings s)
    {
        try
        {
            if (File_ is not { } f) return;
            if (!s.DotaAuto || !s.Auto) { if (File.Exists(f)) { File.Delete(f); Log.Write("Связь с Dota 2 выключена"); } return; }
            var text = $"\"Sakura Clip\"\n{{\n\t\"uri\"\t\"http://127.0.0.1:{AutoClips.Port}/\"\n\t\"timeout\"\t\"1.0\"\n\t\"buffer\"\t\"0.1\"\n\t\"throttle\"\t\"0.1\"\n\t\"heartbeat\"\t\"30\"\n\t\"auth\"\n\t{{\n\t\t\"token\"\t\"{s.GameToken}\"\n\t}}\n\t\"data\"\n\t{{\n\t\t\"map\"\t\"1\"\n\t\t\"player\"\t\"1\"\n\t\t\"hero\"\t\"1\"\n\t\t\"items\"\t\"1\"\n\t\t\"events\"\t\"1\"\n\t}}\n}}\n";
            if (File.Exists(f) && File.ReadAllText(f) == text) return; Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); Log.Write("Связь с Dota 2 включена: " + f);
        }
        catch (Exception e) { Log.Write("Связь с Dota 2 не настроена: " + e.Message); }
    }
}
