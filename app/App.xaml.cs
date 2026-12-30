using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace SakuraClip;

public partial class App : Application
{
    Mutex? mutex; EventWaitHandle? showEvent; Forms.NotifyIcon? tray; Forms.ToolStripMenuItem? pauseItem;
    MainWindow? window; Hotkeys? keys; bool exiting;
    public Settings Settings { get; private set; } = null!;
    public Recorder Recorder { get; private set; } = null!;
    public AutoClips Auto { get; private set; } = null!;
    public Hotkeys Keys => keys!;
    public static new App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // команды установщика: закрыться по-хорошему и убрать за собой файл настроек из папки Dota 2
        if (e.Args.Contains("--quit")) { if (EventWaitHandle.TryOpenExisting(@"Local\SakuraClip.Quit", out var q)) q.Set(); Shutdown(); return; }
        if (e.Args.Contains("--cleanup")) { try { DotaConfig.Sync(new Settings { DotaAuto = false }); } catch { } Shutdown(); return; }
        if (Environment.GetEnvironmentVariable("SAKURACLIP_VALTEST") is { } vt) { ValorantTest.Run(vt); Shutdown(); return; }
        var tag = Environment.GetEnvironmentVariable("SAKURACLIP_DATA") == null ? "" : ".Test";
        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SakuraClip.Show" + tag);
        mutex = new Mutex(true, @"Local\SakuraClip" + tag, out bool first);
        if (!first) { showEvent.Set(); Shutdown(); return; }   // уже запущена: просто показать её окно

        Settings = Settings.Load();
        SliderDrag.Enable();
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Write("Сбой: " + a.ExceptionObject);
        DispatcherUnhandledException += (_, a) => { Log.Write("Ошибка окна: " + a.Exception); a.Handled = true; };
        Log.Write("Запуск, версия " + Version);
        try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal; } catch { }

        Recorder = new Recorder(Settings);
        Recorder.Saved += r => Dispatcher.BeginInvoke(() => { if (Settings.Notifications) Toast.Show(r); if (Settings.Sound) Toast.Beep(r.Ok); window?.OnSaved(r); });
        Recorder.Saving += src => Dispatcher.BeginInvoke(() => { if (Settings.Notifications) Toast.Show(new(true, "Сохраняю клип…", src, null)); });
        Recorder.Changed += s => Dispatcher.BeginInvoke(() => { UpdateTray(s); window?.OnState(s); });
        Auto = new AutoClips(Recorder, Settings); try { Settings.Save(); } catch { }   // ключ связи с Dota должен быть постоянным
        keys = new Hotkeys(); BindKeys();
        MakeTray();
        SystemEvents.SessionSwitch += OnSession;
        if (Environment.GetEnvironmentVariable("SAKURACLIP_NOREC") != null) Recorder.Paused = true;   // проверка окна: ничего не записывать
        Recorder.Start(); Auto.Start();

        var th = new Thread(() => { while (showEvent.WaitOne() && !exiting) Dispatcher.BeginInvoke(ShowWindow); }) { IsBackground = true }; th.Start();
        var quit = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SakuraClip.Quit" + tag); new Thread(() => { quit.WaitOne(); if (!exiting) Dispatcher.BeginInvoke(Quit); }) { IsBackground = true }.Start();
        if (!e.Args.Contains("--tray")) ShowWindow();
    }
    void OnSession(object s, SessionSwitchEventArgs a)
    {
        if (a.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect) Recorder.SetLocked(true);
        if (a.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect) Recorder.SetLocked(false);
    }
    void BindKeys() => keys!.Set((Settings.ClipHotkey, () => Recorder.SaveClip("клавиша")), (Settings.ScreenshotHotkey, () => Recorder.SaveScreenshot()));

    // engine = нужно ли перезапустить запись (память с последними минутами при этом очищается)
    public void Commit(bool engine)
    {
        try { Settings.Save(); } catch (Exception e) { Log.Write("Настройки не сохранены: " + e.Message); }
        BindKeys(); Auto.Apply(Settings);
        if (engine) Recorder.Apply(Settings);
    }
    public void ShowWindow()
    {
        if (window == null) { window = new MainWindow(); window.Closing += (_, a) => { if (!exiting) { a.Cancel = true; window.Hide(); } }; }
        if (Environment.GetEnvironmentVariable("SAKURACLIP_OFFSCREEN") is { } shot)   // проверка вида, не мешая пользователю: окно за экраном, картинка в файл
        {
            window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -6000; if (Environment.GetEnvironmentVariable("SAKURACLIP_SIZE")?.Split('x') is { Length: 2 } sz) { window.Width = int.Parse(sz[0]); window.Height = int.Parse(sz[1]); } window.Show(); window.Refresh();
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            t.Tick += (_, _) => { var r = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); var bg = new System.Windows.Media.DrawingVisual(); using (var d = bg.RenderOpen()) { d.DrawRectangle(window.Background, null, new Rect(0, 0, window.ActualWidth, window.ActualHeight)); } r.Render(bg); r.Render((System.Windows.Media.Visual)window.Content); var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(r)); try { using var s = File.Create(shot + ".tmp"); e.Save(s); s.Close(); File.Move(shot + ".tmp", shot, true); } catch { } };
            if (Environment.GetEnvironmentVariable("SAKURACLIP_OPEN") != null) { var o = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) }; o.Tick += (_, _) => { o.Stop(); window.OpenFirst(); var m = Environment.GetEnvironmentVariable("SAKURACLIP_OPEN"); if (m is "trim" or "drag" or "playtrim") window.StartTrim(); if (m != null && m.StartsWith("set") && int.TryParse(m[3..], out var n)) window.TestSettings(n); if (m == "album") window.TestAlbums(); if (m == "mix") window.TestMix(); if (m == "flip") window.TestFlip(); if (m == "del") window.TestDelete(); if (m == "toast") Toast.Test(); if (m == "seek") window.TestSeek(); if (m == "edit") window.TestEdit(); if (m == "shots") window.TestShots(); if (m == "filter") window.TestFilter(); if (m == "slide") window.TestSlide(); if (m == "warn") window.TestWarn(false); if (m == "warntrim") window.TestWarn(true); if (m != null && m.StartsWith("me-")) window.TestProfile(m[3..]); if (m is "play" or "playtrim") { var z = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; z.Tick += (_, _) => Log.Write("тест: " + window.TestSound()); z.Start(); } if (m == "drag") { var q = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) }; q.Tick += (_, _) => { q.Stop(); window.TestDrag(); }; q.Start(); } }; o.Start(); }
            t.Start(); return;
        }
        window.Show(); if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate(); window.Refresh();
    }
    void MakeTray()
    {
        using var s = GetResourceStream(new Uri("pack://application:,,,/sakura-clip.ico")).Stream;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть", null, (_, _) => ShowWindow());
        menu.Items.Add("Сохранить клип", null, (_, _) => Recorder.SaveClip("трей"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        pauseItem = new Forms.ToolStripMenuItem("Приостановить запись", null, (_, _) => Recorder.Paused = !Recorder.Paused); menu.Items.Add(pauseItem);
        menu.Items.Add("Выход", null, (_, _) => Quit());
        tray = new Forms.NotifyIcon { Icon = new Icon(s, 32, 32), Text = "Sakura Clip", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) ShowWindow(); };
    }
    void UpdateTray(RecorderState s)
    {
        if (tray == null) return;
        var t = s.Paused ? "Sakura Clip: пауза" : s.Recording ? "Sakura Clip: " + s.Source : "Sakura Clip: ждёт игру";
        if (t.Length > 60) t = t[..60]; if (tray.Text != t) tray.Text = t;
        pauseItem!.Text = s.Paused ? "Продолжить запись" : "Приостановить запись";
    }
    public void Quit()
    {
        window?.KeepPlace(); exiting = true; if (tray != null) tray.Visible = false; SystemEvents.SessionSwitch -= OnSession;
        keys?.Dispose(); Recorder.Dispose(); Auto.Dispose(); Log.Write("Выход"); Shutdown();
    }

    public static string Version => typeof(App).Assembly.GetName().Version!.ToString(3);
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool Autostart
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return (k?.GetValue("SakuraClip") as string)?.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase) == true; }
        set { using var k = Registry.CurrentUser.CreateSubKey(RunKey); if (value) k.SetValue("SakuraClip", $"\"{Environment.ProcessPath}\" --tray"); else k.DeleteValue("SakuraClip", false); }
    }
}
