using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace SakuraClip;

// Всё видео одной полосой: куски по порядку, ширина куска равна его длине. Нажал в любом месте и ведёшь
public sealed class LaneBar : FrameworkElement
{
    List<Piece> list = []; double pos; bool drag;
    public double Total { get; private set; } public bool Held => drag;
    public double Position { get => pos; set { if (value == pos) return; pos = value; InvalidateVisual(); } }
    public event Action? Grabbed, Dropped; public event Action<double>? Seeked;
    public LaneBar() => Cursor = Cursors.Hand;
    public void Set(IEnumerable<Piece> p) { list = p.ToList(); Total = list.Sum(x => x.Span); InvalidateVisual(); }
    public double Before(int i) => list.Take(i).Sum(x => x.Span);
    // Какой кусок стоит в этом месте и сколько секунд от его начала
    public (int I, double T) Find(double t) { for (int i = 0; i < list.Count; i++) { if (t < list[i].Span || i == list.Count - 1) return (i, Math.Clamp(t, 0, list[i].Span)); t -= list[i].Span; } return (-1, 0); }
    double X(double t) => Total <= 0 ? 0 : ActualWidth * Math.Clamp(t / Total, 0, 1);
    Brush B(string k) => (Brush)FindResource(k);
    protected override void OnRender(DrawingContext d)
    {
        double w = ActualWidth, h = ActualHeight, top = 4, bh = h - 8; d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); if (Total <= 0 || w < 10) { d.DrawRoundedRectangle(B("Hover"), null, new Rect(0, top, w, bh), 7, 7); return; } double t = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var p = list[i]; double a = X(t), b = X(t + p.Span); t += p.Span; double pad = b - a > 6 ? 1 : 0.25; var r = new Rect(a + (i > 0 ? pad : 0), top, Math.Max(0.75, b - a - (i > 0 ? pad : 0) - (i < list.Count - 1 ? pad : 0)), bh); double c = Math.Min(6, r.Width / 2);
            d.DrawRoundedRectangle(new SolidColorBrush(p.Asset ? Color.FromRgb(0x4C, 0x3A, 0x8C) : Color.FromRgb(0x1B, 0x25, 0x45)), null, r, c, c);
            if (p.Thumb != null && r.Width > 14) { double iw = p.Thumb.Height > 0 ? bh * p.Thumb.Width / p.Thumb.Height : bh * 16 / 9; d.DrawRoundedRectangle(new ImageBrush(p.Thumb) { TileMode = TileMode.Tile, Viewport = new Rect(r.X, top, iw, bh), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.UniformToFill, Opacity = p.Chosen ? 0.9 : 0.5 }, null, r, c, c); }
            if (p.Missing) d.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x99, 0xDC, 0x26, 0x26)), null, r, c, c);
            if (p.Chosen) d.DrawRoundedRectangle(null, new Pen(B("Accent"), 2), new Rect(r.X + 1, r.Y + 1, Math.Max(0, r.Width - 2), r.Height - 2), c, c);
            if (r.Width > 26) { var n = new FormattedText($"{i + 1}", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface((FontFamily)FindResource("Ui"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 11, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip); d.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xD9, 0x08, 0x0B, 0x14)), null, new Rect(r.X + 4, top + 4, n.Width + 8, 15), 4, 4); d.DrawText(n, new(r.X + 8, top + 3.5)); }
        }
        double x = Math.Clamp(X(pos), 1.5, w - 1.5); d.DrawRoundedRectangle(B("Strong"), new Pen(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), 1), new Rect(x - 1.5, 0, 3, h), 1.5, 1.5); d.DrawEllipse(B("Strong"), null, new(x, 4), 5, 5);
    }
    internal void Go(double x) { double t = Total * Math.Clamp(x / Math.Max(1, ActualWidth), 0, 1); Position = t; Seeked?.Invoke(t); }
    internal void Take() { drag = true; Grabbed?.Invoke(); }
    internal void Release() { if (!drag) return; drag = false; Dropped?.Invoke(); }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { e.Handled = true; if (Total <= 0 || !CaptureMouse()) return; Take(); Go(e.GetPosition(this).X); }
    protected override void OnMouseMove(MouseEventArgs e) { if (drag) Go(e.GetPosition(this).X); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { e.Handled = true; ReleaseMouseCapture(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) => Release();
}
