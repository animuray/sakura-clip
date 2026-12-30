using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SakuraClip;

// За какое время показывать записи. «Сегодня» и «7 дней» считаются от текущего дня, программа может не закрываться неделями
public sealed record Period(int Back, DateTime From = default, DateTime To = default)
{
    public static readonly Period All = new(0), Today = new(1), Yesterday = new(2), Week = new(7), Month = new(30);
    public static Period Days(DateTime a, DateTime b) => a <= b ? new(-1, a.Date, b.Date) : new(-1, b.Date, a.Date);
    public bool Any => Back == 0;
    public (DateTime From, DateTime To) Span => Back switch { 0 => (DateTime.MinValue, DateTime.MaxValue.Date), -1 => (From, To), 2 => (DateTime.Today.AddDays(-1), DateTime.Today.AddDays(-1)), _ => (DateTime.Today.AddDays(1 - Back), DateTime.Today) };
    public bool Has(DateTime d) { var (a, b) = Span; return d.Date >= a && d.Date <= b; }
    public string Name => Back switch { 0 => "Всё время", 1 => "Сегодня", 2 => "Вчера", 7 => "7 дней", 30 => "30 дней", _ => Range(From, To) };
    static string Range(DateTime a, DateTime b)
    {
        string y = b.Year != DateTime.Today.Year || a.Year != b.Year ? " yyyy" : "";
        return a == b ? a.ToString("d MMMM" + y) : a.Month == b.Month && a.Year == b.Year ? $"{a.Day}–{b.ToString("d MMMM" + y)}" : $"{a.ToString("d MMM" + y)} – {b.ToString("d MMM" + y)}";
    }
}

// Выбор даты: готовые промежутки и календарь, где подсвечены дни с записями
public sealed class DayPicker : Border
{
    readonly HashSet<DateTime> days; readonly Grid grid = new(); readonly TextBlock title = new(); readonly StackPanel quick = new(); readonly Button prev, next; readonly DateTime first;
    DateTime month; DateTime? start; Period now;
    public event Action<Period, bool>? Picked;   // второе значение: выбор закончен, можно закрывать
    Brush B(string k) => (Brush)Application.Current.FindResource(k);
    static Style St(string k) => (Style)Application.Current.FindResource(k);

    public DayPicker(IEnumerable<DateTime> with, Period chosen)
    {
        days = with.Select(d => d.Date).ToHashSet(); now = chosen; var last = days.Count > 0 ? days.Max() : DateTime.Today; first = days.Count > 0 ? days.Min() : DateTime.Today;
        var at = chosen.Back == -1 ? chosen.To : last; month = new(at.Year, at.Month, 1);
        Background = B("Solid"); BorderBrush = B("LineStrong"); BorderThickness = new(1); CornerRadius = new(14); Padding = new(12); System.Windows.Documents.TextElement.SetForeground(this, B("Ink")); System.Windows.Documents.TextElement.SetFontFamily(this, (FontFamily)Application.Current.FindResource("Ui"));
        prev = Arrow("ILeft", "Прошлый месяц", -1); next = Arrow("IRight", "Следующий месяц", 1);
        title.FontSize = 14; title.FontWeight = FontWeights.SemiBold; title.Foreground = B("Strong"); title.HorizontalAlignment = HorizontalAlignment.Center; title.VerticalAlignment = VerticalAlignment.Center;
        var head = new DockPanel { Margin = new(0, 0, 0, 6) }; DockPanel.SetDock(prev, Dock.Left); DockPanel.SetDock(next, Dock.Right); head.Children.Add(prev); head.Children.Add(next); head.Children.Add(title);
        for (int i = 0; i < 7; i++) grid.ColumnDefinitions.Add(new() { Width = new(36) }); for (int i = 0; i < 7; i++) grid.RowDefinitions.Add(new() { Height = new(i == 0 ? 22 : 34) });
        var cal = new StackPanel { Margin = new(12, 0, 0, 0) }; cal.Children.Add(head); cal.Children.Add(grid); cal.Children.Add(new TextBlock { Text = "Щёлкни два дня подряд, чтобы выбрать промежуток", FontSize = 11.5, Foreground = B("Faint"), TextWrapping = TextWrapping.Wrap, Width = 252, TextAlignment = TextAlignment.Center, Margin = new(0, 8, 0, 0) });
        var row = new StackPanel { Orientation = Orientation.Horizontal }; quick.Width = 112; row.Children.Add(quick); row.Children.Add(new Border { Width = 1, Background = B("Line"), Margin = new(12, 0, 0, 0) }); row.Children.Add(cal); Child = row; Draw();
    }
    Button Arrow(string icon, string tip, int d) { var b = new Button { Style = St("Ghost"), ToolTip = tip, Content = new Viewbox { Width = 16, Height = 16, Child = new Path { Style = St("Icon"), Data = (Geometry)Application.Current.FindResource(icon) } } }; System.Windows.Automation.AutomationProperties.SetName(b, tip); b.Click += (_, _) => { month = month.AddMonths(d); Draw(); }; return b; }
    void Draw()
    {
        quick.Children.Clear();
        foreach (var p in new[] { Period.All, Period.Today, Period.Yesterday, Period.Week, Period.Month })
        {
            bool on = p.Back == now.Back; var b = new Button { Style = St("Ghost"), Content = p.Name, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new(10, 8, 10, 8), Margin = new(0, 0, 0, 2), Background = on ? B("AccentSoft") : Brushes.Transparent, Foreground = B(on ? "Strong" : "Ink") };
            b.Click += (_, _) => { now = p; Picked?.Invoke(p, true); }; quick.Children.Add(b);
        }
        title.Text = Cap(month.ToString("MMMM yyyy")); prev.IsEnabled = month > new DateTime(first.Year, first.Month, 1); next.IsEnabled = month < new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        grid.Children.Clear(); var names = new[] { "Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс" };
        for (int i = 0; i < 7; i++) { var t = new TextBlock { Text = names[i], FontSize = 11.5, Foreground = B("Faint"), HorizontalAlignment = HorizontalAlignment.Center }; Grid.SetColumn(t, i); grid.Children.Add(t); }
        int shift = ((int)month.DayOfWeek + 6) % 7; var (a, z) = now.Any ? (DateTime.MaxValue, DateTime.MinValue) : now.Span;
        for (int d = 1; d <= DateTime.DaysInMonth(month.Year, month.Month); d++)
        {
            var day = month.AddDays(d - 1); bool has = days.Contains(day), on = day >= a && day <= z, edge = on && now.Back == -1 && (day == a || day == z);
            var c = new Grid(); c.Children.Add(new TextBlock { Text = d.ToString(), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 0, 3) });
            if (has) c.Children.Add(new Ellipse { Width = 4, Height = 4, Fill = edge ? Brushes.White : B("Accent"), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 0, 0, 1) });
            var b = new Button { Style = St("Ghost"), Content = c, Padding = new(0), Margin = new(1), HorizontalContentAlignment = HorizontalAlignment.Stretch, IsEnabled = day <= DateTime.Today, Foreground = B(edge ? "Strong" : has ? "Strong" : "Faint"), Background = edge ? B("Accent") : on ? B("AccentSoft") : Brushes.Transparent, FontWeight = has ? FontWeights.SemiBold : FontWeights.Normal };
            c.Height = 28; System.Windows.Automation.AutomationProperties.SetName(b, day.ToString("d MMMM yyyy") + (has ? ", есть записи" : "")); b.Click += (_, _) => Pick(day);
            Grid.SetColumn(b, (shift + d - 1) % 7); Grid.SetRow(b, 1 + (shift + d - 1) / 7); grid.Children.Add(b);
        }
    }
    static string Cap(string s) => char.ToUpper(s[0]) + s[1..];
    // первый щелчок показывает один день, второй по другому дню делает промежуток
    internal void Pick(DateTime day)
    {
        bool second = start is { } s0 && s0 != day; now = second ? Period.Days(start!.Value, day) : Period.Days(day, day); start = second ? null : day; Draw(); Picked?.Invoke(now, second);
    }
}
