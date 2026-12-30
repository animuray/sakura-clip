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
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;

namespace SakuraClip;

// Монтаж: лента кусков, материалы, сборка и просмотр готового видео
public partial class MontageView : UserControl
{
    public Action<string, string, string, Action>? Ask { get; set; }           // вопрос поверх окна: заголовок, текст, кнопка, что сделать
    public Action<List<MediaItem>>? DeleteClips { get; set; } public Func<double> Loud { get; set; } = () => 1; public event Action? Changed;
    List<MediaItem> all = [], found = []; List<Asset>? assets; int shown = 40, sel = -1; string? game; bool ready, setting, narrow, pickOpen;
    List<Piece> P => Montage.Pieces;
    Piece? Cur => sel >= 0 && sel < P.Count ? P[sel] : null;
    Brush B(string k) => (Brush)FindResource(k);
    MediaItem? ClipOf(string path) => all.FirstOrDefault(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    public MontageView()
    {
        InitializeComponent(); Bar.Changed += Cut; Bar.Seeked += t => Jump(t); Bar.Grabbed += () => { Stop(); if (!cutting) { cutting = true; Remember(); } }; Bar.LostMouseCapture += (_, _) => { cutting = false; Montage.Save(); };
        Marks.Picked += t => { if (Cur is { } p) Jump(Math.Clamp(t, 0, p.Length)); }; clock.Tick += (_, _) => Tick(); Video.Failed += m => Fail(m); FilmVideo.Failed += m => { Log.Write("Готовое видео не открылось: " + m); FilmFail.Visibility = Visibility.Visible; Playing(false); };
        Video.Ended += () => { if (playing) Onward(); }; FilmVideo.Opened += () => FilmSeek.Maximum = Math.Max(1, FilmVideo.Length); FilmVideo.Ended += () => { FilmVideo.Pause(); Playing(false); again = true; };
        SliderDrag.Started += q => { if (q == FilmSeek && playing) FilmVideo.Pause(); if (q == Vol || q == PhotoLen) Remember(); }; SliderDrag.Ended += q => { if (q == FilmSeek && playing) FilmVideo.Play(); if (q == Vol || q == PhotoLen) Montage.Save(); };
        busy.Tick += (_, _) => Progress();
    }
    // Узкое окно: список клипов открывается кнопкой поверх, панель готового видео уходит вниз
    public void Fit(double w)
    {
        narrow = w < 820; PickCol.Width = new(narrow ? 0 : 314); Grid.SetColumn(Picker, narrow ? 0 : 1); Picker.Width = narrow ? 300 : double.NaN; Picker.HorizontalAlignment = narrow ? HorizontalAlignment.Right : HorizontalAlignment.Stretch; Picker.Background = B(narrow ? "Solid" : "Card"); Panel.SetZIndex(Picker, 3);
        PickBtn.Visibility = narrow && Editing ? Visibility.Visible : Visibility.Collapsed; Picker.Visibility = !narrow || pickOpen ? Visibility.Visible : Visibility.Collapsed; PageTitle.Visibility = w < (Editing ? 760 : 460) ? Visibility.Collapsed : Visibility.Visible; ClearBtn.Visibility = Editing && w >= 540 ? Visibility.Visible : Visibility.Collapsed; UndoBtn.Visibility = Editing ? Visibility.Visible : Visibility.Collapsed;
        SideWide.Width = new(narrow ? 0 : 330); Grid.SetColumn(FilmSide, narrow ? 0 : 1); Grid.SetRow(FilmSide, narrow ? 2 : 0); Grid.SetRowSpan(FilmSide, narrow ? 1 : 2); FilmSide.Margin = narrow ? new(0, 12, 0, 0) : new(14, 0, 0, 0); FilmSide.MaxHeight = narrow ? 230 : double.PositiveInfinity; RateBox.Width = w < 640 ? 124 : 150; width = w;
    }
    double width = 1000; bool Editing => EditPage.Visibility == Visibility.Visible;

    // ---- страница
    public void Enter(List<MediaItem> items)
    {
        Refresh(items); if (!ready) { ready = true; setting = true; SizeBox.SelectedItem = SizeBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == $"{Montage.Height}") ?? SizeBox.Items[1]; RateBox.SelectedItem = RateBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == $"{Montage.Mbit}") ?? RateBox.Items[1]; setting = false; }
        if (sel < 0 && P.Count > 0) sel = 0; Show(); if (film == null && !Montage.Busy) Load(false);
    }
    public void Refresh(List<MediaItem> items)
    {
        all = items; foreach (var p in P) { p.Missing = !File.Exists(p.Path); if (ClipOf(p.Path) is { Ms: > 0 } c && Math.Abs(c.Ms / 1000.0 - p.Length) > 0.05) { p.Length = c.Ms / 1000.0; p.From = Math.Min(p.From, Math.Max(0, p.Length - 0.2)); p.To = Math.Clamp(p.To, p.From + 0.2, p.Length); } p.Thumb ??= ThumbOf(p); }   // клип могли обрезать или удалить
        Find(); Strip_();
    }
    static ImageSource? ThumbOf(Piece p) => Library.Thumb(p.Asset ? Montage.ThumbOf(p.Path) : Library.ThumbPath(p.Path), 260);
    public void Leave() { Shut(); FilmName_Save(); }
    void Show()
    {
        bool films = TabFilms.IsChecked == true, work = Montage.Busy && !films; BusyPage.Visibility = work ? Visibility.Visible : Visibility.Collapsed; EditPage.Visibility = !films && !work ? Visibility.Visible : Visibility.Collapsed; ResultPage.Visibility = films && film != null ? Visibility.Visible : Visibility.Collapsed; FilmsPage.Visibility = films && film == null ? Visibility.Visible : Visibility.Collapsed;
        if (films && film == null) { var l = Montage.Films; FilmList.ItemsSource = l; FilmsEmpty.Visibility = l.Count == 0 ? Visibility.Visible : Visibility.Collapsed; } Fit(width); if (!films) Strip_();
    }
    void Tab_Checked(object o, RoutedEventArgs e) { if (!IsInitialized || setting) return; Shut(); FilmName_Save(); film = null; Show(); if (Editing) Load(false); }
    void Pick_Click(object o, RoutedEventArgs e) { pickOpen = !pickOpen; Fit(width); }

    // ---- откуда брать
    void Src_Checked(object o, RoutedEventArgs e)
    {
        if (!IsInitialized) return; bool a = SrcAssets.IsChecked == true; ClipList.Visibility = ClipTools.Visibility = a ? Visibility.Collapsed : Visibility.Visible; AssetList.Visibility = LoadBtn.Visibility = a ? Visibility.Visible : Visibility.Collapsed; SrcScroll.ScrollToTop(); if (a) _ = LoadAssets(); else Find();
    }
    async Task LoadAssets() { try { assets = await Task.Run(Montage.Assets); } catch (Exception e) { Log.Write("Материалы: " + e.Message); assets = []; } AssetList.ItemsSource = assets; Emptiness(); }
    void Query_Changed(object o, TextChangedEventArgs e) { shown = 40; Find(); SrcScroll.ScrollToTop(); }
    void Find()
    {
        var q = Query.Text.Trim(); if (game != null && !all.Any(i => i.IsClip && i.Game == game)) game = null;
        found = all.Where(i => i.IsClip && (game == null || i.Game == game) && (q.Length == 0 || i.Game.Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Date.ToString("d MMMM yyyy").Contains(q, StringComparison.CurrentCultureIgnoreCase))).ToList();
        ClipList.ItemsSource = found.Take(shown).ToList(); GameBtn.Background = B(game != null ? "AccentSoft" : "Hover"); GameBtn.BorderBrush = B(game != null ? "Accent" : "Line"); GameBtn.ToolTip = game ?? "Только одна игра"; Emptiness();
    }
    void Emptiness() { bool a = SrcAssets.IsChecked == true; SrcEmpty.Text = a ? "Загрузи сюда переходы, заставки и картинки. Они сохранятся, и потом их можно вставлять одним щелчком." : all.Any(i => i.IsClip) ? "Ничего не нашлось" : "Клипов пока нет"; SrcEmpty.Visibility = (a ? assets is { Count: 0 } : found.Count == 0) ? Visibility.Visible : Visibility.Collapsed; }
    void Src_Scrolled(object o, ScrollChangedEventArgs e) { if (SrcClips.IsChecked == true && shown < found.Count && e.VerticalChange > 0 && e.VerticalOffset + e.ViewportHeight > e.ExtentHeight - 300) { shown += 40; ClipList.ItemsSource = found.Take(shown).ToList(); } }
    void Game_Click(object o, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = GameBtn, Placement = PlacementMode.Bottom, VerticalOffset = 4 }; void Add(string? g, string t) { var i = new MenuItem { Header = new TextBlock { Text = t, FontWeight = g == game ? FontWeights.SemiBold : FontWeights.Normal, Foreground = B(g == game ? "Strong" : "Ink") } }; i.Click += (_, _) => { game = g; shown = 40; Find(); SrcScroll.ScrollToTop(); }; m.Items.Add(i); }
        Add(null, "Все игры"); foreach (var g in all.Where(i => i.IsClip).GroupBy(i => i.Game).OrderByDescending(g => g.Count())) Add(g.Key, $"{g.Key}  ·  {g.Count()}"); m.IsOpen = true;
    }
    void Clip_Up(object o, MouseButtonEventArgs e) => Insert([FromClip((MediaItem)((FrameworkElement)o).DataContext)]);
    void Asset_Up(object o, MouseButtonEventArgs e) => Insert([FromAsset((Asset)((FrameworkElement)o).DataContext)]);
    static Piece FromClip(MediaItem i) { var p = new Piece { Path = i.Path, Name = i.Heading, Length = i.Ms / 1000.0, To = i.Ms / 1000.0 }; p.Thumb = ThumbOf(p); return p; }
    static Piece FromAsset(Asset a) => new() { Path = a.Path, Name = a.Name, Asset = true, Image = a.Image, Length = a.Image ? 15 : a.Length, To = a.Image ? 3 : a.Length, Thumb = a.Thumb };
    // Один щелчок ставит материал между всеми кусками
    void AssetAll_Click(object o, RoutedEventArgs e)
    {
        e.Handled = true; var a = (Asset)((FrameworkElement)o).DataContext; if (P.Count < 2) { Toast.Show(new(false, "Пока не между чем вставлять", "Добавь хотя бы два куска", null)); return; } Remember(); var keep = Cur; int n = 0;
        for (int i = P.Count - 1; i > 0; i--) if (P[i].Path != a.Path && P[i - 1].Path != a.Path) { P.Insert(i, FromAsset(a)); n++; } sel = keep != null ? P.IndexOf(keep) : 0; Touch();
    }
    void AssetDelete_Click(object o, RoutedEventArgs e)
    {
        e.Handled = true; var a = (Asset)((FrameworkElement)o).DataContext; bool used = P.Any(p => p.Path == a.Path);
        Ask?.Invoke($"Удалить «{a.Name}»?", (used ? "Из ленты он тоже уберётся. " : "") + "Из корзины Windows его можно будет вернуть.", "Удалить", async () => { Shut(); await Video.Free(); try { FileSystem.DeleteFile(a.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); } catch (Exception x) { Log.Write("Материал не удалён: " + x.Message); return; } if (used) { past.Clear(); P.RemoveAll(p => p.Path == a.Path); sel = Math.Min(sel, P.Count - 1); Touch(); } else Load(false); await LoadAssets(); });
    }
    void Load_Click(object o, RoutedEventArgs e) { var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = Montage.Filter, Title = "Что загрузить в материалы" }; if (d.ShowDialog() == true) _ = Import(d.FileNames); }
    void Files_Over(object o, DragEventArgs e) { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; }
    void Files_Drop(object o, DragEventArgs e) { e.Handled = true; if (e.Data.GetData(DataFormats.FileDrop) is string[] f && Editing) _ = Import(f); }
    internal async Task Import(string[] files)
    {
        SrcAssets.IsChecked = true; LoadBtn.IsEnabled = false; var bad = new List<string>(); int k = 0; foreach (var f in files) { LoadBtn.Content = files.Length > 1 ? $"Загружаю {++k} из {files.Length}…" : "Загружаю…"; if (await Task.Run(() => { try { return Montage.Import(f); } catch (Exception e) { Log.Write("Материал: " + e.Message); return Path.GetFileName(f) + ": " + e.Message; } }) is { } why) bad.Add(why); }
        LoadBtn.Content = "Загрузить видео или картинки"; LoadBtn.IsEnabled = true; await LoadAssets(); if (bad.Count > 0) Toast.Show(new(false, bad.Count == files.Length ? "Не загрузилось" : "Загрузилось не всё", string.Join("; ", bad.Take(3)), null));
    }
    // Клипы из библиотеки, по кнопке под карточкой: в конец ленты
    public int AddClips(IEnumerable<MediaItem> items) { var l = items.Where(i => i.IsClip && i.Ms > 0).OrderBy(i => i.Date).Select(FromClip).ToList(); if (l.Count == 0) return 0; Remember(); P.AddRange(l); Montage.Save(); Changed?.Invoke(); return l.Count; }

    // ---- лента
    readonly Stack<(List<Piece>, int)> past = new(); bool cutting;
    void Remember() { past.Push((P.Select(p => p.Copy()).ToList(), sel)); }
    void Undo_Click(object o, RoutedEventArgs e) { if (past.Count == 0) return; Stop(); (var l, sel) = past.Pop(); Montage.Pieces = l; Touch(); }
    void Insert(List<Piece> l) { if (l.Any(p => !p.Image && p.Length <= 0)) return; Remember(); int at = Cur != null ? sel + 1 : P.Count; P.InsertRange(at, l); sel = at + l.Count - 1; Touch(); Dispatcher.BeginInvoke(ToSel, DispatcherPriority.Loaded); }
    void ToSel() { if (sel >= 0) StripScroll.ScrollToHorizontalOffset(Math.Max(0, sel * Step - StripScroll.ViewportWidth / 2 + Step / 2)); }
    const double Step = 134;   // ширина карточки на ленте вместе с отступом
    void Touch(bool load = true) { Strip_(); Montage.Save(); Changed?.Invoke(); if (load) Load(false); }
    void Strip_()
    {
        for (int i = 0; i < P.Count; i++) { P[i].N = i + 1; P[i].Chosen = i == sel; P[i].Raise(); }
        if (Strip.ItemsSource is not List<Piece> l || !l.SequenceEqual(P)) Strip.ItemsSource = P.ToList(); Total();
    }
    void Total()
    {
        double t = P.Sum(p => p.Span); TotalText.Text = P.Count == 0 ? "Лента пуста" : $"{Montage.T(t)}  ·  {Stats.Plural(P.Count, "кусок", "куска", "кусков")}"; long size = Montage.Estimate; bool big = size > Montage.TelegramLimit * 0.95;
        SizeText.Text = P.Count == 0 ? "" : $"Файл примерно {Library.Bytes(size)}" + (big ? ". Telegram без Premium принимает до 2 ГБ" : ""); SizeText.Foreground = big ? new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)) : B("Muted");
        BuildBtn.IsEnabled = P.Count > 0 && !P.Any(p => p.Missing); ClearBtn.IsEnabled = P.Count > 0; UndoBtn.IsEnabled = past.Count > 0; StripBox.Visibility = P.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    void PieceX_Click(object o, RoutedEventArgs e) { e.Handled = true; Remove(P.IndexOf((Piece)((FrameworkElement)o).DataContext)); }
    void Remove(int i) { if (i < 0 || i >= P.Count) return; Remember(); Stop(); P.RemoveAt(i); if (i < sel || sel >= P.Count) sel--; if (sel < 0 && P.Count > 0) sel = 0; Touch(); }
    void Clear_Click(object o, RoutedEventArgs e) => Ask?.Invoke("Начать монтаж заново?", "Лента очистится. Сами клипы и материалы останутся на месте.", "Очистить", () => { Remember(); Shut(); P.Clear(); sel = -1; Touch(); });
    void Move(int from, int to) { if (from < 0 || to < 0 || from >= P.Count || to >= P.Count || from == to) return; var p = P[from]; var c = Cur; P.RemoveAt(from); P.Insert(to, p); sel = c != null ? P.IndexOf(c) : to; Strip_(); }
    void Left_Click(object o, RoutedEventArgs e) { if (sel > 0) { Remember(); Move(sel, sel - 1); Touch(false); ToSel(); } }
    void Right_Click(object o, RoutedEventArgs e) { if (sel >= 0 && sel < P.Count - 1) { Remember(); Move(sel, sel + 1); Touch(false); ToSel(); } }
    void Strip_Wheel(object o, MouseWheelEventArgs e) { StripScroll.ScrollToHorizontalOffset(StripScroll.HorizontalOffset - e.Delta); e.Handled = true; }
    // Щелчок выбирает кусок, а если повести, кусок едет на новое место
    int grab = -1; double grabX; bool moving;
    static bool OnButton(object? o) { for (var d = o as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d)) if (d is ButtonBase) return true; return false; }
    void Strip_Down(object o, MouseButtonEventArgs e) { if (OnButton(e.OriginalSource)) return; double x = e.GetPosition(Strip).X; int i = (int)(x / Step); if (i < 0 || i >= P.Count) return; grab = i; grabX = x; moving = false; Strip.CaptureMouse(); e.Handled = true; }
    void Strip_Move(object o, MouseEventArgs e)
    {
        if (grab < 0) return; double x = e.GetPosition(Strip).X; if (!moving && Math.Abs(x - grabX) < 8) return; if (!moving) { moving = true; Remember(); }
        double v = e.GetPosition(StripScroll).X; if (v < 30) StripScroll.ScrollToHorizontalOffset(StripScroll.HorizontalOffset - 14); else if (v > StripScroll.ViewportWidth - 30) StripScroll.ScrollToHorizontalOffset(StripScroll.HorizontalOffset + 14);
        int to = Math.Clamp((int)(x / Step), 0, P.Count - 1); if (to != grab) { Move(grab, to); grab = to; }
    }
    void Strip_Up(object o, MouseButtonEventArgs e) { if (grab < 0) return; int i = grab; bool m = moving; Strip.ReleaseMouseCapture(); if (m) Touch(false); else Select(i, playing); }
    void Strip_Lost(object o, MouseEventArgs e) { grab = -1; moving = false; }
    void Select(int i, bool run) { if (i < 0 || i >= P.Count) return; sel = i; Strip_(); Load(run); ToSel(); }

    // ---- просмотр куска
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(60) }; readonly Stopwatch still = new(); bool playing, again; double photoAt; int gen; string? loaded;
    ClipView Screen => film != null ? FilmVideo : Video;
    void Playing(bool on) { playing = on; PlayIcon.Data = FilmPlay.Data = (Geometry)FindResource(on ? "IPause" : "IPlay"); }
    void Shut() { gen++; clock.Stop(); still.Reset(); if (loaded != null) { Video.Shut(); FilmVideo.Shut(); Engine.EnginePlayerClose(); } loaded = null; Photo.Source = null; Playing(false); }
    void Fail(string m) { Log.Write("Кусок не открылся: " + m); clock.Stop(); Playing(false); Hint.Visibility = Visibility.Visible; HintTitle.Text = "Этот файл не открывается"; HintText.Text = "Убери его из ленты или замени другим."; }
    // Показать выбранный кусок с начала или с заданного места
    void Load(bool run, double? at = null)
    {
        if (!Editing) return; var p = Cur; bool can = p is { Missing: false }; Tools.Visibility = can ? Visibility.Visible : Visibility.Collapsed; Hint.Visibility = can ? Visibility.Collapsed : Visibility.Visible;
        HintTitle.Text = p == null ? "Собери видео из клипов" : "Файл не найден"; HintText.Text = p == null ? $"Щёлкай по клипам {(narrow ? "в списке «Добавить»" : "справа")}, и они встанут на ленту. Потом обрежь каждый, вставь переходы из материалов и собери всё в одно видео." : $"«{p.Name}» удалён или переименован. Убери этот кусок с ленты.";
        if (!can) { Shut(); return; }
        setting = true; Bar.Maximum = Math.Max(0.2, p!.Length); Bar.Start = p.From; Bar.End = p.To; Bar.Position = at ?? p.From; Vol.Value = p.Volume; PhotoLen.Value = p.To; setting = false; CutBox.Visibility = FromBtn.Visibility = ToBtn.Visibility = SplitBtn.Visibility = VolBox.Visibility = p.Image ? Visibility.Collapsed : Visibility.Visible; PhotoBox.Visibility = p.Image ? Visibility.Visible : Visibility.Collapsed; Marks.Set(ClipOf(p.Path)?.Marks ?? [], p.Length); Labels();
        double from = at ?? p.From; if (p.Image) { Shut(); photoAt = from; Photo.Source = Library.Thumb(p.Path, 1600); loaded = p.Path; if (run) still.Restart(); Playing(run); clock.Start(); return; }
        if (loaded == p.Path && film == null) { Photo.Source = null; still.Reset(); Video.Position = from; Sound(); if (run) Video.Play(); else Video.Pause(); Playing(run); clock.Start(); return; }   // тот же файл: просто перейти
        Shut(); Start(Video, p.Path, from, run); Sound(p);
    }
    async void Start(ClipView v, string path, double from, bool run)
    {
        int me = gen; loaded = path; v.Open(path, run); if (from > 0) v.Position = from; Playing(run); clock.Start();
        await MainWindow.Opening.WaitAsync(); int hr = -1; try { if (me == gen) hr = await Task.Run(() => Engine.EnginePlayerOpen(path)); if (me != gen && hr >= 0) Engine.EnginePlayerClose(); } finally { MainWindow.Opening.Release(); }
        if (me == gen) Sound();
    }
    void Sound(Piece? now = null) { if (film != null) { Engine.EnginePlayerSet([1, 0, 0, 0, 0, 0, 0, 0], 8, (float)Loud()); return; } if ((now ?? Cur) is { Image: false } p) Engine.EnginePlayerSet(Montage.Gains(p, ClipOf(p.Path)), 8, (float)Loud()); }
    double At => Cur is { Image: true } ? photoAt + still.Elapsed.TotalSeconds : Video.Position;
    void Jump(double t) { if (Cur is not { } p) return; if (p.Image) { photoAt = Math.Clamp(t, 0, p.To); if (still.IsRunning) still.Restart(); } else Video.Position = t; Bar.Position = t; Labels(); }
    void Stop() { if (!playing) return; if (Cur is { Image: true } && film == null) { photoAt = At; still.Reset(); } else Screen.Pause(); Playing(false); }
    void Toggle()
    {
        if (film != null) { if (playing) FilmVideo.Pause(); else { if (again) { FilmVideo.Position = 0; again = false; } FilmVideo.Play(); } Playing(!playing); return; }
        if (Cur is not { Missing: false } p) return; if (playing) { Stop(); return; } double t = At; bool restart = t < p.From - 0.05 || t >= p.To - 0.05; if (restart) Jump(p.From); if (p.Image) still.Restart(); else Video.Play(); Playing(true);
    }
    // Кусок кончился: сразу следующий, чтобы посмотреть всё подряд
    void Onward() { int k = sel + 1; while (k < P.Count && P[k].Missing) k++; if (k < P.Count) Select(k, true); else { Stop(); if (Cur is { } p) Jump(p.To); } }
    void Tick()
    {
        if (film != null) { bool hand = SliderDrag.Held(FilmSeek); double t = hand ? FilmSeek.Value : FilmVideo.Position; if (!hand) { setting = true; FilmSeek.Value = t; setting = false; } FilmTime.Text = $"{Montage.T(t)} / {Montage.T(FilmSeek.Maximum)}"; return; }
        if (Cur is not { } p) return; double at = At; if (playing && at >= p.To - 0.01) { Onward(); return; } if (Bar.Position != at) { Bar.Position = at; Labels(); }
    }
    static string Tx(double s) { int t = (int)Math.Round(s * 10); return $"{t / 600}:{t / 10 % 60:00},{t % 10}"; }
    void Labels()
    {
        if (Cur is not { } p) return; CutText.Text = p.Image ? "" : p.Span >= p.Length - 0.05 ? $"Весь клип, {Tx(p.Length)}" : $"{Tx(p.Span)}, с {Tx(p.From)} по {Tx(p.To)}"; PhotoText.Text = $"Показывать {p.To:0.0} с"; VolText.Text = p.Volume < 0.005 ? "нет" : $"{Math.Round(p.Volume * 100)}%"; VolIcon.Data = (Geometry)FindResource(p.Volume < 0.005 ? "IMute" : "IVolume"); LeftBtn.IsEnabled = sel > 0; RightBtn.IsEnabled = sel < P.Count - 1; SplitBtn.IsEnabled = At > p.From + 0.2 && At < p.To - 0.2;
    }
    void Cut(bool start, double t)
    {
        if (Cur is not { } p) return; const double min = 0.2; if (start) p.From = t = Math.Clamp(t, 0, Math.Max(0, p.To - min)); else p.To = t = Math.Clamp(t, Math.Min(p.Length, p.From + min), p.Length); Bar.Start = p.From; Bar.End = p.To; p.Raise(); Total(); Jump(t);
    }
    void From_Click(object o, RoutedEventArgs e) { double t = At; Stop(); Remember(); Cut(true, t); Montage.Save(); }
    void To_Click(object o, RoutedEventArgs e) { double t = At; Stop(); Remember(); Cut(false, t); Montage.Save(); }
    void Split_Click(object o, RoutedEventArgs e) { if (Cur is not { Image: false } p) return; double t = At; if (t <= p.From + 0.2 || t >= p.To - 0.2) return; Stop(); Remember(); var b = p.Copy(); b = new Piece { Path = p.Path, Name = p.Name, Asset = p.Asset, Length = p.Length, From = t, To = p.To, Volume = p.Volume, Thumb = p.Thumb }; p.To = t; P.Insert(sel + 1, b); sel++; Touch(); }
    void Vol_Changed(object o, RoutedPropertyChangedEventArgs<double> e) { if (setting || Cur is not { } p) return; p.Volume = Math.Abs(e.NewValue - 1) < 0.04 ? 1 : Math.Round(e.NewValue, 2); Sound(); Labels(); }
    void PhotoLen_Changed(object o, RoutedPropertyChangedEventArgs<double> e) { if (setting || Cur is not { Image: true } p) return; p.To = Math.Round(e.NewValue * 2) / 2; p.Raise(); Total(); Labels(); }
    void Play_Click(object o, RoutedEventArgs e) => Toggle();
    void Screen_Up(object o, MouseButtonEventArgs e) => Toggle();
    void Quality_Changed(object o, SelectionChangedEventArgs e) { if (setting || !ready) return; if (SizeBox.SelectedItem is ComboBoxItem a) Montage.Height = int.Parse((string)a.Tag); if (RateBox.SelectedItem is ComboBoxItem b) Montage.Mbit = int.Parse((string)b.Tag); Montage.Save(); Total(); }
    // true: клавиша обработана здесь
    public bool Key(KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem) return false; bool fine = Keyboard.Modifiers == ModifierKeys.Shift; double d = fine ? 0.1 : 1;
        if (film != null) { switch (e.Key) { case System.Windows.Input.Key.Space: Toggle(); return true; case System.Windows.Input.Key.Left: FilmVideo.Position = Math.Max(0, FilmVideo.Position - 5); again = false; return true; case System.Windows.Input.Key.Right: FilmVideo.Position = Math.Min(FilmSeek.Maximum, FilmVideo.Position + 5); again = false; return true; case System.Windows.Input.Key.Escape: FilmBack_Click(this, new()); return true; } return false; }
        if (!Editing) return false; if (e.Key == System.Windows.Input.Key.Z && Keyboard.Modifiers == ModifierKeys.Control) { Undo_Click(this, new()); return true; } if (Cur is not { } p) return false;
        switch (e.Key) { case System.Windows.Input.Key.Space: Toggle(); return true; case System.Windows.Input.Key.Left: Stop(); Jump(Math.Max(0, At - d)); return true; case System.Windows.Input.Key.Right: Stop(); Jump(Math.Min(p.Length, At + d)); return true; case System.Windows.Input.Key.Delete: Remove(sel); return true; } return false;
    }

    // ---- сборка
    readonly DispatcherTimer busy = new() { Interval = TimeSpan.FromMilliseconds(250) }; readonly Stopwatch took = new();
    async void Build_Click(object o, RoutedEventArgs e) => await Build();
    async Task Build()
    {
        if (P.Count == 0 || Montage.Busy) return; Shut(); Montage.Save(); var work = Montage.Build(all.ToList()); took.Restart(); StopBtn.IsEnabled = true; Progress(); busy.Start(); Show(); Changed?.Invoke();
        var (f, why) = await work; busy.Stop(); Changed?.Invoke();
        if (f == null) { Show(); if (Visibility == Visibility.Visible && Editing) Load(false); if (why != null) Toast.Show(new(false, "Видео не собралось", char.ToUpper(why[0]) + why[1..], null)); return; }
        Montage.Add(f); Toast.Show(new(true, "Видео готово", $"{f.Name}, {f.Time}", f.Path)); setting = true; TabFilms.IsChecked = true; setting = false; Shut(); OpenFilm(f, Visibility == Visibility.Visible && IsVisible);
    }
    void Progress()
    {
        Engine.EngineMontageState(out long done, out long total, out int piece); double k = total > 0 ? Math.Clamp(done / (double)total, 0, 1) : 0; BusyBar.Width = ((FrameworkElement)BusyBar.Parent).ActualWidth * k; double left = k > 0.02 ? took.Elapsed.TotalSeconds * (1 - k) / k : 0;
        BusyText.Text = !StopBtn.IsEnabled ? "Отменяю…" : k >= 0.999 ? "Дописываю файл…" : k > 0.02 ? $"Кусок {piece + 1} из {P.Count}  ·  {k:0%}  ·  осталось примерно {(left < 60 ? $"{Math.Ceiling(left):0} с" : $"{left / 60:0} мин")}" : "Начинаю…";
    }
    void Stop_Click(object o, RoutedEventArgs e) { StopBtn.IsEnabled = false; Engine.EngineMontageCancel(); Progress(); }

    // ---- готовое видео
    Film? film;
    void Film_Up(object o, MouseButtonEventArgs e) => OpenFilm((Film)((FrameworkElement)o).DataContext, true);
    void OpenFilm(Film f, bool run)
    {
        Shut(); film = f; FilmFail.Visibility = Visibility.Collapsed; again = false; FilmName.Text = f.Name; FilmInfo.Text = $"{f.Time}  ·  {Library.Bytes(f.Size)}  ·  {f.Date:d MMMM, HH:mm}" + (f.Size > Montage.TelegramLimit ? "\nБольше 2 ГБ: Telegram примет только с Premium" : ""); setting = true; FilmSeek.Value = 0; FilmSeek.Maximum = Math.Max(1, f.Length); setting = false; AskFill(); Show(); if (Visibility == Visibility.Visible) Start(FilmVideo, f.Path, 0, run);
    }
    void FilmBack_Click(object o, RoutedEventArgs e) { FilmName_Save(); Shut(); film = null; Show(); }
    void FilmSeek_Changed(object o, RoutedPropertyChangedEventArgs<double> e) { if (setting || film == null) return; FilmVideo.Position = e.NewValue; again = false; }
    void FilmName_Lost(object o, KeyboardFocusChangedEventArgs e) => FilmName_Save();
    void FilmName_Key(object o, KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; FilmName_Save(); } }
    async void FilmName_Save()
    {
        if (film is not { } f || FilmName.Text.Trim().Length == 0 || Montage.Clean(FilmName.Text) == f.Name) return; double at = FilmVideo.Position; bool open = loaded != null, run = playing; Shut(); await FilmVideo.Free();
        if (Montage.Rename(f, FilmName.Text) is { } why) Toast.Show(new(false, "Имя не изменено", why, null)); if (film != f) return; FilmName.Text = f.Name; if (open && IsVisible) Start(FilmVideo, f.Path, at, run);
    }
    void FilmCopy_Click(object o, RoutedEventArgs e) { if (film == null) return; try { Clipboard.SetFileDropList(new StringCollection { film.Path }); Toast.Show(new(true, "Видео скопировано", "Вставь его в Telegram через Ctrl+V", null)); } catch (Exception x) { Log.Write("Не скопировано: " + x.Message); } }
    void FilmPath_Click(object o, RoutedEventArgs e) { if (film == null) return; try { Clipboard.SetText(film.Path); Toast.Show(new(true, "Путь скопирован", film.Path, null)); } catch (Exception x) { Log.Write("Не скопировано: " + x.Message); } }
    void FilmReveal_Click(object o, RoutedEventArgs e) { if (film != null) Process.Start("explorer.exe", $"/select,\"{film.Path}\""); }
    void FilmDelete_Click(object o, RoutedEventArgs e)
    {
        if (film is not { } f) return; if (playing) Toggle(); Ask?.Invoke($"Удалить видео «{f.Name}»?", "Лента с кусками останется, можно поправить и собрать заново. Из корзины Windows видео можно вернуть.", "Удалить", async () =>
        { Shut(); await FilmVideo.Free(); try { FileSystem.DeleteFile(f.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); Montage.Drop(f); } catch (Exception x) { Log.Write("Видео не удалено: " + x.Message); } film = null; if (P.Count > 0) TabEdit.IsChecked = true; else Show(); });
    }
    // Для проверки без мыши: весь путь от пустой ленты до удаления вошедших клипов
    public async Task Test(string files, Func<string, Task> snap, Action answer)
    {
        async Task Wait(Func<bool> ok, double max = 15) { var t = Stopwatch.StartNew(); while (!ok() && t.Elapsed.TotalSeconds < max) await Task.Delay(30); }
        string Lane() => string.Join(" | ", P.Select(p => $"{p.N}{(p.Chosen ? "*" : "")} {p.Name} {p.From:0.0}-{p.To:0.0}{(p.Volume != 1 ? $" громк {p.Volume}" : "")}")) + $"; {TotalText.Text}; {SizeText.Text}"; void L(string s) => Log.Write("тест: " + s);
        L($"пусто: {HintTitle.Text}, собрать {BuildBtn.IsEnabled}, клипов справа {ClipList.Items.Count}"); await snap("0"); var cs = found.ToList(); foreach (var c in cs.Take(4)) { Insert([FromClip(c)]); await Task.Delay(700); } L("добавил 4: " + Lane());
        await Import(files.Split('|')); L($"материалы: {string.Join(", ", assets!.Select(a => $"{a.Name} {a.Time}"))}"); await snap("1"); Select(0, false); await Task.Delay(300); Insert([FromAsset(assets!.First(a => !a.Image))]); L("переход после первого: " + Lane());
        Undo_Click(this, new()); L("отменил: " + Lane()); AssetAll_Click(new FrameworkElement { DataContext = assets!.First(a => !a.Image) }, new(ButtonBase.ClickEvent)); L("переход между всеми: " + Lane()); Select(P.Count - 1, false); Insert([FromAsset(assets!.First(a => a.Image))]); L("картинка в конце: " + Lane());
        Select(0, false); await Task.Delay(800); Bar.Drag(1, 3); Bar.Drag(2, 9); L($"обрезал первый: {CutText.Text}, видео {At:0.00}"); Jump(6); await Task.Delay(200); Split_Click(this, new()); L("разрезал на 6 с: " + Lane()); Remove(0); L("убрал первую часть: " + Lane()); Move(0, 2); L("перенёс на третье: " + Lane()); Move(2, 0); Vol.Value = 0.5; L("громкость: " + Lane());
        for (int i = 0; i < P.Count; i++) if (!P[i].Asset && P[i].Span > 5) { Select(i, false); Cut(false, P[i].From + 4); } Strip_(); L("укоротил: " + Lane()); Select(0, false); await Task.Delay(1200); await snap("2"); Toggle(); var way = new List<int> { sel }; var sw = Stopwatch.StartNew(); await Wait(() => { if (way[^1] != sel) way.Add(sel); return !playing && sw.Elapsed.TotalSeconds > 1; }, 60); L($"посмотрел подряд за {sw.Elapsed.TotalSeconds:0.0} с, ждал {P.Sum(p => p.Span):0.0}, куски {string.Join(",", way)}");
        var b = Build(); await Task.Delay(600); await snap("3"); L("сборка: " + BusyText.Text); await b; L($"готово: {film?.Path}, {film?.Time}, {Library.Bytes(film?.Size ?? 0)}, клипы {film?.Clips.Count}, страница {ResultPage.Visibility}, вопрос {AskBox.Visibility}"); if (film == null) { L("готово"); return; } await Task.Delay(1500); L($"просмотр {FilmTime.Text}, играет {playing}, ошибка {FilmFail.Visibility}"); await snap("4");
        FilmName.Text = "Моя нарезка: декабрь"; FilmName_Save(); await Task.Delay(1500); L($"имя {film.File}, файл {File.Exists(film.Path)}, играет {playing}, {FilmTime.Text}"); FilmCopyTest(); AskAll_Click(this, new()); await snap("5"); L(AskDelete.Content + ""); marks[0].Box.IsChecked = false; AskCount(); var stay = marks[0].Clip.Path; var go = marks.Skip(1).Select(m => m.Clip.Path).ToList(); AskDelete_Click(this, new()); answer(); await Task.Delay(1500);
        L($"удалил {go.Count}: осталось на диске {go.Count(File.Exists)}, неотмеченный цел {File.Exists(stay)}, видео цело {File.Exists(film.Path)}, вопрос {AskBox.Visibility}, лента: {Lane()}"); FilmBack_Click(this, new()); await Task.Delay(300); await snap("6"); L($"готовых {FilmList.Items.Count}"); TabEdit.IsChecked = true; await Task.Delay(500); var c2 = Build(); await Task.Delay(250); Stop_Click(this, new()); await c2; L($"отменил сборку: страница {EditPage.Visibility}, готовых {Montage.Films.Count}, в папке {string.Join(", ", Directory.GetFiles(Montage.FilmDir).Select(Path.GetFileName))}"); L("готово");
    }
    void FilmCopyTest() => Log.Write($"тест: до 2 ГБ {film!.Size < Montage.TelegramLimit}");
    // ---- вопрос про клипы, которые вошли в видео
    List<(CheckBox Box, MediaItem Clip)> marks = [];
    void AskFill()
    {
        AskList.Children.Clear(); marks = []; if (film is not { } f) return; var l = f.Clips.Select(ClipOf).OfType<MediaItem>().ToList(); AskBox.Visibility = l.Count > 0 && !f.Asked ? Visibility.Visible : Visibility.Collapsed;
        foreach (var i in l)
        {
            var row = new DockPanel { Margin = new(0, 0, 0, 8), Background = Brushes.Transparent, Cursor = Cursors.Hand }; var c = new CheckBox { VerticalAlignment = VerticalAlignment.Center }; System.Windows.Automation.AutomationProperties.SetName(c, i.Heading); c.Click += (_, _) => AskCount(); DockPanel.SetDock(c, Dock.Right); row.Children.Add(c);
            row.Children.Add(new Border { Width = 64, Height = 36, CornerRadius = new(6), Margin = new(0, 0, 10, 0), Background = new ImageBrush(Library.Thumb(Library.ThumbPath(i.Path), 130)) { Stretch = Stretch.UniformToFill } }); var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) }; t.Children.Add(new TextBlock { Text = i.Heading, FontSize = 12.5, Foreground = B("Ink"), TextTrimming = TextTrimming.CharacterEllipsis }); t.Children.Add(new TextBlock { Text = (i.Fav ? "★  " : "") + $"{i.Date:dd.MM}  ·  {i.Length}  ·  {i.SizeText}", FontSize = 11.5, Foreground = B(i.Fav ? "Ink" : "Faint"), TextTrimming = TextTrimming.CharacterEllipsis }); row.Children.Add(t);
            row.MouseLeftButtonUp += (_, e) => { if (OnButton(e.OriginalSource)) return; c.IsChecked = c.IsChecked != true; AskCount(); }; AskList.Children.Add(row); marks.Add((c, i));
        }
        AskCount();
    }
    void AskCount() { var on = marks.Where(m => m.Box.IsChecked == true).ToList(); AllBtn.Content = on.Count == marks.Count && on.Count > 0 ? "Снять отметки" : "Отметить все"; AskDelete.IsEnabled = on.Count > 0; AskDelete.Content = on.Count == 0 ? "Удалить отмеченные" : $"Удалить {Stats.Plural(on.Count, "клип", "клипа", "клипов")}, {Library.Bytes(on.Sum(m => m.Clip.Size))}"; }
    void AskAll_Click(object o, RoutedEventArgs e) { bool v = marks.Any(m => m.Box.IsChecked != true); foreach (var m in marks) m.Box.IsChecked = v; AskCount(); }
    void AskKeep_Click(object o, RoutedEventArgs e) { if (film == null) return; film.Asked = true; Montage.Save(); AskBox.Visibility = Visibility.Collapsed; }
    void AskDelete_Click(object o, RoutedEventArgs e)
    {
        if (film is not { } f) return; var l = marks.Where(m => m.Box.IsChecked == true).Select(m => m.Clip).ToList(); if (l.Count == 0) return; if (!File.Exists(f.Path)) { Toast.Show(new(false, "Клипы не тронуты", "Готового видео нет на месте", null)); return; }
        int fav = l.Count(i => i.Fav); Ask?.Invoke($"Удалить {Stats.Plural(l.Count, "клип", "клипа", "клипов")}?", (fav > 0 ? $"Среди них {Stats.Plural(fav, "избранный", "избранных", "избранных")}. " : "") + "Готовое видео останется. Клипы можно будет вернуть из корзины Windows.", "Удалить", () =>
        {
            DeleteClips?.Invoke(l); var gone = l.Where(i => !File.Exists(i.Path)).Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase); P.RemoveAll(p => gone.Contains(p.Path)); past.Clear(); sel = P.Count > 0 ? 0 : -1; if (P.All(p => p.Asset)) { P.Clear(); sel = -1; } else for (int k = P.Count - 1; k > 0; k--) if (P[k].Asset && P[k].Path == P[k - 1].Path) P.RemoveAt(k);   // одни переходы без клипов не нужны
            f.Clips.RemoveAll(gone.Contains); f.Asked = true; all.RemoveAll(i => gone.Contains(i.Path)); Montage.Save(); Changed?.Invoke(); AskBox.Visibility = Visibility.Collapsed; Toast.Show(new(gone.Count == l.Count, gone.Count == l.Count ? "Клипы удалены" : "Удалились не все клипы", $"{Stats.Plural(gone.Count, "файл", "файла", "файлов")} в корзине Windows", null));
        });
    }
}
