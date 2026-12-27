using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskShell.Services;

namespace DeskShell.Notch;

public sealed partial class NotchWindow
{
    readonly Border _flyout = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(16, 10, 16, 16) };
    readonly Dictionary<string, NotchPage> _compactPages = [];
    NotchPage? _compact;
    double _anchor;
    internal bool IsShellBar => _bar != null;
    internal double AppsAnchor => _bar?.Anchor("apps") ?? 0;

    internal static double PanelLeft(double barWidth, double anchor, double width)
    {
        double inset = Math.Min(Ear, Math.Max(0, (barWidth - width) / 2));
        return Math.Clamp(anchor - width / 2, inset, Math.Max(inset, barWidth - width - inset));
    }

    void OpenBarPanel(string id, double anchor)
    {
        if (_bar == null || App.SensitiveHidden) return;
        if (id.Length == 0) { Collapse(false); return; }
        _hoverTimer.Stop();
        _leaveTimer.Stop();
        if (_expanded && _compact?.Id == id) { Collapse(); return; }
        if (_tabDraft != null) EndTabEdit();
        _colours.IsOpen = false;
        if (_inPop) EndPop(false);
        _anchor = anchor;
        _expanded = true;
        if (!_compactPages.TryGetValue(id, out var page))
            _compactPages[id] = page = id switch
            {
                "quick" => new QuickSettingsPage(_context, compact: true),
                "telegram" => new NotificationsPage(_context, compact: true, telegram: true),
                "notifications" => new NotificationsPage(_context, compact: true),
                "tray" => new TrayPage(_context),
                _ => new BarSummary(_context, id, _bar)
            };
        _compact = page;
        _bar.SelectPanel(id);
        _panel.Visibility = Visibility.Collapsed;
        _flyout.Child = null;
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var dismiss = UI.Round("\uE711", 26, () => Collapse(), "Close");
        DockPanel.SetDock(dismiss, Dock.Right);
        header.Children.Add(dismiss);
        var more = UI.Round("\uE8A7", 26, () => ShowTab(id switch { "volume" => "quick", "telegram" => "notifications", _ => id }), "Open full panel");
        more.Margin = new Thickness(0, 0, 6, 0);
        DockPanel.SetDock(more, Dock.Right);
        header.Children.Add(more);
        header.Children.Add(UI.Label(page.Title, 15, true));
        DockPanel.SetDock(header, Dock.Top);
        var stack = new DockPanel { Children = { header } };
        // Cached page views can only belong to one visual parent.
        if (page.View is FrameworkElement { Parent: Panel parent }) parent.Children.Remove(page.View);
        stack.Children.Add(page.View);
        _flyout.Child = stack;
        _flyout.Width = Math.Min(_bar.Width - 2 * Ear, id switch
        {
            "quick" => 418, "telegram" or "notifications" => 440, "volume" => 308, _ => 364
        });
        _flyout.Height = id switch
        {
            "media" => 168, "volume" => 120, "system" => 180, "planner" => 242,
            "quick" => 310, "telegram" or "notifications" => 328, _ => 246
        };
        _flyout.Visibility = Visibility.Visible;
        BeginAnimation(ProgressProperty, null);
        Progress = 0;
        SetSize(true);
        page.Refresh();
        _tickTimer.Start();
        AnimateTo(ProgressProperty, 1, 190);
        TakeFocus();
    }

    void ClearFlyout()
    {
        _compact = null;
        _bar?.SelectPanel(null);
        _flyout.Visibility = Visibility.Collapsed;
        _flyout.Child = null;
    }

    void LayoutBar(double progress, double pop)
    {
        if (_bar == null) return;
        double p = Math.Clamp(progress, 0, 1), m = Math.Clamp(pop, 0, 1);
        double reveal = m + p * (1 - m);
        _body.Visibility = reveal > 0 ? Visibility.Visible : Visibility.Hidden;
        var panel = _compact == null ? (FrameworkElement)_panel : _flyout;
        var width = 48 + (PopW - 48) * m;
        width += (panel.Width - width) * p;
        var height = PopH * m + (panel.Height - PopH * m) * p;
        double left = PanelLeft(_winW, _anchor, width);
        var ear = Math.Min(Ear, height / 2);
        var radius = Math.Min(20, height / 2);
        _outline.Resize(left - ear, width, height, ear, radius);
        if (!_drawerOpen || _expanded)
            _glowWin.SetContour(_bar.Width, left - ear, width, height, ear, radius);
        _pop.Opacity = Math.Clamp((m - .35) / .5, 0, 1) * (1 - p);
        panel.Opacity = Math.Clamp((p - .3) / .55, 0, 1);
    }
}

internal sealed class BarSummary(NotchContext context, string id, ShellBar bar) : NotchPage(context)
{
    public override string Id => id;
    public override string Title => id switch
    {
        "media" => "Now playing", "volume" => "Volume", "planner" => "Agenda", _ => "System usage"
    };
    public override string Glyph => "";
    readonly StackPanel _content = new();
    readonly TextBlock _track = UI.Label("", 14, true), _artist = UI.Label("", 12, brush: UI.Dim);
    readonly Image _art = new() { Width = 52, Height = 52, Margin = new Thickness(0, 0, 12, 0) };
    readonly Slider _slider = new() { Minimum = 0, Maximum = 100, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _percent = UI.Label("", 13, true);
    bool _reading;

    protected override UIElement Build()
    {
        if (id == "media")
        {
            _content.Children.Add(new DockPanel { Children = { _art, new StackPanel { VerticalAlignment = VerticalAlignment.Center,
                Children = { _track, _artist } } } });
            _content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0), Children =
                {
                    UI.Round("\uE892", 32, () => _ = Context.Media.PreviousAsync(), "Previous"),
                    UI.Round("\uE768", 34, () => _ = Context.Media.PlayPauseAsync(), "Play or pause", true),
                    UI.Round("\uE893", 32, () => _ = Context.Media.NextAsync(), "Next")
                } });
        }
        if (id == "volume")
        {
            var mute = UI.Round("\uE767", 30, () => { AudioService.SetMuted(!AudioService.IsMuted()); Refresh(); }, "Toggle mute");
            _slider.Margin = new Thickness(10, 0, 10, 0);
            _slider.ValueChanged += (_, _) =>
            {
                if (_reading) return;
                AudioService.SetVolume((int)Math.Round(_slider.Value));
                _percent.Text = $"{_slider.Value:0}%";
                bar.UpdateVolume();
            };
            DockPanel.SetDock(_percent, Dock.Right);
            _content.Children.Add(new DockPanel { Children = { mute, _percent, _slider } });
        }
        return id == "planner" ? new ScrollViewer { Content = _content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } : _content;
    }

    public override void Tick()
    {
        if (id != "planner") Refresh();
    }

    public override async void Refresh()
    {
        if (_reading) return;
        if (id == "media")
        {
            _reading = true;
            try
            {
                var now = await Context.Media.GetAsync();
                _track.Text = now?.Title ?? "Nothing playing";
                _artist.Text = now?.Byline ?? "";
                _art.Source = now?.Art;
                _art.Visibility = now?.Art == null ? Visibility.Collapsed : Visibility.Visible;
            }
            catch (Exception ex) { Log.Error("Media preview failed", ex); }
            finally { _reading = false; }
        }
        else if (id == "volume" && !_slider.IsMouseCaptureWithin)
        {
            _reading = true;
            var level = AudioService.GetVolume();
            _slider.IsEnabled = level.HasValue;
            _slider.Value = level ?? 0;
            _percent.Text = level == null ? "Offline" : AudioService.IsMuted() ? "Muted" : $"{level}%";
            _reading = false;
            bar.UpdateVolume();
        }
        else if (id == "planner")
        {
            _content.Children.Clear();
            foreach (var entry in Planner.Current.Agenda(DateTime.Now).Take(8))
            {
                _content.Children.Add(UI.Label(entry.Title, 13, true));
                var when = UI.Label(entry.When, 12, brush: UI.Dim);
                when.Margin = new Thickness(0, 2, 0, 10);
                _content.Children.Add(when);
            }
            if (_content.Children.Count == 0) _content.Children.Add(UI.Label("Nothing scheduled", 13, brush: UI.Dim));
        }
        else if (id == "system" && bar.LastSample is { } stats)
        {
            _content.Children.Clear();
            foreach (var (name, value) in new[] { ("CPU", stats.Cpu), ($"Memory   {stats.RamUsedGb:0.0} / {stats.RamTotalGb:0.0} GB", stats.Ram) })
            {
                _content.Children.Add(UI.Label($"{name}     {value:0}%", 13, true));
                _content.Children.Add(new ProgressBar { Value = value, Height = 5, Margin = new Thickness(0, 6, 0, 14),
                    Foreground = UI.Accent, Background = UI.Raised });
            }
        }
    }
}
