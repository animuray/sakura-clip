using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace SakuraClip;

public partial class ProfileView : UserControl
{
    public event Action? Changed;                               // имя или аватар: обновить боковую панель
    public event Action<MediaItem, List<MediaItem>>? Play; public event Action? ShowAll;
    public Cropper? Crop { get; set; } List<MediaItem> clips = [];
    public ProfileView() => InitializeComponent();
    // Узкое окно: всё в один столбец
    public void Fit(double w)
    {
        bool one = w < 760; HomeGap.Width = new(one ? 0 : 16); HomeSide.Width = one ? new(0) : new(2, GridUnitType.Star); Grid.SetColumn(HomeRight, one ? 0 : 2); Grid.SetRow(HomeRight, one ? 1 : 0); HomeRight.Margin = new(0, one ? 16 : 0, 0, 0); Show.Columns = w < 420 ? 1 : 2;
        Tiles3.Rows = w < 620 ? 3 : 1; foreach (FrameworkElement t in Tiles3.Children) t.Margin = new(8, 0, 8, w < 620 ? 10 : 0); BannerWord.Visibility = one ? Visibility.Collapsed : Visibility.Visible; bool tiny = w < 560; NameText.FontSize = tiny ? 19 : 25; FaceBox.Width = FaceBox.Height = tiny ? 108 : 140; Head.Margin = new(tiny ? 12 : 26, tiny ? -46 : -62, 0, 0); NameStack.Margin = new(tiny ? 13 : 22, tiny ? 54 : 74, tiny ? 6 : 16, 0);
        EditBtn.Margin = new(0, tiny ? 54 : 78, 0, 0); EditBtn.Padding = tiny ? new(10, 9, 10, 9) : new(14, 8, 14, 8); EditBtn.ToolTip = "Редактировать профиль"; EditBtn.Content = tiny ? new Viewbox { Width = 16, Height = 16, Child = new System.Windows.Shapes.Path { Style = (Style)FindResource("Icon"), Data = (Geometry)FindResource("IPencil") } } : "Редактировать профиль"; BannerBox.Height = one ? 170 : 230;
    }
    Brush B(string k) => (Brush)FindResource(k);
    static TextBlock Text(string t, double size, Brush b, bool bold = false) => new() { Text = t, FontSize = size, Foreground = b, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis };

    public void Refresh(List<MediaItem> all)
    {
        clips = all.Where(i => i.IsClip).ToList(); var me = Profile.Me; NameText.Text = me.Name; AboutText.Text = me.About; AboutText.Visibility = me.About.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        JoinedText.Text = $"С Sakura Clip с {Stats.Joined:d MMMM yyyy} года"; Face.Source = Profile.Avatar(280);
        BannerBox.Background = Profile.Banner() is { } b ? new ImageBrush(b) { Stretch = Stretch.UniformToFill } : new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(0x2B, 0x44, 0xE7), 0), new(Color.FromRgb(0x5C, 0x3A, 0xB8), 0.55), new(Color.FromRgb(0x14, 0x1C, 0x30), 1) }, 20);
        NoAvatar.IsEnabled = Profile.HasAvatar; NoBanner.IsEnabled = Profile.HasBanner;
        var games = Stats.Games; double sec = games.Sum(g => g.Stat.Seconds); int n = Stats.Clips; string word = Stats.Plural(n, "клип сделан", "клипа сделано", "клипов сделано")[(n.ToString().Length + 1)..];
        STime.Text = Stats.Time(sec); HTime.Text = sec >= 3600 ? $"{(int)(sec / 3600)} ч" : $"{(int)(sec / 60)} мин"; HClips.Text = SClips.Text = n.ToString(); HClipsText.Text = SClipsText.Text = word; SJoined.Text = $"{Stats.Joined:d MMMM yyyy}";
        Showcase(); Played(games); ShowList();
    }
    void Showcase()
    {
        var fav = clips.Where(i => i.Fav).Take(4).ToList(); var items = fav.Count > 0 ? fav : clips.Take(4).ToList(); ShowTitle.Text = fav.Count > 0 ? "Избранные клипы" : "Последние клипы"; Show.Children.Clear();
        ShowEmpty.Text = items.Count > 0 ? "" : "Клипов пока нет. Сохрани первый, и он появится здесь."; ShowEmpty.Visibility = items.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var i in items)
        {
            var pic = new Border { CornerRadius = new(11), Background = B("Solid") }; if (Library.Thumb(Library.ThumbPath(i.Path)) is { } t) pic.Background = new ImageBrush(t) { Stretch = Stretch.UniformToFill };
            if (i.HasLength) pic.Child = new Border { CornerRadius = new(6), Background = new SolidColorBrush(Color.FromArgb(0xD9, 8, 11, 20)), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(8), Padding = new(6, 1, 6, 2), Child = Text(i.Length, 12, Brushes.White, true) };
            var p = new StackPanel(); p.Children.Add(new Wide { Child = pic }); var name = Text(i.Heading, 13.5, B("Strong"), true); name.Margin = new(2, 8, 0, 0); p.Children.Add(name); var when = Text(Stats.Ago(i.Date), 12, B("Muted")); when.Margin = new(2, 1, 0, 0); p.Children.Add(when);
            var b = new Button { Content = p, Style = (Style)FindResource("Ghost"), Padding = new(6), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top }; System.Windows.Automation.AutomationProperties.SetName(b, "Открыть клип " + i.Game); b.Click += (_, _) => Play?.Invoke(i, items); Show.Children.Add(b);
        }
    }
    FrameworkElement Icon(string game, double size)
    {
        if (Library.Thumb(Library.IconPath(game), 0) is { } i) { var m = new Image { Source = i, Width = size, Height = size }; RenderOptions.SetBitmapScalingMode(m, BitmapScalingMode.HighQuality); return m; }
        return new Viewbox { Width = size, Height = size, Child = new System.Windows.Shapes.Path { Style = (Style)FindResource("Icon"), Data = (Geometry)FindResource("IPad"), Stroke = B("Muted") } };
    }
    void Played(List<(string Name, GameStat Stat)> games)
    {
        Recent.Children.Clear();
        foreach (var (n, g) in games.Where(g => g.Stat.Last != null).OrderByDescending(g => g.Stat.Last).Take(4))
        {
            var d = new DockPanel { Margin = new(0, 9, 0, 3) }; var i = Icon(n, 30); i.Margin = new(0, 0, 13, 0); d.Children.Add(i); var t = Text(Stats.Time(g.Seconds), 13, B("Ink")); t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new(10, 0, 0, 0); DockPanel.SetDock(t, Dock.Right); d.Children.Add(t);
            var s = new StackPanel(); s.Children.Add(Text(n, 14, B("Strong"), true)); s.Children.Add(Text(Stats.Ago(g.Last), 12, B("Muted"))); d.Children.Add(s); Recent.Children.Add(d);
        }
        if (Recent.Children.Count == 0) Recent.Children.Add(new TextBlock { Text = "Запусти любую игру, и она появится здесь.", Foreground = B("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) });
    }
    void Query_Changed(object o, TextChangedEventArgs e) => ShowList();
    void ShowList()
    {
        List.Children.Clear(); var q = Query.Text.Trim(); int rank = 0;
        foreach (var (n, g) in Stats.Games)
        {
            rank++; if (q.Length > 0 && !n.Contains(q, StringComparison.CurrentCultureIgnoreCase)) continue;
            var d = new DockPanel { Margin = new(2, 16, 2, 16) };
            // обложка: из Steam или своя; если нет, крупный значок
            var cover = new Border { CornerRadius = new(10), Background = new LinearGradientBrush(Color.FromRgb(0x25, 0x33, 0x6B), Color.FromRgb(0x14, 0x1C, 0x30), 70) }; if (SteamInfo.Cover(n) is { } f && Library.Thumb(f, 260) is { } im) cover.Background = new ImageBrush(im) { Stretch = Stretch.UniformToFill }; else cover.Child = Icon(n, 48);
            var cb = new Button { Content = cover, Width = 104, Height = 152, Padding = new(0), Background = Brushes.Transparent, BorderThickness = new(0), HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = "Сменить обложку", Margin = new(0, 0, 22, 0) }; cover.Height = 152; System.Windows.Automation.AutomationProperties.SetName(cb, "Сменить обложку " + n);
            cb.Click += (_, _) => Pick("Обложка: " + n, 600, 877, false, b => { SteamInfo.SetCover(n, b); ShowList(); }); d.Children.Add(cb);
            var num = Text("#" + rank, 34, B(rank <= 3 ? "Accent" : "Faint")); num.FontFamily = (FontFamily)FindResource("Brand"); num.FontWeight = FontWeights.Bold; num.Margin = new(18, 4, 6, 0); num.Opacity = rank <= 3 ? 1 : 0.6; DockPanel.SetDock(num, Dock.Right); d.Children.Add(num);
            var s = new StackPanel { Margin = new(0, 6, 0, 0) }; s.Children.Add(Text(n, 19, B("Strong"), true)); s.Children.Add(Line("IClock", Stats.Time(g.Seconds), "в игре", 12)); s.Children.Add(Line("IFilm", g.Clips.ToString(), Stats.Plural(g.Clips, "клип", "клипа", "клипов")[(g.Clips.ToString().Length + 1)..], 8)); if (g.Last != null) s.Children.Add(Line("IPad", "", "Играл " + Stats.Ago(g.Last), 8));
            if (g.Exe is { } exe)
            {
                var no = new Button { Style = (Style)FindResource("Ghost"), Content = "Это не игра", Padding = new(0, 6, 8, 0), FontSize = 12.5, FontWeight = FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "Убрать из статистики и больше не записывать как игру" };
                no.Click += (_, _) => { var st = App.Current.Settings; st.ExtraGames.RemoveAll(x => x.Equals(exe, StringComparison.OrdinalIgnoreCase)); if (!st.NotGames.Contains(exe, StringComparer.OrdinalIgnoreCase)) st.NotGames.Add(exe); App.Current.Commit(true); Stats.Remove(n); Refresh(clips); }; s.Children.Add(no);
            }
            d.Children.Add(s); List.Children.Add(new Border { BorderBrush = B("Line"), BorderThickness = new(0, List.Children.Count == 0 ? 0 : 1, 0, 0), Child = d });
        }
        if (List.Children.Count == 0) List.Children.Add(new TextBlock { Text = q.Length > 0 ? "Такой игры в статистике нет." : "Здесь появятся игры, как только ты их запустишь.", Foreground = B("Muted"), Margin = new(2, 22, 0, 0) });
    }
    StackPanel Line(string icon, string strong, string rest, double top)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, top, 0, 0) }; p.Children.Add(new Viewbox { Width = 15, Height = 15, Margin = new(0, 1, 9, 0), Child = new System.Windows.Shapes.Path { Style = (Style)FindResource("Icon"), Data = (Geometry)FindResource(icon), Stroke = B("Muted") } });
        if (strong.Length > 0) { var a = Text(strong, 13.5, B("Strong"), true); a.Margin = new(0, 0, 5, 0); p.Children.Add(a); } p.Children.Add(Text(rest, 13.5, B("Muted"))); return p;
    }

    // ---- картинки и правка
    void Pick(string title, int w, int h, bool round, Action<System.Windows.Media.Imaging.BitmapSource> ready)
    {
        var d = new OpenFileDialog { Title = title, Filter = "Картинки|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif" }; if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        if (Cropper.Read(d.FileName) is not { } b) { Toast.Show(new(false, "Картинка не открылась", "Попробуй другой файл: PNG или JPG", null)); return; }
        Crop!.Open(b, title, w, h, round, ready);
    }
    void Avatar_Click(object o, RoutedEventArgs e) => Pick("Аватар", 512, 512, true, SetAvatar);
    void Banner_Click(object o, RoutedEventArgs e) => Pick("Шапка профиля", 1920, 420, false, SetBanner);
    void SetAvatar(System.Windows.Media.Imaging.BitmapSource? b) { Guard(() => Profile.SetAvatar(b)); }
    void SetBanner(System.Windows.Media.Imaging.BitmapSource? b) { Guard(() => Profile.SetBanner(b)); }
    void Guard(Action a) { try { a(); } catch (Exception x) { Log.Write("Картинка профиля: " + x.Message); Toast.Show(new(false, "Картинка не сохранена", x.Message, null)); } Refresh(clips); Changed?.Invoke(); }
    void NoAvatar_Click(object o, RoutedEventArgs e) => SetAvatar(null);
    void NoBanner_Click(object o, RoutedEventArgs e) => SetBanner(null);
    void Edit_Click(object o, RoutedEventArgs e) { NameBox.Text = Profile.Me.Name; AboutBox.Text = Profile.Me.About; EditBox.Visibility = Visibility.Visible; EditBtn.Visibility = Visibility.Hidden; NameBox.Focus(); NameBox.SelectAll(); }
    void Name_Changed(object o, TextChangedEventArgs e) => SaveBtn.IsEnabled = NameBox.Text.Trim().Length > 0;
    public void Cancel_Click(object o, RoutedEventArgs e) { EditBox.Visibility = Visibility.Collapsed; EditBtn.Visibility = Visibility.Visible; }
    void Save_Click(object o, RoutedEventArgs e) { Profile.Me.Name = NameBox.Text.Trim(); Profile.Me.About = AboutBox.Text.Trim(); Profile.Me.Save(); Cancel_Click(o, e); Refresh(clips); Changed?.Invoke(); }
    void Tab_Checked(object o, RoutedEventArgs e) { if (!IsInitialized) return; HomePage.Visibility = TabHome.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; StatsPage.Visibility = TabStats.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; }
    void All_Click(object o, RoutedEventArgs e) => ShowAll?.Invoke();

    // Для проверки без мыши
    internal async void Test(string mode, string file)
    {
        if (mode == "stats") { TabStats.IsChecked = true; Scroll.ScrollToVerticalOffset(330); return; }
        if (mode == "edit") { Edit_Click(this, new()); return; }
        if (mode != "crop" || Cropper.Read(file) is not { } b) return;
        Crop!.Open(b, "Аватар", 512, 512, true, SetAvatar); Crop.TestMove(-40, 25, 1.6); await System.Threading.Tasks.Task.Delay(3500); Crop.Accept(); Crop.Open(b, "Шапка профиля", 1920, 420, false, SetBanner); await System.Threading.Tasks.Task.Delay(3500); Crop.Accept();
    }
}
