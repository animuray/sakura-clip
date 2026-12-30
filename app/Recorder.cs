using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace SakuraClip;

// Source: игра, которая сейчас видна в записи, или «Экран». Screen = пишется весь экран
public sealed record RecorderState(bool Recording, bool Paused, string Source, bool IsGame, bool Screen, int BufferedSeconds, long BufferedBytes, string Encoder, string? Problem);
public sealed record SaveResult(bool Ok, string Title, string Text, string? Path);

// Решает, что записывать, и держит движок в рабочем состоянии. Если включена запись экрана, пишется весь экран без перерыва,
// что бы на нём ни было: игра нужна только для названия клипа, дорожки звука и отметок. Если выключена, пишется окно игры
public sealed class Recorder : IDisposable
{
    readonly Thread thread; readonly AutoResetEvent wake = new(false); readonly SemaphoreSlim saving = new(1, 1);
    volatile bool quit, paused, locked, restart;
    volatile Settings cfg;
    GameWindow? game; IntPtr monitor; bool active, screen; string source = "", device = ""; string? problem; volatile string? shown;   // shown: игра, которая сейчас видна на записываемом экране
    readonly List<(DateTime At, string? Game)> seen = []; volatile float[] area = [0, 0, 1, 1]; int swaps;
    public float[] GameArea => area;   // где на картинке игра, в долях
    DateTime retryAt; int failures; bool audioWarned; DateTime tick = DateTime.UtcNow;
    static readonly int SilenceSeconds = int.TryParse(Environment.GetEnvironmentVariable("SAKURACLIP_SILENCE"), out var q) ? q : 120;   // переменная только для проверки
    public RecorderState State { get; private set; } = new(false, false, "", false, false, 0, 0, "", null);
    public event Action<RecorderState>? Changed;
    public event Action<SaveResult>? Saved;
    public event Action<string>? Saving;   // клавиша принята, файл ещё пишется

    public Recorder(Settings s) { cfg = s.Clone(); thread = new Thread(Loop) { IsBackground = true, Name = "Recorder" }; thread.SetApartmentState(ApartmentState.MTA); }
    public void Start() => thread.Start();
    public void Apply(Settings s) { cfg = s.Clone(); restart = true; wake.Set(); }
    public string? GameExe => game?.Exe;   // какая игра сейчас записывается
    public bool Paused { get => paused; set { paused = value; wake.Set(); } }
    public void SetLocked(bool v) { locked = v; wake.Set(); }
    public void Dispose() { quit = true; wake.Set(); thread.Join(5000); }

    public static Forms.Screen ScreenFor(Settings s) => Forms.Screen.AllScreens.FirstOrDefault(x => x.DeviceName == s.Monitor) ?? Forms.Screen.PrimaryScreen!;
    static IntPtr MonitorHandle(Settings s) { var b = ScreenFor(s).Bounds; return Win32.MonitorFromPoint(new(b.X + b.Width / 2, b.Y + b.Height / 2), 2); }

    void Loop()
    {
        while (!quit)
        {
            try { Step(); }
            catch (Exception e) { Log.Write("Ошибка записи: " + e); problem = e.Message; }
            Publish();
            wake.WaitOne(700);
        }
        Engine.EngineStop(); Stats.Save();
    }

    GameWindow? PickGame(Settings s)
    {
        var all = Games.Find(s);
        if (all.Count == 0) return null;
        // держимся за ту же игру; если у неё появилось окно больше (после заставки), берём его
        if (game != null && all.Where(g => g.Pid == game.Pid).ToList() is { Count: > 0 } same)
        {
            var cur = same.FirstOrDefault(g => g.Hwnd == game.Hwnd);
            var fg0 = Win32.GetForegroundWindow();
            var other = all.FirstOrDefault(g => g.Hwnd == fg0 && g.Pid != game.Pid);
            if (other != null) return other;
            var big = same.OrderByDescending(g => g.Area).First();
            return cur == null || (cur.Area > 1 && big.Area > cur.Area * 1.5) ? big : cur;
        }
        var fg = Win32.GetForegroundWindow();
        return all.FirstOrDefault(g => g.Hwnd == fg) ?? all.OrderByDescending(g => g.Area).First();
    }

    void Step()
    {
        var s = cfg; var now = DateTime.UtcNow; double passed = Math.Min(30, (now - tick).TotalSeconds); tick = now;   // сон компьютера временем в игре не считается
        if (locked) { StopEngine(); return; }
        var g = PickGame(s); if (g != null) Stats.Play(Safe(g.Name), g.Exe, passed); else Stats.Save();   // игра закрылась: дописать последние секунды
        if (paused) { StopEngine(); return; }
        var m = s.RecordDesktop ? MonitorHandle(s) : IntPtr.Zero; bool wide = m != IntPtr.Zero; var on = wide ? ScreenFor(s) : null;
        if (g == null && !wide) { StopEngine(); problem = null; return; }

        bool same = active && wide == screen && (wide ? on!.DeviceName == device : g?.Hwnd == game?.Hwnd);
        if (same && wide && !restart)
        {
            if (g?.Pid != game?.Pid) { Engine.EngineGame(g?.Pid ?? 0); if (g != null) Library.SaveIcon(Safe(g.Name), g.Exe); Log.Write(g != null ? $"Запущена игра: {g.Name}. Запись экрана продолжается" : $"Игра закрыта: {game!.Name}. Запись экрана продолжается"); }
            game = g; Watch(g, m, on!.Bounds);
            Engine.EngineGetStats(out var q);
            if (q.Running != 0 && (q.SourceClosed != 0 || m != monitor))   // экран сменил режим: переподключаемся, накопленная запись остаётся
            {
                int r = Engine.EngineSwap(m); if (r >= 0) { monitor = m; swaps = 0; Log.Write("Экран сменил режим, запись продолжается"); return; }
                if (++swaps < 15) return; Log.Write($"Экран не подключается: 0x{r:X8}"); swaps = 0;
            }
        }
        if (same && !restart)
        {
            Engine.EngineGetStats(out var st);
            if (st.GameAudio < 0 && !audioWarned)
            {
                audioWarned = true; Log.Write("Отдельный звук игры не получился, пишу весь звук компьютера: " + source);
                Report(new(false, "Пишу весь звук компьютера", "Отдельно звук этой игры получить не удалось", null));
            }
            if (st.GameAudio == 1 && !audioWarned && st.FramesEncoded > s.Fps * SilenceSeconds)
            {
                audioWarned = true; Log.Write("От игры за всё время ни звука: " + source);
                Report(new(false, "Звука игры не слышно", "Если в игре он есть, включи в настройках звука «Музыка и остальное»", null));
            }
            if (st.Running != 0 && st.SourceClosed == 0) { if (st.BufferedMs > 10000) failures = 0; return; }
            if (st.LastError != 0) { failures++; problem = $"Запись прервалась (0x{st.LastError:X8}), перезапускаю"; Log.Write(problem); }
            else Log.Write(st.SourceClosed != 0 ? "Источник закрылся, начинаю заново: " + source : "Запись остановилась, начинаю заново: " + source);
            StopEngine(); retryAt = DateTime.UtcNow.AddSeconds(Math.Min(30, 1 + failures * 3));
        }
        if (DateTime.UtcNow < retryAt && !restart) return;
        if (restart && active) Log.Write("Настройки изменены, начинаю запись заново");
        restart = false;

        var b = ScreenFor(s).Bounds;
        int h = s.Height, w = h * 16 / 9;
        if (!wide && g != null) { var r = Win32.Bounds(g.Hwnd); if (r.W >= 640 && r.H >= 360) (w, h) = Fit(r.W, r.H, s.Height); }
        else { var z = Win32.NativeSize(ScreenFor(s).DeviceName) ?? (b.Width, b.Height); (w, h) = Fit(z.Item1, z.Item2, s.Height); }
        var ec = new EngineConfig
        {
            Width = w, Height = h, Fps = s.Fps, BitrateKbps = s.BitrateMbps * 1000, Codec = s.Hevc ? 0 : 1, BufferSeconds = Math.Max(s.ClipSeconds, s.Auto && (wide || g != null) ? s.AutoSeconds + 40 : 0),
            SystemAudio = s.SystemAudio ? 1 : 0, Microphone = s.Microphone ? 1 : 0, SeparateTracks = s.SeparateTracks ? 1 : 0, CaptureCursor = s.Cursor ? 1 : 0,
            SystemGain = s.SystemVolume / 100f, MicGain = s.MicVolume / 100f, MicId = s.MicId ?? "",
            GamePid = g?.Pid ?? 0, MixDiscord = s.MixDiscord ? 1 : 0, MixOther = s.MixOther ? 1 : 0,
        };
        if (active) Stopping?.Invoke(); saving.Wait();   // не обрываем клип, который сейчас сохраняется
        int hr;
        try { hr = Engine.EngineStart(ref ec, wide ? IntPtr.Zero : g!.Hwnd, m); } finally { saving.Release(); }
        audioWarned = false; game = g; monitor = m; screen = wide; device = on?.DeviceName ?? ""; source = wide ? "Экран" : g!.Name; seen.Clear(); if (wide) Watch(g, m, on!.Bounds); else { shown = null; area = [0, 0, 1, 1]; }
        if (hr < 0)
        {
            active = false; failures++; retryAt = DateTime.UtcNow.AddSeconds(Math.Min(30, 2 + failures * 3));
            problem = $"Не удалось начать запись: {source} (0x{hr:X8})"; Log.Write(problem);
        }
        else { active = true; problem = null; if (g != null) Library.SaveIcon(Safe(g.Name), g.Exe); Log.Write($"Записываю: {source}, {w}x{h}, {s.Fps} к/с, {s.BitrateMbps} Мбит/с, звук: {(!s.SystemAudio ? "нет" : wide || (s.MixDiscord && s.MixOther) ? "весь" : "игра" + (s.MixDiscord ? " + Discord" : "") + (s.MixOther ? " + остальное" : ""))}{(s.Microphone ? " + микрофон" : "")}{(s.SeparateTracks ? ", дорожки отдельно" : "")}"); }
    }

    // Видна ли игра на записываемом экране и где именно
    void Watch(GameWindow? g, IntPtr m, System.Drawing.Rectangle b)
    {
        string? now = null;
        if (g != null && !Win32.IsIconic(g.Hwnd))
        {
            var r = Win32.Bounds(g.Hwnd); float x0 = Math.Clamp((r.L - b.X) / (float)b.Width, 0, 1), y0 = Math.Clamp((r.T - b.Y) / (float)b.Height, 0, 1), x1 = Math.Clamp((r.R - b.X) / (float)b.Width, 0, 1), y1 = Math.Clamp((r.B - b.Y) / (float)b.Height, 0, 1);
            if ((x1 - x0) * (y1 - y0) > 0.1f) { now = g.Name; area = [x0, y0, x1 - x0, y1 - y0]; }
        }
        shown = now; var t = DateTime.UtcNow; lock (seen) { seen.Add((t, now)); seen.RemoveAll(q => (t - q.At).TotalMinutes > 6); }
    }
    // Клип экрана называется по игре, если она была видна хотя бы треть клипа
    string Named(int seconds, double cutEnd)
    {
        if (!screen) return source; var t = DateTime.UtcNow; lock (seen)
        {
            var l = seen.Where(q => (t - q.At).TotalSeconds <= seconds + cutEnd + 1 && (t - q.At).TotalSeconds >= cutEnd - 1).ToList(); var best = l.Where(q => q.Game != null).GroupBy(q => q.Game!).OrderByDescending(q => q.Count()).FirstOrDefault();
            return best != null && best.Count() * 3 >= l.Count ? best.Key : source;
        }
    }

    // Высота по настройке, но не больше исходной; ширина по пропорциям источника. Размеры чётные
    static (int, int) Fit(int sw, int sh, int target)
    {
        int h = Math.Min(sh, target) & ~1; int w = (int)Math.Round(h * (double)sw / sh / 2) * 2;
        if (w > 4096) { h = (int)((long)h * 4096 / w) & ~1; w = 4096; }
        return (Math.Max(w, 320), Math.Max(h, 180));
    }

    void StopEngine()
    {
        if (!active) return;
        Stopping?.Invoke(); saving.Wait(); try { Engine.EngineStop(); } finally { saving.Release(); }
        active = false; game = null; shown = null; monitor = IntPtr.Zero; Log.Write("Запись остановлена: " + source); source = "";
    }

    void Publish()
    {
        Engine.EngineGetStats(out var st);
        State = new(active && st.Running != 0, paused, shown ?? source, screen ? shown != null : game != null, screen, (int)Math.Min(st.BufferedMs / 1000, cfg.ClipSeconds), st.BufferedBytes, st.Encoder ?? "", problem);
        Changed?.Invoke(State);
    }

    public static string Safe(string n) { foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, ' '); n = n.Trim().TrimEnd('.'); return n.Length == 0 ? "Игра" : n; }
    public static string Unique(string dir, string name, string ext)
    {
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, name + ext);
        for (int i = 2; File.Exists(p); i++) p = Path.Combine(dir, $"{name} ({i}){ext}");
        return p;
    }
    public static string Reason(int hr) => (uint)hr switch
    {
        0x80070070 or 0x80070027 => "на диске закончилось место",
        0x80070015 => "сейчас ничего не записывается",
        0x800700E8 => "в памяти ещё нет видео, подожди пару секунд",
        0x80070005 => "нет доступа к папке",
        0x80070003 => "папка не найдена",
        _ => $"ошибка 0x{hr:X8}",
    };

    long lastClip = -10000;
    public event Action? Stopping;                                     // запись сейчас остановится: последний шанс сохранить автоклип
    public Func<DateTime, double, List<Mark>>? MarksFor { get; set; }  // какие моменты игры попали в клип
    public Task SaveClip(string by) => Task.Run(() =>
    {
        if (!saving.Wait(0)) return;   // предыдущее нажатие ещё обрабатывается
        try { if (Environment.TickCount64 - lastClip >= 2000) Save(by, cfg.ClipSeconds, 0, ""); }   // случайные повторные нажатия не считаем
        finally { lastClip = Environment.TickCount64; saving.Release(); }
    });
    // now: запись вот-вот остановится, ждать нельзя
    public void SaveAuto(string title, int seconds, double cutEnd, bool now)
    {
        void Run() { saving.Wait(); try { Save("автоклип", seconds, cutEnd, title); } finally { saving.Release(); } }
        if (now) Run(); else Task.Run(Run);
    }
    void Save(string by, int seconds, double cutEnd, string title)
    {
        string? part = null; bool auto = title.Length > 0;
        try
        {
            var s = cfg; var st = State;
            if (!active) { if (!auto) Report(new(false, "Клип не сохранён", paused ? "запись на паузе" : "сейчас ничего не записывается", null)); return; }
            var title0 = Named(seconds, cutEnd); var name = Safe(title0); var dir = Path.Combine(s.Folder, "Клипы", name);
            Directory.CreateDirectory(dir);
            var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace;
            if (free < st.BufferedBytes * 1.1 + 100_000_000) { Report(new(false, "Клип не сохранён", "на диске мало места", null)); return; }
            if (!auto) Saving?.Invoke(title0);
            var path = Unique(dir, $"{name} {DateTime.Now:yyyy-MM-dd HH-mm-ss}", ".mp4");
            var thumb = Library.ThumbPath(path); Directory.CreateDirectory(Path.GetDirectoryName(thumb)!);
            Engine.EngineScreenshot(thumb, IntPtr.Zero, 480, 1);
            part = path[..^4] + ".part.mp4";
            var t = System.Diagnostics.Stopwatch.StartNew(); var called = DateTime.UtcNow;
            var layout = new System.Text.StringBuilder(64); int hr = Engine.EngineSave(part, seconds, cutEnd, layout, layout.Capacity, out long ago);
            if (hr < 0) { File.Delete(part); Log.Write($"Клип не сохранён: 0x{hr:X8}"); Report(new(false, "Клип не сохранён", Reason(hr), null)); return; }
            double length = ago / 1e7 - cutEnd; var marks = MarksFor?.Invoke(called.AddTicks(-ago), length);
            File.Move(part, path); Library.SetTracks(path, layout.ToString(), title, marks); Stats.Clip(name);
            int sec = (int)Math.Round(length);
            Engine.EngineGetStats(out var es); Log.Write($"Клип сохранён ({by}) за {t.ElapsedMilliseconds} мс: {path}. Моментов {marks?.Count ?? 0}. Кадров с начала записи {es.FramesEncoded}, пропущено {es.FramesDropped} (поток {es.DroppedLate}, видеокарта {es.DroppedQueue})");
            Report(new(true, auto ? "Автоклип: " + title : "Клип сохранён", $"{title0} · {sec / 60}:{sec % 60:00}", path));
        }
        catch (Exception e)
        {
            try { if (part != null) File.Delete(part); } catch { }
            Log.Write("Клип не сохранён: " + e); Report(new(false, "Клип не сохранён", e.Message, null));
        }
    }

    public Task SaveScreenshot() => Task.Run(() =>
    {
        try
        {
            var s = cfg; var name = active ? Safe(shown ?? source) : "Экран";
            var path = Unique(Path.Combine(s.Folder, "Скриншоты", name), $"{name} {DateTime.Now:yyyy-MM-dd HH-mm-ss}", ".png");
            int hr = Engine.EngineScreenshot(path, MonitorHandle(s), 0, 0);
            if (hr < 0) { File.Delete(path); Log.Write($"Скриншот не сохранён: 0x{hr:X8}"); Report(new(false, "Скриншот не сохранён", Reason(hr), null)); return; }
            Log.Write("Скриншот сохранён: " + path); Report(new(true, "Скриншот сохранён", name, path));
        }
        catch (Exception e) { Log.Write("Скриншот не сохранён: " + e); Report(new(false, "Скриншот не сохранён", e.Message, null)); }
    });
    void Report(SaveResult r) => Saved?.Invoke(r);
}
