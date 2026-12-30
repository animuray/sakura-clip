using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace SakuraClip;

// Слушает клавиатуру через Raw Input: клавиша продолжает работать и в игре, и в других программах
public sealed class Hotkeys : IDisposable
{
    readonly HwndSource src; readonly HashSet<int> down = [];
    readonly List<(ModifierKeys Mods, int Vk, Action Run)> map = [];
    public bool Suspended { get; set; }   // пока в настройках выбирают новую клавишу

    public Hotkeys()
    {
        src = new HwndSource(new HwndSourceParameters("SakuraClipKeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        src.AddHook(Hook);
        var d = new[] { new Win32.RAWINPUTDEVICE { UsagePage = 1, Usage = 6, Flags = 0x100, Target = src.Handle } };   // RIDEV_INPUTSINK
        if (!Win32.RegisterRawInputDevices(d, 1, (uint)Marshal.SizeOf<Win32.RAWINPUTDEVICE>())) Log.Write("Горячие клавиши недоступны: " + Marshal.GetLastWin32Error());
    }
    public void Set(params (string Key, Action Run)[] keys)
    {
        map.Clear();
        foreach (var (k, run) in keys) if (Parse(k, out var m, out var key)) map.Add((m, KeyInterop.VirtualKeyFromKey(key), run));
    }
    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != 0xFF) return IntPtr.Zero;
        uint cb = (uint)Marshal.SizeOf<Win32.RAWKEYBOARD>();
        uint n = Win32.GetRawInputData(l, 0x10000003, out var k, ref cb, (uint)(8 + 2 * IntPtr.Size));
        if (n == uint.MaxValue || k.Type != 1) return IntPtr.Zero;
        if ((k.Flags & 1) != 0) { down.Remove(k.VKey); return IntPtr.Zero; }
        if (!down.Add(k.VKey) || Suspended) return IntPtr.Zero;     // автоповтор удержания не считаем
        var mods = ModifierKeys.None;
        bool P(int vk) => (Win32.GetAsyncKeyState(vk) & 0x8000) != 0;
        if (P(0x11)) mods |= ModifierKeys.Control; if (P(0x12)) mods |= ModifierKeys.Alt; if (P(0x10)) mods |= ModifierKeys.Shift;
        foreach (var m in map) if (m.Vk == k.VKey && m.Mods == mods) { m.Run(); break; }
        return IntPtr.Zero;
    }
    public static bool Parse(string s, out ModifierKeys mods, out Key key)
    {
        mods = ModifierKeys.None; key = Key.None;
        foreach (var p in s.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            switch (p) { case "Ctrl": mods |= ModifierKeys.Control; break; case "Alt": mods |= ModifierKeys.Alt; break; case "Shift": mods |= ModifierKeys.Shift; break; default: if (!Enum.TryParse(p, out key)) return false; break; }
        return key != Key.None;
    }
    public static string Format(ModifierKeys m, Key k) => (m.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (m.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") + (m.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + (k == Key.PageDown ? "PageDown" : k == Key.PageUp ? "PageUp" : k.ToString());
    public static string Pretty(string s) => s.Replace("PageDown", "Page Down").Replace("Next", "Page Down").Replace("PageUp", "Page Up").Replace("Prior", "Page Up").Replace("Snapshot", "Print Screen").Replace("+", " + ");
    public void Dispose() => src.Dispose();
}
