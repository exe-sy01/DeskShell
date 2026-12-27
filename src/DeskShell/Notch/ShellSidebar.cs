using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DeskShell.Services;
using DeskShell.WindowManagement;
using ManagedShell.AppBar;

namespace DeskShell.Notch;

internal sealed class ShellSidebar : Window
{
    static ShellSidebar? _active;
    readonly AppBarScreen _screen;
    readonly bool _right;
    readonly Action<string> _open;
    readonly StackPanel _body = new();
    StackPanel _windows = new();
    readonly TextBlock _track = UI.Label("No active player", 15, true);
    readonly TextBlock _artist = UI.Label("", 12, brush: UI.Dim);
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    string? _signature;
    bool _closed;
    static AutoTiler Tiler => App.Instance.Tiler;

    internal static void Toggle(AppBarScreen screen, bool right, Action<string> open)
    {
        var same = _active?._screen.HMonitor == screen.HMonitor && _active._right == right;
        _active?.Close();
        if (same || App.SensitiveHidden || GameMode.Active) return;
        _active = new(screen, right, open);
        _active.Show();
    }

    internal static void Dismiss(AppBarScreen screen)
    {
        if (_active?._screen.HMonitor == screen.HMonitor) _active.Close();
    }

    internal ShellSidebar(AppBarScreen screen, bool right, Action<string> open)
    {
        _screen = screen;
        _right = right;
        _open = open;
        Title = right ? "Media and controls" : "Windows and tiling";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = Topmost = true;
        ShowInTaskbar = false;
        Background = Brushes.Transparent;
        Left = Top = -20000;
        ThemeManager.Use(Resources);
        var scale = WmNative.ScaleFor(screen.HMonitor);
        var area = screen.WorkingArea;
        var top = Math.Max(area.Top, screen.Bounds.Top + (int)Math.Round(App.Settings.TopBarHeight * scale));
        Width = Math.Min(388, area.Width / scale - 20);
        Height = Math.Max(120, (area.Bottom - top) / scale - 20);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        var close = UI.Round("\uE711", 30, Close, "Close sidebar");
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(UI.Label(Title, 21, true, font: UI.Display));
        DockPanel.SetDock(header, Dock.Top);
        var slide = new TranslateTransform();
        Content = new Border
        {
            Background = UI.Background, BorderBrush = UI.CardEdge, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(24), Padding = new Thickness(16), RenderTransform = slide,
            Child = new DockPanel { Children = { header, new ScrollViewer { Content = _body,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } } }
        };
        if (right) BuildControls(); else { BuildWindows(); _timer.Tick += Tick; }
        SourceInitialized += (_, _) =>
        {
            var w = (int)Math.Round(Width * scale);
            var margin = (int)Math.Round(10 * scale);
            WmNative.SetWindowPos(new WindowInteropHelper(this).Handle, WmNative.HWND_TOPMOST,
                right ? area.Right - w - margin : area.Left + margin, top + margin, w,
                (int)Math.Round(Height * scale), WmNative.SWP_NOACTIVATE);
        };
        Loaded += (_, _) =>
        {
            if (SystemParameters.ClientAreaAnimation)
                slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(right ? Width : -Width, 0,
                    TimeSpan.FromMilliseconds(190)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            if (right)
            {
                App.Instance.Media.Changed += MediaChanged;
                MediaChanged();
            }
            else _timer.Start();
        };
        Deactivated += (_, _) => { if (!_closed) Close(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closing += (_, _) => _closed = true;
        Closed += (_, _) =>
        {
            if (_active == this) _active = null;
            _timer.Stop();
            App.Instance.Media.Changed -= MediaChanged;
            ThemeManager.Release(Resources);
        };
    }

    void Launch(Action action) { Close(); action(); }
    void Page(string id) => Launch(() => _open(id));

    void Card(string glyph, string name, UIElement content)
    {
        var box = UI.CardBox(glyph, name, content);
        box.Margin = new Thickness(0, 0, 0, 12);
        _body.Children.Add(box);
    }

    static WrapPanel Row(params Button[] buttons)
    {
        var row = new WrapPanel();
        foreach (var b in buttons) { b.Margin = new Thickness(0, 3, 6, 3); row.Children.Add(b); }
        return row;
    }

    void BuildWindows()
    {
        _body.Children.Clear();
        var s = App.Settings;
        var error = UI.Label("", 12, brush: UI.Accent);
        error.Visibility = Visibility.Collapsed;
        void Change(bool on, bool master)
        {
            if (!App.Instance.SetTiling(on, master)) { error.Visibility = Visibility.Visible; error.Text = "Could not save tiling settings."; return; }
            BuildWindows();
        }
        var controls = new StackPanel();
        var examples = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 4, 0, 8) };
        foreach (var mode in new[] { "Off", "Balanced", "Master" })
        {
            bool selected = mode == (!Tiler.Enabled ? "Off" : s.TileMaster ? "Master" : "Balanced");
            var tiles = mode == "Off"
                ? new WmNative.RECT[] { new(3, 3, 53, 35), new(23, 16, 73, 48) }
                : AutoTiler.Layout(new(0, 0, 76, 51), 4, 3, mode == "Master");
            var diagram = new Canvas { Width = 76, Height = 51 };
            foreach (var tile in tiles)
            {
                var block = new Border { Width = tile.Width, Height = tile.Height, CornerRadius = new CornerRadius(4),
                    Background = selected ? UI.Accent : UI.RaisedHover, BorderBrush = UI.Card, BorderThickness = new Thickness(1) };
                Canvas.SetLeft(block, tile.Left);
                Canvas.SetTop(block, tile.Top);
                diagram.Children.Add(block);
            }
            var label = UI.Label(mode, 12, true, selected ? UI.Accent : UI.Text);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var choice = new Button { Template = UI.Bare(), Cursor = Cursors.Hand,
                Content = new StackPanel { Children = { diagram, label } }, ToolTip = mode };
            System.Windows.Automation.AutomationProperties.SetName(choice, mode);
            choice.Click += (_, _) => Change(mode != "Off", mode == "Off" ? s.TileMaster : mode == "Master");
            examples.Children.Add(choice);
        }
        controls.Children.Add(examples);
        var hint = UI.Label(Tiler.Enabled ? "Drag to float a window. Use the star to put it first." :
            "Choose a layout to tile resizable windows on each monitor.", 12, brush: UI.Dim);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 7, 0, 4);
        controls.Children.Add(hint);
        if (Tiler.Enabled) controls.Children.Add(Row(UI.Pill("Retile all", () => { Tiler.Reset(); RefreshWindows(); }, "\uE72C")));
        controls.Children.Add(error);
        Card("\uE8A9", "Automatic tiling", controls);
        Card("\uE7C4", App.Settings.IslandOnAllMonitors ? "This display" : "Windows", _windows = new StackPanel());
        Card("\uE71D", "Desktop", Row(
            UI.Pill("Workspace overview", () => Launch(() => App.Instance.Overview.Toggle())),
            UI.Pill("Workspaces", () => Launch(() => App.Instance.ShowWorkflow(WorkflowPage.Workspaces))),
            UI.Pill("Apps", () => Launch(App.Instance.ToggleAppDrawer))));
        _signature = null;
        RefreshWindows();

    }

    void Tick(object? sender, EventArgs e) => RefreshWindows();

    void RefreshWindows()
    {
        var entries = Tiler.Windows().Where(w => !App.Settings.IslandOnAllMonitors || w.Monitor == _screen.HMonitor).ToArray();
        var signature = string.Join("|", entries.Select(w => $"{w.Handle}:{w.Title}:{Tiler.Floating(w)}"));
        if (_signature == signature) return;
        _signature = signature;
        _windows.Children.Clear();
        if (entries.Length == 0) _windows.Children.Add(UI.Label("No eligible windows", 13, brush: UI.Dim));
        foreach (var w in entries)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            if (Tiler.Enabled)
            {
                var floating = Tiler.Floating(w);
                var toggle = UI.Round(floating ? "\uE8A9" : "\uE8A7", 28, () =>
                {
                    Tiler.ToggleFloat(w);
                    RefreshWindows();
                }, floating ? "Tile window" : "Float window");
                DockPanel.SetDock(toggle, Dock.Right);
                row.Children.Add(toggle);
                var first = UI.Round("\uE734", 28, () => { Tiler.Promote(w); RefreshWindows(); }, "Make first tile");
                first.Margin = new Thickness(0, 0, 4, 0);
                DockPanel.SetDock(first, Dock.Right);
                row.Children.Add(first);
            }
            var label = UI.Label(w.Title, 13, brush: Tiler.Floating(w) ? UI.Accent : UI.Text);
            var focus = new Button { Template = UI.Bare(), Content = label, ToolTip = w.Title, Cursor = Cursors.Hand };
            focus.Click += (_, _) => Launch(() => WmNative.Activate(w.Handle));
            row.Children.Add(focus);
            _windows.Children.Add(row);
        }
    }

    void BuildControls()
    {
        var media = App.Instance.Media;
        Card("\uE8D6", "Now playing", new StackPanel { Children = { _track, _artist, Row(
            UI.Round("\uE892", 32, () => _ = media.PreviousAsync(), "Previous"),
            UI.Round("\uE768", 32, () => _ = media.PlayPauseAsync(), "Play or pause", true),
            UI.Round("\uE893", 32, () => _ = media.NextAsync(), "Next"),
            UI.Pill("Player", () => Page("media"))) } });
        var level = AudioService.GetVolume();
        var volume = new Slider { Minimum = 0, Maximum = 100, Value = level ?? 0, IsEnabled = level != null,
            Margin = new Thickness(0, 5, 0, 10), IsMoveToPointEnabled = true };
        var text = UI.Label(level == null ? "No audio output" : $"Volume   {level}%", 14, true);
        volume.ValueChanged += (_, _) =>
        {
            var value = (int)Math.Round(volume.Value);
            AudioService.SetVolume(value);
            text.Text = $"Volume   {value}%";
        };
        var toggles = new WrapPanel();
        void Toggles()
        {
            toggles.Children.Clear();
            if (level != null) toggles.Children.Add(UI.Pill(AudioService.IsMuted() ? "Unmute" : "Mute",
                () => { AudioService.SetMuted(!AudioService.IsMuted()); Toggles(); }));
            if (DoNotDisturb.IsSupported) toggles.Children.Add(UI.Pill("Do not disturb",
                () => { DoNotDisturb.SetOn(!DoNotDisturb.IsOn); Toggles(); }, primary: DoNotDisturb.IsOn));
        }
        Toggles();
        Card("\uE767", "Sound", new StackPanel { Children = { text, volume, toggles } });
        Card("\uE9E9", "Shortcuts", Row(UI.Pill("Quick settings", () => Page("quick")),
            UI.Pill("Notifications", () => Page("notifications")), UI.Pill("Clipboard", () => Page("clipboard")),
            UI.Pill("Settings", () => Launch(App.Instance.ShowSettings))));
        var agenda = new StackPanel();
        foreach (var plan in Planner.Current.Agenda(DateTime.Now).Take(5))
        {
            agenda.Children.Add(UI.Label(plan.Title, 13, true));
            var when = UI.Label(plan.When, 12, brush: UI.Dim);
            when.Margin = new Thickness(0, 1, 0, 8);
            agenda.Children.Add(when);
        }
        if (agenda.Children.Count == 0) agenda.Children.Add(UI.Label("Nothing scheduled", 13, brush: UI.Dim));
        agenda.Children.Add(Row(UI.Pill("Open planner", () => Page("planner"))));
        Card("\uE787", DateTime.Now.ToString("dddd, d MMMM"), agenda);
    }

    void MediaChanged() => Dispatcher.BeginInvoke(async () =>
    {
        if (_closed) return;
        NowPlaying? now;
        try { now = await App.Instance.Media.GetAsync(); }
        catch (Exception ex) { Log.Error("Sidebar media refresh failed", ex); return; }
        if (_closed) return;
        _track.Text = now?.Title ?? "No active player";
        _artist.Text = now?.Byline ?? "";
    });
}
