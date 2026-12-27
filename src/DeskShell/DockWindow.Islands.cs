using System.IO;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskShell.Services;
using Microsoft.Win32;
using Rectangle = System.Drawing.Rectangle;

namespace DeskShell;

public partial class DockWindow
{
    readonly Dictionary<string, Border> _islands = [];
    readonly Dictionary<string, TextBlock> _labels = [];
    readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal };
    readonly DispatcherTimer _refresh = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    StatsService? _stats;
    long _nextSlow, _nextWeather, _bytes, _sampleTime;
    Color? _tint;
    bool _disposed, _busy;

    void BuildIslands(FloatingLayout layout)
    {
        DockRow.Children.Clear();
        DockRow.HorizontalAlignment = HorizontalAlignment.Center;
        DockRow.Children.Add(new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = _strip });
        _islands["system"] = SystemPill;
        if (layout.Shows("apps") || !FloatingLayout.Names.Keys.Any(layout.Shows)) _islands["apps"] = Pill;
        foreach (var (key, name) in FloatingLayout.Names)
        {
            if (key == "apps" || !layout.Shows(key)) continue;
            var text = _labels[key] = new TextBlock { Text = "…", FontSize = 14, FontWeight = FontWeights.SemiBold,
                MaxWidth = 126, TextTrimming = TextTrimming.CharacterEllipsis };
            var line = new TextBlock { Text = name, FontSize = 11, Opacity = .8 };
            line.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
            var button = new Button { Style = (Style)FindResource("GhostButton"), ToolTip = name,
                Width = double.NaN, Height = 44, MinWidth = 60,
                Content = new StackPanel { Margin = new Thickness(6,0,6,0), Children = { line, text } } };
            button.Click += (_, _) => IslandClick(key);
            _islands[key] = new Border { Height = 52, Child = button, CornerRadius = new CornerRadius(15),
                BorderThickness = new Thickness(1), Padding = new Thickness(6,0,6,0) };
        }
        foreach (var (key, border) in _islands)
        {
            border.Margin = new Thickness(4,0,4,0);
            if (key != "apps") border.SizeChanged += (_, _) => FitIslands(DockRow.LayoutTransform.Value.M11);
            IslandInput(border, key);
        }
        OrderIslands();
        PaintIslands();
        ThemeManager.Changed += PaintIslands;
        _refresh.Tick += (_, _) => RefreshIslands();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && !_disposed)
            {
                RefreshIslands();
                if (_labels.Count > 0 || layout.Tint) _refresh.Start();
            }
            else _refresh.Stop();
        };
    }

    void IslandClick(string id)
    {
        switch (id)
        {
            case "storage": App.Instance.OpenCentre(Tool.Storage); break;
            case "network": ToolsMenu.WindowsSettings("network"); break;
            case "wallpaper": ToolsMenu.WindowsSettings("personalization-background"); break;
            case "github": case "limits": DockData.Edit(); break;
            case "time": App.Instance.DockPage("screentime", Screen.HMonitor); break;
            case "weather":
                if (string.IsNullOrWhiteSpace(App.Settings.WeatherCity)) App.Instance.ShowSettings();
                else App.Instance.DockPage("weather", Screen.HMonitor);
                break;
            case "date": App.Instance.ToggleHome(); break;
            default: App.Instance.OpenTaskManager(); break;
        }
    }

    internal void OrderIslands()
    {
        _strip.Children.Clear();
        foreach (var key in App.Settings.Floating.Ordered)
            if (_islands.TryGetValue(key, out var border)) _strip.Children.Add(border);
    }

    void FitIslands(double scale)
    {
        if (ActualWidth <= 0 || scale <= 0) return;
        var fixedWidth = _islands.Values.Where(b => b != Pill && b.Visibility == Visibility.Visible).Sum(b => b.ActualWidth + 8);
        // Give the app scroller a minimum viewport. The outer Viewbox handles exceptionally narrow monitors.
        Pill.MaxWidth = Math.Max(230, (ActualWidth - 16) / scale - fixedWidth - 8);
    }

    void PaintIslands()
    {
        var theme = ThemeManager.Current;
        var colour = ThemePalette.Mix(theme.Background, _tint ?? theme.Raised, _tint == null ? .18 : .24);
        var glass = App.Settings.Floating.Glass;
        Brush fill = glass ? new LinearGradientBrush(
            ThemePalette.Mix(colour, theme.Text, .08) with { A = 233 }, colour with { A = 201 }, 90)
            : new SolidColorBrush(colour with { A = 255 });
        var rim = new SolidColorBrush(theme.Text with { A = glass ? (byte)49 : (byte)25 });
        foreach (var b in _islands.Values) { b.Background = fill; b.BorderBrush = rim; }
    }

    void Label(string id, string value, string? hint = null)
    {
        if (!_labels.TryGetValue(id, out var label)) return;
        if (label.Text != value) label.Text = value;
        if (hint != null) _islands[id].Child.SetValue(ToolTipProperty, hint);
    }

    async void RefreshIslands()
    {
        if (_busy || _disposed || App.Private) return;
        _busy = true;
        try
        {
            var now = Environment.TickCount64;
            Label("date", DateTime.Today.ToString("ddd d MMM"));
            if (_labels.ContainsKey("time")) Label("time", ScreenTime.Format(ScreenTime.TodaySeconds));
            if (_labels.ContainsKey("cpu") || _labels.ContainsKey("ram"))
            {
                var s = (_stats ??= new StatsService(false)).Sample();
                Label("cpu", $"{s.Cpu:0}%");
                Label("ram", $"{s.Ram:0}%", $"{s.RamUsedGb:0.0} / {s.RamTotalGb:0.0} GB");
            }
            if (_labels.ContainsKey("network"))
            {
                var bytes = await Task.Run(Traffic);
                if (_disposed) return;
                var rate = 1000d * (bytes - _bytes) / Math.Max(1, now - _sampleTime);
                Label("network", bytes < 0 ? "Offline" : _sampleTime == 0 || _bytes < 0 || rate < 0 ? "Connected"
                    : rate >= 1048576 ? $"{rate/1048576:0.0} MB/s" : $"{rate/1024:0} KB/s", "Total upload and download");
                _bytes = bytes; _sampleTime = now;
            }
            if (now >= _nextSlow)
            {
                _nextSlow = now + 30000;
                if (_labels.ContainsKey("storage"))
                {
                    var disk = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
                    Label("storage", $"{disk.AvailableFreeSpace/1073741824d:N0} GB", $"Free space on {disk.Name}");
                }
                if (_labels.ContainsKey("github") || _labels.ContainsKey("limits"))
                {
                    var data = await Task.Run(DockData.Load);
                    if (_disposed) return;
                    Label("github", data?.Contributions ?? "Set up", "Local contribution total · Click to edit");
                    var usage = data?.Usage ?? [];
                    Label("limits", usage.FirstOrDefault() ?? "Set up", usage.Length > 0 ? string.Join("\n", usage) : "Click to edit local plan totals");
                }
                if (_labels.ContainsKey("wallpaper") || App.Settings.Floating.Tint)
                {
                    var (name, tint) = await Task.Run(WallpaperSample);
                    if (_disposed) return;
                    Label("wallpaper", name, "Windows background settings");
                    if (App.Settings.Floating.Tint && _tint != tint) { _tint = tint; PaintIslands(); }
                }
            }
            if (_labels.ContainsKey("weather") && now >= _nextWeather && IsVisible && !App.Private)
            {
                _nextWeather = now + 900000;
                var (weather, error) = await WeatherService.GetAsync(App.Settings.WeatherCity, App.Settings.Fahrenheit);
                if (_disposed) return;
                if (weather == null) Label("weather", string.IsNullOrWhiteSpace(App.Settings.WeatherCity) ? "Set city" : "Unavailable", error);
                else Label("weather", $"{weather.Temperature:0}°{(weather.Fahrenheit ? "F" : "C")}", $"{weather.Place} · {weather.Condition}");
            }
        }
        catch (Exception ex) { Log.Error("Dock status update failed", ex); }
        finally { _busy = false; }
    }

    static long Traffic()
    {
        try
        {
            var active = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
                n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)).ToArray();
            return active.Length == 0 ? -1 : active.Select(n => n.GetIPStatistics()).Sum(s => s.BytesReceived + s.BytesSent);
        }
        catch (NetworkInformationException) { return -1; }
    }

    static (string, Color?) WallpaperSample()
    {
        try
        {
            var path = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", "") as string;
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\"))
                return ("Background", null);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(path);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.DecodePixelWidth = bitmap.DecodePixelHeight = 8;
            bitmap.EndInit();
            var pixels = new byte[192];
            new FormatConvertedBitmap(bitmap, PixelFormats.Rgb24, null, 0).CopyPixels(pixels, 24, 0);
            byte Channel(int offset) => (byte)Enumerable.Range(0,64).Average(i => pixels[3*i+offset]);
            return (Path.GetFileNameWithoutExtension(path), Color.FromRgb(Channel(0), Channel(1), Channel(2)));
        }
        catch { return ("Background", null); }
    }

    bool HasOverlap()
    {
        if (App.Fullscreen == null || !IsLoaded) return false;
        // Hidden windows retain their last arranged layout. Use physical coordinates throughout.
        var dpi = WindowManagement.WmNative.ScaleFor(Screen.HMonitor);
        var screen = Screen.Bounds;
        var top = App.Settings.Floating.Top ? screen.Top : screen.Bottom - (int)Math.Round(ActualHeight * dpi);
        foreach (var pill in _islands.Count == 0 ? new[] { Pill, SystemPill } : _islands.Values.ToArray())
        {
            if (pill.Visibility != Visibility.Visible || pill.ActualWidth <= 0) continue;
            var r = pill.TransformToAncestor(this).TransformBounds(new Rect(pill.RenderSize));
            var area = Rectangle.FromLTRB(screen.Left + (int)(r.Left*dpi), top + (int)(r.Top*dpi),
                screen.Left + (int)Math.Ceiling(r.Right*dpi), top + (int)Math.Ceiling(r.Bottom*dpi));
            if (App.Fullscreen.Frames.Any(area.IntersectsWith)) return true;
        }
        return false;
    }

    void StopIslands()
    {
        _disposed = true;
        ThemeManager.Changed -= PaintIslands;
        _refresh.Stop();
        _stats?.Dispose();
    }
}
