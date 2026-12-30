using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace SakuraClip;

public sealed class Settings
{
    // Значения по умолчанию взяты из настроек Medal пользователя
    public int ClipSeconds { get; set; } = 300;
    public int Height { get; set; } = 1080;
    public int Fps { get; set; } = 60;
    public int BitrateMbps { get; set; } = 10;
    public bool Hevc { get; set; } = true;
    public string ClipHotkey { get; set; } = "PageDown";
    public string ScreenshotHotkey { get; set; } = "PageUp";
    public bool RecordDesktop { get; set; } = true;
    public string Monitor { get; set; } = "";          // пусто = основной экран
    public bool Cursor { get; set; } = true;
    public bool SystemAudio { get; set; } = true;
    public bool MixDiscord { get; set; }              // слышен ли в игровом клипе сразу Discord
    public bool MixOther { get; set; }                // и музыка, браузер, остальное
    public bool? GameAudioOnly { get; set; }          // прежняя настройка, переносится в две новые
    public int SystemVolume { get; set; } = 100;
    public bool Microphone { get; set; } = false;
    public string MicId { get; set; } = "";
    public int MicVolume { get; set; } = 65;
    public bool SeparateTracks { get; set; } = true;
    public string Folder { get; set; } = "";
    public bool Notifications { get; set; } = true;
    public bool Sound { get; set; } = true;
    // автоклипы; набор событий Dota 2 как был в Medal
    public bool Auto { get; set; } = true;
    public int AutoSeconds { get; set; } = 60;
    public bool DotaAuto { get; set; }
    public List<string> DotaEvents { get; set; } = ["TRIPLE Kill", "ULTRA KILL!", "RAMPAGE!!!", "Aegis Snatched"];
    public bool ValorantAuto { get; set; } = true;     // события узнаются по записываемой картинке
    public List<string> ValorantEvents { get; set; } = ["3K", "4K", "Ace"];
    public bool SteamAuto { get; set; } = true;
    public int SteamRarity { get; set; } = 10;         // клип, если достижение есть не больше чем у стольких процентов игроков; 100 = любое
    public string GameToken { get; set; } = Guid.NewGuid().ToString("N");
    public int[]? Window { get; set; }                // место и размер окна: развёрнуто, слева, сверху, справа, снизу
    public bool Mixer { get; set; } = true;           // открыт ли микшер в просмотре
    public List<string> ExtraGames { get; set; } = [];
    public List<string> NotGames { get; set; } = [];

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    public static string DataDir { get; } = Environment.GetEnvironmentVariable("SAKURACLIP_DATA") ?? Path.Combine(AppContext.BaseDirectory, "data");
    static string FilePath => Path.Combine(DataDir, "settings.json");

    public static Settings Load()
    {
        Directory.CreateDirectory(DataDir);
        Settings? s = null;
        try { if (File.Exists(FilePath)) s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)); }
        catch (Exception e) { Log.Write("Настройки не прочитаны, беру стандартные: " + e.Message); try { File.Copy(FilePath, FilePath + ".bad", true); } catch { } }
        s ??= new Settings(); s.AutoSeconds = Math.Clamp(s.AutoSeconds, 15, 150);
        if (s.GameAudioOnly is { } only) { s.MixDiscord = s.MixOther = !only; s.GameAudioOnly = null; }
        s.ClipSeconds = Math.Clamp(s.ClipSeconds, 10, 600); s.BitrateMbps = Math.Clamp(s.BitrateMbps, 2, 30);
        s.Fps = Math.Clamp(s.Fps, 24, 120); s.Height = Math.Clamp(s.Height, 480, 2160);
        if (s.Folder.Length == 0)
            s.Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Sakura Clip");
        return s;
    }
    public void Save()
    {
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, true);
    }
    public Settings Clone() => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(this))!;
}

public static class Log
{
    static readonly object L = new();
    public static void Write(string text)
    {
        lock (L)
            try
            {
                var f = Path.Combine(Settings.DataDir, "log.txt");
                if (File.Exists(f) && new FileInfo(f).Length > 1_000_000) File.Move(f, f + ".old", true);
                File.AppendAllText(f, $"{DateTime.Now:dd.MM.yyyy HH:mm:ss}  {text}{Environment.NewLine}");
            }
            catch { }
    }
}
