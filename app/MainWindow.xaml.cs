using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;

namespace SakuraClip;

public partial class MainWindow : Window
{
    readonly Settings s = App.Current.Settings; readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(80) };
    List<MediaItem> all = [], view = []; int shown, version; string? game, album; MediaItem? open; bool playing, seeking, resume; string iconFor = "";
    RecorderState state = new(false, false, "", false, false, 0, 0, "", null);
    const int Page = 48;

    public MainWindow()
    {
        InitializeComponent(); if (Environment.GetEnvironmentVariable("SAKURACLIP_NOREC") != null) Volume.Value = 0;
        SetView.Changed += Labels; Labels();
        SeekMarks.Picked += t => { Jump(t); resume = false; if (!playing) Toggle(); }; TrimMarks.Picked += t => { Jump(t); Bar.Position = t; resume = false; };
        MeView.Crop = Crop; MeView.Changed += Me; MeView.ShowAll += () => Home_Click(this, new()); MeView.Play += (i, list) => { view = list; Library.GroupByDay(view); OpenItem(i); }; Me();
        Bar.Changed += TrimMoved; Bar.Seeked += t => { Jump(t); resume = false; }; Bar.Grabbed += () => { if (playing) Toggle(); };
        clock.Tick += (_, _) => Tick(); Video.Opened += () => Seek.Maximum = Math.Max(1, Video.Length); Video.Ended += () => { Video.Pause(); Playing(false); resume = true; };
        Video.Failed += m => { Log.Write("Видео не открылось: " + m); clock.Stop(); Controls.Visibility = Visibility.Collapsed; PlayFail.Visibility = Visibility.Visible; };
        Activated += (_, _) => Petals.Run(true); Deactivated += (_, _) => { Petals.Run(false); SetView.EndPick(); };
        StateChanged += (_, _) => Root.Margin = new(WindowState == WindowState.Maximized ? 7 : 0);
        IsVisibleChanged += (_, _) => { if (!IsVisible && open != null) CloseItem(); };
        // Обычный щелчок куда угодно снимает выделение: выбирают клипы через Ctrl или Shift
        PreviewMouseLeftButtonUp += (_, e) => { if (Cards.SelectedItems.Count > 0 && Keyboard.Modifiers == ModifierKeys.None && !Inside<ButtonBase>(e.OriginalSource) && !Inside<ScrollBar>(e.OriginalSource)) Dispatcher.BeginInvoke(Cards.UnselectAll); };
        PreviewKeyDown += OnKey; SizeChanged += (_, _) => { Fit(); DrawDisk(); keep.Stop(); keep.Start(); }; LocationChanged += (_, _) => { keep.Stop(); keep.Start(); };
        keep.Tick += (_, _) => { keep.Stop(); KeepPlace(); }; SourceInitialized += (_, _) => RestorePlace(); Closing += (_, _) => KeepPlace();
        OnState(App.Current.Recorder.State);
    }
    static bool Inside<TP>(object? o) where TP : DependencyObject { for (var d = o as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d)) if (d is TP) return true; return false; }
    static MediaItem Of(object o) => (MediaItem)((FrameworkElement)o).DataContext;
    static string T(double sec) => $"{(int)sec / 60}:{(int)sec % 60:00}";
    Brush B(string k) => (Brush)FindResource(k);

    // ---- верхняя строка
    void Labels()
    {
        ClipKeyText.Text = Hotkeys.Pretty(s.ClipHotkey); ShotKeyText.Text = Hotkeys.Pretty(s.ScreenshotHotkey);
        ClipText.Text = "Клип " + (s.ClipSeconds < 60 ? $"{s.ClipSeconds} сек" : $"{s.ClipSeconds / 60} мин");
    }
    public void OnState(RecorderState st)
    {
        state = st;
        StateTitle.Text = st.Paused ? "Пауза" : st.Recording ? st.Screen && st.IsGame ? "Экран: " + st.Source : st.Source : st.Problem != null ? "Запись не идёт" : s.RecordDesktop ? "Запускаю запись" : "Жду игру";
        StateTime.Text = st.Recording ? $"{T(st.BufferedSeconds)} / {T(s.ClipSeconds)}" : "";
        Pill.ToolTip = st.Paused ? "Клипы сейчас не сохранятся" : st.Recording ? $"Идёт запись. В памяти {st.BufferedBytes >> 20} МБ" : st.Problem ?? "Запись начнётся сама, когда запустится игра";
        Dot.Fill = st.Recording ? B("Accent") : st.Problem != null && !st.Paused ? Brushes.IndianRed : B("Faint");
        var want = st.Recording && st.IsGame ? st.Source : ""; if (want != iconFor) { iconFor = want; GameIcon.Source = want.Length > 0 ? Library.Thumb(Library.IconPath(want), 0) : null; }
        Dot.Visibility = GameIcon.Source == null ? Visibility.Visible : Visibility.Hidden;
        PauseIcon.Data = (Geometry)FindResource(st.Paused ? "IPlay" : "IPause"); PauseBtn.ToolTip = st.Paused ? "Продолжить запись" : "Приостановить запись";
        ClipBtn.IsEnabled = st.Recording;
        Tape.Width = st.Recording ? ((FrameworkElement)Tape.Parent).ActualWidth * Math.Min(1, st.BufferedSeconds / (double)s.ClipSeconds) : 0;
    }
    void Clip_Click(object o, RoutedEventArgs e) => App.Current.Recorder.SaveClip("кнопка");
    void Shot_Click(object o, RoutedEventArgs e) => App.Current.Recorder.SaveScreenshot();
    void Pause_Click(object o, RoutedEventArgs e) => App.Current.Recorder.Paused = !App.Current.Recorder.Paused;
    void Min_Click(object o, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Max_Click(object o, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    // ---- окно помнит место, размер и то, было ли развёрнуто
    readonly DispatcherTimer keep = new() { Interval = TimeSpan.FromMilliseconds(600) }; bool placed;
    IntPtr Handle => new System.Windows.Interop.WindowInteropHelper(this).Handle;
    void RestorePlace()
    {
        if (s.Window is { Length: 5 } w && w[3] - w[1] >= 300 && w[4] - w[2] >= 250 && Left > -5000)
        {
            var p = new Win32.PLACEMENT { Length = System.Runtime.InteropServices.Marshal.SizeOf<Win32.PLACEMENT>(), Show = w[0] != 0 ? 3 : 1, MinX = -1, MinY = -1, MaxX = -1, MaxY = -1, Normal = new() { L = w[1], T = w[2], R = w[3], B = w[4] } };
            Win32.SetWindowPlacement(Handle, ref p);   // если того экрана больше нет, Windows сама подвинет окно на видимый
        }
        placed = true;
    }
    public void KeepPlace()
    {
        if (!placed || !IsVisible || WindowState == WindowState.Minimized || Handle == IntPtr.Zero) return;
        var p = new Win32.PLACEMENT { Length = System.Runtime.InteropServices.Marshal.SizeOf<Win32.PLACEMENT>() }; if (!Win32.GetWindowPlacement(Handle, ref p)) return;
        int[] now = [p.Show == 3 ? 1 : 0, p.Normal.L, p.Normal.T, p.Normal.R, p.Normal.B]; if (s.Window != null && now.SequenceEqual(s.Window)) return;
        s.Window = now; try { s.Save(); } catch (Exception e) { Log.Write("Размер окна не сохранён: " + e.Message); }
    }
    // Узкое окно: слева остаются значки, лишние подписи прячутся
    void Fit()
    {
        double w = ActualWidth; bool c = w < 900, t = w < 660; Visibility V(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        Look.SetCompact(this, c); SideCol.Width = new(c ? 66 : 252); LogoText.Visibility = DiskBlock.Visibility = AlbumsTitle.Visibility = V(!c); GamesTitle.Visibility = V(!c && GamesList.Children.Count > 0);
        StateBox.Width = c ? 104 : 172; StateTime.Visibility = V(!t); PauseBtn.Visibility = V(!t); ClipText.Visibility = ShotText.Visibility = V(!c); ShotBtn.Visibility = V(w >= 580); Pill.Margin = new(0, 0, c ? 6 : 18, 0);
        FolderBtn.Content = "Открыть папку"; FolderBtn.Visibility = V(!c && album == null); Query.Width = t ? 170 : c ? 210 : 270; PageTitle.FontSize = t ? 20 : 25;
        VolumeIcon.Visibility = Volume.Visibility = V(!t); TrimWord.Visibility = V(!t); PTime.Width = t ? 88 : 106; SetView.Fit(c); MeView.Fit(w - SideCol.Width.Value - 48);
        // микшеру рядом тесно: пусть лежит поверх видео
        Grid.SetColumn(MixerBox, c ? 0 : 1); MixerBox.HorizontalAlignment = c ? HorizontalAlignment.Right : HorizontalAlignment.Stretch; MixerBox.Margin = c ? new(10) : new(14, 0, 0, 0); MixerBox.Background = B(c ? "Solid" : "Card");
    }
    void Me() { NavMe.Content = Profile.Me.Name; Look.SetImage(NavMe, Profile.Avatar(64)); }
    // Какая страница видна, когда клип не открыт
    void Pages()
    {
        bool set = NavSet.IsChecked == true, me = NavMe.IsChecked == true; SetView.Visibility = set ? Visibility.Visible : Visibility.Collapsed; MeView.Visibility = me ? Visibility.Visible : Visibility.Collapsed; LibraryView.Visibility = set || me ? Visibility.Collapsed : Visibility.Visible;
        if (me) MeView.Refresh(all); else MeView.Cancel_Click(this, new());
    }
    void Home_Enter(object o, MouseEventArgs e) => LogoArt.Bloom();
    void Home_Click(object o, RoutedEventArgs e)
    {
        if (open != null) CloseItem(); Query.Text = ""; if (NavClips.IsChecked == true) { Filter(); ToTop(); } else NavClips.IsChecked = true;
    }
    void Close_Click(object o, RoutedEventArgs e) => Close();

    // ---- библиотека
    public void OnSaved(SaveResult r) { if (r.Ok && IsVisible) Refresh(); }
    public async void Refresh() => await Reload();
    async Task Reload()
    {
        int v = ++version; var folder = s.Folder; List<MediaItem> r;
        try { r = await Task.Run(() => Library.Load(folder)); } catch (Exception e) { Log.Write("Библиотека: " + e.Message); r = []; }
        if (v != version) return;
        all = r; Stats.Seed(all); Sidebar(); if (open == null) Filter(); Disk(folder); if (NavMe.IsChecked == true && open == null) MeView.Refresh(all);
    }
    void Sidebar()
    {
        Look.SetCount(NavClips, $"{all.Count(i => i.IsClip)}"); Look.SetCount(NavShots, $"{all.Count(i => !i.IsClip)}"); Look.SetCount(NavFav, $"{all.Count(i => i.Fav)}");
        AlbumsList.Children.Clear(); var alive = all.Select(i => i.Key).ToHashSet();
        foreach (var a in Albums.List())
        {
            var b = new RadioButton { Style = (Style)FindResource("Nav"), Content = a.Name, Tag = a, IsChecked = album == a.Id }; Look.SetCount(b, $"{a.Items.Count(alive.Contains)}"); Look.SetIcon(b, (Geometry)FindResource("IAlbum"));
            b.Checked += Nav_Checked; AlbumsList.Children.Add(b);
        }
        GamesList.Children.Clear();
        foreach (var g in all.GroupBy(i => i.Game).OrderByDescending(g => g.Count()).Take(20))
        {
            var b = new RadioButton { Style = (Style)FindResource("Nav"), Content = g.Key, Tag = g.Key, IsChecked = game == g.Key }; Look.SetCount(b, $"{g.Count()}");
            var img = Library.Thumb(Library.IconPath(g.Key), 0); if (img != null) Look.SetImage(b, img); else Look.SetIcon(b, (Geometry)FindResource(g.Key == "Экран" ? "IMonitor" : "IPad"));
            b.Checked += Nav_Checked; GamesList.Children.Add(b);
        }
        GamesTitle.Visibility = GamesList.Children.Count > 0 && ActualWidth >= 900 ? Visibility.Visible : Visibility.Collapsed;
        if (game != null && !all.Any(i => i.Game == game)) { game = null; NavClips.IsChecked = true; }
    }
    void Nav_Checked(object o, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        if (open != null) CloseItem();
        game = ((FrameworkElement)o).Tag as string; album = (((FrameworkElement)o).Tag as Album)?.Id; Pages();
        if (LibraryView.Visibility == Visibility.Visible) { Filter(); ToTop(); }
    }
    void Query_Changed(object o, TextChangedEventArgs e) => Filter();
    void Filter()
    {
        if (!IsInitialized) return;
        bool shots = NavShots.IsChecked == true, fav = NavFav.IsChecked == true; var q = Query.Text.Trim();
        var al = Albums.Get(album); AlbumTools.Visibility = al != null ? Visibility.Visible : Visibility.Collapsed; FolderBtn.Visibility = al != null || ActualWidth < 900 ? Visibility.Collapsed : Visibility.Visible;
        PageTitle.Text = al?.Name ?? game ?? (shots ? "Скриншоты" : fav ? "Избранное" : "Клипы");
        view = all.Where(i => al != null ? Albums.Has(al, i.Key) : game != null ? i.Game == game : fav ? i.Fav : i.IsClip != shots).Where(i => q.Length == 0 || i.Game.Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Date.ToString("d MMMM yyyy").Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Date.ToString("dd.MM.yyyy").Contains(q)).ToList();
        Library.GroupByDay(view); shown = Math.Max(Page, Math.Min(shown, view.Count)); Show_();
        Empty.Visibility = view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        (EmptyTitle.Text, EmptyText.Text) = q.Length > 0 ? ("Ничего не нашлось", "Попробуй другое название игры или дату.") : al != null ? ("Альбом пуст", "Нажми на значок альбома под клипом, чтобы добавить его сюда.") : fav ? ("В избранном пусто", "Отмечай звёздочкой клипы, которые хочешь сохранить под рукой.")
            : shots ? ("Скриншотов пока нет", $"Нажми {Hotkeys.Pretty(s.ScreenshotHotkey)} в игре или на экране.") : ("Клипов пока нет", $"Нажми {Hotkeys.Pretty(s.ClipHotkey)}, и сохранятся последние минуты игры.");
    }
    void Show_() { var v = new ListCollectionView(view.Take(shown).ToList()); v.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MediaItem.Day))); Cards.ItemsSource = v; }
    ScrollViewer? Scroller => VisualTreeHelper.GetChildrenCount(Cards) > 0 ? VisualTreeHelper.GetChild(Cards, 0) as ScrollViewer : null;
    void ToTop() { shown = Page; Scroller?.ScrollToTop(); }
    void Cards_Scrolled(object o, ScrollChangedEventArgs e) { if (shown < view.Count && e.VerticalChange > 0 && e.VerticalOffset + e.ViewportHeight > e.ExtentHeight - 500) { double y = e.VerticalOffset; shown += Page; Show_(); Dispatcher.BeginInvoke(() => Scroller?.ScrollToVerticalOffset(y), DispatcherPriority.Loaded); } }
    async void Disk(string folder)
    {
        long mine = all.Sum(i => i.Size); long free = 0;
        try { free = await Task.Run(() => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace); } catch { }
        DiskText.Text = $"Записи занимают {Library.Bytes(mine)}"; DiskFree.Text = $"свободно {Library.Bytes(free)}"; DiskBar.Tag = mine + free > 0 ? mine / (double)(mine + free) : 0; DrawDisk();
    }
    void DrawDisk() { if (DiskBar.Tag is double k) DiskBar.Width = Math.Max(k > 0 ? 5 : 0, ((FrameworkElement)DiskBar.Parent).ActualWidth * k); }
    void Folder_Open(object o, RoutedEventArgs e) { Directory.CreateDirectory(s.Folder); Process.Start("explorer.exe", $"\"{s.Folder}\""); }

    void Thumb_Up(object o, MouseButtonEventArgs e) { if (Keyboard.Modifiers == ModifierKeys.None) OpenItem(Of(o)); }
    void Cards_KeyDown(object o, KeyEventArgs e) { if (e.Key == Key.Delete) AskDelete(Cards.SelectedItems.Cast<MediaItem>().ToList()); else if (e.Key == Key.Enter && Cards.SelectedItem is MediaItem i) OpenItem(i); }
    List<MediaItem> Many(object o) { var i = Of(o); return Cards.SelectedItems.Contains(i) ? Cards.SelectedItems.Cast<MediaItem>().ToList() : [i]; }
    void Copy_Click(object o, RoutedEventArgs e) => Copy(Many(o));
    void Delete_Click(object o, RoutedEventArgs e) => AskDelete(Many(o));
    void AskDelete(List<MediaItem> items, Action? before = null)
    {
        if (items.Count == 0) return; bool clips = items.All(i => i.IsClip), shots = items.All(i => !i.IsClip); int n = items.Count;
        var what = n == 1 ? (clips ? "этот клип" : "этот скриншот") : clips ? Stats.Plural(n, "клип", "клипа", "клипов") : shots ? Stats.Plural(n, "скриншот", "скриншота", "скриншотов") : Stats.Plural(n, "файл", "файла", "файлов");
        Ask($"Удалить {what}?", (n == 1 ? $"{items[0].Heading}, {items[0].Date:d MMMM}, {items[0].Info}. " : "") + "Из корзины Windows можно будет вернуть.", null, "Удалить", null, _ => { before?.Invoke(); Dispatcher.BeginInvoke(() => Delete(items), DispatcherPriority.Background); });
    }
    void Reveal_Click(object o, RoutedEventArgs e) => Reveal(Of(o));
    void Fav_Click(object o, RoutedEventArgs e) => Fav(Of(o));
    static void Reveal(MediaItem i) => Process.Start("explorer.exe", $"/select,\"{i.Path}\"");
    void Fav(MediaItem i) { Library.SetFav(i, !i.Fav); Sidebar(); if (NavFav.IsChecked == true && open == null) Filter(); }
    static void Copy(List<MediaItem> items)
    {
        bool hidden = items.Any(i => i.Tracks is { Length: > 1 } t && t.Skip(1).Any(f => (f & t[0]) == 0));
        var c = new StringCollection(); c.AddRange(items.Select(i => i.Path).ToArray());
        try { Clipboard.SetFileDropList(c); Toast.Show(new(true, "Файл скопирован", hidden ? "Внутри есть дорожки, которых не слышно: открой клип и открой микшер и нажми «Сохранить»" : "Вставь его в чат через Ctrl+V", null)); } catch (Exception e) { Log.Write("Не скопировано: " + e.Message); }
    }
    void Delete(List<MediaItem> items)
    {
        foreach (var i in items)
            try { FileSystem.DeleteFile(i.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); Library.Forget(i); all.Remove(i); }
            catch (Exception e) { Log.Write("Не удалён: " + e.Message); }
        Sidebar(); Filter(); Disk(s.Folder);
    }

    // ---- альбомы
    void Album_Click(object o, RoutedEventArgs e) => AlbumMenu((FrameworkElement)o, Many(o));
    void PAlbum_Click(object o, RoutedEventArgs e) { if (open != null) AlbumMenu(PAlbum, [open]); }
    void AlbumMenu(FrameworkElement at, List<MediaItem> items)
    {
        var m = new ContextMenu { PlacementTarget = at, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom }; var keys = items.Select(i => i.Key).ToList();
        foreach (var a in Albums.List())
        {
            bool has = keys.All(k => Albums.Has(a, k)); var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Viewbox { Width = 16, Height = 16, Margin = new(0, 0, 9, 0), Child = new System.Windows.Shapes.Path { Style = (Style)FindResource("Icon"), Data = (Geometry)FindResource(has ? "ICheck" : "IAlbum") } }); row.Children.Add(new TextBlock { Text = a.Name });
            var i = new MenuItem { Header = row }; i.Click += (_, _) => { Albums.Set(a, keys, !has); Sidebar(); if (album != null && open == null) Filter(); Toast.Show(new(true, has ? "Убрано из альбома" : "Добавлено в альбом", a.Name, null)); }; m.Items.Add(i);
        }
        var n = new MenuItem { Header = "Новый альбом…" }; n.Click += (_, _) => NewAlbum(keys); m.Items.Add(n); m.IsOpen = true;
    }
    void NewAlbum_Click(object o, RoutedEventArgs e) => NewAlbum([]);
    void NewAlbum(List<string> keys) => Ask("Новый альбом", keys.Count > 0 ? "Выбранное сразу попадёт в него." : "Файлы останутся на месте, альбом просто собирает их вместе.", "", "Создать", null, name => { var a = Albums.Create(name); Albums.Set(a, keys, true); Sidebar(); });
    void AlbumRename_Click(object o, RoutedEventArgs e) { if (Albums.Get(album) is { } a) Ask("Переименовать альбом", "", a.Name, "Сохранить", a, name => { Albums.Rename(a, name); Sidebar(); Filter(); }); }
    void AlbumDelete_Click(object o, RoutedEventArgs e) { if (Albums.Get(album) is { } a) Ask($"Удалить альбом «{a.Name}»?", "Сами клипы останутся в библиотеке.", null, "Удалить", null, _ => { Albums.Delete(a); album = null; NavClips.IsChecked = true; Sidebar(); }); }

    Action<string>? answer; Album? editing;
    void Ask(string title, string text, string? value, string ok, Album? edit, Action<string> done)
    {
        answer = done; editing = edit; DTitle.Text = title; DText.Text = text; DText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; DOk.Content = ok; DError.Text = ""; if (ok.StartsWith("Удалить")) { DOk.Background = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)); DOk.BorderBrush = Brushes.Transparent; } else { DOk.ClearValue(BackgroundProperty); DOk.ClearValue(BorderBrushProperty); }
        DInput.Visibility = DError.Visibility = value != null ? Visibility.Visible : Visibility.Collapsed; DInput.Text = value ?? ""; DOk.IsEnabled = value == null || value.Length > 0;
        Dialog.Visibility = Visibility.Visible; if (value != null) { DInput.Focus(); DInput.SelectAll(); } else DOk.Focus();
    }
    void DInput_Changed(object o, TextChangedEventArgs e) { if (answer == null) return; var n = DInput.Text.Trim(); bool taken = Albums.Taken(n, editing); DError.Text = taken ? "Такой альбом уже есть" : ""; DOk.IsEnabled = n.Length > 0 && !taken; }
    void DOk_Click(object o, RoutedEventArgs e) { var a = answer; var n = DInput.Text.Trim(); DCancel_Click(o, e); a?.Invoke(n); }
    void DCancel_Click(object o, RoutedEventArgs e) { answer = null; Dialog.Visibility = Visibility.Collapsed; }

    // ---- микшер: у каждой дорожки своя громкость, слышно сразу
    sealed record Track(int Index, int Parts, Fader Fader, float Usual);
    List<Track> tracks = []; readonly float[] levels = new float[8];
    bool Multi => tracks.Count > 0;
    bool Untouched => tracks.All(t => Math.Abs(t.Fader.Value - t.Usual) < 0.005);
    // Громкости для движка. Если ничего не меняли, берётся готовая общая дорожка: она копируется без пережатия
    float[] Gains() { var g = new float[8]; if (!Multi || (Untouched && tracks[0].Index > 0)) g[0] = 1; else foreach (var t in tracks) g[t.Index] = (float)t.Fader.Value; return g; }
    static string PartsName(int p) => p switch { 1 => "Игра", 2 => "Discord", 4 => "Музыка", 8 => "Микрофон", _ => "Компьютер" };
    static string PartsNote(int p) => p switch { 1 => "Звук самой игры", 2 => "Голоса и звуки Discord", 4 => "Музыка, браузер и остальные программы", 8 => "Твой голос", _ => "Весь звук компьютера" };
    async Task LoadTracks(MediaItem i)
    {
        tracks = []; Faders.Children.Clear(); ShowMixer();
        var l = i.Tracks; if (l == null) { int n = await Task.Run(() => Library.CountAudio(i.Path)); if (open != i) return; l = n switch { 1 => [15], 2 => [7, 8], 3 => [15, 7, 8], _ => [] }; }   // клипы первых версий
        bool mix = l.Length > 2 || (i.Tracks != null && l.Length > 1); var r = new List<Track>();
        for (int k = mix ? 1 : 0; k < l.Length; k++)
        {
            float usual = !mix || (l[0] & l[k]) == l[k] ? 1 : 0; bool only = l.Length == 1;
            var f = new Fader { Caption = only ? "Весь звук" : PartsName(l[k]), Icon = (Geometry)FindResource(only ? "IVolume" : l[k] switch { 1 => "IPad", 2 => "IChat", 4 => "IMusic", 8 => "IMic", _ => "IVolume" }), Value = usual, Usual = usual, ToolTip = (only ? "В этом клипе звук записан одной дорожкой" : PartsNote(l[k])) + ". Двойной щелчок вернёт 100%" };
            System.Windows.Automation.AutomationProperties.SetName(f, f.Caption); f.Changed += TracksChanged; Faders.Children.Add(f); r.Add(new(k, l[k], f, usual));
        }
        // по одному: при быстром листании звук прошлого клипа не должен открыться позже нового
        await opening.WaitAsync(); int hr = -1; try { if (open == i) hr = await Task.Run(() => Engine.EnginePlayerOpen(i.Path)); if (open != i) { if (hr >= 0) Engine.EnginePlayerClose(); return; } } finally { opening.Release(); }
        if (hr < 0) { Faders.Children.Clear(); Log.Write($"Звук клипа не открылся: 0x{hr:X8}"); return; }
        tracks = r; ShowMixer(); TracksChanged();   // звук сам пойдёт следом за видео
    }
    readonly System.Threading.SemaphoreSlim opening = new(1, 1);
    void ShowMixer()
    {
        MixerBox.Visibility = Multi && s.Mixer ? Visibility.Visible : Visibility.Collapsed; MixBtn.IsEnabled = MixBtn2.IsEnabled = Multi;
        foreach (var b in new[] { MixBtn, MixBtn2 }) { b.Background = B(Multi && s.Mixer ? "AccentSoft" : "Hover"); b.BorderBrush = B(Multi && s.Mixer ? "Accent" : "Line"); }
    }
    void Mix_Click(object o, RoutedEventArgs e) { s.Mixer = !s.Mixer; ShowMixer(); App.Current.Commit(false); }
    void MixReset_Click(object o, RoutedEventArgs e) { foreach (var t in tracks) t.Fader.Value = t.Usual; TracksChanged(); }
    void TracksChanged()
    {
        Engine.EnginePlayerSet(Gains(), 8, (float)Volume.Value); bool same = Untouched; MixReset.IsEnabled = !same; SaveMix.Visibility = trimming ? Visibility.Collapsed : Visibility.Visible;
        // сохранять есть смысл, если громкость изменена или в файле лежат звуки, которых не слышно
        SaveMix.IsEnabled = !saving && (!same || tracks.Any(t => t.Usual == 0)); if (trimming) TrimLabels();
    }
    void Jump(double sec) => Video.Position = sec;
    async void SaveMix_Click(object o, RoutedEventArgs e) { if (open is { } i) await SavePiece(i, 0, double.MaxValue, " звук"); }

    // ---- просмотр
    void OpenItem(MediaItem i)
    {
        Cards.UnselectAll(); clock.Stop(); Engine.EnginePlayerClose(); tracks = []; Faders.Children.Clear(); ShowMixer(); Photo.Source = null;   // от прошлого клипа ничего не остаётся
        int at = view.IndexOf(i); PrevBtn.IsEnabled = at > 0; NextBtn.IsEnabled = at >= 0 && at < view.Count - 1;
        open = i; EndTrim(); PTrim.Visibility = i.IsClip ? Visibility.Visible : Visibility.Collapsed; PTitle.Text = i.Heading; PInfo.Text = $"{i.Day?.Title ?? i.Date.ToString("d MMMM")}, {(i.Title.Length > 0 ? i.Game + "  ·  " : "")}{i.Info}" + (view.Count > 1 && at >= 0 ? $"  ·  {at + 1} из {view.Count}" : ""); Star(i); PlayFail.Visibility = Visibility.Collapsed;
        LibraryView.Visibility = MeView.Visibility = Visibility.Collapsed; PlayerView.Visibility = Visibility.Visible; Controls.Visibility = Video.Visibility = i.IsClip ? Visibility.Visible : Visibility.Collapsed; Photo.Visibility = i.IsClip ? Visibility.Collapsed : Visibility.Visible;
        Controls.Margin = new(0, i.Marks.Count > 0 ? 30 : 14, 0, 0); SeekMarks.Set(i.Marks, Math.Max(1, i.Ms / 1000.0)); TrimMarks.Set(i.Marks, Math.Max(1, i.Ms / 1000.0));
        if (i.IsClip) { Seek.Value = 0; Seek.Maximum = Math.Max(1, i.Ms / 1000.0); Video.Open(i.Path, true); Playing(true); clock.Start(); PlayBtn.Focus(); _ = LoadTracks(i); }
        else Photo.Source = Library.Thumb(i.Path, 0);
    }
    public void TestDrag()
    {
        foreach (var (h, to) in new[] { (1, 5.3), (2, 11.7), (1, 11.5), (2, 2.0), (2, 999.0), (1, 999.0), (1, -50.0), (3, 8.0), (2, 9.25) })
        { Bar.Drag(h, to); Log.Write($"тест: {(h == 1 ? "начало" : h == 2 ? "конец" : "линия")} -> {to}: отрезок {Bar.Start:0.00}–{Bar.End:0.00}, линия {Bar.Position:0.00}, «{TrimText.Text}», {TrimNote.Text}"); }
    }
    // Для проверки вида без мыши
    public void TestSettings(int n) { CloseItem(); NavSet.IsChecked = true; SetView.OpenAt(n); }
    public void TestProfile(string mode) { CloseItem(); NavMe.IsChecked = true; MeView.Test(mode, Environment.GetEnvironmentVariable("SAKURACLIP_IMAGE") ?? ""); }
    public async void TestAlbums()
    {
        CloseItem(); var a = Albums.Create("Проверка"); Albums.Set(a, all.Take(2).Select(i => i.Key), true); Sidebar(); AlbumsList.Children.OfType<RadioButton>().First(b => b.Tag == a).IsChecked = true;
        Log.Write($"тест: альбом «{PageTitle.Text}», видно {view.Count}, всего {all.Count}"); Albums.Set(a, [all[0].Key], false); Filter(); Log.Write($"тест: убрал один, видно {view.Count}"); Albums.Rename(a, "Другое имя"); Sidebar(); Filter(); Log.Write($"тест: переименован в «{PageTitle.Text}»");
        NavSet.IsChecked = true; Log.Write($"тест: в настройках, библиотека {LibraryView.Visibility}"); Home_Click(this, new()); await Task.Delay(200); Log.Write($"тест: после логотипа «{PageTitle.Text}», видно {view.Count}, настройки {SetView.Visibility}");
        LogoArt.Bloom(); for (int k = 0; k < 6; k++) { await Task.Delay(170); Log.Write("тест: лепестки " + LogoArt.Pose); }
    }
    public async void TestFlip()
    {
        string Now() => $"{System.IO.Path.GetFileName(open!.Path)}, {PInfo.Text}, назад {PrevBtn.IsEnabled}, дальше {NextBtn.IsEnabled}";
        await Task.Delay(1500); Log.Write("тест: " + Now()); Next_Click(this, new()); await Task.Delay(2000); Log.Write("тест: " + Now() + "; " + TestSound());
        for (int k = 0; k < 12; k++) { Next(k % 2 == 0 ? -1 : 1); await Task.Delay(15); } await Task.Delay(2500); Log.Write("тест: после быстрого листания " + Now() + "; " + TestSound());
        for (int k = 0; k < 9; k++) Next(1); await Task.Delay(2000); Log.Write("тест: в конце " + Now() + "; " + TestSound()); CloseItem(); NavShots.IsChecked = true; OpenItem(view[0]); await Task.Delay(500); Log.Write($"тест: скриншот, микшер {MixerBox.Visibility}, {Now()}"); CloseItem(); NavClips.IsChecked = true; OpenItem(view[1]);
    }
    // Перемотка: одиночная и «тянем ползунок», сколько ждать нужный кадр
    public async void TestSeek()
    {
        await Task.Delay(1500); CloseItem();
        var c = System.Globalization.CultureInfo.InvariantCulture;
        async Task<double> Settle(int before) { var t = Stopwatch.StartNew(); double last = -1; int n = before; while (t.Elapsed.TotalSeconds < 15) { await Task.Delay(5); if (Video.Frames != n) { n = Video.Frames; last = t.Elapsed.TotalMilliseconds; } if (last >= 0 && t.Elapsed.TotalMilliseconds - last > 700) break; } return last; }
        foreach (var i in view.ToList())
        {
            var t0 = Stopwatch.StartNew(); OpenItem(i); while (Video.Frames < 0 && t0.Elapsed.TotalSeconds < 10) await Task.Delay(5); double opened = t0.Elapsed.TotalMilliseconds; await Task.Delay(3000);
            var drift = new List<long>(); for (int k = 0; k < 10; k++) { long v = (long)(Video.Position * 1e7); Engine.EnginePlayerSync(v, out long a); drift.Add((a - v) / 10000); await Task.Delay(150); }
            double at = Video.Position; if (playing) Toggle(); await Task.Delay(300); var one = new List<double>(); foreach (var f in new[] { .3, .9, .1, .97, .5, .999, 0 }) { int b = Video.Frames; Jump(f * Seek.Maximum); one.Add(await Settle(b)); }
            int b2 = Video.Frames; for (int k = 0; k <= 60; k++) { Seek.Value = Seek.Maximum * (.1 + .8 * k / 60); await Task.Delay(16); } int during = Video.Frames - b2; double paused = await Settle(Video.Frames - 1);
            Toggle(); await Task.Delay(500); for (int k = 0; k <= 60; k++) { Seek.Value = Seek.Maximum * (.9 - .8 * k / 60); await Task.Delay(16); } double p0 = Video.Position; var t1 = Stopwatch.StartNew(); while (Video.Position <= p0 + .02 && t1.Elapsed.TotalSeconds < 10) await Task.Delay(5); double play = t1.Elapsed.TotalMilliseconds; await Task.Delay(1000); long v2 = (long)(Video.Position * 1e7); Engine.EnginePlayerSync(v2, out long a2);
            Log.Write(string.Create(c, $"тест: {System.IO.Path.GetFileName(i.Path)} открылся {opened:0} мс, за 3+1,5 с прошло {at:0.0} с, звук {drift.Min()}..{drift.Max()} мс; перемотка {string.Join(" ", one.Select(x => x.ToString("0", c)))} мс; тянул 1 с: кадров {during}, потом ждать {paused:0} мс, при воспроизведении {play:0} мс, звук после {(a2 - v2) / 10000} мс"));
        }
        // до самого конца
        Jump(Seek.Maximum - 1); if (!playing) Toggle(); await Task.Delay(2000); Log.Write(string.Create(c, $"тест: конец, играет {playing}, место {Video.Position:0.00} из {Seek.Maximum:0.00}")); Toggle(); await Task.Delay(700); Log.Write(string.Create(c, $"тест: снова пуск, место {Video.Position:0.00}")); Log.Write("тест: готово");
    }
    public async void TestEdit()
    {
        var i = view.First(q => q.Marks.Count > 0 && q.Tracks?.Length > 1); int n = all.Count; Library.SetFav(i, true); await Task.Delay(300); OpenItem(i); await Task.Delay(2000); StartTrim(); await Task.Delay(500); Bar.Drag(1, Math.Max(0, i.Marks[0].T - 4)); Bar.Drag(2, i.Marks[0].T + 9); await Task.Delay(500); Log.Write($"тест: до {i.Ms} мс, {i.Date:HH:mm:ss}, дорожки {string.Join(",", i.Tracks ?? [])}, место {view.IndexOf(i)}, {TrimText.Text}, {TrimNote.Text}");
        TrimSave_Click(this, new()); while (saving) await Task.Delay(50); await Task.Delay(1500); var x = open!; Log.Write($"тест: после {x.Ms} мс, {x.Date:HH:mm:ss}, дорожки {string.Join(",", x.Tracks ?? [])}, место {view.IndexOf(x)}, избранное {x.Fav}, метки {string.Join(" ", x.Marks.Select(m => $"{m.T}:{m.N}"))}, файлов {all.Count} из {n}, играет {playing}; {TestSound()}");
        CloseItem(); await Task.Delay(500); Log.Write($"тест: в списке место {view.FindIndex(q => q.Path == x.Path)}, порядок {string.Join(" | ", view.Select(q => System.IO.Path.GetFileName(q.Path)))}"); Log.Write("тест: готово");
    }
    public void TestShots() { CloseItem(); NavShots.IsChecked = true; }
    public async void TestMix()
    {
        await Task.Delay(2500); Log.Write("тест: " + TestSound()); foreach (var t in tracks) t.Fader.Value = t.Parts switch { 2 => 0.25, 4 => 1.5, _ => 0.8 }; TracksChanged(); await Task.Delay(2500); Log.Write("тест: " + TestSound());
        tracks[0].Fader.Toggle(); Log.Write($"тест: значок {tracks[0].Fader.Value:0%}"); tracks[0].Fader.Toggle(); Log.Write($"тест: ещё раз {tracks[0].Fader.Value:0%}"); await Task.Delay(1500); if (open is { } i) await SavePiece(i, 0, double.MaxValue, " звук");
        await Task.Delay(1500); CloseItem(); await Task.Delay(500); void Click(UIElement on) { on.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = PreviewMouseUpEvent, Source = on }); }
        Cards.SelectedIndex = 0; Log.Write($"тест: выделено {Cards.SelectedItems.Count}"); Click(PageTitle); await Task.Delay(300); Log.Write($"тест: щелчок мимо, выделено {Cards.SelectedItems.Count}"); OpenItem(all[0]); CloseItem(); Log.Write($"тест: после просмотра выделено {Cards.SelectedItems.Count}");
    }
    public async void TestDelete()
    {
        await Task.Delay(500); CloseItem(); Log.Write("тест: метки " + (all.FirstOrDefault(i => i.Marks.Count > 0) is { } q ? string.Join(", ", q.Marks.Select(m => $"{m.T}:{m.N}")) : "нет")); int n = all.Count; AskDelete([all[^1]]); Log.Write($"тест: вопрос «{DTitle.Text}» {DText.Text} виден {Dialog.Visibility}, файлов {all.Count} из {n}"); await Task.Delay(2500);
        DCancel_Click(this, new()); await Task.Delay(300); Log.Write($"тест: отмена, файлов {all.Count}"); AskDelete([all[^1]]); DOk_Click(this, new()); await Task.Delay(1500); Log.Write($"тест: согласие, файлов {all.Count}");
    }
    public string TestSound() => $"дорожки: {string.Join(", ", tracks.Select(t => $"{t.Fader.Caption} {t.Fader.Value:0%} (уровень {t.Fader.Level:0.000})"))}; движку {string.Join(" ", Gains().Take(5).Select(g => g.ToString("0.##")))}; видео {Video.Position:0.00} с";
    public void OpenFirst() { if (view.Count > 0) OpenItem(view[0]); }
    void CloseItem()
    {
        EndTrim();
        clock.Stop(); Engine.EnginePlayerClose(); tracks = []; Faders.Children.Clear(); ShowMixer(); Video.Shut(); Photo.Source = null; open = null; Playing(false);
        PlayerView.Visibility = Visibility.Collapsed; Pages(); if (LibraryView.Visibility == Visibility.Visible) Filter();
    }
    void Playing(bool on) { playing = on; PlayIcon.Data = TrimPlayIcon.Data = (Geometry)FindResource(on ? "IPause" : "IPlay"); }
    void Tick()
    {
        if (open == null) return; double p = Video.Position; Meters();
        seeking = true; Seek.Value = p; seeking = false; PTime.Text = $"{T(p)} / {T(Seek.Maximum)}"; if (!trimming) return; if (playing && p >= Bar.End) { Video.Pause(); Playing(false); p = Bar.End; } Bar.Position = p;
    }
    // Живые уровни на ручках микшера
    void Meters() { if (!Multi || MixerBox.Visibility != Visibility.Visible) return; Engine.EnginePlayerLevels(levels, 8); foreach (var t in tracks) t.Fader.Level = levels[t.Index] * t.Fader.Value; }
    void Toggle() { if (open?.IsClip != true) return; if (playing) Video.Pause(); else { double p = Video.Position; if (trimming && (p < Bar.Start - 0.05 || p >= Bar.End - 0.05)) { Video.Position = Bar.Start; resume = false; } if (resume) { Video.Position = 0; resume = false; } Video.Play(); } Playing(!playing); }
    void Step(double d) { Jump(Math.Clamp(Video.Position + d, 0, Seek.Maximum)); resume = false; Tick(); }
    void Next(int d) { if (open == null || trimming || saving) return; int k = view.IndexOf(open) + d; if (k >= 0 && k < view.Count) OpenItem(view[k]); }
    void Prev_Click(object o, RoutedEventArgs e) => Next(-1);
    void Next_Click(object o, RoutedEventArgs e) => Next(1);
    void Play_Click(object o, RoutedEventArgs e) => Toggle();
    void Video_Click(object o, MouseButtonEventArgs e) { if (PlayFail.Visibility != Visibility.Visible) Toggle(); }
    void Seek_Changed(object o, RoutedPropertyChangedEventArgs<double> e) { if (!seeking && open != null) { Jump(e.NewValue); resume = false; } }
    void Volume_Changed(object o, RoutedPropertyChangedEventArgs<double> e) { if (Video == null) return; Engine.EnginePlayerSet(Gains(), 8, (float)e.NewValue); }
    void Back_Click(object o, RoutedEventArgs e) => CloseItem();
    void External_Click(object o, RoutedEventArgs e) { if (open != null) try { Process.Start(new ProcessStartInfo(open.Path) { UseShellExecute = true }); } catch { } }
    void PFav_Click(object o, RoutedEventArgs e) { if (open == null) return; Fav(open); Star(open); }
    void Star(MediaItem i) { var c = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)); PFav.Foreground = i.Fav ? c : B("Strong"); PFavIcon.Fill = i.Fav ? c : null; PFav.ToolTip = i.Fav ? "Убрать из избранного" : "В избранное"; }
    void PCopy_Click(object o, RoutedEventArgs e) { if (open != null) Copy([open]); }
    void PReveal_Click(object o, RoutedEventArgs e) { if (open != null) Reveal(open); }
    void PDelete_Click(object o, RoutedEventArgs e) { if (open is { } i) { if (playing) Toggle(); AskDelete([i], CloseItem); } }

    // ---- обрезка: сжатые кадры копируются как есть, поэтому начало встаёт на опорный кадр
    bool trimming, saving; double[] keys = [];
    public async void StartTrim()
    {
        if (open is not { IsClip: true } i || trimming || PlayFail.Visibility == Visibility.Visible) return;
        var k = await Task.Run(() => Library.Keyframes(i.Path)); if (open != i || trimming) return;
        trimming = true; keys = k; if (playing) Toggle();
        Bar.Maximum = Seek.Maximum; Bar.Start = 0; Bar.End = Bar.Maximum; Bar.Position = Video.Position;
        Controls.Visibility = Visibility.Collapsed; TrimPanel.Visibility = Visibility.Visible; PTrim.IsEnabled = false; PrevBtn.Visibility = NextBtn.Visibility = Visibility.Collapsed; SaveMix.Visibility = Visibility.Collapsed; ShowMixer(); TrimLabels();
    }
    void EndTrim() { if (!trimming) return; trimming = false; PrevBtn.ClearValue(VisibilityProperty); NextBtn.ClearValue(VisibilityProperty); TrimPanel.Visibility = Visibility.Collapsed; Controls.Visibility = SaveMix.Visibility = Visibility.Visible; PTrim.IsEnabled = true; }
    double Snap(double t) { if (keys.Length == 0) return Math.Floor(t); double b = keys[0]; foreach (var k in keys) if (Math.Abs(k - t) < Math.Abs(b - t)) b = k; return b; }
    void TrimMoved(bool start, double t)
    {
        const double min = 1;
        if (start) { double a = Snap(Math.Min(t, Bar.End - min)); if (a > Bar.End - min) a = keys.LastOrDefault(k => k <= Bar.End - min); Bar.Start = Math.Max(0, a); t = Bar.Start; }
        else { Bar.End = Math.Min(Bar.Maximum, Math.Max(t, Bar.Start + min)); t = Bar.End; }
        Jump(t); Bar.Position = t; resume = false; TrimLabels();
    }
    static string Tx(double s) => $"{(int)s / 60}:{(int)s % 60:00},{(int)(s * 10) % 10}";
    void TrimLabels()
    {
        double len = Bar.End - Bar.Start; bool all = len >= Bar.Maximum - 0.05;
        TrimText.Text = $"Отрезок {Tx(len)}"; TrimNote.Text = all ? "Двигай края полосы, чтобы выбрать момент" : $"с {Tx(Bar.Start)} по {Tx(Bar.End)}, примерно {Library.Bytes((long)((open?.Size ?? 0) * len / Math.Max(1, Bar.Maximum)))}";
        TrimSave.IsEnabled = !all && !saving;
    }
    void PTrim_Click(object o, RoutedEventArgs e) => StartTrim();
    void TrimCancel_Click(object o, RoutedEventArgs e) => EndTrim();
    void TrimFrom_Click(object o, RoutedEventArgs e) => TrimMoved(true, Video.Position);
    void TrimTo_Click(object o, RoutedEventArgs e) => TrimMoved(false, Video.Position);
    async void TrimSave_Click(object o, RoutedEventArgs e) { if (open is { } i) await SavePiece(i, Bar.Start, Bar.End, null); }
    // Обрезка меняет сам клип: имя, дата, место в списке, название, избранное и альбомы остаются, прежний файл уходит в корзину.
    // suffix: сохранить рядом новый клип с другим звуком. Видео нигде не пережимается
    async Task SavePiece(MediaItem i, double a, double b, string? suffix)
    {
        if (saving) return; bool edit = suffix == null, keep = edit && Untouched;   // громкость не трогали: остаются все дорожки, и микшер работает дальше
        var gains = Gains(); int heard = !Multi ? i.Tracks?.FirstOrDefault() ?? 0 : tracks.Where(t => t.Fader.Value > 0.004).Aggregate(0, (p, t) => p | t.Parts); bool whole = b >= i.Ms / 1000.0 - 0.02;
        if (playing) Toggle();
        saving = true; Bar.IsEnabled = TrimCancel.IsEnabled = TrimSave.IsEnabled = SaveMix.IsEnabled = Faders.IsEnabled = MixReset.IsEnabled = false; TrimSave.Content = SaveMixText.Text = "Сохраняю…";
        string? done = null, fail = null;
        await Task.Run(() =>
        {
            string? part = null;
            try
            {
                var dir = Path.GetDirectoryName(i.Path)!; var path = edit ? i.Path : Recorder.Unique(dir, Path.GetFileNameWithoutExtension(i.Path) + suffix, ".mp4"); part = path[..^4] + ".part.mp4";
                if (new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace < i.Size * (whole ? 1 : (b - a) / Math.Max(1, i.Ms / 1000.0)) * 1.1 + 50_000_000) { fail = "на диске мало места"; return; }
                var thumb = edit ? Library.ThumbPath(path) + ".new" : Library.ThumbPath(path); Directory.CreateDirectory(Path.GetDirectoryName(thumb)!);
                int hr = Engine.EngineTrim(i.Path, part, (long)(a * 1e7), whole ? long.MaxValue / 2 : (long)(b * 1e7), keep ? null : gains, keep ? -1 : 8, thumb);
                if (hr < 0) { File.Delete(part); fail = Recorder.Reason(hr); Log.Write($"Клип не сохранён: 0x{hr:X8}"); return; }
                if (!edit) File.Move(part, path); double from = i.Marks.Count == 0 || keys.Length == 0 && a > 0 ? a : keys.LastOrDefault(k => k <= a + 0.001);
                var marks = i.Marks.Where(m => m.T >= from && m.T <= b).Select(m => new Mark { T = Math.Round(m.T - from, 2), N = m.N, K = m.K }).ToList();
                if (edit) { Dispatcher.Invoke(Video.Free).Wait(); Engine.EnginePlayerClose(); Library.Replace(i, part, thumb, keep ? i.Tracks : heard != 0 ? [heard] : null, marks); done = path; Log.Write($"Клип обрезан: {path}, {a:0.0}–{(whole ? "конец" : b.ToString("0.0"))}, дорожки {(keep ? "все" : string.Join(" ", gains.Select(g => g.ToString("0.##"))))}"); return; }
                Library.SetTracks(path, heard != 0 ? heard.ToString() : "", i.Title, marks); done = path; Log.Write($"Сохранён новый клип: {path}, {a:0.0}–{(whole ? "конец" : b.ToString("0.0"))}, громкости {string.Join(" ", gains.Select(g => g.ToString("0.##")))}");
            }
            catch (Exception x) { try { if (part != null) File.Delete(part); } catch { } fail = x.Message; Log.Write("Клип не сохранён: " + x); }
        });
        saving = false; Bar.IsEnabled = TrimCancel.IsEnabled = Faders.IsEnabled = true; TrimSave.Content = "Обрезать клип"; SaveMixText.Text = "Сохранить"; TrimLabels(); if (Multi) TracksChanged();
        Toast.Show(done != null ? edit ? new(true, "Клип обрезан", "Прежний файл в корзине Windows", done) : new(true, "Новый клип сохранён", "Исходный остался на месте", done) : new(false, edit ? "Клип не обрезан" : "Клип не сохранён", fail ?? "", null));
        if (done == null) { if (edit && open == i) { EndTrim(); OpenItem(i); } return; }
        await Reload();
        if (open == i && all.FirstOrDefault(x => x.Path.Equals(done, StringComparison.OrdinalIgnoreCase)) is { } n) { int at = view.IndexOf(i); if (!view.Contains(n)) { if (edit && at >= 0) view[at] = n; else view.Insert(Math.Max(0, at), n); n.Day = i.Day; } EndTrim(); OpenItem(n); }
    }
    void OnKey(object o, KeyEventArgs e)
    {
        if (Crop.Visibility == Visibility.Visible) { if (e.Key == Key.Escape) { Crop.Close(); e.Handled = true; } else if (e.Key == Key.Enter) { Crop.Accept(); e.Handled = true; } return; }
        if (Dialog.Visibility == Visibility.Visible) { if (e.Key == Key.Escape) { DCancel_Click(o, e); e.Handled = true; } else if (e.Key == Key.Enter && DOk.IsEnabled) { DOk_Click(o, e); e.Handled = true; } return; }
        if (open == null || (Keyboard.FocusedElement is Fader && e.Key is (Key.Up or Key.Down))) return;
        switch (e.Key) { case Key.Escape: if (trimming) { if (!saving) EndTrim(); } else CloseItem(); break; case Key.Left when trimming: Step(-1); break; case Key.Right when trimming: Step(1); break; case Key.Space: Toggle(); break; case Key.Left when open.IsClip: Step(-5); break; case Key.Right when open.IsClip: Step(5); break; case Key.Up or Key.Left: Next(-1); break; case Key.Down or Key.Right: Next(1); break; default: return; }
        e.Handled = true;
    }
}
