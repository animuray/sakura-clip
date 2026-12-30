using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SakuraClip;

// Меню у значка возле часов, в стиле программы. Это отдельное окошко: обычное меню WPF у программы без активного окна закрывается само
public sealed class TrayMenu : Window
{
    static TrayMenu? now; readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(60) }; readonly StackPanel list = new(); IntPtr own; bool held = true, gone;
    readonly TextBlock title = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold }, note = new() { FontSize = 12, Margin = new(0, 1, 0, 0) }; readonly Ellipse dot = new() { Width = 11, Height = 11, StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
    static object R(string k) => Application.Current.FindResource(k);
    static Brush B(string k) => (Brush)R(k);
    internal static TrayMenu? Now => now;
    internal Button[] Rows => list.Children.OfType<Button>().ToArray();

    TrayMenu(RecorderState st, Settings s, Action open, Action clip, Action pause, Action quit)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; Topmost = true; ResizeMode = ResizeMode.NoResize; SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.Manual; Opacity = 0;
        Title = "Меню Sakura Clip"; FontFamily = (FontFamily)R("Ui"); FontSize = 13; Foreground = B("Ink"); UseLayoutRounding = true;
        list.Children.Add(Head()); list.Children.Add(Line());
        Add("Открыть", "IApp", open); Add("Сохранить клип", "IFilm", clip, Hotkeys.Pretty(s.ClipHotkey), st.Recording); Add(st.Paused ? "Продолжить запись" : "Приостановить запись", st.Paused ? "IPlay" : "IPause", pause, solid: true);
        list.Children.Add(Line()); Add("Выход", "IPower", quit); Update(st);
        KeyboardNavigation.SetDirectionalNavigation(list, KeyboardNavigationMode.Cycle); KeyboardNavigation.SetTabNavigation(list, KeyboardNavigationMode.Cycle);
        Content = new Border { Background = B("Solid"), BorderBrush = B("LineStrong"), BorderThickness = new(1), CornerRadius = new(14), Padding = new(6), MinWidth = 256, Child = list };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Shut(); } }; Deactivated += (_, _) => Shut(); watch.Tick += (_, _) => Watch(); Closing += (_, _) => { gone = true; watch.Stop(); if (now == this) now = null; };
    }
    public static void Open(RecorderState st, Settings s, Action open, Action clip, Action pause, Action quit)
    {
        now?.Shut(); var m = now = new TrayMenu(st, s, open, clip, pause, quit); var at = System.Windows.Forms.Cursor.Position; m.ShowActivated = false; m.Show(); m.own = new WindowInteropHelper(m).Handle;
        // сначала на нужный экран, чтобы размер посчитался в его масштабе, потом точно на место: над курсором и не на панели задач
        Win32.SetWindowPos(m.own, IntPtr.Zero, at.X, at.Y, 0, 0, 0x15); m.UpdateLayout(); m.Place(at); m.Dispatcher.BeginInvoke(() => { if (!m.gone) { m.Place(at); m.Opacity = 1; } }, DispatcherPriority.Loaded);
        Win32.SetForegroundWindow(m.own); m.Activate(); m.list.Focus(); m.watch.Start();
    }
    void Place(System.Drawing.Point at)
    {
        Win32.GetWindowRect(own, out var r); int w = r.R - r.L, h = r.B - r.T; var mon = Win32.MonitorFromPoint(at, 2); var work = Win32.Monitors().Where(x => x.Handle == mon).Select(x => x.Work).FirstOrDefault(); if (work.R <= work.L) return;
        int x = Math.Clamp(at.X - w / 2, work.L + 8, Math.Max(work.L + 8, work.R - w - 8)), y = Math.Min(at.Y - 10, work.B - 8) - h; if (y < work.T + 8) y = Math.Clamp(at.Y + 10, work.T + 8, Math.Max(work.T + 8, work.B - h - 8));
        Win32.SetWindowPos(own, IntPtr.Zero, x, y, 0, 0, 0x15);
    }
    void Shut() { if (gone) return; gone = true; Close(); }
    // Щелчок мимо закрывает меню, даже если Windows не дала ему стать активным окном
    void Watch()
    {
        bool down = new[] { 1, 2, 4 }.Any(k => (Win32.GetAsyncKeyState(k) & 0x8000) != 0), press = down && !held; held = down; if (!press || !Win32.GetWindowRect(own, out var r)) return;
        var p = System.Windows.Forms.Cursor.Position; if (p.X < r.L || p.X >= r.R || p.Y < r.T || p.Y >= r.B) Shut();
    }
    public static void State(RecorderState st) => now?.Update(st);
    void Update(RecorderState st)
    {
        title.Text = st.Paused ? "Запись на паузе" : st.Recording ? st.Screen && st.IsGame ? "Экран: " + st.Source : st.Source : st.Problem != null ? "Запись не идёт" : "Жду игру";
        int sec = st.BufferedSeconds; note.Text = st.Paused ? "Клипы сейчас не сохранятся" : st.Recording ? $"В памяти последние {sec / 60}:{sec % 60:00}" : st.Problem ?? "Запись начнётся сама";
        if (Rows.Length > 1) Rows[1].IsEnabled = st.Recording;   // сохранять есть что, только пока идёт запись
        dot.Fill = st.Recording ? B("Accent") : st.Problem != null && !st.Paused ? Brushes.IndianRed : B("Faint");
    }
    StackPanel Head()
    {
        title.Foreground = B("Strong"); note.Foreground = B("Muted"); foreach (var t in new[] { title, note }) { t.Width = 178; t.TextTrimming = TextTrimming.CharacterEllipsis; }
        dot.Stroke = B("Solid"); var logo = new Grid { Width = 32, Height = 32, Margin = new(0, 0, 11, 0) }; logo.Children.Add(new Image { Source = (ImageSource)R("Logo") }); logo.Children.Add(dot);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; text.Children.Add(title); text.Children.Add(note); var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(11, 7, 11, 6) }; row.Children.Add(logo); row.Children.Add(text); return row;
    }
    static Border Line() => new() { Height = 1, Background = B("Line"), Margin = new(8, 5, 8, 5) };
    void Add(string text, string icon, Action run, string? key = null, bool enabled = true, bool solid = false)
    {
        var art = new Path { Style = (Style)R("Icon"), Data = (Geometry)R(icon), Stroke = B("Muted") }; if (solid) { art.Fill = B("Muted"); art.StrokeThickness = 0; }
        var row = new DockPanel(); row.Children.Add(new Viewbox { Width = 17, Height = 17, Margin = new(0, 0, 12, 0), Child = art });
        if (key != null) { var k = new Border { Background = B("Hover"), CornerRadius = new(6), Padding = new(7, 1, 7, 2), Margin = new(14, 0, 0, 0), Child = new TextBlock { Text = key, FontSize = 11.5, Foreground = B("Muted") } }; DockPanel.SetDock(k, Dock.Right); row.Children.Add(k); }
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }); var b = new Button { Style = (Style)R("MenuRow"), Content = row, IsEnabled = enabled }; AutomationProperties.SetName(b, text);
        b.Click += (_, _) => { Shut(); Application.Current.Dispatcher.BeginInvoke(run, DispatcherPriority.Background); }; list.Children.Add(b);
    }
}
