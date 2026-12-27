using System.Windows;
using System.Windows.Controls;
using System.IO;
using System.Text.Json;

namespace DeskShell;

public sealed record FloatingLayout(bool Enabled = false, bool Top = false, bool Glass = true, bool Tint = false,
    bool Magnify = true, bool Previews = true, bool Calm = false, int Speed = 100,
    string Islands = "apps,date,cpu,ram", string Order = "")
{
    internal static readonly Dictionary<string, string> Names = new()
    {
        ["apps"] = "Apps", ["date"] = "Date", ["weather"] = "Weather", ["cpu"] = "CPU",
        ["ram"] = "RAM", ["storage"] = "Storage", ["network"] = "Network",
        ["time"] = "Screen time", ["wallpaper"] = "Wallpaper", ["github"] = "GitHub", ["limits"] = "Plan limits"
    };

    internal string[] Ordered => (Order ?? "").Split(',').Concat(Names.Keys).Append("system")
        .Where(k => Names.ContainsKey(k) || k == "system").Distinct().ToArray();
    internal bool Shows(string id) => (Islands ?? "").Split(',').Contains(id);
    internal FloatingLayout Toggle(string id, bool visible) => this with
    {
        Islands = string.Join(',', Names.Keys.Where(k => k == id ? visible : Shows(k)))
    };
    internal FloatingLayout Move(string id, string target)
    {
        var order = Ordered.ToList();
        int index = order.IndexOf(target);
        if (index < 0 || !order.Remove(id)) return this;
        order.Insert(index, id);
        return this with { Order = string.Join(',', order) };
    }
    internal bool Motion => SystemParameters.ClientAreaAnimation && !Calm;
    internal double Duration(double milliseconds) => milliseconds * 100 / Math.Clamp(Speed, 50, 200);
}

public partial class SettingsWindow
{
    FloatingLayout _floating = new();

    void LoadFloating(FloatingLayout layout)
    {
        _floating = layout;
        FloatingOptions.Children.Clear();
        var o = new Options(FloatingOptions);
        o.Heading("Layout and movement", "Drag pins to reorder. Drag an island by its edge or hold Alt while dragging any part of it.");
        o.Choose("Screen edge", layout.Top, v => _floating = _floating with { Top = v }, (false,"Bottom"), (true,"Top"));
        var details = new StackPanel();
        o.Switch("Floating islands", layout.Enabled, v =>
        {
            _floating = _floating with { Enabled = v };
            details.Visibility = v ? Visibility.Visible : Visibility.Collapsed;
        });
        FloatingOptions.Children.Add(details);
        details.Visibility = layout.Enabled ? Visibility.Visible : Visibility.Collapsed;
        var options = new Options(details);
        options.Switch("Translucent glass", layout.Glass, v => _floating = _floating with { Glass = v });
        options.Switch("Tint islands from the Windows wallpaper", layout.Tint, v => _floating = _floating with { Tint = v });
        options.Switch("Magnify apps on hover", layout.Magnify, v => _floating = _floating with { Magnify = v });
        options.Switch("Show draggable window previews", layout.Previews, v => _floating = _floating with { Previews = v });
        options.Switch("Calm mode", layout.Calm, v => _floating = _floating with { Calm = v });
        options.Number("Motion speed", layout.Speed, 50, 200, 10, v => _floating = _floating with { Speed = v }, "%");
        options.Heading("Visible islands", "Choose what to show. System controls keep their own visibility and button order. Weather uses your existing location settings.");
        foreach (var (id, label) in FloatingLayout.Names)
            options.Switch(label, layout.Shows(id), v => _floating = _floating.Toggle(id, v));
        options.Heading("Local data", "GitHub and plan limits read dock-data.json every 30 seconds. Enter your totals or point a local exporter at the file.");
        options.Reset("Open data file", DockData.Edit);
    }
}

internal sealed record DockData(DockData.Activity? Github, DockData.Limit[]? Limits)
{
    internal sealed record Activity(string User, int Contributions);
    internal sealed record Limit(string Name, double Used, double Total);
    static string FileName => Path.Combine(Settings.Folder, "dock-data.json");
    internal static DockData? Read(string path)
    {
        try
        {
            if (new FileInfo(path) is not { Exists: true, Length: <= 65536 }) return null;
            return JsonSerializer.Deserialize<DockData>(File.ReadAllText(path), JsonSerializerOptions.Web);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
    internal static DockData? Load() => Read(FileName);
    internal string? Contributions => Github is { User.Length: > 0 and <= 39, Contributions: >= 0 } g
        ? $"{g.User} · {g.Contributions:N0}" : null;
    internal string[] Usage => (Limits ?? []).Where(l => l is { Name.Length: > 0 and <= 40, Total: > 0, Used: >= 0 }
        && double.IsFinite(l.Used / l.Total)).Take(12).Select(l => $"{l.Name} · {l.Used / l.Total:P0}").ToArray();

    internal static void Edit()
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            if (!File.Exists(FileName))
            {
                using var file = File.Open(FileName, FileMode.CreateNew, FileAccess.Write);
                JsonSerializer.Serialize(file, new DockData(new("", 0), [new("", 0, 100)]),
                    new JsonSerializerOptions(JsonSerializerOptions.Web) { WriteIndented = true });
            }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"))
                { ArgumentList = { FileName } });
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "DeskShell dock"); }
    }
}
