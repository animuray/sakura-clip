using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using Microsoft.Win32;

namespace SakuraClip;

// Другие папки с видео: старые записи NVIDIA, OBS и прочих программ. Файлы остаются на месте, библиотека их только показывает
public static class Folders
{
    sealed class State { public List<string> Extra { get; set; } = []; public Dictionary<string, string> Games { get; set; } = []; }   // Games: игра для файлов, у которых её не видно из имени
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) }; static readonly object L = new(); static State? state;
    static string FilePath => Path.Combine(Settings.DataDir, "folders.json");
    static State S { get { if (state != null) return state; try { state = JsonSerializer.Deserialize<State>(File.ReadAllText(FilePath)); } catch (Exception e) { if (File.Exists(FilePath)) { Log.Write("Список папок не прочитан: " + e.Message); try { File.Copy(FilePath, FilePath + ".bad", true); } catch { } } } return state ??= new(); } }
    static void Save() { try { var t = FilePath + ".tmp"; File.WriteAllText(t, JsonSerializer.Serialize(S, Json)); File.Move(t, FilePath, true); } catch (Exception e) { Log.Write("Список папок не сохранён: " + e.Message); } }
    static string Norm(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
    static bool Inside(string p, string dir) => (p + "\\").StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    public static List<string> List() { lock (L) return [.. S.Extra]; }
    public static string? Add(string path, string own)   // почему нельзя, или null
    {
        path = Norm(path); own = Norm(own); if (Inside(path, own)) return "Записи из этой папки и так видны";
        lock (L) { if (S.Extra.Any(x => Inside(path, x))) return "Эта папка уже добавлена"; S.Extra.RemoveAll(x => Inside(x, path)); S.Extra.Add(path); Save(); } return null;
    }
    public static void Remove(string path) { lock (L) { S.Extra.Remove(path); Save(); } }

    // Все видео и снимки PNG из этих папок вместе с вложенными. Своя папка записей пропускается
    public static IEnumerable<FileInfo> Files(string own)
    {
        own = Norm(own); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var todo = new Stack<string>(List().Where(Directory.Exists));
        while (todo.Count > 0)
        {
            var d = todo.Pop(); if (Inside(d, own) || !seen.Add(d)) continue; FileInfo[] fs = [];
            try { var i = new DirectoryInfo(d); fs = i.GetFiles(); foreach (var x in i.GetDirectories()) if ((x.Attributes & (FileAttributes.System | FileAttributes.Hidden | FileAttributes.ReparsePoint)) == 0) todo.Push(x.FullName); } catch (Exception e) { Log.Write("Папка не прочитана: " + d + ". " + e.Message); }
            foreach (var f in fs) if (f.Length > 0 && f.Extension.ToLowerInvariant() is ".mp4" or ".png") yield return f;
        }
    }
    static readonly Regex Dated = new(@"^(.*?)[\s\-_]*(?:Screenshot[\s\-_]*)?\d{4}[.\-]\d{2}[.\-]\d{2}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static string Bare(string s) => new([.. s.ToLowerInvariant().Where(char.IsLetterOrDigit)]);
    // Другие программы называют игру по-своему: берём то имя, которое уже есть в библиотеке
    public static string Game(FileInfo f, IEnumerable<string> known)
    {
        lock (L) if (S.Games.TryGetValue(Library.Key(f.FullName), out var set)) return set;
        string Same(string n) => known.FirstOrDefault(k => Bare(k) == Bare(n)) ?? Bare(n) switch { "desktop" => "Экран", "valorant" => "VALORANT", _ => n };
        var m = Dated.Match(f.Name); if (m.Success && m.Groups[1].Value.Trim() is { Length: > 1 } name) return Same(name);
        return known.FirstOrDefault(k => Bare(k) == Bare(f.Directory!.Name)) ?? "Экран";
    }
}

// Сколько вмещает корзина Windows: лишнее она удаляет насовсем и без вопросов
public static class Bin
{
    [StructLayout(LayoutKind.Sequential)] struct INFO { public int Size; public long Bytes, Items; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBinW(string root, ref INFO i);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder name, int cch);
    internal static (long Used, long Max, bool Off)? Of(string root)
    {
        try
        {
            var sb = new StringBuilder(64); if (!GetVolumeNameForVolumeMountPointW(root, sb, 64)) return null; var id = Regex.Match(sb.ToString(), @"\{[^}]+\}").Value;
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + id); if (k?.GetValue("MaxCapacity") is not int mb) return null;
            var i = new INFO { Size = Marshal.SizeOf<INFO>() }; if (SHQueryRecycleBinW(root, ref i) != 0) i.Bytes = 0; return (i.Bytes, (long)mb << 20, k.GetValue("NukeOnDelete") is 1);
        }
        catch { return null; }
    }
    // Что станет с удалёнными файлами, честно
    public static string Note(IEnumerable<(string Path, long Size)> files)
    {
        foreach (var g in files.GroupBy(f => Path.GetPathRoot(Path.GetFullPath(f.Path))!))
        {
            if (Of(g.Key) is not { } b) continue; long sum = g.Sum(f => f.Size); if (b.Off) return $"Корзина для диска {g.Key[..2]} выключена: файлы удалятся насовсем.";
            if (sum > b.Max) return $"Это {Library.Bytes(sum)}, а корзина диска {g.Key[..2]} вмещает {Library.Bytes(b.Max)}. Всё в неё не поместится, часть файлов удалится насовсем.";
            if (b.Used + sum > b.Max) return $"В корзине диска {g.Key[..2]} уже {Library.Bytes(b.Used)} из {Library.Bytes(b.Max)}. Чтобы поместилось новое, Windows насовсем удалит из неё самое старое.";
        }
        return "Из корзины Windows можно будет вернуть.";
    }
}
