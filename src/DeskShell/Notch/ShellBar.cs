using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskShell.Services;

namespace DeskShell.Notch;

/// <summary>Side controls behind the existing clock, notification and Home surfaces.</summary>
internal sealed class ShellBar : Grid
{
    readonly TextBlock _track = UI.Label("Media", 12);
    readonly Ring _cpu = Meter(), _ram = Meter();
    readonly TextBlock _cpuText = UI.Label("", 12, true), _ramText = UI.Label("", 12, true);
    static Ring Meter() => new() { Width = 16, Height = 16, Thickness = 3, TextSize = 0,
        Track = UI.RaisedHover, Margin = new Thickness(0, 0, 5, 0) };
    readonly TextBlock _volume = UI.Label("", 12);
    readonly Button _play;
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
    StatsService? _stats;
    readonly Dictionary<string, Button> _anchors = [];

    Button? _selected;

    internal void SelectPanel(string? id)
    {
        if (_selected != null) ((Border)_selected.Content).Background = Brushes.Transparent;
        _selected = id == null ? null : _anchors.GetValueOrDefault(id);
        if (_selected != null) ((Border)_selected.Content).Background = UI.RaisedHover;
    }

    internal double Anchor(string id)
    {
        if (!_anchors.TryGetValue(id, out var button) || button.ActualWidth == 0) return Width / 2;
        return button.TranslatePoint(new Point(button.ActualWidth / 2, 0), this).X;
    }

    internal ShellBar(double width, double height, double clockWidth, Action<string, double> open, Action play, Action<bool>? sidebar = null)
    {
        Width = width;
        Height = height;
        ClipToBounds = true;
        SetResourceReference(BackgroundProperty, "IslandBrush");
        var room = (width - clockWidth) / 2 - 28;
        var left = Side(HorizontalAlignment.Left);
        var right = Side(HorizontalAlignment.Right);

        StackPanel Side(HorizontalAlignment edge)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            Children.Add(new Viewbox
            {
                HorizontalAlignment = edge, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(9, 0, 9, 0), MaxWidth = Math.Max(1, room),
                StretchDirection = StretchDirection.DownOnly, Child = row
            });
            return row;
        }

        Button Icon(StackPanel row, string glyph, string tip, Action click)
        {
            var button = UI.Round(glyph, 30, click, tip);
            var surface = (Border)button.Content;
            surface.Background = Brushes.Transparent;
            button.MouseLeave += (_, _) => surface.Background = button == _selected ? UI.RaisedHover : Brushes.Transparent;
            button.Margin = new Thickness(2, 0, 2, 0);
            row.Children.Add(button);
            return button;
        }

        Button Chip(StackPanel row, FrameworkElement label, double size, string tip, Action click)
        {
            var box = new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(15),
                Width = size, Height = 30, Padding = new Thickness(10, 0, 10, 0), Child = label };
            var button = new Button { Template = UI.Bare(), Content = box, ToolTip = tip,
                Focusable = false, Cursor = Cursors.Hand, Margin = new Thickness(2, 0, 2, 0) };
            System.Windows.Automation.AutomationProperties.SetName(button, tip);
            button.MouseEnter += (_, _) => box.Background = UI.RaisedHover;
            button.MouseLeave += (_, _) => box.Background = button == _selected ? UI.RaisedHover : Brushes.Transparent;
            button.Click += (_, _) => click();
            row.Children.Add(button);
            return button;
        }

        Button Page(string id, StackPanel row, string glyph, string tip, FrameworkElement? label = null, double size = 0)
        {
            void Click() => open(id, Anchor(id));
            return _anchors[id] = label == null ? Icon(row, glyph, tip, Click) : Chip(row, label, size, tip, Click);
        }

        PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (!_anchors.Any(pair => pair.Key != "apps" && pair.Value.IsMouseOver)) open("", 0);
        };
        if (sidebar != null) Icon(left, "\uE76C", "Windows and tiling", () => sidebar(false));
        left.Children.Add(_anchors["apps"] = UI.Pill("Apps", () => App.Instance.ToggleAppDrawer(), "\uE71D", primary: true));
        if (room >= 275) Icon(left, "\uE721", "Search files", () => App.Instance.OpenFileSearch());
        int slots = room >= 680 ? 9 : room >= 455 ? 5 : 3;
        left.Children.Add(new WorkspaceStrip(slots));
        Icon(left, "\uE7C4", "Workspace overview", () => App.Instance.Overview.Toggle());
        if (room >= 320) Icon(left, "\uE8A9", "Saved workspaces", () => App.Instance.ShowWorkflow(WorkflowPage.Workspaces));
        _play = Icon(left, "\uE768", "Play or pause", play);
        if (room >= 460) Page("media", left, "", "Media controls", _track, Math.Min(300, room - 260 - slots * 29));
        else Page("media", left, "\uE8D6", "Media controls");

        // Keep the clock fixed. Extra groups stay reachable in the tabs menu
        // when there is too little room for another full shortcut.
        var shortcuts = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(shortcuts);
        var tabs = Icon(right, "\uE8F1", "Application tabs", () => App.Instance.OpenCentre(Tool.Tabs));
        var groups = App.Instance.TabGroups;
        async void Recall(Guid id)
        {
            try { await groups.ToggleShortcutAsync(id); }
            catch (Exception ex)
            {
                App.Instance.OpenCentre(Tool.Tabs);
                MessageBox.Show(ex.Message, "Application tabs", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        void RefreshShortcuts()
        {
            shortcuts.Children.Clear();
            var menu = new ContextMenu();
            var manage = new MenuItem { Header = "Manage application tabs" };
            manage.Click += (_, _) => App.Instance.OpenCentre(Tool.Tabs);
            menu.Items.Add(manage);
            var remaining = room - (App.Settings.Island.TelegramNotifications ? 78 : 0) - (room >= 460 ? 530 : room >= 320 ? 325 : 295);
            foreach (var (id, group) in groups.Saved)
            {
                if (string.IsNullOrWhiteSpace(group.Label)) continue;
                var busy = groups.Launching(id);
                var title = busy ? group.Label + "…" : group.Label;
                var item = new MenuItem { Header = title, IsEnabled = !busy };
                item.Click += (_, _) => Recall(id);
                menu.Items.Add(item);
                if (remaining < 70) continue;
                var label = UI.Label(title, 12, true);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.Measure(new Size(double.PositiveInfinity, 30));
                var size = Math.Min(Math.Min(144, remaining - 4), label.DesiredSize.Width + 22);
                var button = Chip(shortcuts, label, size, group.Label, () => Recall(id));
                button.IsEnabled = !busy;
                if (busy) button.ToolTip = "Waiting for application windows";
                ((Border)button.Content).Background = UI.Raised;
                button.MouseLeave += (_, _) => ((Border)button.Content).Background = UI.Raised;
                remaining -= size + 4;
            }
            tabs.ContextMenu = menu;
        }
        Loaded += (_, _) => { groups.ShortcutsChanged += RefreshShortcuts; RefreshShortcuts(); };
        Unloaded += (_, _) => groups.ShortcutsChanged -= RefreshShortcuts;

        if (room >= 460)
        {
            var usage = new StackPanel { Orientation = Orientation.Horizontal };
            _cpuText.Width = 70;
            foreach (var item in new FrameworkElement[] { _cpu, _cpuText, _ram, _ramText }) usage.Children.Add(item);
            Page("system", right, "", "System usage", usage, 201);
        }
        if (room >= 320) Page("planner", right, "\uE787", "Planner");
        Page("tray", right, "\uE70E", "Background apps");
        if (App.Settings.Island.TelegramNotifications)
        {
            var plane = UI.Glyph("\uE724", 14, UI.Text);
            var badge = UI.Label("", 12, true);
            var content = new StackPanel { Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center, Children = { plane, badge } };
            var telegram = Page("telegram", right, "", "Telegram", content, 72);
            void UpdateTelegram()
            {
                var n = TelegramDesktop.Unread;
                badge.Text = n > 99 ? " 99+" : n > 0 ? $" {n}" : "";
                badge.Foreground = UI.Accent;
                telegram.ToolTip = n.HasValue ? $"Telegram · {n:N0} unread" : "Telegram";
            }
            Loaded += (_, _) => { TelegramDesktop.Changed += UpdateTelegram; UpdateTelegram(); };
            Unloaded += (_, _) => TelegramDesktop.Changed -= UpdateTelegram;
        }
        Page("notifications", right, "\uE91C", "Notifications");
        var sound = Page("volume", right, "", "Volume · Scroll to adjust", _volume, 68);
        sound.MouseWheel += (_, e) =>
        {
            if (AudioService.GetVolume() is int value)
                AudioService.SetVolume(value + Math.Sign(e.Delta) * 2);
            UpdateVolume();
            e.Handled = true;
        };
        Page("quick", right, "\uE9E9", "Quick settings");
        Icon(right, "\uE713", "DeskShell settings", () => App.Instance.ShowSettings());

        if (sidebar != null) Icon(right, "\uE76B", "Media and controls", () => sidebar(true));

        _timer.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                if (room >= 460) _stats = new StatsService(withGpu: false, withDisk: false);
                Refresh();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
                _stats?.Dispose();
                _stats = null;
            }
        };
    }

    void Refresh()
    {
        if (_stats?.Sample() is { } s) UpdateUsage(s);
        UpdateVolume();
    }

    internal SystemStats? LastSample { get; private set; }

    internal void UpdateUsage(SystemStats sample)
    {
        LastSample = sample;
        _cpu.Value = sample.Cpu;
        _ram.Value = sample.Ram;
        _cpuText.Text = $"CPU {sample.Cpu:0}%";
        _ramText.Text = $"RAM {sample.Ram:0}%";
    }

    internal void UpdateVolume() => _volume.Text = AudioService.IsMuted() ? "Muted" :
        AudioService.GetVolume() is int value ? $"Vol {value}%" : "Audio";

    internal void UpdateMedia(NowPlaying? now)
    {
        _track.Text = now == null ? "Media" : string.Join("  ·  ", new[] { now.Title, now.Artist }.Where(s => !string.IsNullOrEmpty(s)));
        ((TextBlock)((Border)_play.Content).Child).Text = now?.IsPlaying == true ? "\uE769" : "\uE768";
    }
}
