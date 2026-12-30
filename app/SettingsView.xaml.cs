using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace SakuraClip;

public partial class SettingsView : UserControl
{
    readonly Settings s = App.Current.Settings; readonly DispatcherTimer apply = new() { Interval = TimeSpan.FromMilliseconds(700) }; bool loading = true; Button? picking;
    public event Action? Changed, FoldersChanged;

    public SettingsView()
    {
        InitializeComponent();
        apply.Tick += (_, _) => { apply.Stop(); App.Current.Commit(true); };
        PreviewKeyDown += PickKey;
        IsVisibleChanged += (_, _) => { EndPick(); Watch(); }; live.Tick += (_, _) => Shots();
        FillAll(); Labels(); loading = false; Open(SClip);
    }

    // ---- разделы: слева список, под открытым разделом его настройки
    StackPanel? section; readonly DispatcherTimer live = new() { Interval = TimeSpan.FromSeconds(3) };
    StackPanel[] Sections => [SClip, SAuto, SQual, SScreen, SSound, SApp];
    static IEnumerable<SettingCard> Cards(StackPanel s) => s.Children.OfType<Tiles>().SelectMany(t => t.Children.OfType<SettingCard>());
    void Open(StackPanel s)
    {
        section = s; EndPick(); foreach (var x in Sections) x.Visibility = x == s ? Visibility.Visible : Visibility.Collapsed;
        SecTitle.Text = (string)s.Tag; Scroll.ScrollToTop(); Nav.Children.Clear();
        foreach (var x in Sections)
        {
            var b = new RadioButton { Style = (Style)FindResource("Nav"), GroupName = "settings", Content = x.Tag, IsChecked = x == s }; Look.SetIcon(b, Look.GetIcon(x)); var to = x; b.Checked += (_, _) => Open(to); Nav.Children.Add(b);
            if (x != s) continue;
            foreach (var c in Cards(x)) { var card = c; var i = new Button { Style = (Style)FindResource("SubNav"), Content = new TextBlock { Text = c.Title, TextWrapping = TextWrapping.Wrap } }; System.Windows.Automation.AutomationProperties.SetName(i, "К настройке: " + c.Title); i.Click += (_, _) => Reveal(card); Nav.Children.Add(i); }
        }
        Watch();
    }
    async void Reveal(SettingCard c) { foreach (var x in Cards(section!)) x.Lit = false; c.BringIntoView(); c.Lit = true; await Task.Delay(1600); c.Lit = false; }
    public void Fit(bool compact) { NavCol.Width = new(compact ? 66 : 232); NavGap.Width = new(compact ? 14 : 22); }
    // Для проверки вида
    internal void OpenAt(int i) => Open(Sections[i]);

    // ---- живые превью экранов: снимаются, только пока этот раздел на виду
    bool shooting;
    void Watch() { bool on = IsVisible && section == SScreen; if (on && !live.IsEnabled) { ShowMonitors(); live.Start(); Shots(); } else if (!on) live.Stop(); }
    void ShowMonitors()
    {
        Monitors.Children.Clear(); var all = Forms.Screen.AllScreens; var cur = Recorder.ScreenFor(s).DeviceName;
        for (int i = 0; i < all.Length; i++)
        {
            var m = all[i]; bool on = m.DeviceName == cur; double h = 128, w = Math.Clamp(h * m.Bounds.Width / m.Bounds.Height, 72, 300);
            var img = new Border { Width = w, Height = h, CornerRadius = new(10), Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1D, 0x30)), Tag = m };
            var text = new StackPanel { Margin = new(2, 10, 0, 0) }; text.Children.Add(new TextBlock { Text = $"Экран {i + 1}" + (m.Primary ? ", основной" : ""), FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Strong") }); text.Children.Add(new TextBlock { Text = $"{m.Bounds.Width}×{m.Bounds.Height}" + (on ? "  ·  записывается" : ""), FontSize = 12.5, Foreground = (Brush)FindResource(on ? "Ink" : "Muted"), Margin = new(0, 2, 0, 0) });
            var p = new StackPanel(); p.Children.Add(img); p.Children.Add(text);
            var b = new Button { Content = p, Padding = new(10), Margin = new(0, 0, 12, 0), Background = (Brush)FindResource(on ? "AccentSoft" : "Hover"), BorderBrush = (Brush)FindResource(on ? "Accent" : "Line"), BorderThickness = new(on ? 2 : 1) }; Look.SetRound(b, new(16)); System.Windows.Automation.AutomationProperties.SetName(b, $"Экран {i + 1}");
            b.Click += (_, _) => { s.Monitor = m.Primary ? "" : m.DeviceName; Touch(true); ShowMonitors(); Shots(); }; Monitors.Children.Add(b);
        }
    }
    async void Shots()
    {
        if (shooting) return; shooting = true;
        try
        {
            foreach (var b in Monitors.Children.OfType<Button>().Select(x => (Border)((StackPanel)x.Content).Children[0]).ToList())
            {
                var r = ((Forms.Screen)b.Tag).Bounds; var f = Path.Combine(Settings.DataDir, "screen.tmp.jpg");
                var img = await Task.Run(() => { try { return Engine.EngineMonitorShot(f, Win32.MonitorFromPoint(new(r.X + r.Width / 2, r.Y + r.Height / 2), 2), 480) < 0 ? null : Library.Thumb(f, 0); } finally { try { File.Delete(f); } catch { } } });   // снимок сразу удаляется
                if (img != null) b.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            }
        }
        catch (Exception e) { Log.Write("Превью экрана: " + e.Message); }
        finally { shooting = false; }
    }
    sealed record Opt(string Text, object Value) { public override string ToString() => Text; }
    static void Fill<TV>(ComboBox c, TV cur, Action<TV> set, IEnumerable<(string, TV)> items, Action changed) where TV : notnull
    {
        foreach (var (t, v) in items) c.Items.Add(new Opt(t, v));
        c.SelectedItem = c.Items.Cast<Opt>().FirstOrDefault(o => o.Value.Equals(cur));
        if (c.SelectedItem == null) { var o = new Opt(cur.ToString()!, cur); c.Items.Add(o); c.SelectedItem = o; }
        c.SelectionChanged += (_, _) => { if (c.SelectedItem is Opt o) { set((TV)o.Value); changed(); } };
    }
    void Check(CheckBox c, bool v, Action<bool> set, bool engine) { c.IsChecked = v; RoutedEventHandler h = (_, _) => { set(c.IsChecked == true); Touch(engine); }; c.Checked += h; c.Unchecked += h; }
    void Touch(bool engine) { if (loading) return; Labels(); Changed?.Invoke(); if (engine) { apply.Stop(); apply.Start(); } else App.Current.Commit(false); }

    void FillAll()
    {
        void E() => Touch(true);
        Fill(Length, s.ClipSeconds, v => s.ClipSeconds = v, [("15 секунд", 15), ("30 секунд", 30), ("1 минута", 60), ("2 минуты", 120), ("3 минуты", 180), ("5 минут", 300), ("10 минут", 600)], E);
        Fill(Res, s.Height, v => s.Height = v, [("720p", 720), ("1080p", 1080), ("1440p", 1440), ("2160p (4K)", 2160)], E);
        Fill(Fps, s.Fps, v => s.Fps = v, [("30", 30), ("60", 60), ("120", 120)], E);
        Fill(Bitrate, s.BitrateMbps, v => s.BitrateMbps = v, new[] { 4, 6, 8, 10, 15, 20, 30 }.Select(b => ($"{b} Мбит/с", b)), E);
        Fill(Codec, s.Hevc, v => s.Hevc = v, [("H.265", true), ("H.264", false)], E);
        Fill(MicDev, s.MicId, v => s.MicId = v, new[] { ("По умолчанию", "") }.Concat(Engine.Mics().Select(m => (m.Name, m.Id))), E);
        Check(Desktop, s.RecordDesktop, v => s.RecordDesktop = v, true); Check(Cursor_, s.Cursor, v => s.Cursor = v, true);
        Check(Sys, s.SystemAudio, v => { s.SystemAudio = v; MixD.IsEnabled = MixO.IsEnabled = v; }, true); MixD.IsEnabled = MixO.IsEnabled = s.SystemAudio; Check(MixD, s.MixDiscord, v => s.MixDiscord = v, true); Check(MixO, s.MixOther, v => s.MixOther = v, true); Check(Mic, s.Microphone, v => s.Microphone = v, true); Check(Split, s.SeparateTracks, v => s.SeparateTracks = v, true);
        Check(Notes, s.Notifications, v => s.Notifications = v, false); Check(Snd, s.Sound, v => s.Sound = v, false); Check(Auto, App.Autostart, v => App.Autostart = v, false);
        SysVol.Value = s.SystemVolume; SysVol.ValueChanged += (_, _) => { s.SystemVolume = (int)SysVol.Value; E(); };
        MicVol.Value = s.MicVolume; MicVol.ValueChanged += (_, _) => { s.MicVolume = (int)MicVol.Value; E(); };
        AppNote.Text = $"Запуск и уведомления. Версия {App.Version}."; ShowGames(); ShowFolders();
        void Dim() { bool a = s.Auto; AutoLen.IsEnabled = DotaOn.IsEnabled = AchOn.IsEnabled = a; ValPicks.IsEnabled = a && s.ValorantAuto; DotaPicks.IsEnabled = a && s.DotaAuto; AchRate.IsEnabled = a && s.SteamAuto; }
        Check(AutoOn, s.Auto, v => { s.Auto = v; Dim(); }, false); Check(ValOn, s.ValorantAuto, v => { s.ValorantAuto = v; Dim(); }, false); Check(DotaOn, s.DotaAuto, v => { s.DotaAuto = v; Dim(); }, false); Check(AchOn, s.SteamAuto, v => { s.SteamAuto = v; Dim(); }, false);
        Fill(AutoLen, s.AutoSeconds, v => s.AutoSeconds = v, [("30 секунд", 30), ("1 минута", 60), ("1,5 минуты", 90), ("2 минуты", 120)], E);
        Fill(AchRate, s.SteamRarity, v => s.SteamRarity = v, [("Любое достижение", 100), ("Редкое: есть у 10% игроков или меньше", 10), ("Очень редкое: есть у 5% или меньше", 5)], () => Touch(false));
        Picks(ValPicks, s.ValorantEvents, [("Kill", "Убийство", "ISkull"), ("2K", "2K", "IZap"), ("3K", "3K", "IZap"), ("4K", "4K", "IZap"), ("Ace", "Эйс", "IStar"), ("Death", "Смерть", "ITomb")]);
        Picks(DotaPicks, s.DotaEvents, [("Kill", "Убийство", "ISkull"), ("Double Kill", "Double Kill", "IZap"), ("TRIPLE Kill", "TRIPLE Kill", "IZap"), ("ULTRA KILL!", "ULTRA KILL!", "IZap"), ("RAMPAGE!!!", "RAMPAGE!!!", "IZap"), ("Death", "Смерть", "ITomb"), ("Assist", "Помощь", "IUsers"), ("Aegis", "Подобран аегис", "IShield"), ("Aegis Snatched", "Украден аегис", "IShield")]);
        void Picks(WrapPanel box, System.Collections.Generic.List<string> on, (string, string, string)[] all) { foreach (var (key, text, icon) in all)
        {
            var b = new ToggleButton { Style = (Style)FindResource("Pick"), Content = text, IsChecked = on.Contains(key) }; Look.SetIcon(b, (Geometry)FindResource(icon)); box.Children.Add(b);
            RoutedEventHandler h = (_, _) => { on.Remove(key); if (b.IsChecked == true) on.Add(key); Touch(false); }; b.Checked += h; b.Unchecked += h;
        } }
        DotaCard.Note = DotaConfig.Found ? "Игра сама сообщает о событиях, это официальная возможность Valve. При включении в папку Dota 2 добавится маленький файл настроек. Если игра уже открыта, перезапусти её." : "Dota 2 на этом компьютере не найдена."; if (!DotaConfig.Found) DotaCard.IsEnabled = false; Dim();
    }
    void Labels()
    {
        ClipKey.Content = Hotkeys.Pretty(s.ClipHotkey); ShotKey.Content = Hotkeys.Pretty(s.ScreenshotHotkey); FolderRow.Note = s.Folder;
        SysVolRow.Note = $"{s.SystemVolume}%"; MicVolRow.Note = $"{s.MicVolume}%";
        int mb = s.BitrateMbps * s.ClipSeconds / 8 + s.ClipSeconds / 40 * (s.SeparateTracks ? 5 : 1); SizeNote.Text = $"С этими настройками клип займёт до {mb} МБ, а программа будет держать в оперативной памяти до {mb + 240} МБ.";
        var sc = Recorder.ScreenFor(s).Bounds; ResRow.Note = s.Height > sc.Height ? $"Твой экран {sc.Width}×{sc.Height}, поэтому запись будет в {sc.Height}p" : "Высота картинки в клипе";
    }
    void ShowGames()
    {
        GameList.Children.Clear();
        void Row(string text, string tip, string button, Action act)
        {
            var d = new DockPanel { Margin = new(0, 0, 0, 8) }; var x = new Button { Content = button, Padding = new(12, 6, 12, 6) }; DockPanel.SetDock(x, Dock.Right); x.Click += (_, _) => { act(); ShowGames(); App.Current.Commit(true); };
            d.Children.Add(x); d.Children.Add(new TextBlock { Text = text, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }); GameList.Children.Add(d);
        }
        // найденная сама программа может оказаться не игрой, например магазином
        if (App.Current.Recorder.GameExe is { } now && !s.ExtraGames.Contains(now, StringComparer.OrdinalIgnoreCase) && !s.NotGames.Contains(now, StringComparer.OrdinalIgnoreCase)) Row($"Сейчас запущена: {Path.GetFileNameWithoutExtension(now)}", now, "Это не игра", () => s.NotGames.Add(now));
        foreach (var g in s.NotGames.ToList()) Row($"{Path.GetFileNameWithoutExtension(g)}: не игра", g, "Снова считать игрой", () => s.NotGames.Remove(g));
        foreach (var g in s.ExtraGames.ToList())
        {
            var d = new DockPanel { Margin = new(0, 0, 0, 8) }; var x = new Button { Content = "Убрать", Padding = new(12, 6, 12, 6) }; DockPanel.SetDock(x, Dock.Right);
            x.Click += (_, _) => { s.ExtraGames.Remove(g); ShowGames(); App.Current.Commit(true); };
            d.Children.Add(x); d.Children.Add(new TextBlock { Text = Path.GetFileName(g), ToolTip = g, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }); GameList.Children.Add(d);
        }
    }
    void ShowFolders()
    {
        FolderList.Children.Clear();
        foreach (var f in Folders.List())
        {
            var d = new DockPanel { Margin = new(0, 0, 0, 8) }; var x = new Button { Content = "Убрать", Padding = new(12, 6, 12, 6), ToolTip = "Перестать показывать. Файлы останутся на месте" }; DockPanel.SetDock(x, Dock.Right); x.Click += (_, _) => { Folders.Remove(f); ShowFolders(); FoldersChanged?.Invoke(); };
            d.Children.Add(x); d.Children.Add(new TextBlock { Text = f, ToolTip = f, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }); FolderList.Children.Add(d);
        }
    }
    void AddFolder_Click(object o, RoutedEventArgs e) { var d = new OpenFolderDialog(); if (d.ShowDialog(Window.GetWindow(this)) != true) return; if (Folders.Add(d.FolderName, s.Folder) is { } why) Toast.Show(new(false, "Папка не добавлена", why, null)); else { ShowFolders(); FoldersChanged?.Invoke(); } }
    void AddGame_Click(object o, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = AddGame, Placement = PlacementMode.Bottom };
        void Add(string exe) { if (!s.ExtraGames.Contains(exe, StringComparer.OrdinalIgnoreCase)) s.ExtraGames.Add(exe); ShowGames(); App.Current.Commit(true); }
        foreach (var (title, exe) in Games.Candidates(s)) { var i = new MenuItem { Header = new TextBlock { Text = title }, ToolTip = exe }; i.Click += (_, _) => Add(exe); m.Items.Add(i); }
        var f = new MenuItem { Header = "Выбрать файл игры…" }; f.Click += (_, _) => { var d = new OpenFileDialog { Filter = "Программы (*.exe)|*.exe" }; if (d.ShowDialog(Window.GetWindow(this)) == true) Add(d.FileName); }; m.Items.Add(f);
        m.IsOpen = true;
    }
    void Folder_Click(object o, RoutedEventArgs e) { var d = new OpenFolderDialog { InitialDirectory = Directory.Exists(s.Folder) ? s.Folder : null }; if (d.ShowDialog(Window.GetWindow(this)) == true) { s.Folder = d.FolderName; Touch(true); } }

    void Key_Click(object o, RoutedEventArgs e) { EndPick(); picking = (Button)o; picking.Content = "Нажми клавишу, Esc отменит"; picking.Focus(); App.Current.Keys.Suspended = true; }
    public void EndPick() { if (picking == null) return; picking = null; App.Current.Keys.Suspended = false; Labels(); }
    void PickKey(object o, KeyEventArgs e)
    {
        if (picking == null) return;
        e.Handled = true; var k = e.Key == Key.System ? e.SystemKey : e.Key;
        if (k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if (k != Key.Escape)
        {
            var t = Hotkeys.Format(Keyboard.Modifiers & ~ModifierKeys.Windows, k); bool clip = picking == ClipKey;
            if (t == (clip ? s.ScreenshotHotkey : s.ClipHotkey)) { picking.Content = "Занята, нажми другую"; return; }
            if (clip) s.ClipHotkey = t; else s.ScreenshotHotkey = t;
            App.Current.Commit(false); Changed?.Invoke();
        }
        EndPick();
    }
}
