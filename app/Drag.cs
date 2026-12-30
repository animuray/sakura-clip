using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace SakuraClip;

// Любой ползунок в программе: нажми в любом месте полосы, ручка встанет туда, и её сразу можно вести дальше
public static class SliderDrag
{
    sealed class Hold { public double Shift; }
    static readonly ConditionalWeakTable<Slider, Hold> held = [];
    internal static Func<Slider, MouseEventArgs, double> Where = (s, e) => e.GetPosition(s).X;   // для проверки без мыши
    public static event Action<Slider>? Started, Ended;
    public static bool Held(Slider s) => held.TryGetValue(s, out _);
    public static void Enable()
    {
        EventManager.RegisterClassHandler(typeof(Slider), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(Down));
        EventManager.RegisterClassHandler(typeof(Slider), UIElement.MouseMoveEvent, new MouseEventHandler((o, e) => { var s = (Slider)o; if (held.TryGetValue(s, out var h)) { Set(s, Where(s, e) - h.Shift); e.Handled = true; } }));
        EventManager.RegisterClassHandler(typeof(Slider), UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler((o, e) => { var s = (Slider)o; if (Held(s)) { s.ReleaseMouseCapture(); e.Handled = true; } }));
        EventManager.RegisterClassHandler(typeof(Slider), UIElement.LostMouseCaptureEvent, new MouseEventHandler((o, _) => { var s = (Slider)o; if (held.Remove(s)) Ended?.Invoke(s); }));
    }
    static double Knob(Slider s) => (s.Template?.FindName("PART_Track", s) as Track)?.Thumb?.ActualWidth ?? 0;
    static void Down(object o, MouseButtonEventArgs e)
    {
        var s = (Slider)o; if (s.Orientation != Orientation.Horizontal || s.ActualWidth < 1) return; e.Handled = true;
        // взялся за саму ручку: она не прыгает под курсор
        double x = Where(s, e), k = Knob(s), span = Math.Max(1, s.ActualWidth - k), at = k / 2 + span * (s.Value - s.Minimum) / Math.Max(1e-9, s.Maximum - s.Minimum), shift = Math.Abs(x - at) <= k / 2 ? x - at : 0;
        if (!s.CaptureMouse()) return; held.AddOrUpdate(s, new() { Shift = shift }); Started?.Invoke(s); if (shift == 0) Set(s, x);
    }
    static void Set(Slider s, double x) { double k = Knob(s); s.Value = s.Minimum + (s.Maximum - s.Minimum) * Math.Clamp((x - k / 2) / Math.Max(1, s.ActualWidth - k), 0, 1); }
}
