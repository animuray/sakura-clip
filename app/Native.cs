using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace SakuraClip;

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct EngineConfig
{
    public int Width, Height, Fps, BitrateKbps, Codec, BufferSeconds;
    public int SystemAudio, Microphone, SeparateTracks, CaptureCursor;
    public float SystemGain, MicGain;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string MicId;
    public uint GamePid;
    public int MixDiscord, MixOther;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct EngineStats
{
    public int Running, SourceClosed, LastError, SourceWidth, SourceHeight, Codec;
    public long FramesEncoded, FramesDropped, BufferedMs, BufferedBytes;
    public long DroppedLate, DroppedQueue;
    public float SystemPeak, MicPeak;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Encoder;
    public int GameAudio;
}

static class Engine
{
    const string Dll = "sakura_clip_engine.dll";
    [DllImport(Dll)] public static extern int EngineStart(ref EngineConfig cfg, IntPtr hwnd, IntPtr monitor);
    [DllImport(Dll)] public static extern int EngineStop();
    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int EngineSave(string path, int seconds, double cutEnd, StringBuilder layout, int cch, out long startedAgo);
    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int EngineScreenshot(string path, IntPtr monitor, int maxWidth, int jpeg);
    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int EngineCut(string src, string dst, long[] ranges, int parts, float[]? gains, int n, string thumb);
    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int EngineMonitorShot(string path, IntPtr monitor, int maxWidth);
    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int EnginePlayerOpen(string path);
    [DllImport(Dll)] public static extern int EnginePlayerClose();
    [DllImport(Dll)] public static extern int EnginePlayerSet(float[] gains, int n, float volume);
    [DllImport(Dll)] public static extern int EnginePlayerLevels([Out] float[] levels, int n);
    [DllImport(Dll)] public static extern int EnginePlayerPlay(long pos);
    [DllImport(Dll)] public static extern int EnginePlayerPause();
    [DllImport(Dll)] public static extern int EnginePlayerSync(long pos, out long audio);
    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int EngineVideoOpen(string path, out int w, out int h, out long dur);
    [DllImport(Dll)] public static extern int EngineVideoClose();
    [DllImport(Dll)] public static extern int EngineVideoPlay(int on);
    [DllImport(Dll)] public static extern int EngineVideoSeek(long t);
    [DllImport(Dll)] public static extern int EngineVideoSize(int w, int h);
    [DllImport(Dll)] public static extern int EngineVideoState(out long pos, out int ended, out int serial, out int w, out int h);
    [DllImport(Dll)] public static extern int EngineVideoFrame(IntPtr dst, int stride, int w, int h);
    [DllImport(Dll)] public static extern int EngineLook([Out] byte[] px, int cb, float x, float y, float w, float h);
    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int EngineMontage([In] MontagePiece[] pieces, int n, ref MontageConfig cfg, string dst, string thumb);
    [DllImport(Dll)] public static extern int EngineMontageState(out long done, out long total, out int piece);
    [DllImport(Dll)] public static extern int EngineMontageCancel();
    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int EngineProbe(string path, int image, string? jpg, out int w, out int h, out long dur, out int audio);
    [DllImport(Dll)] public static extern int EngineGame(uint pid);
    [DllImport(Dll)] public static extern int EngineSwap(IntPtr monitor);
    [DllImport(Dll)] public static extern int EngineGetStats(out EngineStats stats);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern int EngineListMics(StringBuilder buf, int cch);

    public static (string Id, string Name)[] Mics()
    {
        var sb = new StringBuilder(32768);
        if (EngineListMics(sb, sb.Capacity) < 0) return [];
        var lines = sb.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return Array.ConvertAll(lines, l => { var p = l.Split('\t'); return (p[0], p.Length > 1 ? p[1] : p[0]); });
    }
}

[StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; public readonly int W => R - L; public readonly int H => B - T; }

static class Win32
{
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] public struct PLACEMENT { public int Length, Flags, Show, MinX, MinY, MaxX, MaxY; public RECT Normal; }
    [DllImport("user32.dll")] public static extern bool GetWindowPlacement(IntPtr h, ref PLACEMENT p);
    [DllImport("user32.dll")] public static extern bool SetWindowPlacement(IntPtr h, ref PLACEMENT p);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern IntPtr SetWindowLongPtrW(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(System.Drawing.Point p, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int cb);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT v, int cb);
    // Видимые границы окна: именно эту область отдаёт захват
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    // Игра заняла экран целиком в полноэкранном режиме: поверх неё обычные окна могут быть не видны
    public static bool FullScreenGame => SHQueryUserNotificationState(out int s) == 0 && s == 3;
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Screen, Work; public int Flags; }
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFO i);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    delegate bool MonitorProc(IntPtr m, IntPtr dc, IntPtr r, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc p, IntPtr l);
    // Экраны в их нынешнем разрешении: Windows Forms и WPF узнают о смене режима с опозданием
    public static List<(IntPtr Handle, RECT Screen, RECT Work)> Monitors()
    {
        var r = new List<(IntPtr, RECT, RECT)>(); EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) => { var i = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() }; if (GetMonitorInfoW(m, ref i)) r.Add((m, i.Screen, i.Work)); return true; }, IntPtr.Zero); return r;
    }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int c, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string device, int mode, byte[] dm);
    // Обычное разрешение экрана: игра может на время включить другое
    public static (int W, int H)? NativeSize(string device)
    {
        var d = new byte[220]; BitConverter.TryWriteBytes(d.AsSpan(68), (ushort)220); if (!EnumDisplaySettingsW(device, -2, d)) return null;
        int w = BitConverter.ToInt32(d, 172), h = BitConverter.ToInt32(d, 176); return w >= 640 && h >= 360 ? (w, h) : null;
    }
    public static RECT Bounds(IntPtr h) { if (DwmGetWindowAttribute(h, 9, out RECT r, 16) != 0) GetClientRect(h, out r); return r; }
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder s, ref int n);

    // Работает и для защищённых античитом процессов: нужны только ограниченные права на чтение имени
    public static string? ProcessPath(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        try { var sb = new StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageNameW(h, 0, sb, ref n) ? sb.ToString() : null; }
        finally { CloseHandle(h); }
    }

    // Окна, которым нельзя становиться активными. Windows спрашивает перед каждой активацией в этом потоке, ответ 1 запрещает её
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookExW(int id, HookProc p, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    static readonly HashSet<IntPtr> passive = []; static IntPtr cbt;
    static readonly HookProc guard = (code, w, l) => code is 5 or 9 && passive.Contains(w) ? 1 : CallNextHookEx(cbt, code, w, l);   // HCBT_ACTIVATE, HCBT_SETFOCUS
    public static void NeverActivate(IntPtr h, bool on = true)
    {
        if (on) passive.Add(h); else passive.Remove(h);
        if (cbt == IntPtr.Zero && (cbt = SetWindowsHookExW(5, guard, IntPtr.Zero, GetCurrentThreadId())) == IntPtr.Zero) Log.Write("Запрет активации уведомлений не включился: " + Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }
    [StructLayout(LayoutKind.Sequential)] public struct RAWKEYBOARD { public uint Type, Size; public IntPtr Device, WParam; public ushort MakeCode, Flags, Reserved, VKey; public uint Message, Extra; }
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint cb);
    [DllImport("user32.dll")] public static extern uint GetRawInputData(IntPtr h, uint cmd, out RAWKEYBOARD d, ref uint cb, uint header);
}
