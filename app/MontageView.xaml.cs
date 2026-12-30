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
using System.Windows.Media.Animation;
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
        busy.Tick += (_, _) => Progress(); creep.Tick += (_, _) => Creep(); bool ran = false; Lane.Grabbed += () => { ran = playing; Stop(); }; Lane.Seeked += SeekAll; Lane.Dropped += () => { ToSel(); if (ran) Toggle(); };
        SizeBox.ItemsSource = new Choice[] { new(720, "720p", "720p", "Лёгкий файл. Для просмотра с телефона хватит"), new(1080, "1080p", "1080p", "Как у большинства экранов. Подходит почти всегда"), new(1440, "1440p", "1440p", "Только если клипы записаны в 1440p или выше") };
        RateBox.ItemsSource = new Choice[] { new(8, "Экономное", "Экономное качество", "Файл почти вдвое легче. В быстрых сценах картинка немного мылится"), new(14, "Обычное", "Обычное качество", "Хорошо выглядит в играх. Подходит почти всегда"), new(24, "Высокое", "Высокое качество", "Чётче трава, дым и резкие повороты, но файл почти вдвое тяжелее") };
    }
    // Узкое окно: список клипов открывается кнопкой поверх, панель готового видео уходит вниз
    public void Fit(double w)
    {
        narrow = w < 820; PickCol.Width = new(narrow ? 0 : Side(w)); Split.Visibility = narrow || !Editing ? Visibility.Collapsed : Visibility.Visible; Split.Margin = new(0, 0, 18 + PickCol.Width.Value - 14, 70); Grid.SetColumn(Picker, narrow ? 0 : 1); Picker.Width = narrow ? 300 : double.NaN; Picker.HorizontalAlignment = narrow ? HorizontalAlignment.Right : HorizontalAlignment.Stretch; Picker.Background = B(narrow ? "Solid" : "Card"); Panel.SetZIndex(Picker, 3);
        PickBtn.Visibility = narrow && Editing ? Visibility.Visible : Visibility.Collapsed; Picker.Visibility = !narrow || pickOpen ? Visibility.Visible : Visibility.Collapsed; PageTitle.Visibility = w < (Editing ? 760 : 460) ? Visibility.Collapsed : Visibility.Visible; ClearBtn.Visibility = Editing && w >= 540 ? Visibility.Visible : Visibility.Collapsed; UndoBtn.Visibility = Editing ? Visibility.Visible : Visibility.Collapsed;
        SideWide.Width = new(narrow ? 0 : 330); Grid.SetColumn(FilmSide, narrow ? 0 : 1); Grid.SetRow(FilmSide, narrow ? 2 : 0); Grid.SetRowSpan(FilmSide, narrow ? 1 : 2); FilmSide.Margin = narrow ? new(0, 12, 0, 0) : new(14, 0, 0, 0); FilmSide.MaxHeight = narrow ? 230 : double.PositiveInfinity; RateBox.Width = w < 640 ? 158 : 190; width = w;
    }
    // Ширина списка справа: тянется мышью и запоминается
    static double Side(double w) => Math.Clamp(Montage.PickWidth, 200, Math.Max(200, w - 480));
    void Split_Delta(object o, DragDeltaEventArgs e) { Montage.PickWidth = Math.Clamp(PickCol.Width.Value - e.HorizontalChange, 200, Math.Max(200, width - 480)); Fit(width); }
    void Split_Done(object o, DragCompletedEventArgs e) => Montage.Save();
    void Split_Reset(object o, MouseButtonEventArgs e) { Montage.PickWidth = 314; Fit(width); Montage.Save(); }
    double width = 1000; bool Editing => EditPage.Visibility == Visibility.Visible;

    // ---- страница
    public void Enter(List<MediaItem> items)
    {
        Refresh(items); if (!ready) { ready = true; setting = true; SizeBox.SelectedItem = SizeBox.Items.Cast<Choice>().FirstOrDefault(i => i.Value == Montage.Height) ?? SizeBox.Items[1]; RateBox.SelectedItem = RateBox.Items.Cast<Choice>().FirstOrDefault(i => i.Value == Montage.Mbit) ?? RateBox.Items[1]; setting = false; }
        if (sel < 0 && P.Count > 0) sel = 0; Show(); if (film == null && !Montage.Busy) Load(false);
    }
    public void Refresh(List<MediaItem> items)
    {
        all = items; foreach (var p in P) { p.Missing = !File.Exists(p.Path); if (ClipOf(p.Path) is { Ms: > 0 } c && Math.Abs(c.Ms / 1000.0 - p.Length) > 0.05) { p.Length = c.Ms / 1000.0; p.From = Math.Min(p.From, Math.Max(0, p.Length - 0.2)); p.To = Math.Clamp(p.To, p.From + 0.2, p.Length); } p.Thumb ??= ThumbOf(p); }   // клип могли обрезать или удалить
        Find(); Strip_(); Learn();
    }
    // Высота картинки в файлах: чтобы подсказать, когда большой размер ничего не даст
    bool learning;
    async void Learn() { if (learning) return; learning = true; try { while (P.FirstOrDefault(p => p.Lines == 0 && !p.Missing) is { } p) { int h = await Task.Run(() => { try { return Montage.Lines(p.Path); } catch { return 0; } }); foreach (var x in P.Where(x => x.Path == p.Path)) x.Lines = h > 0 ? h : -1; p.Lines = h > 0 ? h : -1; } } finally { learning = false; } Total(); }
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
    // Файлы из проводника: в материалы, а если их бросили на ленту, то сразу и на неё
    void Files_Over(object o, DragEventArgs e) { bool ok = e.Data.GetDataPresent(DataFormats.FileDrop) && Editing; e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; if (ok) Gap(OverStrip(e.GetPosition(StripBox)) ? Slot(e.GetPosition(Strip).X) : -1); }
    void Files_Leave(object o, DragEventArgs e) => Gap(-1);
    async void Files_Drop(object o, DragEventArgs e)
    {
        e.Handled = true; int at = Editing && OverStrip(e.GetPosition(StripBox)) ? Slot(e.GetPosition(Strip).X) : -1; if (e.Data.GetData(DataFormats.FileDrop) is not string[] f || !Editing) { Gap(-1); return; }
        var put = await Import(f); Gap(-1); var l = put.Select(x => assets?.FirstOrDefault(a => a.Path.Equals(x, StringComparison.OrdinalIgnoreCase))).OfType<Asset>().Select(FromAsset).ToList(); if (at >= 0 && l.Count > 0) Insert(l, Math.Min(at, P.Count));
    }
    internal async Task<List<string>> Import(string[] files)
    {
        SrcAssets.IsChecked = true; LoadBtn.IsEnabled = false; var bad = new List<string>(); var put = new List<string>(); int k = 0; foreach (var f in files) { LoadBtn.Content = files.Length > 1 ? $"Загружаю {++k} из {files.Length}…" : "Загружаю…"; var (why, to) = await Task.Run(() => { try { return (Montage.Import(f, out var x), x); } catch (Exception e) { Log.Write("Материал: " + e.Message); return (Path.GetFileName(f) + ": " + e.Message, null); } }); if (why != null) bad.Add(why); if (to != null) put.Add(to); }
        LoadBtn.Content = "Загрузить видео или картинки"; LoadBtn.IsEnabled = true; await LoadAssets(); if (bad.Count > 0) Toast.Show(new(false, bad.Count == files.Length ? "Не загрузилось" : "Загрузилось не всё", string.Join("; ", bad.Take(3)), null)); return put;
    }
    // Клипы из библиотеки, по кнопке под карточкой: в конец ленты
    public int AddClips(IEnumerable<MediaItem> items) { var l = items.Where(i => i.IsClip && i.Ms > 0).OrderBy(i => i.Date).Select(FromClip).ToList(); if (l.Count == 0) return 0; Remember(); P.AddRange(l); Montage.Save(); Changed?.Invoke(); return l.Count; }

    // ---- лента
    readonly Stack<(List<Piece>, int)> past = new(); bool cutting;
    void Remember() { past.Push((P.Select(p => p.Copy()).ToList(), sel)); }
    void Undo_Click(object o, RoutedEventArgs e) { if (past.Count == 0) return; Stop(); (var l, sel) = past.Pop(); Montage.Pieces = l; Touch(); }
    // Без места: после выбранного куска. room: место уже раздвинуто перетаскиванием
    void Insert(List<Piece> l, int place = -1, bool room = false) { if (l.Any(p => !p.Image && p.Length <= 0)) return; Remember(); int at = place >= 0 ? Math.Min(place, P.Count) : Cur != null ? sel + 1 : P.Count; P.InsertRange(at, l); sel = at + l.Count - 1; Touch(); Learn(); Dispatcher.BeginInvoke(() => { ToSel(); Arrive(at, l.Count, room); }, DispatcherPriority.Loaded); }
    void ToSel() { if (sel >= 0) StripScroll.ScrollToHorizontalOffset(Math.Max(0, sel * Step - StripScroll.ViewportWidth / 2 + Step / 2)); }
    const double Step = 134;   // ширина карточки на ленте вместе с отступом
    void Touch(bool load = true) { Strip_(); Montage.Save(); Changed?.Invoke(); if (load) Load(false); else Labels(); }
    void Strip_()
    {
        for (int i = 0; i < P.Count; i++) { P[i].N = i + 1; P[i].Chosen = i == sel; P[i].Raise(); }
        if (Strip.ItemsSource is not List<Piece> l || !l.SequenceEqual(P)) { Strip.ItemsSource = P.ToList(); shifts.Clear(); } StripHint.Visibility = P.Count == 0 ? Visibility.Visible : Visibility.Collapsed; Lane.Set(P); Total();
    }
    void Total()
    {
        double t = P.Sum(p => p.Span); TotalText.Text = P.Count == 0 ? "Лента пуста" : $"{Montage.T(t)}  ·  {Stats.Plural(P.Count, "кусок", "куска", "кусков")}"; long size = Montage.Estimate; bool big = size > Montage.ChatLimit * 0.95;
        int most = P.Where(p => !p.Image && p.Lines > 0).Select(p => p.Lines).DefaultIfEmpty(0).Max(); bool vain = most > 0 && Montage.Height > most * 1.1 && P.Any(p => !p.Asset);
        SizeText.Text = P.Count == 0 ? "" : $"Файл примерно {Library.Bytes(size)}" + (big ? ". Больше 2 ГБ принимают не все мессенджеры" : vain ? $". Клипы записаны в {most}p: {Montage.Height}p сделает файл тяжелее, но не чётче" : ""); SizeText.Foreground = big || vain ? new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)) : B("Muted"); if (SizeText.Foreground.CanFreeze) SizeText.Foreground.Freeze();
        BuildBtn.IsEnabled = P.Count > 0 && !P.Any(p => p.Missing); ClearBtn.IsEnabled = P.Count > 0; UndoBtn.IsEnabled = past.Count > 0; WholeBox.Visibility = P.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    void PieceX_Click(object o, RoutedEventArgs e) { e.Handled = true; Remove(P.IndexOf((Piece)((FrameworkElement)o).DataContext)); }
    void Remove(int i) { if (i < 0 || i >= P.Count) return; Remember(); Stop(); P.RemoveAt(i); if (i < sel || sel >= P.Count) sel--; if (sel < 0 && P.Count > 0) sel = 0; Touch(); Dispatcher.BeginInvoke(() => { for (int k = i; k < P.Count; k++) Shift(k, 0, Step); }, DispatcherPriority.Loaded); }
    void Clear_Click(object o, RoutedEventArgs e) => Ask?.Invoke("Начать монтаж заново?", "Лента очистится. Сами клипы и материалы останутся на месте.", "Очистить", () => { Remember(); Shut(); P.Clear(); sel = -1; Touch(); });
    void Move(int from, int to) { if (from < 0 || to < 0 || from >= P.Count || to >= P.Count || from == to) return; var p = P[from]; var c = Cur; P.RemoveAt(from); P.Insert(to, p); sel = c != null ? P.IndexOf(c) : to; Strip_(); }
    // Кусок и его сосед плавно меняются местами
    void Swap(int d) { int to = sel + d; if (sel < 0 || to < 0 || to >= P.Count) return; Remember(); Move(sel, to); Touch(false); ToSel(); Dispatcher.BeginInvoke(() => { Shift(to, 0, -d * Step); Shift(to - d, 0, d * Step); }, DispatcherPriority.Loaded); }
    void Left_Click(object o, RoutedEventArgs e) => Swap(-1);
    void Right_Click(object o, RoutedEventArgs e) => Swap(1);
    void Strip_Wheel(object o, MouseWheelEventArgs e) { StripScroll.ScrollToHorizontalOffset(StripScroll.HorizontalOffset - e.Delta); e.Handled = true; }
    static bool OnButton(object? o) { for (var d = o as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d)) if (d is ButtonBase) return true; return false; }
    // ---- перетаскивание. Карточка едет за курсором, остальные расступаются
    readonly Dictionary<UIElement, double> shifts = []; readonly DispatcherTimer creep = new() { Interval = TimeSpan.FromMilliseconds(16) }; const double Card = 126;
    static bool Lively => SystemParameters.ClientAreaAnimation;
    FrameworkElement? CardAt(int i) => i >= 0 && i < P.Count ? Strip.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement : null;
    static TranslateTransform Slider(UIElement e) { if (e.RenderTransform is TranslateTransform { IsFrozen: false } t) return t; t = new(); e.RenderTransform = t; return t; }
    void Shift(int i, double to, double? from = null, Action? done = null)
    {
        if (CardAt(i) is not { } e) { done?.Invoke(); return; } if (from == null && done == null && shifts.GetValueOrDefault(e) == to) return; shifts[e] = to; var t = Slider(e);
        if (!Lively) { t.BeginAnimation(TranslateTransform.XProperty, null); t.X = to; done?.Invoke(); return; }
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(190)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }; if (from is { } f) a.From = f; if (done != null) a.Completed += (_, _) => done(); t.BeginAnimation(TranslateTransform.XProperty, a);
    }
    // Щель, куда встанет новый кусок
    int gap = -1;
    void Gap(int at) { if (at == gap) return; gap = at; for (int i = 0; i < P.Count; i++) Shift(i, at >= 0 && i >= at ? Step : 0); StripBox.BorderBrush = B(at >= 0 ? "Accent" : "Line"); }
    int Slot(double x) => Math.Clamp((int)Math.Round(x / Step), 0, P.Count);
    bool OverStrip(Point p) => p.X >= -10 && p.X <= StripBox.ActualWidth + 10 && p.Y >= -40 && p.Y <= StripBox.ActualHeight + 30;
    // Новые карточки появляются, соседи отъезжают
    void Arrive(int at, int n, bool room)
    {
        if (!Lively) return; if (!room) for (int i = at + n; i < P.Count; i++) Shift(i, 0, -Step * Math.Min(n, 6));
        for (int i = at; i < Math.Min(at + n, P.Count); i++) if (CardAt(i) is { } e) { var s = new ScaleTransform(1, 1, Card / 2, 49); e.RenderTransform = s; var ease = new CubicEase { EasingMode = EasingMode.EaseOut }; foreach (var q in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty }) s.BeginAnimation(q, new DoubleAnimation(room ? 1.05 : 0.8, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease }); if (!room) e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))); }
    }
    static void Lift(UIElement e, bool up) { Panel.SetZIndex(e, up ? 5 : 0); e.Effect = up ? new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 22, ShadowDepth = 5, Opacity = 0.7, Color = Colors.Black } : null; }
    // Кусок на ленте: щелчок выбирает, а если повести, кусок едет на новое место
    int grab = -1, target; double grabX; bool moving, settling;
    void Strip_Down(object o, MouseButtonEventArgs e) { if (settling || OnButton(e.OriginalSource)) return; double x = e.GetPosition(Strip).X; int i = (int)(x / Step); if (x < 0 || i >= P.Count || !Strip.CaptureMouse()) return; e.Handled = true; Hold(i, x); }
    internal void Hold(int i, double x) { grab = target = i; grabX = x; moving = false; }
    void Strip_Move(object o, MouseEventArgs e) { if (grab >= 0) Carry(e.GetPosition(Strip).X); }
    internal void Carry(double x)
    {
        if (grab < 0 || settling || CardAt(grab) is not { } card) return; if (!moving) { if (Math.Abs(x - grabX) < 6) return; moving = true; Stop(); Lift(card, true); creep.Start(); }
        var t = Slider(card); t.BeginAnimation(TranslateTransform.XProperty, null); double dx = Math.Clamp(x - grabX, -grab * Step - 40, (P.Count - 1 - grab) * Step + 40); t.X = dx; shifts[card] = dx; target = Math.Clamp((int)Math.Round((grab * Step + dx) / Step), 0, P.Count - 1);
        for (int i = 0; i < P.Count; i++) if (i != grab) Shift(i, i > grab && i <= target ? -Step : i < grab && i >= target ? Step : 0);
    }
    void Strip_Up(object o, MouseButtonEventArgs e) { if (grab < 0) return; e.Handled = true; int i = grab; if (moving) Put(); else { grab = -1; Strip.ReleaseMouseCapture(); Select(i, false); } }
    // Отпустили: карточка доезжает до места, и только потом меняется порядок
    internal void Put() { int from = grab, to = target; settling = true; creep.Stop(); grab = -1; Strip.ReleaseMouseCapture(); Shift(from, (to - from) * Step, null, () => { settling = false; moving = false; if (CardAt(from) is { } c) { Lift(c, false); Slider(c).BeginAnimation(TranslateTransform.XProperty, null); } if (from == to) { Calm(); return; } Remember(); Move(from, to); Touch(false); }); }
    void Calm() { for (int i = 0; i < P.Count; i++) if (CardAt(i) is { } c) { var t = Slider(c); t.BeginAnimation(TranslateTransform.XProperty, null); t.X = 0; shifts[c] = 0; } }
    void Strip_Lost(object o, MouseEventArgs e) { if (grab < 0) return; if (moving) { target = grab; Put(); } else grab = -1; }
    // У края лента сама едет дальше
    void Creep()
    {
        double x = Mouse.GetPosition(StripScroll).X, v = x < 40 ? -Math.Min(16, (40 - x) / 2) : x > StripScroll.ViewportWidth - 40 ? Math.Min(16, (x - StripScroll.ViewportWidth + 40) / 2) : 0; if (v == 0 || StripScroll.ScrollableWidth <= 0 || tile != null && gap < 0) return; StripScroll.ScrollToHorizontalOffset(StripScroll.HorizontalOffset + v);
        if (grab >= 0) Carry(Mouse.GetPosition(Strip).X); else if (tile != null) Gap(Slot(Mouse.GetPosition(Strip).X));
    }
    // Клип или материал справа: щелчок добавляет, а можно перетащить в нужное место ленты
    object? tile; Point tileAt; ContentPresenter? ghost;
    void Tile_Down(object o, MouseButtonEventArgs e) { if (OnButton(e.OriginalSource) || settling) return; e.Handled = true; Pick(((FrameworkElement)o).DataContext, e.GetPosition(DragLayer)); if (!CaptureMouse()) tile = null; }
    internal void Pick(object item, Point p) { tile = item; tileAt = p; }
    Piece Fresh() => tile is Asset a ? FromAsset(a) : FromClip((MediaItem)tile!);
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (tile != null) Pull(e.GetPosition(DragLayer), e.GetPosition(StripBox), e.GetPosition(Strip).X); }
    internal void Pull(Point p, Point box, double x)
    {
        if (tile == null) return; if (ghost == null)
        {
            if ((p - tileAt).Length < 6) return; var g = Fresh(); g.N = P.Count + 1; ghost = new ContentPresenter { Content = g, ContentTemplate = (DataTemplate)FindResource("PieceCard"), RenderTransform = new ScaleTransform(1, 1, Card / 2, 49) }; Lift(ghost, true); DragLayer.Children.Add(ghost); creep.Start(); if (narrow && pickOpen) { pickOpen = false; Fit(width); }
            if (Lively) foreach (var q in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty }) ghost.RenderTransform.BeginAnimation(q, new DoubleAnimation(0.8, 1.04, TimeSpan.FromMilliseconds(140)));
        }
        Canvas.SetLeft(ghost, p.X - Card / 2); Canvas.SetTop(ghost, p.Y - 40); Gap(OverStrip(box) ? Slot(x) : -1);
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { base.OnMouseLeftButtonUp(e); if (tile == null) return; e.Handled = true; Let(false); }
    protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); if (tile != null && !IsMouseCaptured) Let(true); }
    internal void Let(bool cancel)
    {
        if (tile == null) return; var fresh = Fresh(); var g = ghost; int at = gap; ghost = null; tile = null; creep.Stop(); if (IsMouseCaptured) ReleaseMouseCapture(); if (g == null) { if (!cancel) Insert([fresh]); return; }
        void Bye() { DragLayer.Children.Remove(g); }
        if (cancel || at < 0) { Gap(-1); if (!Lively) { Bye(); return; } var f = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)); f.Completed += (_, _) => Bye(); g.BeginAnimation(OpacityProperty, f); return; }
        // карточка влетает в щель
        var to = Strip.TranslatePoint(new(at * Step, 0), DragLayer); void Land() { Bye(); StripBox.BorderBrush = B("Line"); gap = -1; settling = false; Insert([fresh], at, true); if (Strip.ItemsSource is not null) Calm(); } settling = true;
        if (!Lively) { Land(); return; } var ease = new CubicEase { EasingMode = EasingMode.EaseOut }; var ax = new DoubleAnimation(to.X, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease }; ax.Completed += (_, _) => Land(); g.BeginAnimation(Canvas.LeftProperty, ax); g.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(to.Y, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
    }
    void Select(int i, bool run) { if (i < 0 || i >= P.Count) return; sel = i; Strip_(); Load(run); ToSel(); }

    // ---- просмотр куска
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(60) }; readonly Stopwatch still = new(); bool playing, again; double photoAt; int gen; string? loaded;
    ClipView Screen => film != null ? FilmVideo : Video;
    void Playing(bool on) { playing = on; PlayIcon.Data = FilmPlay.Data = (Geometry)FindResource(on ? "IPause" : "IPlay"); }
    void Shut() { gen++; clock.Stop(); still.Reset(); if (loaded != null) { Video.Shut(); FilmVideo.Shut(); Engine.EnginePlayerClose(); } loaded = null; Photo.Source = null; Playing(false); }
    void Fail(string m) { Log.Write("Кусок не открылся: " + m); Video.Shut(); clock.Stop(); Playing(false); Hint.Visibility = Visibility.Visible; HintTitle.Text = "Этот файл не открывается"; HintText.Text = "Убери его из ленты или замени другим."; }
    // Показать выбранный кусок с начала или с заданного места
    void Load(bool run, double? at = null)
    {
        if (!Editing) return; var p = Cur; bool can = p is { Missing: false }; Tools.Visibility = can ? Visibility.Visible : Visibility.Collapsed; Hint.Visibility = can ? Visibility.Collapsed : Visibility.Visible;
        HintTitle.Text = p == null ? "Собери видео из клипов" : "Файл не найден"; HintText.Text = p == null ? $"Щёлкай по клипам {(narrow ? "в списке «Добавить»" : "справа")}, и они встанут на ленту. Потом обрежь каждый, вставь переходы из материалов и собери всё в одно видео." : $"«{p.Name}» удалён или переименован. Убери этот кусок с ленты.";
        if (!can) { Shut(); return; }
        setting = true; Bar.Maximum = Math.Max(0.2, p!.Length); Bar.Start = p.From; Bar.End = p.To; Bar.Position = at ?? p.From; Vol.Value = p.Volume; PhotoLen.Value = p.To; setting = false; CutBox.Visibility = FromBtn.Visibility = ToBtn.Visibility = SplitBtn.Visibility = VolBox.Visibility = p.Image ? Visibility.Collapsed : Visibility.Visible; PhotoBox.Visibility = p.Image ? Visibility.Visible : Visibility.Collapsed; Marks.Set(ClipOf(p.Path)?.Marks ?? [], p.Length); Labels();
        double from = at ?? p.From; if (p.Image) { Shut(); photoAt = from; Photo.Source = picture.Path == p.Path ? picture.Image : (picture = (p.Path, Library.Thumb(p.Path, 1600))).Image; loaded = p.Path; if (run) still.Restart(); Playing(run); clock.Start(); return; }
        if (loaded == p.Path && film == null) { Photo.Source = null; still.Reset(); Video.Position = from; Sound(); if (run) Video.Play(); else Video.Pause(); Playing(run); clock.Start(); return; }   // тот же файл: просто перейти
        gen++; still.Reset(); Photo.Source = null; Engine.EnginePlayerClose(); Start(Video, p.Path, from, run, true); Sound(p);   // прошлый кадр остаётся, пока открывается новый файл
    }
    async void Start(ClipView v, string path, double from, bool run, bool keep = false)
    {
        int me = gen; loaded = path; v.Open(path, run, keep); if (from > 0) v.Position = from; Playing(run); clock.Start();
        await MainWindow.Opening.WaitAsync(); int hr = -1; try { if (me == gen) hr = await Task.Run(() => Engine.EnginePlayerOpen(path)); if (me != gen && hr >= 0) Engine.EnginePlayerClose(); } finally { MainWindow.Opening.Release(); }
        if (me == gen) Sound();
    }
    void Sound(Piece? now = null) { if (film != null) { Engine.EnginePlayerSet([1, 0, 0, 0, 0, 0, 0, 0], 8, (float)Loud()); return; } if ((now ?? Cur) is { Image: false } p) Engine.EnginePlayerSet(Montage.Gains(p, ClipOf(p.Path)), 8, (float)Loud()); }
    (string Path, ImageSource? Image) picture = ("", null);
    double At => Cur is { Image: true } ? photoAt + still.Elapsed.TotalSeconds : Video.Position;
    void Jump(double t) { if (Cur is not { } p) return; if (p.Image) { photoAt = Math.Clamp(t, 0, p.To); if (still.IsRunning) still.Restart(); } else Video.Position = t; Bar.Position = t; Labels(); }
    void Stop() { if (!playing) return; if (Cur is { Image: true } && film == null) { photoAt = At; still.Reset(); } else Screen.Pause(); Playing(false); }
    void Toggle()
    {
        if (film != null) { if (playing) FilmVideo.Pause(); else { if (again) { FilmVideo.Position = 0; again = false; } FilmVideo.Play(); } Playing(!playing); return; }
        if (Cur is not { Missing: false } p) return; if (playing) { Stop(); return; } double t = At; if (t >= p.To - 0.05) { Select(sel < P.Count - 1 ? sel + 1 : 0, true); return; } if (t < p.From - 0.05) Jump(p.From); if (p.Image) still.Restart(); else Video.Play(); Playing(true);
    }
    // Общая дорожка: место во всём видео
    void SeekAll(double t) { var (i, inside) = Lane.Find(t); if (i < 0) return; double at = P[i].From + inside; if (i == sel && loaded == P[i].Path) Jump(at); else { sel = i; Strip_(); Load(false, at); } Whole(); }
    void Whole() { if (!Lane.Held && Cur is { } p) Lane.Position = Lane.Before(sel) + Math.Clamp(At - p.From, 0, p.Span); WholeTime.Text = $"{Montage.T(Lane.Position)} / {Montage.T(Lane.Total)}"; }
    // Кусок кончился: сразу следующий, чтобы посмотреть всё подряд
    void Onward() { int k = sel + 1; while (k < P.Count && P[k].Missing) k++; if (k < P.Count) Select(k, true); else { Stop(); if (Cur is { } p) Jump(p.To); } }
    void Tick()
    {
        if (film != null) { bool hand = SliderDrag.Held(FilmSeek); double t = hand ? FilmSeek.Value : FilmVideo.Position; if (!hand) { setting = true; FilmSeek.Value = t; setting = false; } FilmTime.Text = $"{Montage.T(t)} / {Montage.T(FilmSeek.Maximum)}"; return; }
        if (Cur is not { } p) return; double at = At; if (playing && at >= p.To - 0.01) { Onward(); return; } if (Bar.Position != at) { Bar.Position = at; Labels(); } Whole();
    }
    static string Tx(double s) { int t = (int)Math.Round(s * 10); return $"{t / 600}:{t / 10 % 60:00},{t % 10}"; }
    void Labels()
    {
        if (Cur is not { } p) return; CutText.Text = p.Image ? "" : p.Span >= p.Length - 0.05 ? $"Весь клип, {Tx(p.Length)}" : $"{Tx(p.Span)}, с {Tx(p.From)} по {Tx(p.To)}"; PhotoText.Text = $"Показывать {p.To:0.0} с"; VolText.Text = p.Volume < 0.005 ? "нет" : $"{Math.Round(p.Volume * 100)}%"; VolIcon.Data = (Geometry)FindResource(p.Volume < 0.005 ? "IMute" : "IVolume"); LeftBtn.IsEnabled = sel > 0; RightBtn.IsEnabled = sel < P.Count - 1; SplitBtn.IsEnabled = At > p.From + 0.2 && At < p.To - 0.2; PieceText.Text = $"Кусок\n{sel + 1} из {P.Count}"; Whole();
    }
    void Cut(bool start, double t)
    {
        if (Cur is not { } p) return; const double min = 0.2; if (start) p.From = t = Math.Clamp(t, 0, Math.Max(0, p.To - min)); else p.To = t = Math.Clamp(t, Math.Min(p.Length, p.From + min), p.Length); Bar.Start = p.From; Bar.End = p.To; p.Raise(); Lane.Set(P); Total(); Jump(t);
    }
    void From_Click(object o, RoutedEventArgs e) { double t = At; Stop(); Remember(); Cut(true, t); Montage.Save(); }
    void To_Click(object o, RoutedEventArgs e) { double t = At; Stop(); Remember(); Cut(false, t); Montage.Save(); }
    void Split_Click(object o, RoutedEventArgs e) { if (Cur is not { Image: false } p) return; double t = At; if (t <= p.From + 0.2 || t >= p.To - 0.2) return; Stop(); Remember(); var b = p.Copy(); b = new Piece { Path = p.Path, Name = p.Name, Asset = p.Asset, Length = p.Length, From = t, To = p.To, Volume = p.Volume, Thumb = p.Thumb }; p.To = t; P.Insert(sel + 1, b); sel++; Touch(); }
    void Vol_Changed(object o, RoutedPropertyChangedEventArgs<double> e) { if (setting || Cur is not { } p) return; p.Volume = Math.Abs(e.NewValue - 1) < 0.04 ? 1 : Math.Round(e.NewValue, 2); Sound(); Labels(); }
    void PhotoLen_Changed(object o, RoutedPropertyChangedEventArgs<double> e) { if (setting || Cur is not { Image: true } p) return; p.To = Math.Round(e.NewValue * 2) / 2; p.Raise(); Lane.Set(P); Total(); Labels(); }
    void Play_Click(object o, RoutedEventArgs e) => Toggle();
    void Screen_Up(object o, MouseButtonEventArgs e) => Toggle();
    void Quality_Changed(object o, SelectionChangedEventArgs e) { if (setting || !ready) return; if (SizeBox.SelectedItem is Choice a) Montage.Height = a.Value; if (RateBox.SelectedItem is Choice b) Montage.Mbit = b.Value; Montage.Save(); Total(); }
    // Рядом с каждым вариантом видно, сколько будет весить именно это видео
    void Quality_Open(object? o, EventArgs e) { double sec = P.Sum(p => p.Span); string S(long n) => "≈ " + Library.Bytes(n) + (sec > 0 ? "" : " за минуту"); double t = sec > 0 ? sec : 60; foreach (Choice c in SizeBox.Items) c.Size = S(Montage.Size(t, c.Value, Montage.Mbit)); foreach (Choice c in RateBox.Items) c.Size = S(Montage.Size(t, Montage.Height, c.Value)); }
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
        Shut(); film = f; FilmFail.Visibility = Visibility.Collapsed; again = false; FilmName.Text = f.Name; FilmInfo.Text = $"{f.Time}  ·  {Library.Bytes(f.Size)}  ·  {f.Date:d MMMM, HH:mm}" + (f.Size > Montage.ChatLimit ? "\nБольше 2 ГБ: такой файл принимают не все мессенджеры" : ""); setting = true; FilmSeek.Value = 0; FilmSeek.Maximum = Math.Max(1, f.Length); setting = false; AskFill(); Show(); if (Visibility == Visibility.Visible) Start(FilmVideo, f.Path, 0, run);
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
    void FilmCopy_Click(object o, RoutedEventArgs e) { if (film != null) CopyFilm(film); }
    static void CopyFilm(Film f) { try { Clipboard.SetFileDropList(new StringCollection { f.Path }); Toast.Show(new(true, "Видео скопировано", "Вставь его куда нужно через Ctrl+V", null)); } catch (Exception x) { Log.Write("Не скопировано: " + x.Message); } }
    static Film FilmOf(object o) => (Film)((FrameworkElement)o).DataContext;
    void TileCopy_Click(object o, RoutedEventArgs e) => CopyFilm(FilmOf(o));
    void TileReveal_Click(object o, RoutedEventArgs e) => Process.Start("explorer.exe", $"/select,\"{FilmOf(o).Path}\"");
    void TileDelete_Click(object o, RoutedEventArgs e) => AskFilm(FilmOf(o));
    void FilmPath_Click(object o, RoutedEventArgs e) { if (film == null) return; try { Clipboard.SetText(film.Path); Toast.Show(new(true, "Путь скопирован", film.Path, null)); } catch (Exception x) { Log.Write("Не скопировано: " + x.Message); } }
    void FilmReveal_Click(object o, RoutedEventArgs e) { if (film != null) Process.Start("explorer.exe", $"/select,\"{film.Path}\""); }
    void FilmDelete_Click(object o, RoutedEventArgs e) { if (film is not { } f) return; if (playing) Toggle(); AskFilm(f); }
    void AskFilm(Film f) => Ask?.Invoke($"Удалить видео «{f.Name}»?", $"{f.Time}, {Library.Bytes(f.Size)}. Клипы и лента монтажа останутся. Из корзины Windows видео можно вернуть.", "Удалить", async () =>
    { bool here = film == f; if (here) { Shut(); await FilmVideo.Free(); } try { FileSystem.DeleteFile(f.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); Montage.Drop(f); } catch (Exception x) { Log.Write("Видео не удалено: " + x.Message); } if (here) film = null; Show(); });
    // Перетаскивание, общая дорожка и списки качества: те же вызовы, что от мыши
    public async Task TestLane(string files, Func<string, Task> snap, Action<FrameworkElement, string> png, Action answer)
    {
        string Lane_() => string.Join(" | ", P.Select(p => $"{p.N}{(p.Chosen ? "*" : "")} {p.Name}")); void L(string s) => Log.Write("тест: " + s); string X() => string.Join(" ", Enumerable.Range(0, P.Count).Select(i => CardAt(i) is { RenderTransform: TranslateTransform t } ? $"{t.X:0}" : "-")); var cs = found.ToList();
        if (!narrow) {
        L($"столбцов {(int)(ClipList.ActualWidth / Math.Max(1, ((FrameworkElement)ClipList.ItemContainerGenerator.ContainerFromIndex(0)).ActualWidth))}"); foreach (var w in new[] { 200.0, 460, 900, 314 }) { Montage.PickWidth = w; Fit(width); UpdateLayout(); L($"ширина {w}: стало {PickCol.Width.Value:0}, плитка {((FrameworkElement)ClipList.ItemContainerGenerator.ContainerFromIndex(0)).ActualWidth:0}, столбцов {(int)Math.Round((ClipList.ActualWidth + 9) / (((FrameworkElement)ClipList.ItemContainerGenerator.ContainerFromIndex(0)).ActualWidth + 9))}"); if (w == 460) await snap("wide"); }
        }
        foreach (var c in cs.Take(4)) { Insert([FromClip(c)]); await Task.Delay(350); } foreach (var p in P) { p.From = 2; p.To = 8; } await Import(files.Split('|')); Select(0, false); Insert([FromAsset(assets!.First(a => !a.Image))]); await Task.Delay(600); L("лента: " + Lane_() + $"; высота картинок {string.Join(" ", P.Select(p => p.Lines))}");
        SrcClips.IsChecked = true; await Task.Delay(300); Hold(0, 60); Carry(64); L($"сдвиг на 4 точки ещё не перенос: {moving}"); Carry(150); await Task.Delay(60); Carry(60 + 300); await Task.Delay(260); L($"веду первый на 300: сдвиги {X()}, место {target + 1}"); await snap("drag"); Put(); await Task.Delay(450); L("отпустил: " + Lane_() + "; сдвиги " + X()); Hold(1, 200); Carry(260); await Task.Delay(100); Carry(202); await Task.Delay(250); Put(); await Task.Delay(400); L("вернул на место: " + Lane_() + "; сдвиги " + X());
        Pick(cs[5], new(900, 300)); Pull(new(902, 300), new(900, -300), 900); L($"ещё не тянул: {ghost == null}"); var sp = Strip.TranslatePoint(new(Step * 2 + 6, 40), DragLayer); Pull(new(700, 300), new(700, -200), 700); await Task.Delay(100); Pull(sp, new(Step * 2 + 16, 50), Step * 2 + 6); await Task.Delay(300); L($"тяну клип на ленту: щель {gap + 1}, сдвиги {X()}"); await snap("pull"); Let(false); await Task.Delay(700); L("бросил: " + Lane_() + "; сдвиги " + X() + $", следов {DragLayer.Children.Count}");
        Pick(cs[6], new(900, 300)); Pull(new(700, 300), new(700, -200), 700); Let(false); await Task.Delay(400); L($"бросил мимо: {Lane_()}, следов {DragLayer.Children.Count}"); Pick(cs[6], new(900, 300)); Let(false); await Task.Delay(700); L("щелчок: " + Lane_()); Remove(sel); await Task.Delay(500); L("убрал: " + Lane_() + "; сдвиги " + X()); Swap(-1); await Task.Delay(400); L("левее: " + Lane_());
        Select(0, true); await Task.Delay(700); Lane.Take(); var bad = 0; for (int k = 0; k <= 80; k++) { Lane.Go(Lane.ActualWidth * (.05 + .85 * k / 80)); await Task.Delay(16); if (Video.Source == null && Cur is { Image: false }) bad++; } double hold = Lane.Position; await Task.Delay(500); L($"веду по всей дорожке: кусок {sel + 1}, {WholeTime.Text}, место {hold:0.00} и через 0,5 с {Lane.Position:0.00}, пустых кадров {bad}, играет {playing}"); Lane.Release(); await Task.Delay(700); L($"отпустил: играет {playing}, {Lane.Position:0.00}"); await snap("whole");
        foreach (var f in new[] { .1, .5, .95, .3, 1, 0 }) { var sw = Stopwatch.StartNew(); if (playing) Stop(); int n = Video.Frames; SeekAll(Lane.Total * f); var (i, inside) = Lane.Find(Lane.Total * f); while (sw.Elapsed.TotalSeconds < 5 && (Video.Frames < 0 || Math.Abs(Video.Position - P[i].From - inside) > .05)) await Task.Delay(5); L($"прыжок на {f:0.00}: кусок {sel + 1}, видео {Video.Position:0.00}, нужно {P[i].From + inside:0.00}, за {sw.ElapsedMilliseconds} мс"); await Task.Delay(300); }
        Montage.Height = 1440; Total(); L(SizeText.Text); Montage.Height = 1080; Total(); foreach (var c in new[] { SizeBox, RateBox }) { c.IsDropDownOpen = true; await Task.Delay(500); png((FrameworkElement)((Popup)c.Template.FindName("PART_Popup", c)).Child, c.Name); L($"{c.SelectedItem}: " + string.Join(" | ", c.Items.Cast<Choice>().Select(q => $"{q.Title} {q.Size}"))); c.IsDropDownOpen = false; }
        await Build(); await Task.Delay(500); L($"видео {film?.Name} {film?.Time}"); FilmBack_Click(this, new()); await Task.Delay(500); await snap("films"); AskFilm((Film)FilmList.Items[0]!); answer(); await Task.Delay(700); L($"удалил из списка: осталось {Montage.Films.Count}, в папке {Directory.GetFiles(Montage.FilmDir).Length}, карточек {FilmList.Items.Count}"); L("готово");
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
    void FilmCopyTest() => Log.Write($"тест: до 2 ГБ {film!.Size < Montage.ChatLimit}");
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
// Вариант в списке качества: название, пояснение и сколько будет весить файл
public sealed class Choice(int value, string title, string shown, string note) : System.ComponentModel.INotifyPropertyChanged
{
    string size = ""; public int Value => value; public string Title => title; public string Note => note; public string Size { get => size; set { size = value; PropertyChanged?.Invoke(this, new(nameof(Size))); } }
    public override string ToString() => shown;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
