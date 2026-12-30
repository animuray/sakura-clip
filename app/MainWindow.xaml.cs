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
        SetView.Changed += Labels; SetView.FoldersChanged += Refresh; Labels();
        SeekMarks.Picked += t => { Jump(t); resume = false; if (!playing) Toggle(); }; TrimMarks.Picked += t => { t = Bar.Unfold(t); Jump(t); Bar.Position = t; resume = false; };
        MontView.Ask = (t, x, ok, go) => Ask(t, x, null, ok, null, _ => go()); MontView.DeleteClips = Delete; MontView.Loud = () => Volume.Value; MontView.Changed += MontCount;
        MeView.Crop = Crop; MeView.Changed += Me; MeView.ShowAll += () => Home_Click(this, new()); MeView.Play += (i, list) => { view = list; Library.GroupByDay(view); OpenItem(i); }; Me();
        SliderDrag.Started += Grab; SliderDrag.Ended += LetGo; System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Popup.IsOpenProperty, typeof(Popup)).AddValueChanged(DatePop, (_, _) => { if (!DatePop.IsOpen) dateShut = DateTime.UtcNow; });
        Bar.Changed += TrimMoved; Bar.Seeked += t => { Jump(t); resume = false; }; Bar.Grabbed += () => { if (playing) Toggle(); }; Bar.CutMoved += CutMoved; Bar.CutPicked += CutBack; Bar.Moved += CutButtons; Bar.SizeChanged += (_, _) => CutButtons();
        clock.Tick += (_, _) => Tick(); Video.Opened += () => Seek.Maximum = Math.Max(1, Video.Length); Video.Ended += () => { Video.Pause(); Playing(false); resume = true; };
        Video.Failed += m => { Log.Write("Видео не открылось: " + m); clock.Stop(); Controls.Visibility = Visibility.Collapsed; PlayFail.Visibility = Visibility.Visible; };
        Activated += (_, _) => Petals.Run(true); Deactivated += (_, _) => { Petals.Run(false); SetView.EndPick(); };
        StateChanged += (_, _) => Root.Margin = new(WindowState == WindowState.Maximized ? 7 : 0);
        IsVisibleChanged += (_, _) => { if (!IsVisible && open != null) CloseItem(); if (!IsVisible) MontView.Leave(); else if (MontOn && open == null) MontView.Enter(all); };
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
        Look.SetCompact(this, c); SideCol.Width = new(c ? 66 : 252); SideScroll.VerticalScrollBarVisibility = c ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto; LogoText.Visibility = DiskBlock.Visibility = AlbumsTitle.Visibility = V(!c); GamesTitle.Visibility = V(!c && GamesList.Children.Count > 0);
        StateBox.Width = c ? 104 : 172; StateTime.Visibility = V(!t); PauseBtn.Visibility = V(!t); ClipText.Visibility = ShotText.Visibility = V(!c); ShotBtn.Visibility = V(w >= 580); Pill.Margin = new(0, 0, c ? 6 : 18, 0);
        FolderBtn.Content = "Открыть папку"; FolderBtn.Visibility = V(!c && album == null); Query.Width = t ? 170 : c ? 210 : 270; PageTitle.FontSize = t ? 20 : 25;
        VolumeIcon.Visibility = Volume.Visibility = V(!t); TrimWord.Visibility = V(!t); PTime.Width = t ? 88 : 106; SetView.Fit(c); MontView.Fit(w - SideCol.Width.Value - 48); MeView.Fit(w - SideCol.Width.Value - 48);
        // микшеру рядом тесно: пусть лежит поверх видео
        Grid.SetColumn(MixerBox, c ? 0 : 1); MixerBox.HorizontalAlignment = c ? HorizontalAlignment.Right : HorizontalAlignment.Stretch; MixerBox.Margin = c ? new(10) : new(14, 0, 0, 0); MixerBox.Background = B(c ? "Solid" : "Card");
    }
    void Me() { NavMe.Content = Profile.Me.Name; Look.SetImage(NavMe, Profile.Avatar(64)); }
    // Какая страница видна, когда клип не открыт
    void Pages()
    {
        bool set = NavSet.IsChecked == true, me = NavMe.IsChecked == true; SetView.Visibility = set ? Visibility.Visible : Visibility.Collapsed; MeView.Visibility = me ? Visibility.Visible : Visibility.Collapsed; LibraryView.Visibility = set || me || MontOn ? Visibility.Collapsed : Visibility.Visible; if (MontOn) { MontView.Visibility = Visibility.Visible; MontView.Enter(all); } else if (MontView.Visibility == Visibility.Visible) { MontView.Leave(); MontView.Visibility = Visibility.Collapsed; }
        if (me) MeView.Refresh(all); else MeView.Cancel_Click(this, new());
    }
    bool MontOn => NavMont.IsChecked == true;
    void MontCount() => Look.SetCount(NavMont, Montage.Busy ? "…" : Montage.Pieces.Count > 0 ? $"{Montage.Pieces.Count}" : "");
    void ToMontage(IEnumerable<MediaItem> items) { int n = MontView.AddClips(items); if (n > 0) Toast.Show(new(true, "Добавлено в монтаж", Stats.Plural(n, "клип", "клипа", "клипов") + $", всего кусков {Montage.Pieces.Count}", null)); }
    void Mont_Click(object o, RoutedEventArgs e) => ToMontage(Many(o));
    void PMont_Click(object o, RoutedEventArgs e) { if (open != null) ToMontage([open]); }
    void Home_Enter(object o, MouseEventArgs e) => LogoArt.Bloom();
    void Home_Click(object o, RoutedEventArgs e)
    {
        if (open != null) CloseItem(); Query.Text = ""; NoFilters(); if (NavClips.IsChecked == true) { Filter(); ToTop(); } else NavClips.IsChecked = true;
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
        all = r; Stats.Seed(all); Sidebar(); if (open == null) Filter(); Disk(folder); if (MontOn && open == null && IsVisible) MontView.Refresh(all); if (NavMe.IsChecked == true && open == null) MeView.Refresh(all);
    }
    void Sidebar()
    {
        Look.SetCount(NavClips, $"{all.Count(i => i.IsClip)}"); Look.SetCount(NavShots, $"{all.Count(i => !i.IsClip)}"); Look.SetCount(NavFav, $"{all.Count(i => i.Fav)}"); MontCount();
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
        game = ((FrameworkElement)o).Tag as string; album = (((FrameworkElement)o).Tag as Album)?.Id; NoFilters(); Pages();
        if (LibraryView.Visibility == Visibility.Visible) { Filter(); ToTop(); }
    }
    void Query_Changed(object o, TextChangedEventArgs e) => Filter();
    void Filter()
    {
        if (!IsInitialized) return;
        bool shots = NavShots.IsChecked == true, fav = NavFav.IsChecked == true; var q = Query.Text.Trim();
        var al = Albums.Get(album); AlbumTools.Visibility = al != null ? Visibility.Visible : Visibility.Collapsed; FolderBtn.Visibility = al != null || ActualWidth < 900 ? Visibility.Collapsed : Visibility.Visible;
        PageTitle.Text = al?.Name ?? game ?? (shots ? "Скриншоты" : fav ? "Избранное" : "Клипы");
        page = all.Where(i => al != null ? Albums.Has(al, i.Key) : game != null ? i.Game == game : fav ? i.Fav : i.IsClip != shots).ToList(); if (only != null && !page.Any(i => i.Game == only)) only = null;
        bool mixed = al != null || game != null || fav; FKind.Visibility = mixed ? Visibility.Visible : Visibility.Collapsed; FGame.Visibility = game == null ? Visibility.Visible : Visibility.Collapsed;
        view = page.Where(i => Kind(i) && (only == null || i.Game == only) && when.Has(i.Date)).Where(i => q.Length == 0 || i.Game.Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Date.ToString("d MMMM yyyy").Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Date.ToString("dd.MM.yyyy").Contains(q)).ToList();
        bool cut = only != null || !when.Any || KAll.IsChecked != true; Lit(FGame, only != null, only ?? "Все игры"); Lit(FDate, !when.Any, when.Name); FReset.Visibility = cut ? Visibility.Visible : Visibility.Collapsed;
        FCount.Text = cut || q.Length > 0 ? $"{view.Count} из {page.Count}" : ""; FilterRow.Visibility = page.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Library.GroupByDay(view); shown = Math.Max(Page, Math.Min(shown, view.Count)); Show_();
        Empty.Visibility = view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        (EmptyTitle.Text, EmptyText.Text) = page.Count > 0 && cut ? ("Ничего не нашлось", "За это время или с такой игрой записей нет. Нажми «Сбросить», чтобы увидеть всё.") : q.Length > 0 ? ("Ничего не нашлось", "Попробуй другое название игры или дату.") : al != null ? ("Альбом пуст", "Нажми на значок альбома под клипом, чтобы добавить его сюда.") : fav ? ("В избранном пусто", "Отмечай звёздочкой клипы, которые хочешь сохранить под рукой.")
            : shots ? ("Скриншотов пока нет", $"Нажми {Hotkeys.Pretty(s.ScreenshotHotkey)} в игре или на экране.") : ("Клипов пока нет", $"Нажми {Hotkeys.Pretty(s.ClipHotkey)}, и сохранятся последние минуты игры.");
    }
    // ---- отбор по игре, дате и виду записи. На другой странице начинается заново
    List<MediaItem> page = []; string? only; ContextMenu? gameMenu; Period when = Period.All; DateTime dateShut;
    bool Kind(MediaItem i) => FKind.Visibility != Visibility.Visible || KAll.IsChecked == true || i.IsClip == (KVideo.IsChecked == true);
    void NoFilters() { only = null; when = Period.All; KAll.IsChecked = true; }
    void Lit(Button b, bool on, string text) { b.Content = text; b.Background = on ? B("AccentSoft") : Brushes.Transparent; b.BorderBrush = B(on ? "Accent" : "Line"); b.Foreground = B(on ? "Strong" : "Muted"); }
    void Again() { Filter(); ToTop(); }
    void Kind_Checked(object o, RoutedEventArgs e) { if (IsInitialized && LibraryView.Visibility == Visibility.Visible && open == null) Again(); }
    void FReset_Click(object o, RoutedEventArgs e) { NoFilters(); Again(); }
    void FGame_Click(object o, RoutedEventArgs e)
    {
        var m = gameMenu = new ContextMenu { PlacementTarget = FGame, Placement = PlacementMode.Bottom, VerticalOffset = 4 }; var had = page.Where(i => Kind(i) && when.Has(i.Date)).ToList();
        void Add(string? g, int n)
        {
            var row = new DockPanel { MinWidth = 210 }; var img = g != null ? Library.Thumb(Library.IconPath(g), 0) : null;
            FrameworkElement pic = img != null ? new Image { Source = img } : new Viewbox { Child = new System.Windows.Shapes.Path { Style = (Style)FindResource("Icon"), Data = (Geometry)FindResource(g == null ? "IGrid" : g == "Экран" ? "IMonitor" : "IPad") } }; pic.Width = pic.Height = 18; pic.Margin = new(0, 0, 10, 0); row.Children.Add(pic);
            var c = new TextBlock { Text = $"{n}", Foreground = B("Faint"), Margin = new(16, 0, 0, 0) }; DockPanel.SetDock(c, Dock.Right); row.Children.Add(c); row.Children.Add(new TextBlock { Text = g ?? "Все игры", FontWeight = g == only ? FontWeights.SemiBold : FontWeights.Normal, Foreground = B(g == only ? "Strong" : "Ink") });
            var i = new MenuItem { Header = row }; i.Click += (_, _) => { only = g; Again(); }; m.Items.Add(i);
        }
        Add(null, had.Count); foreach (var g in had.GroupBy(i => i.Game).OrderByDescending(g => g.Count())) Add(g.Key, g.Count()); m.IsOpen = true;
    }
    void FDate_Click(object o, RoutedEventArgs e)
    {
        if ((DateTime.UtcNow - dateShut).TotalMilliseconds < 250) return;   // этот же щелчок только что закрыл календарь
        DatePop.Child = Dates(); DatePop.IsOpen = true;
    }
    DayPicker Dates() { var p = new DayPicker(page.Where(i => Kind(i) && (only == null || i.Game == only)).Select(i => i.Date), when); p.Picked += (w, done) => { when = w; Again(); if (done) DatePop.IsOpen = false; }; return p; }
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
        Ask($"Удалить {what}?", (n == 1 ? $"{items[0].Heading}, {items[0].Date:d MMMM}, {items[0].Info}. " : "") + Bin.Note(items.Select(i => (i.Path, i.Size))), null, "Удалить", null, _ => { before?.Invoke(); Dispatcher.BeginInvoke(() => Delete(items), DispatcherPriority.Background); });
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
        answer = done; editing = edit; DTitle.Text = title; DText.Text = text; DText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; DOk.Content = ok; DError.Text = ""; if (ok.StartsWith("Удалить") || ok == "Очистить") { DOk.Background = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)); DOk.BorderBrush = Brushes.Transparent; } else { DOk.ClearValue(BackgroundProperty); DOk.ClearValue(BorderBrushProperty); }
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
        await Opening.WaitAsync(); int hr = -1; try { if (open == i) hr = await Task.Run(() => Engine.EnginePlayerOpen(i.Path)); if (open != i) { if (hr >= 0) Engine.EnginePlayerClose(); return; } } finally { Opening.Release(); }
        if (hr < 0) { Faders.Children.Clear(); Log.Write($"Звук клипа не открылся: 0x{hr:X8}"); return; }
        tracks = r; ShowMixer(); TracksChanged();   // звук сам пойдёт следом за видео
    }
    internal static readonly System.Threading.SemaphoreSlim Opening = new(1, 1);
    void ShowMixer()
    {
        MixerBox.Visibility = Multi && mixer ? Visibility.Visible : Visibility.Collapsed; MixBtn.IsEnabled = MixBtn2.IsEnabled = Multi;
        foreach (var b in new[] { MixBtn, MixBtn2 }) { b.Background = B(Multi && mixer ? "AccentSoft" : "Hover"); b.BorderBrush = B(Multi && mixer ? "Accent" : "Line"); }
    }
    bool mixer;   // каждый просмотр начинается с закрытым микшером, при листании он остаётся как есть
    void Mix_Click(object o, RoutedEventArgs e) { mixer = !mixer; ShowMixer(); if (Multi) TracksChanged(); }
    void MixReset_Click(object o, RoutedEventArgs e) { foreach (var t in tracks) t.Fader.Value = t.Usual; TracksChanged(); }
    void TracksChanged()
    {
        Engine.EnginePlayerSet(Gains(), 8, (float)Volume.Value); bool same = Untouched; MixReset.IsEnabled = !same; SaveMix.Visibility = trimming ? Visibility.Collapsed : Visibility.Visible;
        // сохранять есть смысл, если громкость изменена или в файле лежат звуки, которых не слышно
        SaveMix.IsEnabled = !saving && (!same || tracks.Any(t => t.Usual == 0)); if (trimming) TrimLabels(); Warn();
    }
    // Предупреждение появляется, только если звук изменён, и стоит прямо над кнопкой сохранения
    void Warn()
    {
        bool on = Multi && !Untouched, off = tracks.Any(t => t.Usual > 0 && t.Fader.Value < 0.005);
        var text = trimming ? (off ? "Выключенный звук после обрезки в клип уже не вернуть. Прежний файл будет в корзине Windows." : "Прежнюю громкость после обрезки уже не вернуть. Прежний файл будет в корзине Windows.") : off ? "Выключенный звук в новый клип уже не вернуть. Исходный клип останется как был." : "Прежнюю громкость в новом клипе уже не вернуть. Исходный клип останется как был.";
        MixWarnText.Text = TrimWarnText.Text = text; MixWarn.Visibility = on ? Visibility.Visible : Visibility.Hidden; TrimWarn.Visibility = on && trimming && !mixer ? Visibility.Visible : Visibility.Collapsed;
    }
    void Jump(double sec) => Video.Position = sec;
    async void SaveMix_Click(object o, RoutedEventArgs e) { if (open is { } i) await SavePiece(i, [(0, double.MaxValue)], " звук"); }

    // ---- просмотр
    void OpenItem(MediaItem i)
    {
        Cards.UnselectAll(); clock.Stop(); Engine.EnginePlayerClose(); tracks = []; Faders.Children.Clear(); ShowMixer(); Photo.Source = null;   // от прошлого клипа ничего не остаётся
        int at = view.IndexOf(i); PrevBtn.IsEnabled = at > 0; NextBtn.IsEnabled = at >= 0 && at < view.Count - 1;
        open = i; EndTrim(); PMont.Visibility = PTrim.Visibility = i.IsClip ? Visibility.Visible : Visibility.Collapsed; PTitle.Text = i.Heading; PInfo.Text = $"{i.Day?.Title ?? i.Date.ToString("d MMMM")}, {(i.Title.Length > 0 ? i.Game + "  ·  " : "")}{i.Info}" + (view.Count > 1 && at >= 0 ? $"  ·  {at + 1} из {view.Count}" : ""); Star(i); PlayFail.Visibility = Visibility.Collapsed;
        LibraryView.Visibility = MeView.Visibility = MontView.Visibility = Visibility.Collapsed; PlayerView.Visibility = Visibility.Visible; Controls.Visibility = Video.Visibility = i.IsClip ? Visibility.Visible : Visibility.Collapsed; Photo.Visibility = i.IsClip ? Visibility.Collapsed : Visibility.Visible;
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
    public async void TestFilter()
    {
        CloseItem(); var fs = all.GroupBy(i => i.Game).OrderByDescending(g => g.Count()).SelectMany(g => g.Take(4)).ToList(); foreach (var i in fs) i.Fav = true; Sidebar();   // только в памяти
        void Say(string w) => Log.Write($"тест: {w}: «{PageTitle.Text}», {FGame.Content}, {FDate.Content}, видно {view.Count} из {page.Count}, счёт «{FCount.Text}», игра {FGame.Visibility}, вид {FKind.Visibility}, сброс {FReset.Visibility}; игр {view.Select(i => i.Game).Distinct().Count()}, видео {view.Count(i => i.IsClip)}, фото {view.Count(i => !i.IsClip)}, даты {(view.Count > 0 ? $"{view[^1].Date:dd.MM.yy}–{view[0].Date:dd.MM.yy}" : "нет")}");
        Say("клипы"); only = all.First(i => i.IsClip && i.Game != "Экран").Game; Again(); Say("игра"); when = Period.Week; Again(); Say("игра и неделя"); when = Period.Today; Again(); Say("сегодня");
        FReset_Click(this, new()); Say("сброс"); var p = Dates(); var ds = view.Select(i => i.Date.Date).Distinct().Take(3).ToList(); p.Pick(ds[0]); Say("день"); p.Pick(ds[^1]); Say("промежуток"); if (view.Count > 1) { OpenItem(view[0]); Log.Write("тест: просмотр " + PInfo.Text); CloseItem(); Say("после просмотра"); }
        if (Environment.GetEnvironmentVariable("SAKURACLIP_OFFSCREEN") is { } f) { p.Measure(new(9999, 9999)); p.Arrange(new(p.DesiredSize)); p.UpdateLayout(); var r = new System.Windows.Media.Imaging.RenderTargetBitmap((int)p.ActualWidth * 2, (int)p.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32); r.Render(p); var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(r)); using var o = File.Create(f + ".days.png"); e.Save(o); }
        NavShots.IsChecked = true; Say("скриншоты"); NavFav.IsChecked = true; Say("избранное"); KPhoto.IsChecked = true; Say("избранное, фото"); KVideo.IsChecked = true; Say("избранное, видео"); only = "Нет такой"; Again(); Say("игры больше нет"); GamesList.Children.OfType<RadioButton>().First().IsChecked = true; Say("страница игры");
        NavFav.IsChecked = true; when = Period.Days(new(2001, 1, 1), new(2001, 1, 2)); Again(); Say("пусто"); Log.Write($"тест: {EmptyTitle.Text} {EmptyText.Text}"); await Task.Delay(1500); FReset_Click(this, new()); KVideo.IsChecked = true; only = view[0].Game; Again(); Say("конец"); FReset_Click(this, new());
        void Png(FrameworkElement v, string n) { var r = new System.Windows.Media.Imaging.RenderTargetBitmap((int)v.ActualWidth, (int)v.ActualHeight, 96, 96, PixelFormats.Pbgra32); r.Render(v); var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(r)); using var o = File.Create(Environment.GetEnvironmentVariable("SAKURACLIP_OFFSCREEN") + n); e.Save(o); }
        FDate_Click(this, new()); await Task.Delay(400); var dp = (DayPicker)DatePop.Child; dp.Pick(view[0].Date.Date); Log.Write($"тест: календарь открыт {DatePop.IsOpen}, видно {view.Count}, {FDate.Content}"); dp.Pick(view[0].Date.Date.AddDays(-5)); Log.Write($"тест: после второго дня открыт {DatePop.IsOpen}, {FDate.Content}"); FDate_Click(this, new()); Log.Write($"тест: тот же щелчок снова открыл: {DatePop.IsOpen}"); FReset_Click(this, new()); await Task.Delay(400);
        FGame_Click(this, new()); await Task.Delay(500); var gm = gameMenu!; Log.Write($"тест: меню открыто {gm.IsOpen}, пунктов {gm.Items.Count}"); Png(gm, ".games.png"); ((MenuItem)gm.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); gm.IsOpen = false; Say("из меню"); Log.Write("тест: готово");
    }
    // Нажатие в стороне от ручки, ведение и отпускание: события настоящие, подменено только место курсора
    public async void TestSlide()
    {
        await Task.Delay(1500); double at = 0; SliderDrag.Where = (_, _) => at; var track = (System.Windows.Controls.Primitives.Track)Seek.Template.FindName("PART_Track", Seek); double w = Seek.ActualWidth, k = track.Thumb.ActualWidth;
        void Down(UIElement on, double x) { at = x; on.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent }); }
        void Move(double x) { at = x; Seek.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseMoveEvent }); }
        void Up() => Seek.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });
        string Now() => $"полоса {Seek.Value / Seek.Maximum:0.000}, видео {Video.Position / Seek.Maximum:0.000}, держу {SliderDrag.Held(Seek)}, играет {playing}, {PTime.Text}";
        Log.Write("тест: до " + Now()); Down(track.IncreaseRepeatButton, w * .7); Log.Write("тест: нажал на 0,7: " + Now()); await Task.Delay(800); Log.Write("тест: держу 0,8 с: " + Now());
        foreach (var f in new[] { .6, .5, .4, .3 }) { Move(w * f); await Task.Delay(60); } Log.Write("тест: довёл до 0,3: " + Now()); await Task.Delay(400); Up(); Log.Write("тест: отпустил: " + Now()); await Task.Delay(1000); Log.Write("тест: через секунду: " + Now());
        Move(w * .9); Log.Write("тест: повёл без нажатия: " + Now()); Toggle(); double c = k / 2 + (w - k) * Seek.Value / Seek.Maximum, was = Seek.Value; Down(track.Thumb, c + 7); Log.Write($"тест: взял саму ручку сбоку, сдвиг {Seek.Value - was:0.000} с"); Move(c + 7 + 100); Log.Write("тест: +100 точек: " + Now()); Move(-500); Log.Write("тест: за левый край: " + Now()); Move(w + 500); Log.Write("тест: за правый: " + Now()); Move(w * .5); Up(); await Task.Delay(500); Log.Write("тест: отпустил на паузе: " + Now());
        SliderDrag.Where = (s, e) => e.GetPosition(s).X; Log.Write("тест: готово");
    }
    public async void TestWarn(bool trim)
    {
        CloseItem(); OpenItem(view.First(i => i.Tracks?.Length > 2)); await Task.Delay(2500); string Now() => $"микшер {MixerBox.Visibility}, жёлтое {MixWarn.Visibility}/{TrimWarn.Visibility}, высота ручки {(tracks.Count > 0 ? tracks[0].Fader.ActualHeight : 0):0}, «{MixWarnText.Text}»";
        Log.Write("тест: открыл: " + Now()); if (trim) { StartTrim(); await Task.Delay(800); } Mix_Click(this, new()); await Task.Delay(300); Log.Write("тест: микшер: " + Now()); tracks[0].Fader.Value = .5; TracksChanged(); await Task.Delay(200); Log.Write("тест: тише: " + Now()); tracks[^1].Fader.Toggle(); await Task.Delay(200); Log.Write("тест: выключил: " + Now());
        MixReset_Click(this, new()); await Task.Delay(200); Log.Write("тест: вернул: " + Now()); tracks[0].Fader.Toggle(); await Task.Delay(1500); Next(1); await Task.Delay(2500); Log.Write("тест: следующий клип: " + Now()); if (trim) { Mix_Click(this, new()); await Task.Delay(200); Log.Write("тест: обрезка, микшер закрыт: " + Now()); } else { CloseItem(); OpenItem(view[0]); await Task.Delay(2000); Log.Write("тест: открыл заново: " + Now()); CloseItem(); OpenItem(view.First(i => i.Tracks?.Length > 2)); await Task.Delay(2000); Mix_Click(this, new()); tracks[0].Fader.Toggle(); } Log.Write("тест: готово");
    }
    // Вырезание середины на копиях клипов
    public async void TestCut(string shot)
    {
        CloseItem(); await Task.Delay(300); void L(string t) => Log.Write("тест: " + t); string Bars() => $"{Tx(Bar.Start)}–{Tx(Bar.End)}, вырезано [{string.Join(", ", Bar.Cuts.Select(c => $"{c.A:0.00}–{c.B:0.00}"))}], «{TrimText.Text}», {TrimNote.Text}, сохранить {TrimSave.IsEnabled}";
        async Task Snap(string n) { await Task.Delay(700); var v = (FrameworkElement)Content; var r = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32); var bg = new DrawingVisual(); using (var d = bg.RenderOpen()) d.DrawRectangle(Background, null, new Rect(0, 0, ActualWidth, ActualHeight)); r.Render(bg); r.Render(v); var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(r)); using var o = File.Create($"{shot}.{n}.png"); e.Save(o); }
        int num = 0; foreach (var path in view.Select(i => i.Path).ToList())
        {
            var i = view.First(x => x.Path == path); double s0 = i.Ms / 1000.0; OpenItem(i); await Task.Delay(1800); StartTrim(); await Task.Delay(700); L($"=== {i.Heading} {s0:0.0} с, опорных {keys.Length}, шаг {(keys.Length > 2 ? keys[2] - keys[1] : 0):0.00}, дорожки {string.Join(",", i.Tracks ?? [])}, метки {string.Join(" ", i.Marks.Select(m => $"{m.T}:{m.N}"))}");
            Jump(s0 * .3); await Task.Delay(300); Cut_Click(this, new()); L("вырезал: " + Bars()); Bar.Drag(11, s0 * .3 + 9.3); L("правый край: " + Bars()); Bar.Drag(10, s0 * .3 - 1.2); L("левый край: " + Bars()); Cut_Click(this, new()); L("ещё раз там же: " + TrimNote.Text);
            string Where() => $"линия {Bar.Position:0.00} (на полосе {Bar.Fold(Bar.Position):0.00}), сложено [{string.Join(", ", Bar.Gone.Select(g => $"{g.A:0.00}–{g.B:0.00}"))}], кнопок {cutButtons.Count}, вернуть {BackBtn.Visibility}"; if (num == 0) await Snap("mark"); var first = Bar.Cuts[0]; double wide = Bar.X(first.B) - Bar.X(first.A); cutButtons[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); L($"нажал «Вырезать», красное было {wide:0} точек: {Bars()}; {Where()}, играет {playing}"); var pass = new List<double>(); var tt = Stopwatch.StartNew(); while (tt.Elapsed.TotalSeconds < 3) { await Task.Delay(20); pass.Add(Video.Position); } if (num == 0) await Snap("after"); if (playing) Toggle(); L($"проиграл от {pass[0]:0.00} до {pass[^1]:0.00}, внутри вырезанного {pass.Count(q => q > first.A + 0.1 && q < first.B - 0.13)} из {pass.Count}, ширина стыка {Bar.X(first.B) - Bar.X(first.A):0.0}; отметки {TrimMarks.Text}");
            CutUndo_Click(this, new()); L("вернул: " + Bars() + "; " + Where()); await Task.Delay(300); Bar.Cuts.Add(first); Bar.Redraw(); TrimLabels(); if (num % 2 == 0) { CutNow(0); await Task.Delay(500); if (playing) Toggle(); Jump(first.A - 0.5); await Task.Delay(300); Step(1); L($"шаг через стык: {Video.Position:0.00}, ждал {first.B + 0.5:0.00}"); Jump(Math.Max(0.5, first.A - 2)); await Task.Delay(300); Cut_Click(this, new()); if (Bar.Cuts.Count > 0) { Bar.Drag(11, first.B + 2); L("красное поверх стыка: " + Bars()); if (num == 0) await Snap("over"); CutNow(0); await Task.Delay(400); if (playing) Toggle(); L("вырезал и его: " + Bars() + "; " + Where()); } }
            Jump(s0 * .75); await Task.Delay(300); Cut_Click(this, new()); L("второе место: " + Bars()); if (num == 0) await Snap("cut"); if (num > 0) { if (Bar.Cuts.Count > 0) CutBack(Bar.Cuts.Count - 1); L("крестик: " + Bars()); if (Bar.Gone.Count == 0) if (Bar.Cuts.Count > 1) CutBack(Bar.Cuts.Count - 1); } if (num == 1) { Bar.Drag(1, 1); Bar.Drag(2, s0 - 2.4); L("и края: " + Bars()); }
            var c = Bar.Gone.Concat(Bar.Cuts).First(); Jump(c.A - 1); await Task.Delay(300); Toggle(); var seen = new List<double>(); var t = Stopwatch.StartNew(); while (t.Elapsed.TotalSeconds < 2.5) { await Task.Delay(25); seen.Add(Video.Position); } Toggle(); L($"просмотр: от {seen[0]:0.0} до {seen[^1]:0.0}, внутри вырезанного {seen.Count(x => x > c.A + 0.12 && x < c.B - 0.15)} из {seen.Count}");
            double want = Kept().Sum(k => k.B - k.A); var date = i.Date; TrimSave_Click(this, new()); while (saving) await Task.Delay(50); await Task.Delay(1500); var x = open!; L($"сохранил: ждал {want:0.0} с, вышло {x.Ms / 1000.0:0.0}, дата та же {x.Date == date}, дорожки {string.Join(",", x.Tracks ?? [])}, метки {string.Join(" ", x.Marks.Select(m => $"{m.T}:{m.N}"))}, играет {playing}, файл {File.Exists(path)}"); CloseItem(); num++; await Task.Delay(300);
        }
        L("готово");
    }
    // Только читает: ничего в чужих папках не меняется
    public async void TestFolders(string shot)
    {
        CloseItem(); await Task.Delay(500); var own = all.Count(i => i.Path.StartsWith(s.Folder, StringComparison.OrdinalIgnoreCase)); Log.Write($"тест: всего {all.Count}, своих {own}, из других папок {all.Count - own}, без длины {all.Count(i => i.IsClip && i.Ms == 0)}, одинаковых ключей {all.Count - all.Select(i => i.Key).Distinct().Count()}");
        foreach (var g in all.GroupBy(i => i.Game).OrderByDescending(g => g.Count())) Log.Write($"тест: {g.Key}: {g.Count()}, из других папок {g.Count(i => !i.Path.StartsWith(s.Folder, StringComparison.OrdinalIgnoreCase))}"); var ext = all.Where(i => i.IsClip && !i.Path.StartsWith(s.Folder, StringComparison.OrdinalIgnoreCase)).ToList();
        var t = Stopwatch.StartNew(); foreach (var i in ext) _ = i.Image; while (ext.Any(i => i.Image == null) && t.Elapsed.TotalSeconds < 150) await Task.Delay(200); Log.Write($"тест: картинок {ext.Count(i => i.Image != null)} из {ext.Count} за {t.Elapsed.TotalSeconds:0} с"); t.Restart(); await Reload(); Log.Write($"тест: повторное чтение {t.ElapsedMilliseconds} мс, без длины {all.Count(i => i.IsClip && i.Ms == 0)}");
        async Task Snap(string n) { await Task.Delay(900); var v = (FrameworkElement)Content; var r = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32); var bg = new DrawingVisual(); using (var d = bg.RenderOpen()) d.DrawRectangle(Background, null, new Rect(0, 0, ActualWidth, ActualHeight)); r.Render(bg); r.Render(v); var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(r)); using var o = File.Create($"{shot}.{n}.png"); e.Save(o); }
        GamesList.Children.OfType<RadioButton>().First(b => (string)b.Tag == "VALORANT").IsChecked = true; when = Period.Days(new(2025, 11, 1), new(2026, 5, 1)); Again(); await Snap("val"); AskDelete(view.Where(i => i.Size > 1L << 30).Take(30).ToList()); Log.Write("тест: " + DText.Text); DCancel_Click(this, new()); AskDelete([view[0]]); Log.Write("тест: " + DText.Text); DCancel_Click(this, new());
        foreach (var i in new[] { ext.MaxBy(i => i.Ms)!, ext.MaxBy(i => i.Size)!, ext[^1] }) { OpenItem(i); await Task.Delay(1800); Log.Write($"тест: открыл {i.Heading} {i.Length} {i.SizeText}: кадров {Video.Frames}, место {Video.Position:0.0}, ошибка {PlayFail.Visibility}; {TestSound()}"); Jump(i.Ms / 2000.0); await Task.Delay(900); Log.Write($"тест: середина {Video.Position:0.0} из {i.Ms / 1000.0:0}"); CloseItem(); }
        NavSet.IsChecked = true; await Snap("set"); Log.Write("тест: готово");
    }
    public async void TestMontage(string shot, bool lane)
    {
        CloseItem(); NavMont.IsChecked = true; await Task.Delay(500);
        async Task Snap(string n) { await Task.Delay(500); var v = (FrameworkElement)Content; var r = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32); var bg = new DrawingVisual(); using (var d = bg.RenderOpen()) d.DrawRectangle(Background, null, new Rect(0, 0, ActualWidth, ActualHeight)); r.Render(bg); r.Render(v); var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(r)); using var o = File.Create($"{shot}.{n}.png"); e.Save(o); }
        void Png(FrameworkElement v, string n) { var r = new System.Windows.Media.Imaging.RenderTargetBitmap((int)v.ActualWidth * 2, (int)v.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32); r.Render(v); var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(r)); using var o = File.Create($"{shot}.{n}.png"); e.Save(o); }
        try { if (lane) await MontView.TestLane(Environment.GetEnvironmentVariable("SAKURACLIP_FILES") ?? "", Snap, Png, () => { Log.Write($"тест: вопрос «{DTitle.Text}» {DText.Text}"); DOk_Click(this, new()); }); else await MontView.Test(Environment.GetEnvironmentVariable("SAKURACLIP_FILES") ?? "", Snap, () => { Log.Write($"тест: вопрос «{DTitle.Text}» {DText.Text}"); DOk_Click(this, new()); }); } catch (Exception e) { Log.Write("тест: сбой " + e + "\nтест: готово"); }
    }
    public void TestShots() { CloseItem(); NavShots.IsChecked = true; }
    public async void TestMix()
    {
        await Task.Delay(2500); Log.Write("тест: " + TestSound()); foreach (var t in tracks) t.Fader.Value = t.Parts switch { 2 => 0.25, 4 => 1.5, _ => 0.8 }; TracksChanged(); await Task.Delay(2500); Log.Write("тест: " + TestSound());
        tracks[0].Fader.Toggle(); Log.Write($"тест: значок {tracks[0].Fader.Value:0%}"); tracks[0].Fader.Toggle(); Log.Write($"тест: ещё раз {tracks[0].Fader.Value:0%}"); await Task.Delay(1500); if (open is { } i) await SavePiece(i, [(0, double.MaxValue)], " звук");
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
        EndTrim(); mixer = false;
        clock.Stop(); Engine.EnginePlayerClose(); tracks = []; Faders.Children.Clear(); ShowMixer(); Video.Shut(); Photo.Source = null; open = null; Playing(false);
        PlayerView.Visibility = Visibility.Collapsed; Pages(); if (LibraryView.Visibility == Visibility.Visible) Filter();
    }
    void Playing(bool on) { playing = on; PlayIcon.Data = TrimPlayIcon.Data = (Geometry)FindResource(on ? "IPause" : "IPlay"); }
    void Tick()
    {
        if (open == null) return; bool hand = SliderDrag.Held(Seek); double p = hand ? Seek.Value : Video.Position; Meters();
        seeking = true; if (!hand) Seek.Value = p; seeking = false; PTime.Text = $"{T(p)} / {T(Seek.Maximum)}"; if (!trimming) return; foreach (var c in Bar.Gone.Concat(Bar.Cuts)) if (playing && p >= c.A - 0.01 && p < c.B - 0.12) { Jump(c.B); p = c.B; } if (playing && p >= Bar.End) { Video.Pause(); Playing(false); p = Bar.End; } Bar.Position = p;
    }
    // Живые уровни на ручках микшера
    void Meters() { if (!Multi || MixerBox.Visibility != Visibility.Visible) return; Engine.EnginePlayerLevels(levels, 8); foreach (var t in tracks) t.Fader.Level = levels[t.Index] * t.Fader.Value; }
    void Toggle() { if (open?.IsClip != true) return; if (playing) Video.Pause(); else { double p = Video.Position; if (trimming && (p < Bar.Start - 0.05 || p >= Bar.End - 0.05)) { Video.Position = Bar.Start; resume = false; } if (resume) { Video.Position = 0; resume = false; } Video.Play(); } Playing(!playing); }
    // Пока ползунок держат, видео стоит на выбранном кадре, а отпустили и пошло дальше
    void Grab(Slider q) { if (q == Seek && playing) Video.Pause(); }
    void LetGo(Slider q) { if (q == Seek && open != null && playing) Video.Play(); }
    void Step(double d) { Jump(trimming ? Bar.Unfold(Math.Clamp(Bar.Fold(Video.Position) + d, 0, Bar.Fold(Bar.Maximum))) : Math.Clamp(Video.Position + d, 0, Seek.Maximum)); resume = false; Tick(); }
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
        Bar.Maximum = Seek.Maximum; Bar.Cuts.Clear(); Bar.SetGone([]); back.Clear(); clock.Interval = TimeSpan.FromMilliseconds(30); FoldMarks(); Bar.Start = 0; Bar.End = Bar.Maximum; Bar.Position = Video.Position;
        Controls.Visibility = Visibility.Collapsed; TrimPanel.Visibility = Visibility.Visible; PTrim.IsEnabled = false; PrevBtn.Visibility = NextBtn.Visibility = Visibility.Collapsed; SaveMix.Visibility = Visibility.Collapsed; ShowMixer(); TrimLabels(); Warn();
    }
    void EndTrim() { if (!trimming) return; trimming = false; clock.Interval = TimeSpan.FromMilliseconds(80); CutLayer.Children.Clear(); cutButtons.Clear(); PrevBtn.ClearValue(VisibilityProperty); NextBtn.ClearValue(VisibilityProperty); TrimPanel.Visibility = Visibility.Collapsed; Controls.Visibility = SaveMix.Visibility = Visibility.Visible; PTrim.IsEnabled = true; Warn(); }
    double Snap(double t) { if (keys.Length == 0) return Math.Floor(t); double b = keys[0]; foreach (var k in keys) if (Math.Abs(k - t) < Math.Abs(b - t)) b = k; return b; }
    void TrimMoved(bool start, double t)
    {
        const double min = 1;
        if (start) { double a = Snap(Math.Min(t, Bar.End - min)); if (a > Bar.End - min) a = keys.LastOrDefault(k => k <= Bar.End - min); Bar.Start = Math.Max(0, a); t = Bar.Start; }
        else { Bar.End = Math.Min(Bar.Maximum, Math.Max(t, Bar.Start + min)); t = Bar.End; }
        if (Bar.Gone.FirstOrDefault(g => t > g.A + 0.001 && t < g.B - 0.001) is { B: > 0 } hole) { t = start ? hole.B : hole.A; if (start) Bar.Start = t; else Bar.End = t; }
        Bar.Cuts.RemoveAll(c => c.A < Bar.Start + 0.2 || c.B > Bar.End - 0.2); Bar.Redraw(); Jump(t); Bar.Position = t; resume = false; TrimLabels();
    }
    // ---- вырезать из середины. Правый край встаёт на опорный кадр, поэтому видео соединяется без пережатия
    void Cut_Click(object o, RoutedEventArgs e)
    {
        double p = Video.Position, w = Math.Clamp((Bar.End - Bar.Start) * 0.1, 1, 15), lo = Bar.Start, hi = Bar.End; if (playing) Toggle(); if (Bar.Cuts.Any(c => p > c.A - 0.2 && p < c.B + 0.2)) { TrimNote.Text = "Здесь уже отмечено. Нажми «Вырезать» над красным или поставь белую линию в другое место"; return; }
        foreach (var c in Bar.Cuts) { if (c.B <= p) lo = Math.Max(lo, c.B); else hi = Math.Min(hi, c.A); }
        double a = Math.Clamp(p, lo + 0.3, Math.Max(lo + 0.3, hi - 1)), b = Edge(a, Bar.Unfold(Bar.Fold(a) + w), hi); if (b < 0) { TrimNote.Text = "Здесь слишком мало места. Поставь белую линию левее"; return; }
        Bar.Cuts.Add((a, b)); Bar.Cuts.Sort(); Bar.Redraw(); TrimLabels();
    }
    // Ближайший опорный кадр, на котором может закончиться вырезанное место; -1 = такого нет
    double Edge(double a, double want, double hi)
    {
        if (keys.Length == 0) { double t = Math.Floor(Math.Clamp(want, a + 1, Math.Max(a + 1, hi - 0.3))); return t > a + 0.2 && t < hi - 0.2 ? t : -1; }
        double best = -1; foreach (var k in keys) if (k > a + 0.2 && k < hi - 0.2 && !Bar.Gone.Any(g => k > g.A - 0.05 && k < g.B - 0.001) && (best < 0 || Math.Abs(k - want) < Math.Abs(best - want))) best = k; return best;
    }
    void CutMoved(int i, bool left, double t)
    {
        if (i >= Bar.Cuts.Count) return; var (a, b) = Bar.Cuts[i]; double lo = i > 0 ? Bar.Cuts[i - 1].B : Bar.Start, hi = i < Bar.Cuts.Count - 1 ? Bar.Cuts[i + 1].A : Bar.End;
        if (left) a = Math.Clamp(t, lo + 0.3, Math.Max(lo + 0.3, b - 0.2)); else if (Edge(a, t, hi) is >= 0 and var k) b = k;
        Bar.Cuts[i] = (a, b); t = left ? a : b; Jump(t); Bar.Position = t; resume = false; Bar.Redraw(); TrimLabels();
    }
    void CutBack(int i) { if (i < Bar.Cuts.Count) { Bar.Cuts.RemoveAt(i); Bar.Redraw(); TrimLabels(); } }
    // Кнопка над красным: вырезать сразу. Полоса складывается, и видео проигрывается через стык. Файл не меняется до сохранения
    readonly Stack<List<(double A, double B)>> back = new(); readonly List<Button> cutButtons = [];
    void CutNow(int i)
    {
        if (i >= Bar.Cuts.Count || saving) return; var c = Bar.Cuts[i]; Bar.Cuts.RemoveAt(i); back.Push([.. Bar.Gone]); Bar.SetGone(Bar.Gone.Append(c), c); FoldMarks(); TrimLabels(); if (playing) Toggle();
        double t = Bar.Unfold(Math.Max(Bar.Fold(Bar.Start), Bar.Fold(c.A) - 1.5)); Jump(t); Bar.Position = t; resume = false; Toggle();
    }
    void CutUndo_Click(object o, RoutedEventArgs e) { if (!trimming || saving || back.Count == 0) return; if (playing) Toggle(); var was = Bar.Gone; var to = back.Pop(); Bar.SetGone(to); FoldMarks(); TrimLabels(); var c = was.FirstOrDefault(g => !to.Contains(g)); Jump(c.A); Bar.Position = c.A; resume = false; }
    void FoldMarks() { if (open is not { } i) return; TrimMarks.Set(i.Marks.Where(m => !Bar.Gone.Any(g => m.T > g.A && m.T < g.B)).Select(m => new Mark { T = Bar.Fold(m.T), N = m.N, K = m.K }).ToList(), Math.Max(1, Bar.Fold(Bar.Maximum))); }
    void CutButtons()
    {
        if (!trimming) return; while (cutButtons.Count > Bar.Cuts.Count) { CutLayer.Children.Remove(cutButtons[^1]); cutButtons.RemoveAt(cutButtons.Count - 1); }
        while (cutButtons.Count < Bar.Cuts.Count)
        {
            int i = cutButtons.Count; var row = new StackPanel { Orientation = Orientation.Horizontal }; row.Children.Add(new Viewbox { Width = 14, Height = 14, Margin = new(0, 0, 7, 0), Child = new System.Windows.Shapes.Path { Style = (Style)FindResource("Icon"), Data = (Geometry)FindResource("IScissors"), Stroke = Brushes.White } }); row.Children.Add(new TextBlock { Text = "Вырезать" });
            var b = new Button { Content = row, Background = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)), Foreground = Brushes.White, Padding = new(12, 6, 12, 7), Focusable = false, ToolTip = "Убрать красное сразу и посмотреть, что получилось" }; System.Windows.Automation.AutomationProperties.SetName(b, "Вырезать отмеченное"); b.Click += (_, _) => CutNow(i); cutButtons.Add(b); CutLayer.Children.Add(b);
        }
        double free = double.NegativeInfinity, end = Bar.ActualWidth; for (int i = 0; i < cutButtons.Count; i++) { var b = cutButtons[i]; b.IsEnabled = !saving; b.Measure(new(400, 100)); double w = b.DesiredSize.Width, x = Math.Clamp((Bar.X(Bar.Cuts[i].A) + Bar.X(Bar.Cuts[i].B)) / 2 - w / 2, 0, Math.Max(0, end - w)); x = Math.Max(x, free); Canvas.SetLeft(b, x); Canvas.SetTop(b, -b.DesiredSize.Height - (TrimMarks.Visibility == Visibility.Visible ? 2 : 4)); free = x + w + 6; }
    }
    // Что останется от клипа: без вырезанного и без красного
    List<(double A, double B)> Kept() { var r = new List<(double, double)>(); double a = Bar.Start; foreach (var c in TrimBar.Join(Bar.Gone.Concat(Bar.Cuts))) { if (c.B <= Bar.Start + 0.001 || c.A >= Bar.End - 0.001) continue; if (c.A - a > 0.04) r.Add((a, c.A)); a = c.B; } if (Bar.End - a > 0.04 || r.Count == 0) r.Add((a, Math.Max(a + 0.04, Bar.End))); return r; }
    static string Tx(double s) => $"{(int)s / 60}:{(int)s % 60:00},{(int)(s * 10) % 10}";
    void TrimLabels()
    {
        double len = Kept().Sum(k => k.B - k.A), gone = Bar.End - Bar.Start - len; if (gone < 0.05) gone = 0; CutButtons(); BackBtn.Visibility = back.Count > 0 ? Visibility.Visible : Visibility.Collapsed; bool all = len >= Bar.Maximum - 0.05;
        TrimText.Text = gone > 0 ? $"Останется {Tx(len)}" : $"Отрезок {Tx(len)}"; TrimNote.Text = all ? "Двигай края полосы, чтобы выбрать момент" : (gone > 0 ? $"Вырезано {Tx(gone)}, примерно " : $"с {Tx(Bar.Start)} по {Tx(Bar.End)}, примерно ") + $"{Library.Bytes((long)((open?.Size ?? 0) * len / Math.Max(1, Bar.Maximum)))}";
        TrimSave.IsEnabled = !all && !saving && len >= 0.5;
    }
    void PTrim_Click(object o, RoutedEventArgs e) => StartTrim();
    void TrimCancel_Click(object o, RoutedEventArgs e) => EndTrim();
    void TrimFrom_Click(object o, RoutedEventArgs e) => TrimMoved(true, Video.Position);
    void TrimTo_Click(object o, RoutedEventArgs e) => TrimMoved(false, Video.Position);
    async void TrimSave_Click(object o, RoutedEventArgs e) { if (open is { } i) await SavePiece(i, Kept(), null); }
    // Обрезка меняет сам клип: имя, дата, место в списке, название, избранное и альбомы остаются, прежний файл уходит в корзину.
    // suffix: сохранить рядом новый клип с другим звуком. Видео нигде не пережимается
    async Task SavePiece(MediaItem i, List<(double A, double B)> parts, string? suffix)
    {
        double a = parts[0].A, b = parts[^1].B, left = parts.Sum(p => Math.Min(p.B, i.Ms / 1000.0) - p.A);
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
                if (new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace < i.Size * Math.Clamp(left / Math.Max(1, i.Ms / 1000.0), 0, 1) * 1.1 + 50_000_000) { fail = "на диске мало места"; return; }
                var thumb = edit ? Library.ThumbPath(path) + ".new" : Library.ThumbPath(path); Directory.CreateDirectory(Path.GetDirectoryName(thumb)!);
                var cut = parts.SelectMany(p => new[] { (long)(p.A * 1e7), whole && p == parts[^1] ? long.MaxValue / 2 : (long)(p.B * 1e7) }).ToArray(); int hr = Engine.EngineCut(i.Path, part, cut, parts.Count, keep ? null : gains, keep ? -1 : 8, thumb);
                if (hr < 0) { File.Delete(part); fail = Recorder.Reason(hr); Log.Write($"Клип не сохранён: 0x{hr:X8}"); return; }
                if (!edit) File.Move(part, path); double from = i.Marks.Count == 0 || keys.Length == 0 && a > 0 ? a : keys.LastOrDefault(k => k <= a + 0.001);
                var marks = new List<Mark>(); double done0 = 0; for (int k = 0; k < parts.Count; k++) { double p0 = k == 0 ? from : parts[k].A, p1 = parts[k].B; marks.AddRange(i.Marks.Where(m => m.T >= p0 && m.T <= p1).Select(m => new Mark { T = Math.Round(m.T - p0 + done0, 2), N = m.N, K = m.K })); done0 += p1 - p0; }   // отметки в вырезанном месте пропадают вместе с ним
                if (edit) { Dispatcher.Invoke(Video.Free).Wait(); Engine.EnginePlayerClose(); Library.Replace(i, part, thumb, keep ? i.Tracks : heard != 0 ? [heard] : null, marks); done = path; Log.Write($"Клип обрезан: {path}, {string.Join(" + ", parts.Select(p => $"{p.A:0.0}–{(whole && p == parts[^1] ? "конец" : p.B.ToString("0.0"))}"))}, дорожки {(keep ? "все" : string.Join(" ", gains.Select(g => g.ToString("0.##"))))}"); return; }
                Library.SetTracks(path, heard != 0 ? heard.ToString() : "", i.Title, marks); done = path; Log.Write($"Сохранён новый клип: {path}, {a:0.0}–{(whole ? "конец" : b.ToString("0.0"))}, громкости {string.Join(" ", gains.Select(g => g.ToString("0.##")))}");
            }
            catch (Exception x) { try { if (part != null) File.Delete(part); } catch { } fail = x.Message; Log.Write("Клип не сохранён: " + x); }
        });
        saving = false; Bar.IsEnabled = TrimCancel.IsEnabled = Faders.IsEnabled = true; TrimSave.Content = "Сохранить клип"; SaveMixText.Text = "Сохранить"; TrimLabels(); if (Multi) TracksChanged();
        Toast.Show(done != null ? edit ? new(true, "Клип обрезан", "Прежний файл в корзине Windows", done) : new(true, "Новый клип сохранён", "Исходный остался на месте", done) : new(false, edit ? "Клип не обрезан" : "Клип не сохранён", fail ?? "", null));
        if (done == null) { if (edit && open == i) { EndTrim(); OpenItem(i); } return; }
        await Reload();
        if (open == i && all.FirstOrDefault(x => x.Path.Equals(done, StringComparison.OrdinalIgnoreCase)) is { } n) { int at = view.IndexOf(i); if (!view.Contains(n)) { if (edit && at >= 0) view[at] = n; else view.Insert(Math.Max(0, at), n); n.Day = i.Day; } EndTrim(); OpenItem(n); }
    }
    void OnKey(object o, KeyEventArgs e)
    {
        if (Crop.Visibility == Visibility.Visible) { if (e.Key == Key.Escape) { Crop.Close(); e.Handled = true; } else if (e.Key == Key.Enter) { Crop.Accept(); e.Handled = true; } return; }
        if (Dialog.Visibility == Visibility.Visible) { if (e.Key == Key.Escape) { DCancel_Click(o, e); e.Handled = true; } else if (e.Key == Key.Enter && DOk.IsEnabled) { DOk_Click(o, e); e.Handled = true; } return; }
        if (open == null && MontOn) { if (MontView.Key(e)) e.Handled = true; return; }
        if (open == null || (Keyboard.FocusedElement is Fader && e.Key is (Key.Up or Key.Down))) return;
        switch (e.Key) { case Key.Escape: if (trimming) { if (!saving) EndTrim(); } else CloseItem(); break; case Key.Z when trimming && Keyboard.Modifiers == ModifierKeys.Control: CutUndo_Click(this, new()); break; case Key.Delete when trimming: { int k = Bar.Cuts.FindIndex(c => Bar.Position >= c.A - 0.1 && Bar.Position <= c.B + 0.1); if (k >= 0) CutBack(k); break; } case Key.Left when trimming: Step(-1); break; case Key.Right when trimming: Step(1); break; case Key.Space: Toggle(); break; case Key.Left when open.IsClip: Step(-5); break; case Key.Right when open.IsClip: Step(5); break; case Key.Up or Key.Left: Next(-1); break; case Key.Down or Key.Right: Next(1); break; default: return; }
        e.Handled = true;
    }
}
