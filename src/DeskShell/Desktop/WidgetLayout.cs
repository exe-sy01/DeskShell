using System.Drawing;
using System.IO;
using System.Text.Json;
using DeskShell.Services;
using ManagedShell.AppBar;

namespace DeskShell.Desktop;

internal enum WidgetKind { Tile, Target, Window }

internal sealed record WidgetLayout(Guid Id, WidgetKind Kind, string Title, string Target, string Monitor,
    double X, double Y, double Width, double Height, DesktopWindow? Source = null, bool Interactive = false)
{
    public override string ToString() => Title;

    internal Rectangle Bounds(Rectangle area)
    {
        static int Pixels(double part, int total, int min) =>
            (int)Math.Clamp(Math.Round(total * Math.Clamp(part, 0, 1)), Math.Min(min, total), total);
        int w = Pixels(Width, area.Width, 150), h = Pixels(Height, area.Height, 95);
        return new(area.X + Math.Clamp(Pixels(X, area.Width, 0), 0, area.Width - w),
            area.Y + Math.Clamp(Pixels(Y, area.Height, 0), 0, area.Height - h), w, h);
    }

    internal WidgetLayout Place(AppBarScreen screen, Rectangle rect)
    {
        var area = screen.WorkingArea;
        return this with { Monitor = screen.DeviceName, X = (rect.X - area.X) / (double)area.Width,
            Y = (rect.Y - area.Y) / (double)area.Height, Width = rect.Width / (double)area.Width,
            Height = rect.Height / (double)area.Height };
    }
}

internal sealed class WidgetLibrary(string path)
{
    public List<WidgetLayout> Items { get; private set; } = File.Exists(path)
        ? JsonSerializer.Deserialize<List<WidgetLayout>>(File.ReadAllText(path)) ?? throw new InvalidDataException("Invalid widget library.")
        : [];

    public void Save(IEnumerable<WidgetLayout> items)
    {
        var next = items.ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, true);
            Items = next;
        }
        finally { File.Delete(temp); }
    }
}
