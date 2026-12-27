using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using DeskShell.Services;
using DeskShell.Tiles;
using ManagedShell.Common.Helpers;
using ManagedShell.WindowsTray;
using Windows.System.Power;

namespace DeskShell;

/// <summary>One per dock. No listeners or polling while the dock is hidden.</summary>
internal sealed class DockSystemPanel : StackPanel
{
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    readonly Popup _popup = new() { Placement = PlacementMode.Top, AllowsTransparency = true, StaysOpen = false, VerticalOffset = -8 };
    readonly DockLayout _style;
    readonly Func<List<NotifyIcon>> _trayIcons;
    readonly Button? _clock, _battery, _network, _volume;
    readonly TextBlock _time = new() { TextAlignment = TextAlignment.Center, FontSize = 12, Margin = new Thickness(8, 0, 8, 0) };
    long _nextStatus;

    internal bool IsFlyoutOpen => _popup.IsOpen;

    public DockSystemPanel(Settings settings, Func<List<NotifyIcon>> trayIcons)
    {
        Orientation = Orientation.Horizontal;
        _style = settings.DockStyle;
        if (settings.Floating.Top) { _popup.Placement = PlacementMode.Bottom; _popup.VerticalOffset = 8; }
        _trayIcons = trayIcons;
        if (!_style.ShowSystem) return;
        foreach (var id in settings.DockControls.Distinct())
        {
            switch (id)
            {
                case "tray":
                    Add(id, "\uE70E", "Background apps", ShowTray);
                    break;
                case "network":
                    _network = Add(id, "\uE701", "Network", _ => OpenNetworks());
                    break;
                case "volume":
                    _volume = Add(id, "\uE767", "Volume", ShowVolume);
                    _volume.PreviewMouseWheel += (_, e) =>
                    {
                        e.Handled = true;
                        if (AudioService.GetVolume() is not int value) return;
                        AudioService.SetVolume(value + Math.Sign(e.Delta) * 2);
                        UpdateVolume();
                    };
                    _volume.PreviewMouseRightButtonUp += (_, e) =>
                    {
                        e.Handled = true;
                        AudioService.SetMuted(!AudioService.IsMuted());
                        UpdateVolume();
                    };
                    break;
                case "battery":
                    _battery = Add(id, "\uE83F", "Battery", _ => SystemToggles.OpenSettings("powersleep"));
                    break;
                case "notifications":
                    Add(id, "\uEA8F", "Notifications", _ => ShellHelper.ShowNotificationCenter());
                    break;
                case "darkmode":
                    var mode = Add(id, "", "Light and dark mode", SwitchMode);
                    ModeButton.Attach(mode, (TextBlock)mode.Content);
                    break;
                case "clock":
                    _clock = Add(id, "", "Clock and calendar", ShowCalendar);
                    _clock.Content = _time;
                    _clock.Width = double.NaN;
                    _clock.MinWidth = _style.ClockSeconds ? 80 : 62;
                    break;
                case "desktop":
                    Add(id, "\uE7F4", "Show or restore desktop", _ => ToggleDesktop());
                    break;
                case "bluetooth":
                    Add(id, "\uE702", "Bluetooth settings", _ => SystemToggles.OpenSettings("bluetooth"));
                    break;
                case "settings":
                    Add(id, "\uE713", "Dock settings", _ => App.Instance.ShowDockSettings());
                    break;
            }
        }

        _timer.Tick += (_, _) => Refresh();
        _popup.Closed += (_, _) =>
        {
            _popup.Child = null;
            _popup.PlacementTarget = null;
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _nextStatus = 0;
                Refresh();
            }
            else
            {
                _timer.Stop();
                _popup.IsOpen = false;
            }
        };
        if (_battery != null) UpdateBattery();
        if (_clock != null) UpdateClock(DateTime.Now);
    }

    Button Add(string id, string glyph, string label, Action<Button> click)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 16 };
        icon.SetResourceReference(StyleProperty, "Icon");
        var button = new Button { Tag = id, ToolTip = label, Content = icon, Focusable = false };
        button.SetResourceReference(StyleProperty, "GhostButton");
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => click(button);
        Children.Add(button);
        return button;
    }

    void Refresh()
    {
        var now = DateTime.Now;
        var status = _network != null || _battery != null || _volume != null;
        if (_clock != null) UpdateClock(now);
        if (status && Environment.TickCount64 >= _nextStatus)
        {
            _nextStatus = Environment.TickCount64 + 4500;
            if (_volume != null) UpdateVolume();
            if (_battery != null) UpdateBattery();
            if (_network != null)
            {
                var name = SystemToggles.ConnectionName();
                ((TextBlock)_network.Content).Text = name switch
                {
                    "Ethernet" => "\uE839", "" or "Not connected" => "\uE774", _ => "\uE701"
                };
                _network.ToolTip = string.IsNullOrEmpty(name) ? "Network" : name;
            }
        }
        if (_clock == null && !status) return;
        var seconds = _clock != null && _style.ClockSeconds ? 1 : status ? 5 : 60;
        _timer.Interval = TimeSpan.FromMilliseconds((seconds - now.Second % seconds) * 1000 - now.Millisecond + 20);
        _timer.Start();
    }

    async void SwitchMode(Button anchor)
    {
        var message = await ModeButton.ToggleAsync();
        if (message == null || !IsVisible || _popup.IsOpen) return;
        var note = new TextBlock { Text = message };
        Flyout(anchor, note);
        await Task.Delay(3200);
        if (_popup.Child is Border frame && frame.Child == note) _popup.IsOpen = false;
    }

    void UpdateClock(DateTime now)
    {
        var text = now.ToString(_style.ClockSeconds ? "T" : "t");
        if (_style.ShowDate) text += "\n" + now.ToString("d MMM");
        if (_time.Text == text) return;
        _time.Text = text;
        _clock!.ToolTip = now.ToString("D");
    }

    void UpdateBattery()
    {
        var state = PowerManager.BatteryStatus;
        _battery!.Visibility = state == BatteryStatus.NotPresent ? Visibility.Collapsed : Visibility.Visible;
        if (state == BatteryStatus.NotPresent) return;
        var percent = PowerManager.RemainingChargePercent;
        var charging = state == BatteryStatus.Charging;
        var glyph = percent >= 100 ? (charging ? 0xEA93 : 0xE83F) : (charging ? 0xE85A : 0xE850) + Math.Max(0, percent / 10);
        ((TextBlock)_battery.Content).Text = char.ConvertFromUtf32(glyph);
        _battery.ToolTip = $"Battery {percent}% · {state}";
    }

    void UpdateVolume()
    {
        var level = AudioService.GetVolume();
        var muted = AudioService.IsMuted();
        ((TextBlock)_volume!.Content).Text = muted || level is null or 0 ? "\uE74F" :
            level < 34 ? "\uE993" : level < 67 ? "\uE994" : "\uE995";
        _volume.ToolTip = level == null ? "No audio output" :
            $"{(muted ? "Muted" : "Volume")} · {level}%\nScroll to adjust · Right-click to toggle mute";
    }

    void Flyout(Button anchor, UIElement content)
    {
        var frame = new Border { Child = content, CornerRadius = new CornerRadius(14), Padding = new Thickness(12), BorderThickness = new Thickness(1) };
        frame.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        frame.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        frame.SetResourceReference(Border.BackgroundProperty, "MenuBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
        _popup.PlacementTarget = anchor;
        _popup.Child = frame;
        _popup.IsOpen = true;
    }

    void ShowTray(Button anchor)
    {
        void Close() => _popup.IsOpen = false;
        var icons = _trayIcons();
        if (icons.Count == 0)
        {
            Flyout(anchor, new TextBlock { Text = App.Instance.WindowsTaskbarVisible ?
                "Tray apps are on the Windows taskbar." : "No background apps." });
            return;
        }
        var grid = new TrayGrid(Close, Close) { ItemsSource = icons, Width = Math.Min(6, icons.Count) * 42 };
        Flyout(anchor, new ScrollViewer { Content = grid, MaxHeight = 252, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }

    void ShowCalendar(Button anchor)
    {
        if (App.Instance.CreateTile("calendar") is not CalendarTile calendar) return;
        calendar.Width = 272;
        calendar.OnOpened();
        calendar.Unloaded += (_, _) => calendar.OnClosed();
        Flyout(anchor, calendar);
    }

    void ShowVolume(Button anchor)
    {
        var stack = new StackPanel { Width = 240 };
        var value = AudioService.GetVolume();
        var label = new TextBlock { Text = value == null ? "No audio output" : $"Volume · {value}%" };
        stack.Children.Add(label);
        var slider = new Slider { Maximum = 100, Value = value ?? 0, IsEnabled = value != null,
            Margin = new Thickness(0, 10, 0, 12), IsMoveToPointEnabled = true };
        slider.SetResourceReference(StyleProperty, "FlatSlider");
        AutomationProperties.SetName(slider, "Volume");
        slider.ValueChanged += (_, e) =>
        {
            var percent = (int)Math.Round(e.NewValue);
            AudioService.SetVolume(percent);
            label.Text = $"Volume · {percent}%";
            UpdateVolume();
        };
        stack.Children.Add(slider);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        Button ActionButton(string title, string glyph)
        {
            var button = new Button { Content = title, Tag = glyph, Margin = new Thickness(0, 0, 6, 0) };
            button.SetResourceReference(StyleProperty, "PillButton");
            actions.Children.Add(button);
            return button;
        }
        var mute = ActionButton(AudioService.IsMuted() ? "Unmute" : "Mute", "\uE74F");
        mute.IsEnabled = value != null;
        mute.Click += (_, _) =>
        {
            AudioService.SetMuted(!AudioService.IsMuted());
            mute.Content = AudioService.IsMuted() ? "Unmute" : "Mute";
            UpdateVolume();
        };
        ActionButton("Sound settings", "\uE713").Click += (_, _) =>
        {
            _popup.IsOpen = false;
            SystemToggles.OpenSettings("sound");
        };
        stack.Children.Add(actions);
        Flyout(anchor, stack);
    }

    static void OpenNetworks()
    {
        try { Process.Start(new ProcessStartInfo("ms-availablenetworks:") { UseShellExecute = true }); }
        catch { SystemToggles.OpenSettings("network"); }
    }

    static void ToggleDesktop()
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
            shell.ToggleDesktop();
        }
        catch (Exception ex) { Log.Error("Could not toggle the desktop", ex); }
    }
}
