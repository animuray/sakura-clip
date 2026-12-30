using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SakuraClip;

// Свой профиль. Имя, пара слов о себе, аватар и шапка лежат рядом с программой и никуда не отправляются
public sealed class Profile
{
    public string Name { get; set; } = "";
    public string About { get; set; } = "";

    static string Dir => Path.Combine(Settings.DataDir, "profile");
    static string File_ => Path.Combine(Dir, "profile.json");
    static string AvatarFile => Path.Combine(Dir, "avatar.png");
    static string BannerFile => Path.Combine(Dir, "banner.png");
    static Profile? me;
    public static Profile Me { get { if (me != null) return me; try { me = JsonSerializer.Deserialize<Profile>(File.ReadAllText(File_)); } catch { } me ??= new(); if (string.IsNullOrWhiteSpace(me.Name)) me.Name = Environment.UserName; return me; } }
    public void Save() { try { Directory.CreateDirectory(Dir); var t = File_ + ".tmp"; File.WriteAllText(t, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) })); File.Move(t, File_, true); } catch (Exception e) { Log.Write("Профиль не сохранён: " + e.Message); } }

    public static bool HasAvatar => File.Exists(AvatarFile);
    public static bool HasBanner => File.Exists(BannerFile);
    public static void SetAvatar(BitmapSource? b) { if (b == null) File.Delete(AvatarFile); else SavePng(b, AvatarFile); }
    public static void SetBanner(BitmapSource? b) { if (b == null) File.Delete(BannerFile); else SavePng(b, BannerFile); }
    public static void SavePng(BitmapSource b, string path) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); var t = path + ".tmp"; using (var s = File.Create(t)) e.Save(s); File.Move(t, path, true); }

    // Круглый аватар; без своей картинки рисуется цветок Sakura
    public static ImageSource Avatar(int size)
    {
        var img = HasAvatar ? Library.Thumb(AvatarFile, size) : null; var d = new DrawingGroup { ClipGeometry = new EllipseGeometry(new Point(50, 50), 50, 50) };
        if (img != null) d.Children.Add(new ImageDrawing(img, new Rect(0, 0, 100, 100)));
        else
        {
            d.Children.Add(new GeometryDrawing(new LinearGradientBrush(Color.FromRgb(0x3B, 0x5B, 0xFD), Color.FromRgb(0x1B, 0x1F, 0x4B), 60), null, new RectangleGeometry(new Rect(0, 0, 100, 100))));
            d.Children.Add(new ImageDrawing((ImageSource)Application.Current.FindResource("Logo"), new Rect(20, 20, 60, 60)));
        }
        RenderOptions.SetBitmapScalingMode(d, BitmapScalingMode.HighQuality); var r = new DrawingImage(d); r.Freeze(); return r;
    }
    // Шапка: своя, иначе картинка самой любимой игры из Steam
    public static ImageSource? Banner()
    {
        if (HasBanner) return Library.Thumb(BannerFile, 0);
        foreach (var (n, _) in Stats.Games) if (SteamInfo.Hero(n) is { } f) return Library.Thumb(f, 1920);
        return null;
    }
}
