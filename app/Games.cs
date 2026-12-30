using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SakuraClip;

public sealed record GameWindow(IntPtr Hwnd, uint Pid, string Name, string Exe, long Area);

// Игра = видимое окно программы из папки игр (Steam, Riot, Epic и т. д.) или добавленной вручную
static class Games
{
    static readonly Regex Folder = new(@"\\(?:steamapps\\common|Riot Games|Epic Games|XboxGames|GOG Galaxy\\Games|GOG Games|Ubisoft Game Launcher\\games|EA Games|Origin Games|Rockstar Games|Battle\.net Games)\\([^\\]+)\\", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Skip = new(@"^(steam|steamwebhelper|steamservice|gameoverlayui.*|wallpaper(32|64|service.*)|riot ?client.*|leagueclient.*|epicgameslauncher|epicwebhelper|unitycrashhandler.*|crash.*|.*crashreport.*|.*launcher.*|launcher|eac.*|easyanticheat.*|beservice.*|.*_be|vgtray|vgc|galaxyclient.*|uplay.*|upc|socialclub.*|playgtav|vc_?redist.*|dxsetup|unins.*|setup|.*webhelper|cefprocess|soundpad|obs64|blender.*|vroidstudio|sfm|hammer.*|krita|aseprite|tmodloaderserver|steamvr|vrmonitor|vrserver)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Dictionary<uint, (string? Path, DateTime At)> Paths = [];

    static string? PathOf(uint pid)
    {
        if (Paths.TryGetValue(pid, out var c) && DateTime.UtcNow - c.At < TimeSpan.FromSeconds(30)) return c.Path;
        if (Paths.Count > 500) Paths.Clear();
        var p = Win32.ProcessPath(pid);
        Paths[pid] = (p, DateTime.UtcNow);
        return p;
    }

    public static string? NameFor(string exe, Settings s)
    {
        if (s.NotGames.Contains(exe, StringComparer.OrdinalIgnoreCase)) return null;
        var m = Folder.Match(exe);
        if (s.ExtraGames.Contains(exe, StringComparer.OrdinalIgnoreCase)) return m.Success ? Named(exe, m) : Title(exe);
        if (!m.Success || Skip.IsMatch(Path.GetFileNameWithoutExtension(exe))) return null;
        return Named(exe, m);
    }
    static string Named(string exe, Match m) => exe.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) ? SteamInfo.NameFor(m.Groups[1].Value) ?? m.Groups[1].Value : m.Groups[1].Value;
    static string Title(string exe)
    {
        try { var d = FileVersionInfo.GetVersionInfo(exe).FileDescription; if (!string.IsNullOrWhiteSpace(d)) return d.Trim(); } catch { }
        return Path.GetFileNameWithoutExtension(exe);
    }

    public static bool Usable(IntPtr h, out long area)
    {
        area = 0;
        if (!Win32.IsWindow(h) || !Win32.IsWindowVisible(h) || Win32.GetWindow(h, 4) != IntPtr.Zero) return false;   // 4 = владелец
        if (Win32.DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return false;
        if (Win32.IsIconic(h)) { area = 1; return true; }
        Win32.GetClientRect(h, out var r); area = (long)r.W * r.H;
        return r.W >= 640 && r.H >= 360;
    }

    public static List<GameWindow> Find(Settings s)
    {
        var list = new List<GameWindow>();
        Win32.EnumWindows((h, _) =>
        {
            if (Usable(h, out long area))
            {
                Win32.GetWindowThreadProcessId(h, out uint pid);
                var exe = PathOf(pid);
                if (exe != null && NameFor(exe, s) is { } name) list.Add(new(h, pid, name, exe, area));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    // Окна обычных программ: для кнопки «Добавить игру»
    public static List<(string Title, string Exe)> Candidates(Settings s)
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var r = new List<(string, string)>();
        Win32.EnumWindows((h, l) =>
        {
            if (Usable(h, out _))
            {
                Win32.GetWindowThreadProcessId(h, out uint pid);
                var exe = PathOf(pid);
                if (exe != null && pid != Environment.ProcessId && !exe.StartsWith(win, StringComparison.OrdinalIgnoreCase) && NameFor(exe, s) == null && seen.Add(exe)) r.Add((Title(exe), exe));
            }
            return true;
        }, IntPtr.Zero);
        return r;
    }
}
