using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace SakuraClip;

// Альбом хранит только ссылки на клипы: файлы остаются на месте, один клип может быть в нескольких альбомах
public sealed class Album { public string Id { get; set; } = Guid.NewGuid().ToString("N"); public string Name { get; set; } = ""; public List<string> Items { get; set; } = []; }

public static class Albums
{
    static readonly object L = new(); static List<Album>? all;
    static string File_ => Path.Combine(Settings.DataDir, "albums.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    static List<Album> A { get { if (all != null) return all; try { all = JsonSerializer.Deserialize<List<Album>>(File.ReadAllText(File_)); } catch (Exception e) { if (File.Exists(File_)) { Log.Write("Альбомы не прочитаны: " + e.Message); try { File.Copy(File_, File_ + ".bad", true); } catch { } } } return all ??= []; } }
    static void Save() { try { var t = File_ + ".tmp"; File.WriteAllText(t, JsonSerializer.Serialize(A, Json)); File.Move(t, File_, true); } catch (Exception e) { Log.Write("Альбомы не сохранены: " + e.Message); } }

    public static List<Album> List() { lock (L) return [.. A]; }
    public static Album? Get(string? id) { lock (L) return A.FirstOrDefault(a => a.Id == id); }
    public static bool Taken(string name, Album? except = null) { lock (L) return A.Any(a => a != except && a.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)); }
    public static Album Create(string name) { lock (L) { var a = new Album { Name = name }; A.Add(a); Save(); return a; } }
    public static void Rename(Album a, string name) { lock (L) { a.Name = name; Save(); } }
    public static void Delete(Album a) { lock (L) { A.Remove(a); Save(); } }
    public static void Set(Album a, IEnumerable<string> keys, bool on) { lock (L) { foreach (var k in keys) { a.Items.Remove(k); if (on) a.Items.Add(k); } Save(); } }
    public static bool Has(Album a, string key) { lock (L) return a.Items.Contains(key); }
    public static void Drop(string key) { lock (L) { bool c = false; foreach (var a in A) c |= a.Items.Remove(key); if (c) Save(); } }
}
