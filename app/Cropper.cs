using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Path = System.Windows.Shapes.Path;

namespace SakuraClip;

// Кадрирование картинки: двигать мышью, приближать ползунком или колесом
public sealed class Cropper : Grid
{
    readonly Image img = new() { Stretch = Stretch.Fill }; readonly Canvas view = new() { ClipToBounds = true, Background = Brushes.Black, Cursor = Cursors.SizeAll }; readonly Path mask = new() { Fill = new SolidColorBrush(Color.FromArgb(0xA6, 8, 11, 20)), IsHitTestVisible = false };
    readonly Slider zoom = new() { Minimum = 1, Maximum = 5, Width = 240, VerticalAlignment = VerticalAlignment.Center }; readonly TextBlock title = new(); readonly StackPanel box = new();
    BitmapSource? src; double x, y, fit = 1; Point grab; bool drag; int outW, outH; Action<BitmapSource>? done;

    public Cropper()
    {
        Visibility = Visibility.Collapsed; Background = new SolidColorBrush(Color.FromArgb(0xCC, 8, 11, 20)); view.Children.Add(img); view.Children.Add(mask);
        Loaded += (_, _) =>
        {
            if (Children.Count > 0) return;
            title.FontFamily = (FontFamily)FindResource("Brand"); title.FontWeight = FontWeights.SemiBold; title.FontSize = 17; title.Foreground = (Brush)FindResource("Strong"); title.Margin = new(0, 0, 0, 5);
            box.Children.Add(title); box.Children.Add(new TextBlock { Text = "Двигай картинку мышью, приближай ползунком или колесом", Foreground = (Brush)FindResource("Muted"), Margin = new(0, 0, 0, 16) }); box.Children.Add(view);
            var row = new DockPanel { Margin = new(0, 18, 0, 0), LastChildFill = false }; row.Children.Add(zoom); var ok = new Button { Content = "Готово", Style = (Style)FindResource("Primary"), Margin = new(8, 0, 0, 0) }; ok.Click += (_, _) => Accept(); var no = new Button { Content = "Отмена" }; no.Click += (_, _) => Close();
            DockPanel.SetDock(ok, Dock.Right); DockPanel.SetDock(no, Dock.Right); row.Children.Add(ok); row.Children.Add(no); box.Children.Add(row);
            Children.Add(new Border { Child = box, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new(20), Background = (Brush)FindResource("Solid"), BorderBrush = (Brush)FindResource("LineStrong"), BorderThickness = new(1), Padding = new(26, 24, 26, 24) });
        };
        view.MouseLeftButtonDown += (_, e) => { drag = true; grab = e.GetPosition(view); view.CaptureMouse(); }; view.MouseLeftButtonUp += (_, _) => { drag = false; view.ReleaseMouseCapture(); };
        view.MouseMove += (_, e) => { if (!drag) return; var p = e.GetPosition(view); x += p.X - grab.X; y += p.Y - grab.Y; grab = p; Place(); };
        view.MouseWheel += (_, e) => zoom.Value = Math.Clamp(zoom.Value * (e.Delta > 0 ? 1.1 : 1 / 1.1), 1, 5);
        zoom.ValueChanged += (_, e) => { if (src == null) return; double k = e.NewValue / e.OldValue, cx = view.Width / 2, cy = view.Height / 2; x = cx - (cx - x) * k; y = cy - (cy - y) * k; Place(); };
    }
    // Возвращает null, если файл не похож на картинку. Поворот из данных телефона учитывается
    public static BitmapSource? Read(string path)
    {
        try
        {
            using var s = File.OpenRead(path); var f = BitmapDecoder.Create(s, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0]; int o = 1;
            try { if ((f.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") is ushort q) o = q; } catch { }
            BitmapSource b = f; double k = Math.Min(1, 3000.0 / Math.Max(f.PixelWidth, f.PixelHeight)); var t = new TransformGroup(); if (k < 1) t.Children.Add(new ScaleTransform(k, k)); if (o is 3 or 6 or 8) t.Children.Add(new RotateTransform(o == 3 ? 180 : o == 6 ? 90 : 270));
            if (t.Children.Count > 0) b = new TransformedBitmap(f, t); b = new FormatConvertedBitmap(b, PixelFormats.Pbgra32, null, 0); b.Freeze(); return b;
        }
        catch (Exception e) { Log.Write("Картинка не открылась: " + e.Message); return null; }
    }
    public void Open(BitmapSource b, string caption, int w, int h, bool round, Action<BitmapSource> ready)
    {
        src = null; zoom.Value = 1; done = ready; outW = w; outH = h; title.Text = caption; double vw = Math.Min(w >= h ? (w == h ? 340 : 720) : 260, Math.Max(260, ((FrameworkElement)Parent).ActualWidth - 140)); view.Width = vw; view.Height = Math.Round(vw * h / w);
        fit = Math.Max(view.Width / b.PixelWidth, view.Height / b.PixelHeight); img.Source = b; src = b; x = (view.Width - b.PixelWidth * fit) / 2; y = (view.Height - b.PixelHeight * fit) / 2;
        var all = new RectangleGeometry(new Rect(0, 0, view.Width, view.Height)); mask.Data = round ? new CombinedGeometry(GeometryCombineMode.Exclude, all, new EllipseGeometry(new Rect(0, 0, view.Width, view.Height))) : null; Place(); Visibility = Visibility.Visible;
    }
    void Place()
    {
        if (src == null) return; double k = fit * zoom.Value, w = src.PixelWidth * k, h = src.PixelHeight * k; x = Math.Clamp(x, view.Width - w, 0); y = Math.Clamp(y, view.Height - h, 0);
        img.Width = w; img.Height = h; Canvas.SetLeft(img, x); Canvas.SetTop(img, y);
    }
    public void Accept()
    {
        if (src == null) return; double k = outW / view.Width; var v = new DrawingVisual(); RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
        using (var d = v.RenderOpen()) d.DrawImage(src, new Rect(x * k, y * k, img.Width * k, img.Height * k)); var r = new RenderTargetBitmap(outW, outH, 96, 96, PixelFormats.Pbgra32); r.Render(v); r.Freeze(); var f = done; Close(); f?.Invoke(r);
    }
    public void Close() { Visibility = Visibility.Collapsed; src = null; img.Source = null; done = null; }
    internal void TestMove(double dx, double dy, double z) { zoom.Value = z; x += dx; y += dy; Place(); }
}
