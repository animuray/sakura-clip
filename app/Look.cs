using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace SakuraClip;

// Вспомогательные свойства оформления
public static class Look
{
    static Transform R(double a) { var t = new RotateTransform(a, 100, 100); t.Freeze(); return t; }
    public static Transform R72 { get; } = R(72); public static Transform R144 { get; } = R(144); public static Transform R216 { get; } = R(216); public static Transform R288 { get; } = R(288);

    static DependencyProperty A<T>(string n, object? d) => DependencyProperty.RegisterAttached(n, typeof(T), typeof(Look), new PropertyMetadata(d));
    public static readonly DependencyProperty RoundProperty = A<CornerRadius>("Round", new CornerRadius(10));
    public static void SetRound(DependencyObject o, CornerRadius v) => o.SetValue(RoundProperty, v); public static CornerRadius GetRound(DependencyObject o) => (CornerRadius)o.GetValue(RoundProperty);
    public static readonly DependencyProperty IconProperty = A<Geometry>("Icon", null);
    public static void SetIcon(DependencyObject o, Geometry? v) => o.SetValue(IconProperty, v); public static Geometry? GetIcon(DependencyObject o) => (Geometry?)o.GetValue(IconProperty);
    public static readonly DependencyProperty ImageProperty = A<ImageSource>("Image", null);
    public static void SetImage(DependencyObject o, ImageSource? v) => o.SetValue(ImageProperty, v); public static ImageSource? GetImage(DependencyObject o) => (ImageSource?)o.GetValue(ImageProperty);
    // Узкое окно: подписи прячутся, остаются значки. Наследуется всеми вложенными элементами
    public static readonly DependencyProperty CompactProperty = DependencyProperty.RegisterAttached("Compact", typeof(bool), typeof(Look), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
    public static void SetCompact(DependencyObject o, bool v) => o.SetValue(CompactProperty, v); public static bool GetCompact(DependencyObject o) => (bool)o.GetValue(CompactProperty);
    public static readonly DependencyProperty CountProperty = A<string>("Count", "");
    public static void SetCount(DependencyObject o, string v) => o.SetValue(CountProperty, v); public static string GetCount(DependencyObject o) => (string)o.GetValue(CountProperty);
}

public sealed class SettingCard : ContentControl
{
    static DependencyProperty P<T>(string n, object? d) => DependencyProperty.Register(n, typeof(T), typeof(SettingCard), new PropertyMetadata(d));
    public static readonly DependencyProperty TitleProperty = P<string>(nameof(Title), ""), NoteProperty = P<string>(nameof(Note), ""), IconProperty = P<Geometry>(nameof(Icon), null), TintProperty = P<Brush>(nameof(Tint), null), SideProperty = P<bool>(nameof(Side), false), LitProperty = P<bool>(nameof(Lit), false);
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Note { get => (string)GetValue(NoteProperty); set => SetValue(NoteProperty, value); }
    public Geometry? Icon { get => (Geometry?)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public Brush? Tint { get => (Brush?)GetValue(TintProperty); set => SetValue(TintProperty, value); }
    public bool Side { get => (bool)GetValue(SideProperty); set => SetValue(SideProperty, value); }   // переключатель справа, а не под текстом
    public bool Lit { get => (bool)GetValue(LitProperty); set => SetValue(LitProperty, value); }      // подсветка после перехода из списка
    public bool Wide { get; set; }                                                                    // во всю ширину
}

// Плитки настроек: в два столбца, широкие занимают всю строку
public sealed class Tiles : Panel
{
    const double Gap = 14, Min = 300;
    List<(UIElement E, Rect R)> Lay(double w, bool measure)
    {
        int c = w >= Min * 2 + Gap ? 2 : 1; double iw = (w - Gap * (c - 1)) / c, y = 0; var r = new List<(UIElement, Rect)>(); int i = 0; var ch = InternalChildren;
        while (i < ch.Count)
        {
            int n = 1; bool wide = ch[i] is SettingCard { Wide: true } || c == 1; if (!wide && i + 1 < ch.Count && ch[i + 1] is not SettingCard { Wide: true }) n = 2;
            double cw = wide || n == 1 ? w : iw, h = 0;
            for (int k = i; k < i + n; k++) { if (measure) ch[k].Measure(new Size(cw, double.PositiveInfinity)); h = Math.Max(h, ch[k].DesiredSize.Height); }
            for (int k = i; k < i + n; k++) r.Add((ch[k], new Rect((k - i) * (iw + Gap), y, cw, h)));
            y += h + Gap; i += n;
        }
        return r;
    }
    protected override Size MeasureOverride(Size a) { double w = double.IsInfinity(a.Width) ? 700 : a.Width; var l = Lay(w, true); return new Size(w, l.Count == 0 ? 0 : l[^1].R.Bottom + Gap); }
    protected override Size ArrangeOverride(Size s) { foreach (var (e, r) in Lay(s.Width, false)) e.Arrange(r); return s; }
}

// Цветок логотипа. При наведении лепестки по очереди раскрываются, а цветок поворачивается
public sealed class SakuraLogo : Viewbox
{
    readonly List<ScaleTransform> petals = []; readonly RotateTransform turn = new(0, 100, 100); double angle;
    public SakuraLogo()
    {
        var c = new Canvas { Width = 200, Height = 200, RenderTransform = turn }; Child = c; IsHitTestVisible = false;
        Loaded += (_, _) =>
        {
            if (c.Children.Count > 0) return;
            for (int i = 0; i < 5; i++) { var s = new ScaleTransform(1, 1, 100, 100); petals.Add(s); c.Children.Add(new Path { Data = (Geometry)FindResource("Petal"), Fill = (Brush)FindResource("PetalFill"), RenderTransform = new TransformGroup { Children = { s, new RotateTransform(i * 72, 100, 100) } } }); }
            void Dot(double r, Color k) { var e = new Ellipse { Width = r * 2, Height = r * 2, Fill = new SolidColorBrush(k) }; Canvas.SetLeft(e, 100 - r); Canvas.SetTop(e, 100 - r); c.Children.Add(e); }
            Dot(15, Color.FromRgb(0x3B, 0x5B, 0xFD)); Dot(5, Color.FromRgb(0xEE, 0xF2, 0xFF));
        };
    }
    internal string Pose => string.Join(" ", petals.Select(p => p.ScaleX.ToString("0.00"))) + $" / {turn.Angle:0}°";   // для проверки
    public void Bloom()
    {
        for (int i = 0; i < petals.Count; i++)
        {
            var a = new DoubleAnimationUsingKeyFrames(); var t = TimeSpan.FromMilliseconds(70 * i); EasingFunctionBase E(EasingMode m) => new CubicEase { EasingMode = m };
            a.KeyFrames.Add(new EasingDoubleKeyFrame(1, t)); a.KeyFrames.Add(new EasingDoubleKeyFrame(0.35, t + TimeSpan.FromMilliseconds(130), E(EasingMode.EaseOut))); a.KeyFrames.Add(new EasingDoubleKeyFrame(1, t + TimeSpan.FromMilliseconds(560), new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.7 }));
            petals[i].BeginAnimation(ScaleTransform.ScaleXProperty, a); petals[i].BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }
        angle += 72; turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(angle, TimeSpan.FromMilliseconds(900)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }
}

// Сетка карточек: столбцы делят всю ширину поровну
public sealed class CardGrid : Panel
{
    public double Min { get; set; } = 290; public double Gap { get; set; } = 16;
    (int, double) Fit(double w) { if (w < Min) return (1, Math.Max(0, w)); int c = Math.Max(1, (int)((w + Gap) / (Min + Gap))); return (c, Math.Max(0, Math.Floor((w - Gap * (c - 1)) / c))); }
    protected override Size MeasureOverride(Size a)
    {
        double w = double.IsInfinity(a.Width) ? 1000 : a.Width; var (c, iw) = Fit(w); double h = 0, row = 0; int i = 0;
        foreach (UIElement e in InternalChildren) { e.Measure(new Size(iw, double.PositiveInfinity)); row = Math.Max(row, e.DesiredSize.Height); if (++i % c == 0) { h += row + Gap; row = 0; } }
        return new Size(w, i % c != 0 ? h + row + Gap : h);
    }
    protected override Size ArrangeOverride(Size s)
    {
        var (c, iw) = Fit(s.Width); double y = 0; int n = InternalChildren.Count;
        for (int r = 0; r < n; r += c)
        {
            double row = 0; for (int i = r; i < Math.Min(n, r + c); i++) row = Math.Max(row, InternalChildren[i].DesiredSize.Height);
            for (int i = r; i < Math.Min(n, r + c); i++) InternalChildren[i].Arrange(new Rect((i - r) * (iw + Gap), y, iw, row));
            y += row + Gap;
        }
        return s;
    }
}

// Держит пропорции 16:9
public sealed class Wide : Decorator
{
    protected override Size MeasureOverride(Size a) { double w = double.IsInfinity(a.Width) ? 320 : a.Width; var s = new Size(w, w * 9 / 16); Child?.Measure(s); return s; }
}

// Лепестки сакуры на фоне. Двигаются, только пока окно активно, чтобы не отнимать силы у игры
public sealed class Petals : Canvas
{
    readonly List<(AnimationClock Y, AnimationClock X, AnimationClock R)> clocks = []; readonly Random rnd = new(7); bool built;
    public Petals() { IsHitTestVisible = false; ClipToBounds = true; SizeChanged += (_, e) => { if (!built && e.NewSize.Height > 100) Build(e.NewSize); }; }
    void Build(Size s)
    {
        built = true; bool still = !SystemParameters.ClientAreaAnimation;   // анимации Windows выключены: лепестки просто лежат на фоне
        var g = (Geometry)FindResource("Petal"); double span = 1800;
        for (int i = 0; i < 9; i++)
        {
            double size = 11 + rnd.NextDouble() * 12, x = rnd.NextDouble(), sec = 26 + rnd.NextDouble() * 22;
            var p = new Path { Data = g, Stretch = Stretch.Uniform, Width = size, Height = size * 1.7, Fill = new SolidColorBrush(Color.FromRgb(0xC7, 0xD2, 0xFE)), Opacity = 0.10 + rnd.NextDouble() * 0.20, RenderTransformOrigin = new(0.5, 0.5) };
            var rot = new RotateTransform(); var move = new TranslateTransform(); p.RenderTransform = new TransformGroup { Children = { rot, move } };
            SetLeft(p, x * Math.Max(900, s.Width)); SetTop(p, -40); Children.Add(p);
            if (still) { rot.Angle = rnd.Next(360); move.Y = 60 + rnd.NextDouble() * Math.Max(300, s.Height - 80); continue; }
            AnimationClock C(double a, double b, double t, bool back) { var d = new DoubleAnimation(a, b, TimeSpan.FromSeconds(t)) { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = back }; if (back) d.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }; Timeline.SetDesiredFrameRate(d, 30); return d.CreateClock(); }
            var cy = C(0, span * 0.8, sec, false); var cx = C(-50, 60, 5 + rnd.NextDouble() * 4, true); var cr = C(rnd.Next(360), rnd.Next(360) + 360, 15 + rnd.NextDouble() * 10, false);
            move.ApplyAnimationClock(TranslateTransform.YProperty, cy); move.ApplyAnimationClock(TranslateTransform.XProperty, cx); rot.ApplyAnimationClock(RotateTransform.AngleProperty, cr);
            cy.Controller!.Seek(TimeSpan.FromSeconds(sec * rnd.NextDouble()), TimeSeekOrigin.BeginTime); clocks.Add((cy, cx, cr));
        }
    }
    public void Run(bool on) { foreach (var (a, b, c) in clocks) foreach (var k in new[] { a, b, c }) if (on) k.Controller!.Resume(); else k.Controller!.Pause(); }
}

// Полоса обрезки: две ручки и белая линия текущего места
public sealed class TrimBar : FrameworkElement
{
    const double H = 14, E = 9; double start, end = 1, pos; int drag;   // 1 = начало, 2 = конец, 3 = линия; 10, 12, 14… и 11, 13, 15… = левый и правый край вырезанного места
    public double Maximum { get; set; } = 1;
    public double Start { get => start; set { start = value; InvalidateVisual(); } }
    public double End { get => end; set { end = value; InvalidateVisual(); } }
    public double Position { get => pos; set { pos = value; InvalidateVisual(); } }
    // Вырезанные места: они выпадут из клипа, а края соединятся
    public List<(double A, double B)> Cuts { get; } = [];
    public void Redraw() => InvalidateVisual();
    public event Action<int, bool, double>? CutMoved; public event Action<int>? CutPicked;
    public event Action<bool, double>? Changed; public event Action<double>? Seeked; public event Action? Grabbed;
    double Span => Math.Max(1, ActualWidth - 2 * H);
    // Уже вырезанное: на полосе этого места нет, края сошлись. Все времена остаются от исходного клипа, полоса только рисует их ближе. fold: 0 = ещё видно, 1 = схлопнулось
    List<(double A, double B)> gone = []; (double A, double B)? folding; double fold = 1;
    public IReadOnlyList<(double A, double B)> Gone => gone;
    public void SetGone(IEnumerable<(double A, double B)> list, (double A, double B)? fresh = null)
    {
        gone = Join(list); folding = null; fold = 1; if (fresh is { } f && SystemParameters.ClientAreaAnimation) { folding = f; fold = 0; var t = System.Diagnostics.Stopwatch.StartNew(); EventHandler? step = null; step = (_, _) => { double k = Math.Min(1, t.ElapsedMilliseconds / 260.0); fold = 1 - Math.Pow(1 - k, 3); InvalidateVisual(); Moved?.Invoke(); if (k >= 1 || folding != f) { CompositionTarget.Rendering -= step; if (folding == f) folding = null; } }; CompositionTarget.Rendering += step; }
        InvalidateVisual(); Moved?.Invoke();
    }
    public event Action? Moved;   // полоса сдвинулась под тем, что нарисовано над ней
    public static List<(double A, double B)> Join(IEnumerable<(double A, double B)> l) { var r = new List<(double A, double B)>(); foreach (var c in l.OrderBy(c => c.A)) if (r.Count > 0 && c.A <= r[^1].B + 0.001) r[^1] = (r[^1].A, Math.Max(r[^1].B, c.B)); else r.Add(c); return r; }
    // Время исходного клипа в место на сложенной полосе и обратно
    public double Fold(double t) { double cut = gone.Sum(g => Math.Max(0, Math.Min(t, g.B) - g.A)); if (folding is { } f && fold < 1) cut -= (1 - fold) * Math.Max(0, Math.Min(t, f.B) - f.A); return t - cut; }
    public double Unfold(double v) { foreach (var g in gone) { if (v < g.A - 0.0005) break; v += g.B - g.A; } return v; }
    double Xv(double v) => H + Span * Math.Clamp(v / Math.Max(0.001, Fold(Maximum)), 0, 1);
    internal double X(double t) => Xv(Fold(t));
    double At(double x) => Math.Min(Maximum, Unfold(Math.Clamp((x - H) / Span, 0, 1) * Fold(Maximum)));
    Brush B(string k) => (Brush)FindResource(k);
    public TrimBar() { IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1 : 0.5; Focusable = false; }

    protected override void OnRender(DrawingContext d)
    {
        double h = ActualHeight, a = X(start), b = X(end);
        d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, h));
        d.DrawRoundedRectangle(B("Hover"), null, new Rect(H, 5, Span, h - 10), 6, 6);
        // деления: раз в секунду, на длинных клипах реже
        double full = Fold(Maximum), step = full <= 40 ? 1 : full <= 120 ? 5 : full <= 400 ? 15 : 30; var tick = new Pen(B("Line"), 1);
        for (double t = step; t < full; t += step) { double x = Math.Round(Xv(t)) + 0.5; d.DrawLine(tick, new(x, h - 15), new(x, h - 6)); }
        d.DrawRectangle(B("AccentSoft"), null, new Rect(a, 5, Math.Max(0, b - a), h - 10));
        var edge = new Pen(B("Accent"), 2); d.DrawLine(edge, new(a, 5), new(b, 5)); d.DrawLine(edge, new(a, h - 5), new(b, h - 5));
        // место, где сошлись края
        foreach (var g in gone) { double x = Math.Round(X(g.A)) + 0.5; if (folding == g && fold < 1) { d.DrawRectangle(Away, null, new Rect(x, 5, Math.Max(0, X(g.B) - x), h - 10)); continue; } d.DrawLine(Seam, new(x, 6), new(x, h - 6)); foreach (var (y, k) in new[] { (5.0, 1), (h - 5, -1) }) { var tri = new StreamGeometry(); using (var c = tri.Open()) { c.BeginFigure(new(x - 5, y), true, true); c.LineTo(new(x + 5, y), false, false); c.LineTo(new(x, y + 6 * k), false, false); } d.DrawGeometry(Red, null, tri); } }
        foreach (var (ca, cb) in Cuts)
        {
            double x0 = X(ca), x1 = X(cb); var r = new Rect(x0, 5, Math.Max(2, x1 - x0), h - 10); d.DrawRectangle(Away, null, r); d.PushClip(new RectangleGeometry(r)); for (double q = x0 - h; q < x1; q += 9) d.DrawLine(Stripe, new(q, h - 5), new(q + h - 10, 5)); d.Pop();
            foreach (var (x, left) in new[] { (x0, true), (x1, false) }) { var k = new Rect(left ? x - E / 2 : x - E / 2, 3, E, h - 6); d.DrawRoundedRectangle(Red, null, k, 3.5, 3.5); d.DrawRoundedRectangle(Brushes.White, null, new Rect(k.X + E / 2 - 0.75, h / 2 - 6, 1.5, 12), 0.75, 0.75); }
            if (x1 - x0 > 44) { var c = new Point((x0 + x1) / 2, h / 2); d.DrawEllipse(Red, null, c, 10, 10); var w = new Pen(Brushes.White, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; d.DrawLine(w, new(c.X - 3.5, c.Y - 3.5), new(c.X + 3.5, c.Y + 3.5)); d.DrawLine(w, new(c.X - 3.5, c.Y + 3.5), new(c.X + 3.5, c.Y - 3.5)); }
        }
        double p = X(pos); d.DrawRoundedRectangle(B("Strong"), null, new Rect(p - 1.25, 1, 2.5, h - 2), 1, 1);
        foreach (var (x, left) in new[] { (a, true), (b, false) })
        {
            var r = new Rect(left ? x - H : x, 3, H, h - 6); d.DrawRoundedRectangle(B("Accent"), null, r, 5, 5);
            d.DrawRoundedRectangle(Brushes.White, null, new Rect(r.X + H / 2 - 1, h / 2 - 7, 2, 14), 1, 1);
        }
    }
    static readonly Brush Red = Frozen(0xFF, 0xEF, 0x44, 0x44), Away = Frozen(0xD9, 0x2A, 0x10, 0x18); static readonly Pen Stripe = FrozenPen(), Seam = new(Red, 1.5) { DashStyle = new DashStyle([2, 2], 0) };
    static Brush Frozen(byte a, byte r, byte g, byte b) { var q = new SolidColorBrush(Color.FromArgb(a, r, g, b)); q.Freeze(); return q; }
    static Pen FrozenPen() { var q = new Pen(Frozen(0x66, 0xEF, 0x44, 0x44), 2); q.Freeze(); return q; }
    // Крестик в середине вырезанного места возвращает его
    int Cross(double x) => Cuts.FindIndex(c => X(c.B) - X(c.A) > 44 && Math.Abs(x - (X(c.A) + X(c.B)) / 2) < 11);
    int Hit(double x) { int best = -1; double near = 9; for (int i = 0; i < Cuts.Count; i++) for (int s = 0; s < 2; s++) { double q = Math.Abs(x - X(s == 0 ? Cuts[i].A : Cuts[i].B)); if (q < near) { near = q; best = 10 + i * 2 + s; } } return best >= 0 ? best : Ends(x); }
    int Ends(double x) { double a = X(start) - H / 2, b = X(end) + H / 2; double da = Math.Abs(x - a), db = Math.Abs(x - b); return Math.Min(da, db) > 13 ? 3 : da < db ? 1 : 2; }
    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e) { CaptureMouse(); Down(e.GetPosition(this).X); e.Handled = true; }
    void Down(double x) { if (Cross(x) is >= 0 and var c && Hit(x) < 10) { drag = 0; CutPicked?.Invoke(c); return; } drag = Hit(x); Grabbed?.Invoke(); if (drag == 3) Move(x); }
    // Для проверки: то же самое, что перетаскивание мышью от одной секунды до другой
    internal void Drag(int handle, double to) { if (handle >= 10) { var c = Cuts[(handle - 10) / 2]; Down(X(handle % 2 == 0 ? c.A : c.B)); Move(X(to)); drag = 0; return; } Down(handle == 1 ? X(start) - H / 2 : handle == 2 ? X(end) + H / 2 : X(to)); if (drag != 0) Move(X(to) + (handle == 1 ? -H / 2 : handle == 2 ? H / 2 : 0)); drag = 0; }
    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e) { double x = e.GetPosition(this).X; if (drag == 0) Cursor = Hit(x) == 3 || Cross(x) >= 0 && Hit(x) < 10 ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.SizeWE; else Move(x); }
    protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e) { drag = 0; ReleaseMouseCapture(); e.Handled = true; }
    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e) => drag = 0;
    void Move(double x) { if (drag == 3) { Position = At(x); Seeked?.Invoke(pos); } else if (drag >= 10) CutMoved?.Invoke((drag - 10) / 2, drag % 2 == 0, At(x)); else Changed?.Invoke(drag == 1, At(drag == 1 ? x + H / 2 : x - H / 2)); }
}

// Ручка микшера: вертикальная громкость 0–150%, живой уровень, значок внизу выключает звук
public sealed class Fader : FrameworkElement
{
    const double W = 74, Top = 12, Bot = 74; double value = 1, level, shown, back = 1; bool drag;
    public string Caption { get; set; } = ""; public Geometry? Icon { get; set; } public double Usual { get; set; } = 1;
    public double Value { get => value; set { this.value = Math.Clamp(value, 0, 1.5); if (this.value > 0.004) back = this.value; InvalidateVisual(); } }
    public double Level { get => level; set { level = value; double s = Math.Max(value, shown * 0.82); if (s < 0.001) s = 0; if (s != shown) { shown = s; InvalidateVisual(); } } }
    public event Action? Changed;
    public Fader() { Cursor = System.Windows.Input.Cursors.Hand; Width = W; MinHeight = 130; MaxHeight = 420; Focusable = true; FocusVisualStyle = null; IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1 : 0.5; GotKeyboardFocus += (_, _) => InvalidateVisual(); LostKeyboardFocus += (_, _) => InvalidateVisual(); }
    Brush B(string k) => (Brush)FindResource(k);
    double Y(double v) => Top + (ActualHeight - Top - Bot) * (1 - v / 1.5);
    FormattedText T(string t, double size, Brush b, bool bold) => new(t, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface((FontFamily)FindResource("Ui"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = W, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };

    protected override void OnRender(DrawingContext d)
    {
        bool off = value < 0.004; double x = W / 2, y0 = Y(0), y1 = Y(1.5), y = Y(value);
        d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, ActualHeight));
        // деления; 100% заметнее
        foreach (var v in new[] { 0, 0.25, 0.5, 0.75, 1, 1.25, 1.5 }) { double w = v == 1 ? 12 : 6; var p = new Pen(B(v == 1 ? "Muted" : "Line"), 1); d.DrawLine(p, new(x - 9 - w, Math.Round(Y(v)) + 0.5), new(x - 9, Math.Round(Y(v)) + 0.5)); }
        d.DrawRoundedRectangle(B("Line"), null, new Rect(x - 3, y1, 6, y0 - y1), 3, 3);
        if (!off) d.DrawRoundedRectangle(B("Accent"), null, new Rect(x - 3, y, 6, y0 - y), 3, 3);
        // уровень: столбик рядом с ручкой, в логарифмической шкале
        double lv = shown < 0.001 ? 0 : Math.Clamp(1 + Math.Log10(shown) / 3, 0, 1); d.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x1F, 0x94, 0xA3, 0xB8)), null, new Rect(x + 11, y1, 4, y0 - y1), 2, 2);
        if (lv > 0) d.DrawRoundedRectangle(new SolidColorBrush(shown > 0.95 ? Color.FromRgb(0xF8, 0x71, 0x71) : Color.FromRgb(0x34, 0xD3, 0x99)), null, new Rect(x + 11, y0 - (y0 - y1) * lv, 4, (y0 - y1) * lv), 2, 2);
        d.DrawRoundedRectangle(off ? B("Faint") : B("Strong"), IsKeyboardFocused ? new Pen(B("Accent"), 2) : null, new Rect(x - 13, y - 6, 26, 12), 6, 6);
        // значок
        double cy = ActualHeight - 47; d.DrawRoundedRectangle(off ? B("Hover") : B("AccentSoft"), new Pen(off ? B("Line") : B("Accent"), 1), new Rect(x - 17, cy - 15, 34, 30), 9, 9);
        d.PushTransform(new MatrixTransform(0.7, 0, 0, 0.7, x - 8.4, cy - 8.4)); d.DrawGeometry(null, new Pen(off ? B("Faint") : B("Strong"), 1.9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, off ? (Geometry)FindResource("IMute") : Icon); d.Pop();
        d.DrawText(T(Caption, 12, off ? B("Faint") : B("Ink"), true), new(0, ActualHeight - 29)); d.DrawText(T(off ? "выкл" : $"{Math.Round(value * 100)}%", 11.5, B("Muted"), false), new(0, ActualHeight - 14));
    }
    void Set(double v) { if (Math.Abs(v - 1) < 0.035) v = 1; if (v < 0.02) v = 0; Value = Math.Round(v, 2); Changed?.Invoke(); }
    public void Toggle() { double was = back; Value = value < 0.004 ? was : 0; back = was; Changed?.Invoke(); }
    void Drag(double y) => Set(Math.Clamp((Y(0) - y) / (Y(0) - Y(1.5)) * 1.5, 0, 1.5));
    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        Focus(); double y = e.GetPosition(this).Y; e.Handled = true; if (y > ActualHeight - 64) { Toggle(); return; }
        if (e.ClickCount == 2) { Set(1); return; } drag = true; CaptureMouse(); Drag(y);
    }
    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e) { if (drag) Drag(e.GetPosition(this).Y); }
    protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e) { drag = false; ReleaseMouseCapture(); }
    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e) => drag = false;
    protected override void OnMouseWheel(System.Windows.Input.MouseWheelEventArgs e) { Set(value + (e.Delta > 0 ? 0.05 : -0.05)); e.Handled = true; }
    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e) { if (e.Key is System.Windows.Input.Key.Up or System.Windows.Input.Key.Down) { Set(value + (e.Key == System.Windows.Input.Key.Up ? 0.05 : -0.05)); e.Handled = true; } }
}

// Как выглядят моменты игры на дорожке
public static class MarkArt
{
    public static string Kind(Mark m) => m.K.Length > 0 ? m.K : m.N switch { "Kill" => "kill", "Death" => "death", "Assist" => "assist", "Ace" or "Clutch" or "Flawless" => "star", "Knife Kill" => "multi", _ when m.N.Contains('K') || m.N.Contains("Kill") || m.N.Contains("KILL") || m.N.Contains("RAMPAGE") => "multi", _ => "star" };
    public static int Weight(string k) => k switch { "star" => 6, "trophy" => 5, "multi" => 4, "aegis" => 3, "kill" => 2, "death" => 1, _ => 0 };
    public static string Icon(string k) => k switch { "kill" => "ISkull", "death" => "ITomb", "assist" => "IUsers", "multi" => "IZap", "trophy" => "ITrophy", "aegis" => "IShield", _ => "IStar" };
    public static Color Tint(string k) => k switch { "death" => Color.FromRgb(0xF8, 0x71, 0x71), "assist" => Color.FromRgb(0x94, 0xA3, 0xB8), "multi" or "star" => Color.FromRgb(0xFB, 0xBF, 0x24), "trophy" => Color.FromRgb(0x34, 0xD3, 0x99), "aegis" => Color.FromRgb(0x22, 0xD3, 0xEE), _ => Color.FromRgb(0xA5, 0xB4, 0xFC) };
    public static string Name(string n) => n switch { "Kill" => "Убийство", "Death" => "Смерть", "Assist" => "Помощь", "Knife Kill" => "Убийство ножом", "Clutch" => "Клатч", "Ace" => "Эйс", "Flawless" => "Раунд без потерь", "2K" or "3K" or "4K" or "5K" or "6K" => "Серия " + n, "Aegis" => "Аегис", "Aegis Snatched" => "Украден аегис", _ => n };
}

// Полоска с моментами над дорожкой клипа. Щелчок переносит чуть раньше момента
public sealed class MarkStrip : FrameworkElement
{
    const double R = 11; List<Mark> marks = []; double max = 1; List<(double X, List<Mark> M)> groups = []; int over = -1;
    public double Inset { get; set; } = 11;   // отступ шкалы под полоской
    public event Action<double>? Picked;
    public MarkStrip() { Height = 32; ToolTipService.SetInitialShowDelay(this, 0); ToolTipService.SetBetweenShowDelay(this, 0); SizeChanged += (_, _) => Build(); }
    public void Set(List<Mark> m, double length) { marks = m.Where(x => x.T >= 0 && x.T <= length + 0.5).OrderBy(x => x.T).ToList(); max = Math.Max(1, length); Visibility = marks.Count > 0 ? Visibility.Visible : Visibility.Collapsed; Build(); }
    void Build()
    {
        groups = []; double w = Math.Max(1, ActualWidth - 2 * Inset);
        foreach (var m in marks) { double x = Inset + w * Math.Clamp(m.T / max, 0, 1); if (groups.Count > 0 && x - groups[^1].X < R * 2 + 3) groups[^1].M.Add(m); else groups.Add((x, [m])); }
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext d)
    {
        d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        for (int i = 0; i < groups.Count; i++)
        {
            var (x, m) = groups[i]; var k = m.Select(MarkArt.Kind).MaxBy(MarkArt.Weight)!; var c = new SolidColorBrush(MarkArt.Tint(k)); bool on = i == over;
            d.DrawLine(new Pen(c, 1.5), new(x, R * 2), new(x, ActualHeight)); d.DrawEllipse((Brush)FindResource("Solid"), new Pen(c, on ? 2.2 : 1.4), new(x, R), R - 1, R - 1);
            d.PushTransform(new MatrixTransform(0.52, 0, 0, 0.52, x - 6.24, R - 6.24)); d.DrawGeometry(null, new Pen(c, 2.3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, (Geometry)FindResource(MarkArt.Icon(k))); d.Pop();
        }
    }
    // мимо значков щелчок проходит насквозь, к полосе перемотки под ними
    protected override HitTestResult? HitTestCore(PointHitTestParameters p) => Hit(p.HitPoint.X) >= 0 ? new PointHitTestResult(this, p.HitPoint) : null;
    int Hit(double x) { int b = -1; double best = R + 3; for (int i = 0; i < groups.Count; i++) { double q = Math.Abs(groups[i].X - x); if (q < best) { best = q; b = i; } } return b; }
    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        int h = Hit(e.GetPosition(this).X); if (h == over) return; over = h; Cursor = h >= 0 ? System.Windows.Input.Cursors.Hand : null; InvalidateVisual();
        ToolTip = h < 0 ? null : string.Join("\n", groups[h].M.GroupBy(m => (int)m.T).Select(g => $"{g.Key / 60}:{g.Key % 60:00}  {string.Join(", ", g.Select(m => MarkArt.Name(m.N)).Distinct())}"));
    }
    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e) { over = -1; ToolTip = null; InvalidateVisual(); }
    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e) { int h = Hit(e.GetPosition(this).X); if (h < 0) return; e.Handled = true; Picked?.Invoke(Math.Max(0, groups[h].M[0].T - 3)); }
    internal string Text => string.Join("; ", groups.Select(g => $"{g.M[0].T:0} с: {string.Join("+", g.M.Select(m => m.N))}"));
}
