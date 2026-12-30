using System;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SakuraClip;

// Маленькое уведомление в углу. Не забирает фокус у игры и не попадает в запись
sealed class Toast : Window
{
    static Toast? current;
    Toast(SaveResult r)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true; ShowInTaskbar = false; ShowActivated = false; Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight; Title = "Sakura Clip: уведомление"; IsHitTestVisible = false;
        var text = new StackPanel { Margin = new(14, 10, 20, 11) };
        text.Children.Add(new TextBlock { Text = r.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        text.Children.Add(new TextBlock { Text = r.Text, FontSize = 12.5, Margin = new(0, 2, 0, 0), MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = new SolidColorBrush(Color.FromRgb(0xB9, 0xBF, 0xC9)) });
        var row = new DockPanel(); var logo = new Image { Source = (ImageSource)Application.Current.FindResource("Logo"), Width = 34, Height = 34, Margin = new(14, 0, 0, 0) }; var bar = new Border { Width = 4, Background = new SolidColorBrush(r.Ok ? Color.FromRgb(0x3B, 0x5B, 0xFD) : Color.FromRgb(0xF2, 0x5C, 0x54)) };
        DockPanel.SetDock(bar, Dock.Left); row.Children.Add(bar); DockPanel.SetDock(logo, Dock.Left); row.Children.Add(logo); row.Children.Add(text);
        Content = new Border { Background = new SolidColorBrush(Color.FromArgb(0xF5, 0x0F, 0x17, 0x2A)), CornerRadius = new(12), ClipToBounds = true, Child = row };
        FontFamily = new("Segoe UI");
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Win32.SetWindowLongPtrW(h, -20, (IntPtr)((long)Win32.GetWindowLongPtrW(h, -20) | 0x08000000 | 0x80 | 0x20));   // не активировать, не показывать в Alt+Tab, пропускать мышь
            if (Environment.GetEnvironmentVariable("SAKURACLIP_DATA") == null) Win32.SetWindowDisplayAffinity(h, 0x11);   // не показывать в записи
        };
        Loaded += (_, _) => { var a = SystemParameters.WorkArea; Left = a.Right - ActualWidth - 20; Top = a.Top + 20; };
    }
    public static void Show(SaveResult r)
    {
        current?.Close();
        var t = current = new Toast(r); t.Show();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(r.Ok ? 2.5 : 4.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop(); if (current != t) return;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)); fade.Completed += (_, _) => { t.Close(); if (current == t) current = null; };
            t.BeginAnimation(OpacityProperty, fade);
        };
        timer.Start();
    }

    // Короткий тихий сигнал: вверх = сохранено, вниз = ошибка
    static readonly SoundPlayer Good = Make(740, 988), Bad = Make(440, 311);
    public static void Beep(bool ok) { try { (ok ? Good : Bad).Play(); } catch { } }
    static SoundPlayer Make(double a, double b)
    {
        const int rate = 48000, n = rate * 16 / 100; var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
        double ph = 0;
        for (int i = 0; i < n; i++) { bool second = i >= n / 2; int k = second ? i - n / 2 : i; ph += 2 * Math.PI * (second ? b : a) / rate; double env = Math.Min(1, k / 200.0) * Math.Exp(-k / 1800.0); w.Write((short)(Math.Sin(ph) * env * 3800)); }
        ms.Position = 0; var p = new SoundPlayer(ms); p.Load(); return p;
    }
}
