// Установщик и удаление Sakura Clip. Один файл, собирается компилятором, который уже есть в Windows (C# 5).
// С вложенным архивом payload.zip это установщик, без него программа удаления.
// Без окна: /quiet [/dir="папка"] [/desktop=0|1] [/autostart=0|1] [/launch=0|1] [/data=1 удалить и настройки] [/portable=1 ничего не писать в реестр]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Microsoft.Win32;
using IO = System.IO;

static class Core
{
    public const string Name = "Sakura Clip", Exe = "SakuraClip.exe", List = "files.txt";
    const string Uninst = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SakuraClip", Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool Portable;
    public static string Version { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }
    public static Stream Payload() { return Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"); }
    public static bool HasPayload { get { return Assembly.GetExecutingAssembly().GetManifestResourceNames().Contains("payload.zip"); } }
    static string Shell(Environment.SpecialFolder f) { return IO.Path.Combine(Environment.GetFolderPath(f), Name + ".lnk"); }
    public static string Desktop { get { return Shell(Environment.SpecialFolder.DesktopDirectory); } }
    static string Menu { get { return Shell(Environment.SpecialFolder.Programs); } }

    // Уже установленная программа обновляется на своём месте, чтобы настройки остались с ней
    public static string DefaultDir()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(Uninst)) { var d = k == null ? null : k.GetValue("InstallLocation") as string; if (d != null && File.Exists(IO.Path.Combine(d, Exe))) return d; }
        var old = IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "SakuraClip"); if (File.Exists(IO.Path.Combine(old, Exe))) return old;
        return IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name);
    }
    // В чужую непустую папку не ставим: делаем в ней свою
    public static string Settle(string dir)
    {
        dir = IO.Path.GetFullPath(Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"'))); if (File.Exists(IO.Path.Combine(dir, Exe))) return dir;
        bool root = IO.Path.GetPathRoot(dir).TrimEnd('\\') == dir.TrimEnd('\\'); return root || (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) ? IO.Path.Combine(dir, Name) : dir.TrimEnd('\\');
    }
    public static bool Autostart(string dir) { using (var k = Registry.CurrentUser.OpenSubKey(Run)) { var v = k == null ? null : k.GetValue("SakuraClip") as string; return v != null && v.IndexOf(dir, StringComparison.OrdinalIgnoreCase) >= 0; } }

    static List<Process> Running(string dir)
    {
        var exe = IO.Path.Combine(dir, Exe); return Process.GetProcessesByName("SakuraClip").Where(p => { try { return string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase); } catch { return false; } }).ToList();
    }
    public static bool IsRunning(string dir) { return Running(dir).Count > 0; }
    static void Close(string dir)
    {
        var l = Running(dir); if (l.Count == 0) return; EventWaitHandle q;
        if (EventWaitHandle.TryOpenExisting(@"Local\SakuraClip.Quit", out q)) { q.Set(); foreach (var p in l) p.WaitForExit(10000); }   // сама допишет время в игре и автоклип
        foreach (var p in Running(dir)) { p.Kill(); p.WaitForExit(5000); } Thread.Sleep(300);
    }
    static void Retry(Action a) { for (int i = 0; ; i++) try { a(); return; } catch (Exception e) { if (i >= 20 || !(e is IOException || e is UnauthorizedAccessException)) throw; Thread.Sleep(250); } }
    static void Move(string from, string to) { Retry(() => { if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to); }); }
    static void Drop(string p) { if (Directory.Exists(p)) Retry(() => Directory.Delete(p, true)); else if (File.Exists(p)) Retry(() => File.Delete(p)); }

    public static void Install(string dir, bool desktop, bool autostart, Action<double> progress)
    {
        Directory.CreateDirectory(dir); string fresh = IO.Path.Combine(dir, "update.new"), old = IO.Path.Combine(dir, "update.old"); Drop(fresh); Drop(old);
        try
        {
            // сначала распаковываем рядом: если места не хватит, прежняя версия останется целой
            using (var zip = new ZipArchive(Payload(), ZipArchiveMode.Read))
            {
                long all = zip.Entries.Sum(e => e.Length), done = 0; var drive = new DriveInfo(IO.Path.GetPathRoot(dir)); if (drive.AvailableFreeSpace < all + (50L << 20)) throw new IOException("На диске мало места: нужно " + ((all >> 20) + 50) + " МБ");
                foreach (var e in zip.Entries)
                {
                    var to = IO.Path.GetFullPath(IO.Path.Combine(fresh, e.FullName)); if (!to.StartsWith(fresh + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(e.FullName);
                    if (e.Name.Length == 0) { Directory.CreateDirectory(to); continue; } Directory.CreateDirectory(IO.Path.GetDirectoryName(to)); e.ExtractToFile(to, true); done += e.Length; progress(0.9 * done / all);
                }
            }
            Close(dir); var names = Directory.EnumerateFileSystemEntries(fresh).Select(IO.Path.GetFileName).ToList(); Directory.CreateDirectory(old); var moved = new List<string>();
            var had = names; var list = IO.Path.Combine(dir, List); if (File.Exists(list)) had = names.Union(File.ReadAllLines(list).Where(Safe)).ToList();   // файлы прошлой версии, которых больше нет, тоже уйдут
            try
            {
                foreach (var n in had.Concat(new[] { List })) { var p = IO.Path.Combine(dir, n); if (File.Exists(p) || Directory.Exists(p)) { Move(p, IO.Path.Combine(old, n)); moved.Add(n); } }
                foreach (var n in names) Move(IO.Path.Combine(fresh, n), IO.Path.Combine(dir, n));
                File.WriteAllLines(list, names);
            }
            catch { foreach (var n in names) if (!moved.Contains(n) || File.Exists(IO.Path.Combine(old, n)) || Directory.Exists(IO.Path.Combine(old, n))) try { Drop(IO.Path.Combine(dir, n)); } catch { } foreach (var n in moved) try { Move(IO.Path.Combine(old, n), IO.Path.Combine(dir, n)); } catch { } throw; }
        }
        finally { try { Drop(fresh); } catch { } }
        try { Drop(old); } catch { }
        progress(0.95); if (!Portable) Register(dir, desktop, autostart); progress(1);
    }
    static bool Safe(string n) { return n.Length > 0 && n.IndexOfAny(IO.Path.GetInvalidFileNameChars()) < 0 && n != ".." && n != "." && !n.Equals("data", StringComparison.OrdinalIgnoreCase); }
    static void Register(string dir, bool desktop, bool autostart)
    {
        var exe = IO.Path.Combine(dir, Exe); Link(Menu, exe); if (desktop) Link(Desktop, exe); else if (File.Exists(Desktop)) File.Delete(Desktop);
        using (var k = Registry.CurrentUser.CreateSubKey(Run)) if (autostart) k.SetValue("SakuraClip", "\"" + exe + "\" --tray"); else k.DeleteValue("SakuraClip", false);
        using (var k = Registry.CurrentUser.CreateSubKey(Uninst))
        {
            var un = "\"" + IO.Path.Combine(dir, "Uninstall.exe") + "\""; k.SetValue("DisplayName", Name); k.SetValue("DisplayVersion", Version); k.SetValue("Publisher", "animuray"); k.SetValue("DisplayIcon", exe); k.SetValue("InstallLocation", dir); k.SetValue("UninstallString", un); k.SetValue("QuietUninstallString", un + " /quiet"); k.SetValue("URLInfoAbout", "https://github.com/animuray/sakura-clip");
            k.SetValue("NoModify", 1); k.SetValue("NoRepair", 1); k.SetValue("EstimatedSize", (int)(File.ReadAllLines(IO.Path.Combine(dir, List)).Sum(n => Size(IO.Path.Combine(dir, n))) >> 10), RegistryValueKind.DWord);
        }
    }
    static long Size(string p) { return Directory.Exists(p) ? new DirectoryInfo(p).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : File.Exists(p) ? new FileInfo(p).Length : 0; }
    static void Link(string at, string exe)
    {
        dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); dynamic l = sh.CreateShortcut(at); l.TargetPath = exe; l.WorkingDirectory = IO.Path.GetDirectoryName(exe); l.Description = "Клипы и скриншоты"; l.Save();
    }
    // Удаляется только то, что поставил установщик. Настройки по желанию, записи никогда
    public static void Remove(string dir, bool data, Action<double> progress)
    {
        var list = IO.Path.Combine(dir, List); if (!File.Exists(list) || !File.Exists(IO.Path.Combine(dir, Exe))) throw new IOException("Здесь нет Sakura Clip: " + dir);
        Close(dir); progress(0.3); try { using (var p = Process.Start(new ProcessStartInfo(IO.Path.Combine(dir, Exe), "--cleanup") { UseShellExecute = false })) p.WaitForExit(10000); } catch { }
        if (!Portable)
        {
            foreach (var l in new[] { Desktop, Menu }) try { if (File.Exists(l)) File.Delete(l); } catch { }
            if (Autostart(dir)) using (var k = Registry.CurrentUser.CreateSubKey(Run)) k.DeleteValue("SakuraClip", false);
            Registry.CurrentUser.DeleteSubKeyTree(Uninst, false);
        }
        progress(0.5); foreach (var n in File.ReadAllLines(list).Where(Safe)) Drop(IO.Path.Combine(dir, n)); Drop(list); if (data) Drop(IO.Path.Combine(dir, "data")); progress(0.95);
        if (!Directory.EnumerateFileSystemEntries(dir).Any()) try { Directory.Delete(dir); } catch { } progress(1);
    }
    public static void Launch(string dir) { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + IO.Path.Combine(dir, Exe) + "\"") { UseShellExecute = false }); }
}

sealed class SetupWindow : Window
{
    static Brush B(string c) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return b; }
    static readonly Brush Text_ = B("#F1F5F9"), Soft = B("#94A3B8"), Accent = B("#3B5BFD"), Field = B("#1E2638"), Line_ = B("#2A3550");
    readonly bool remove; string dir; readonly TextBlock title, note; readonly StackPanel body; readonly Border bar; readonly Grid track; readonly Button go, no; bool busy, done; CheckBox a, b; TextBox path;

    public SetupWindow(bool remove, string dir)
    {
        this.remove = remove; this.dir = dir; Title = Core.Name; Width = 540; SizeToContent = SizeToContent.Height; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterScreen; FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 14; Foreground = Text_;
        var g = new LinearGradientBrush(Color.FromRgb(0x14, 0x1C, 0x46), Color.FromRgb(0x0B, 0x0F, 0x19), 60); var root = new Border { CornerRadius = new CornerRadius(20), Background = g, BorderBrush = Line_, BorderThickness = new Thickness(1), Padding = new Thickness(30, 28, 30, 26) }; root.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        var p = new StackPanel(); root.Child = p; Content = root; var head = new DockPanel(); p.Children.Add(head); head.Children.Add(Logo()); var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) }; head.Children.Add(t);
        title = new TextBlock { FontSize = 23, FontWeight = FontWeights.Bold }; note = new TextBlock { Foreground = Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }; t.Children.Add(title); t.Children.Add(note);
        body = new StackPanel { Margin = new Thickness(0, 22, 0, 0) }; p.Children.Add(body);
        bar = new Border { CornerRadius = new CornerRadius(3), Background = Accent, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 }; track = new Grid { Height = 6, Margin = new Thickness(0, 22, 0, 0), Visibility = Visibility.Collapsed }; track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Field }); track.Children.Add(bar); p.Children.Add(track);
        var f = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 26, 0, 0) }; p.Children.Add(f); no = Btn("Отмена", false); go = Btn("", true); go.Margin = new Thickness(10, 0, 0, 0); f.Children.Add(no); f.Children.Add(go); no.Click += (s, e) => Close(); go.Click += (s, e) => Go(); go.IsDefault = true; no.IsCancel = true;
        if (remove) { title.Text = "Удалить Sakura Clip?"; note.Text = "Клипы и скриншоты останутся на диске."; go.Content = "Удалить"; body.Children.Add(a = Box("Удалить и настройки: альбомы, отметки, статистику", false)); }
        else
        {
            bool update = File.Exists(IO.Path.Combine(dir, Core.Exe)); title.Text = "Sakura Clip"; note.Text = "Версия " + Core.Version + (update ? ". Обновление, настройки и клипы сохранятся" : ". Клипы и скриншоты без интернета"); go.Content = update ? "Обновить" : "Установить";
            body.Children.Add(new TextBlock { Text = "Папка программы", Foreground = Soft, Margin = new Thickness(0, 0, 0, 6) }); var d = new DockPanel(); var o = Btn("Обзор", false); DockPanel.SetDock(o, Dock.Right); o.Margin = new Thickness(8, 0, 0, 0); d.Children.Add(o); path = new TextBox { Text = dir, Background = Field, Foreground = Text_, CaretBrush = Text_, BorderBrush = Line_, Padding = new Thickness(10, 8, 10, 8), VerticalContentAlignment = VerticalAlignment.Center }; d.Children.Add(path); body.Children.Add(d);
            o.Click += (s, e) => { using (var w = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = path.Text, Description = "Куда установить Sakura Clip" }) if (w.ShowDialog() == System.Windows.Forms.DialogResult.OK) path.Text = Core.Settle(w.SelectedPath); };
            body.Children.Add(a = Box("Ярлык на рабочем столе", !update || File.Exists(Core.Desktop))); a.Margin = new Thickness(0, 18, 0, 0); body.Children.Add(b = Box("Запускать вместе с Windows", update ? Core.Autostart(dir) : true));
            if (Core.IsRunning(dir)) body.Children.Add(new TextBlock { Text = "Sakura Clip сейчас работает. Она закроется, и последние минуты записи в памяти пропадут. Нужный момент сохрани заранее.", TextWrapping = TextWrapping.Wrap, Foreground = B("#FBBF24"), Margin = new Thickness(0, 16, 0, 0) });
        }
    }
    static UIElement Logo()
    {
        var c = new Canvas { Width = 200, Height = 200 }; var g = Geometry.Parse("M100 98C84 78 78 54 88 38 93 30 99 34 100 44 101 34 107 30 112 38 122 54 116 78 100 98Z"); var f = new LinearGradientBrush(Colors.White, Color.FromRgb(0xA9, 0xB8, 0xD4), 70);
        for (int i = 0; i < 5; i++) { var r = new RotateTransform(i * 72, 100, 100); c.Children.Add(new System.Windows.Shapes.Path { Data = g, Fill = f, RenderTransform = r }); r.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(i * 72 - 60, i * 72, TimeSpan.FromMilliseconds(900 + i * 90)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }); }
        var e = new Ellipse { Width = 30, Height = 30, Fill = Accent }; Canvas.SetLeft(e, 85); Canvas.SetTop(e, 85); c.Children.Add(e); return new Viewbox { Width = 84, Height = 84, Child = c };
    }
    static ControlTemplate Round(Type t, double r) { var f = new FrameworkElementFactory(typeof(Border)); f.SetValue(Border.CornerRadiusProperty, new CornerRadius(r)); f.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent }); var c = new FrameworkElementFactory(typeof(ContentPresenter)); c.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center); c.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center); c.SetValue(FrameworkElement.MarginProperty, new Thickness(18, 0, 18, 1)); f.AppendChild(c); return new ControlTemplate(t) { VisualTree = f }; }
    static Button Btn(string text, bool main)
    {
        var b = new Button { Content = text, Height = 40, MinWidth = 96, FontWeight = FontWeights.SemiBold, Foreground = Text_, Background = main ? Accent : Field, Template = Round(typeof(Button), 11), Cursor = Cursors.Hand }; b.MouseEnter += (s, e) => b.Opacity = 0.86; b.MouseLeave += (s, e) => b.Opacity = 1; b.IsEnabledChanged += (s, e) => b.Opacity = b.IsEnabled ? 1 : 0.45; return b;
    }
    static CheckBox Box(string text, bool on) { return new CheckBox { Content = new TextBlock { Text = text, Margin = new Thickness(6, 0, 0, 0), Foreground = Text_ }, IsChecked = on, Margin = new Thickness(0, 12, 0, 0), VerticalContentAlignment = VerticalAlignment.Center }; }
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e) { if (busy) e.Cancel = true; base.OnClosing(e); }

    async void Go()
    {
        if (done) { if (!remove) try { Core.Launch(dir); } catch { } Close(); return; }
        try { if (!remove) dir = Core.Settle(path.Text); } catch { note.Text = "Такой папки быть не может. Проверь путь."; return; }
        bool x = a.IsChecked == true, y = b != null && b.IsChecked == true; busy = true; body.IsEnabled = go.IsEnabled = no.IsEnabled = false; body.Opacity = 0.5; track.Visibility = Visibility.Visible; note.Text = remove ? "Удаляю…" : "Устанавливаю…"; string fail = null;
        Action<double> show = v => Dispatcher.BeginInvoke(new Action(() => bar.Width = track.ActualWidth * v));
        await System.Threading.Tasks.Task.Run(() => { try { if (remove) Core.Remove(dir, x, show); else Core.Install(dir, x, y, show); } catch (Exception e) { fail = e.Message; } });
        busy = false; go.IsEnabled = no.IsEnabled = true; if (fail != null) { title.Text = remove ? "Удалить не получилось" : "Установить не получилось"; note.Text = fail; go.Content = "Ещё раз"; body.IsEnabled = true; body.Opacity = 1; track.Visibility = Visibility.Collapsed; return; }
        done = true; body.Visibility = Visibility.Collapsed; if (remove) { title.Text = "Sakura Clip удалена"; note.Text = x ? "Клипы и скриншоты остались на диске." : "Клипы, скриншоты и настройки остались на диске."; go.Content = "Готово"; no.Visibility = Visibility.Collapsed; } else { title.Text = "Готово"; note.Text = "Sakura Clip установлена. Она живёт возле часов и записывает сама."; go.Content = "Запустить"; no.Content = "Закрыть"; }
    }
    public void Shot(string file) { UpdateLayout(); var r = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32); r.Render(this); var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(r)); using (var s = File.Create(file)) e.Save(s); }
}

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Func<string, string> arg = n => args.Where(a => a.StartsWith("/" + n + "=", StringComparison.OrdinalIgnoreCase)).Select(a => a.Substring(n.Length + 2)).FirstOrDefault(); Func<string, bool, bool> flag = (n, or) => arg(n) == null ? or : arg(n) != "0";
        bool quiet = args.Contains("/quiet"), remove = !Core.HasPayload; Core.Portable = flag("portable", false); var me = Assembly.GetExecutingAssembly().Location;
        try
        {
            // опечатка в параметре не должна кончиться установкой не туда
            var known = new[] { "dir", "desktop", "autostart", "launch", "data", "portable", "shot" }; var odd = args.FirstOrDefault(a => a != "/quiet" && !known.Any(k => a.StartsWith("/" + k + "=", StringComparison.OrdinalIgnoreCase)));
            if (odd != null) throw new ArgumentException("Непонятный параметр: " + odd); if (Core.Portable && !remove && arg("dir") == null) throw new ArgumentException("Для /portable=1 нужна папка: /dir=\"папка\"");
            if (remove && arg("dir") == null)   // программа не может удалить сама себя: дальше работает копия из временной папки
            {
                var t = IO.Path.Combine(IO.Path.GetTempPath(), "SakuraClipUninstall-" + Guid.NewGuid().ToString("N").Substring(0, 8)); Directory.CreateDirectory(t); var copy = IO.Path.Combine(t, "Uninstall.exe"); File.Copy(me, copy);
                var p = Process.Start(new ProcessStartInfo(copy, "\"/dir=" + IO.Path.GetDirectoryName(me) + "\" " + string.Join(" ", args)) { UseShellExecute = false }); if (quiet) p.WaitForExit(); return quiet ? p.ExitCode : 0;
            }
            var dir = arg("dir") ?? Core.DefaultDir(); if (!remove) dir = Core.Settle(dir); int code = 0;
            if (quiet)
            {
                if (remove) Core.Remove(dir, flag("data", false), v => { }); else { bool update = File.Exists(IO.Path.Combine(dir, Core.Exe)); Core.Install(dir, flag("desktop", !update || File.Exists(Core.Desktop)), flag("autostart", update && Core.Autostart(dir)), v => { }); if (flag("launch", true)) Core.Launch(dir); }
            }
            else
            {
                var app = new Application(); var w = new SetupWindow(remove, dir); if (arg("shot") != null) { w.Left = -6000; w.WindowStartupLocation = WindowStartupLocation.Manual; w.ShowActivated = false; w.Loaded += async (s, e) => { await System.Threading.Tasks.Task.Delay(1600); w.Shot(arg("shot")); w.Close(); }; }
                app.Run(w);
            }
            if (remove && me.IndexOf("SakuraClipUninstall-", StringComparison.Ordinal) > 0) Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 4 127.0.0.1 >nul & rmdir /s /q \"" + IO.Path.GetDirectoryName(me) + "\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = IO.Path.GetTempPath() });
            return code;
        }
        catch (Exception e) { if (quiet) Console.Error.WriteLine(e.Message); else MessageBox.Show(e.Message, Core.Name); return 1; }
    }
}
