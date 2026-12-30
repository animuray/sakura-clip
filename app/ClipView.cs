using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SakuraClip;

// Показывает клип: кадры готовит движок, здесь они только выводятся. Перемотка всегда идёт сразу к последнему выбранному месту
public sealed class ClipView : Image
{
    static readonly SemaphoreSlim gate = new(1, 1);   // открываем по одному: при быстром листании прошлый клип не должен открыться позже нового
    WriteableBitmap? bmp; int gen, serial = -1, w, h; bool ready, play, told; long pos, wish = -1;
    public event Action? Opened, Ended; public event Action<string>? Failed;
    public double Length { get; private set; }
    internal int Frames => serial;
    public ClipView() { Stretch = Stretch.Uniform; RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality); }

    // keep: прошлый кадр остаётся на экране, пока новый файл открывается
    public async void Open(string path, bool run, bool keep = false)
    {
        int me = ++gen; Hush(); play = run; pos = 0; wish = -1; told = false; if (!keep) Source = null; bmp = null; serial = -1;
        await gate.WaitAsync();
        try
        {
            if (me != gen) return; int hr = 0, a = 0, b = 0; long d = 0; await Task.Run(() => hr = Engine.EngineVideoOpen(path, out a, out b, out d));
            if (me != gen) { Engine.EngineVideoClose(); return; }
            if (hr < 0) { Failed?.Invoke($"0x{hr:X8}"); return; }
            w = a; h = b; Length = d / 1e7; ready = true; Fit(); if (wish > 0 && Engine.EngineVideoState(out _, out _, out int n0, out _, out _) == 0) serial = n0;   // самый первый кадр файла не нужен, если смотрим не с начала
            if (wish >= 0) Engine.EngineVideoSeek(wish); Engine.EngineVideoPlay(play ? 1 : 0); CompositionTarget.Rendering += Draw; Opened?.Invoke();
        }
        finally { gate.Release(); }
    }
    void Hush() { if (ready) CompositionTarget.Rendering -= Draw; ready = false; Engine.EngineVideoClose(); }
    // Файл после этого свободен: его можно удалить или заменить
    public void Shut() { gen++; Hush(); play = false; Source = null; bmp = null; }
    public async Task Free() { Shut(); await gate.WaitAsync(); gate.Release(); }
    public void Play() { play = true; told = false; if (ready) Engine.EngineVideoPlay(1); }
    public void Pause() { play = false; if (ready) Engine.EngineVideoPlay(0); }
    public double Position
    {
        get { if (ready && Engine.EngineVideoState(out long p, out _, out _, out _, out _) == 0) pos = p; return pos / 1e7; }
        set { pos = (long)(Math.Max(0, value) * 1e7); told = false; if (ready) Engine.EngineVideoSeek(pos); else wish = pos; }
    }
    void Fit()
    {
        if (!ready || Parent is not FrameworkElement p || p.ActualWidth < 16 || p.ActualHeight < 16) return; var dpi = VisualTreeHelper.GetDpi(this);
        double k = Math.Min(1, Math.Min(p.ActualWidth * dpi.DpiScaleX / w, p.ActualHeight * dpi.DpiScaleY / h)); Engine.EngineVideoSize(Math.Max(16, (int)Math.Round(w * k)), Math.Max(16, (int)Math.Round(h * k)));
    }
    void Draw(object? o, EventArgs e)
    {
        if (!ready) return; int hr = Engine.EngineVideoState(out long p, out int end, out int n, out int fw, out int fh); if (hr < 0) { Shut(); Failed?.Invoke($"0x{hr:X8}"); return; }
        Fit();
        if (n != serial && fw > 0)
        {
            if (bmp == null || bmp.PixelWidth != fw || bmp.PixelHeight != fh) Source = bmp = new WriteableBitmap(fw, fh, 96, 96, PixelFormats.Bgr32, null);
            bmp.Lock(); try { if (Engine.EngineVideoFrame(bmp.BackBuffer, bmp.BackBufferStride, fw, fh) == 0) { bmp.AddDirtyRect(new(0, 0, fw, fh)); serial = n; } } finally { bmp.Unlock(); }
        }
        if (end != 0 && play && !told) { told = true; Ended?.Invoke(); }
    }
}
