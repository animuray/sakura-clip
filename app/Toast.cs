using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SakuraClip;

// Маленькое уведомление в углу. Не попадает в запись и не показывается поверх игры, которая держит экран монопольно
sealed class Toast : Window
{
    static readonly List<Toast> current = []; const uint NoActivate = 0x10, NoSize = 1, NoMove = 2;
    Toast(SaveResult r, RECT area)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true; ShowInTaskbar = false; ShowActivated = false; Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight; Title = "Sakura Clip: уведомление"; IsHitTestVisible = false;
        var text = new StackPanel { Margin = new(14, 10, 20, 11) };
        text.Children.Add(new TextBlock { Text = r.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        text.Children.Add(new TextBlock { Text = r.Text, FontSize = 12.5, Margin = new(0, 2, 0, 0), MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = new SolidColorBrush(Color.FromRgb(0xB9, 0xBF, 0xC9)) });
        var row = new DockPanel(); var logo = new Image { Source = (ImageSource)Application.Current.FindResource("Logo"), Width = 34, Height = 34, Margin = new(14, 0, 0, 0) }; var bar = new Border { Width = 4, Background = new SolidColorBrush(r.Ok ? Color.FromRgb(0x3B, 0x5B, 0xFD) : Color.FromRgb(0xF2, 0x5C, 0x54)) };
        DockPanel.SetDock(bar, Dock.Left); row.Children.Add(bar); DockPanel.SetDock(logo, Dock.Left); row.Children.Add(logo); row.Children.Add(text);
        Content = new Border { Background = new SolidColorBrush(Color.FromArgb(0xF5, 0x0F, 0x17, 0x2A)), CornerRadius = new(12), ClipToBounds = true, Child = row };
        FontFamily = new("Segoe UI");
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Win32.SetWindowLongPtrW(h, -20, (IntPtr)((long)Win32.GetWindowLongPtrW(h, -20) | 0x08000000 | 0x80 | 0x20));   // не активировать, не показывать в Alt+Tab, пропускать мышь
            // При переезде на экран с другим масштабом WPF сам меняет размер окна и делает его активным, несмотря на стили: игра теряет фокус и сворачивается.
            // Поэтому активация уведомлений запрещена совсем, а двигаем окно только после этого: Loaded бывает раньше, чем SourceInitialized
            Win32.NeverActivate(h); Closed += (_, _) => Win32.NeverActivate(h, false);
            if (Environment.GetEnvironmentVariable("SAKURACLIP_DATA") == null) Win32.SetWindowDisplayAffinity(h, 0x11);   // не показывать в записи
            // сначала на нужный экран (там может быть другой масштаб), потом в угол по получившемуся размеру
            Win32.SetWindowPos(h, Top_, area.L + 20, area.T + 20, 0, 0, NoSize | NoActivate);
            Dispatcher.BeginInvoke(() => { UpdateLayout(); Win32.GetWindowRect(h, out var w); int gap = (int)(20 * VisualTreeHelper.GetDpi(this).DpiScaleX); Win32.SetWindowPos(h, Top_, area.R - w.W - gap, area.T + gap, 0, 0, NoSize | NoActivate); Opacity = 1; }, DispatcherPriority.Loaded);
        };
        Opacity = 0; WindowStartupLocation = WindowStartupLocation.Manual; Left = Top = 0;
    }
    static readonly IntPtr Top_ = -1;
    // На экране, где сейчас окно. Но если игра держит экран монопольно, окно поверх не видно или выбивает игру из полного экрана,
    // поэтому тогда только на остальных экранах, а если их нет, остаётся звук
    static List<RECT> Places(out bool full)
    {
        full = Win32.FullScreenGame; var all = Win32.Monitors(); var fg = Win32.GetForegroundWindow(); var at = Win32.MonitorFromWindow(fg, 1);
        if (!full) { var main = all.Where(m => m.Handle == at).ToList(); return (main.Count > 0 ? main : all).Take(1).Select(m => m.Work).ToList(); }
        // какой экран занят игрой, понятно, только если её окно сейчас впереди и закрывает его целиком
        Win32.GetWindowRect(fg, out var w); if (!all.Any(m => m.Handle == at && w.L <= m.Screen.L && w.T <= m.Screen.T && w.R >= m.Screen.R && w.B >= m.Screen.B)) return [];
        return all.Where(m => m.Handle != at).Select(m => m.Work).ToList();
    }
    // Проверка: где на самом деле оказались уведомления, если считать, что игра держит экран целиком
    internal static async void Test()
    {
        foreach (var o in current.ToList()) o.Close(); current.Clear(); int n = 0;
        foreach (var (_, scr, work) in Win32.Monitors())
        {
            var t = new Toast(new(true, "Клип сохранён", "VALORANT · 3:00", null), work); current.Add(t); t.Show(); await System.Threading.Tasks.Task.Delay(500); Win32.GetWindowRect(new WindowInteropHelper(t).Handle, out var w);
            Log.Write($"тест: экран {scr.L},{scr.T} {scr.W}x{scr.H}, уведомление {w.L},{w.T} {w.W}x{w.H}, до правого края {work.R - w.R}, целиком внутри {w.L >= scr.L && w.R <= scr.R && w.T >= scr.T && w.B <= scr.B}, видно {t.Opacity}"); n++;
        }
        var first = Win32.Monitors()[0].Handle; await System.Threading.Tasks.Task.Run(() => Engine.EngineMonitorShot(Path.Combine(Settings.DataDir, "toast.jpg"), first, 0)); Log.Write($"тест: готово, экранов {n}, полный экран {Win32.FullScreenGame}");
    }
    // Проверка поверх полноэкранной программы (test/fullscreen.cpp): те же два уведомления, что и при каждом клипе
    internal static async void TestGame()
    {
        for (int i = 0; i < 8; i++) { Log.Write($"тест: клип {i + 1}, полный экран {Win32.FullScreenGame}"); Show(new(true, "Сохраняю клип…", "Проверка", null)); await System.Threading.Tasks.Task.Delay(700); Show(new(true, "Клип сохранён", "Проверка", "тест")); await System.Threading.Tasks.Task.Delay(3300); }
        Log.Write("тест: конец");
    }
    public static void Show(SaveResult r)
    {
        foreach (var o in current.ToList()) o.Close(); current.Clear();
        var places = Places(out bool full); var l = places.Select(p => new Toast(r, p)).ToList(); current.AddRange(l); foreach (var t in l) t.Show();
        if (r.Path != null) Log.Write($"Уведомление: {(full ? "игра на полный экран" : "обычный экран")}, {(places.Count == 0 ? "только звук" : string.Join(" и ", places.Select(p => $"{p.W}x{p.H}")))}"); if (l.Count == 0) return;
        // обычное окно игры может оказаться выше: пока уведомление видно, возвращаем его наверх. Если игра тем временем заняла экран монопольно, сразу убираем
        var keep = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        keep.Tick += (_, _) =>
        {
            if (!current.Contains(l[0])) { keep.Stop(); return; } if (full) return;
            if (Win32.FullScreenGame) { keep.Stop(); foreach (var t in l) { t.Close(); current.Remove(t); } return; }
            foreach (var t in l) Win32.SetWindowPos(new WindowInteropHelper(t).Handle, Top_, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
        };
        keep.Start();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(r.Ok ? 2.5 : 4.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop(); if (!current.Contains(l[0])) return;
            foreach (var t in l) { var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)); fade.Completed += (_, _) => { t.Close(); current.Remove(t); }; t.BeginAnimation(OpacityProperty, fade); }
        };
        timer.Start();
    }

    // Короткий сигнал: вверх = сохранено, вниз = ошибка. В полноэкранной игре громче, потому что уведомление может быть не видно
    static readonly SoundPlayer Good = Make(740, 988, 3800), Bad = Make(440, 311, 3800), GoodLoud = Make(740, 988, 11000), BadLoud = Make(440, 311, 11000);
    public static void Beep(bool ok) { try { (Win32.FullScreenGame ? ok ? GoodLoud : BadLoud : ok ? Good : Bad).Play(); } catch { } }
    static SoundPlayer Make(double a, double b, int loud)
    {
        const int rate = 48000, n = rate * 16 / 100; var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
        double ph = 0;
        for (int i = 0; i < n; i++) { bool second = i >= n / 2; int k = second ? i - n / 2 : i; ph += 2 * Math.PI * (second ? b : a) / rate; double env = Math.Min(1, k / 200.0) * Math.Exp(-k / 1800.0); w.Write((short)(Math.Sin(ph) * env * loud)); }
        ms.Position = 0; var p = new SoundPlayer(ms); p.Load(); return p;
    }
}
