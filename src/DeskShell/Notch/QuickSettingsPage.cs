using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DeskShell.Services;
using DeskShell.WindowManagement;
using Windows.Devices.Radios;

namespace DeskShell.Notch;

sealed class QuickSettingsPage(NotchContext c, bool compact = false) : NotchPage(c)
{
    public override string Id => "quick";
    public override string Title => "Quick settings";
    public override string Glyph => "\uE713";
    readonly StackPanel _left = new(), _right = new(), _devices = new();
    readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly TextBlock _status = UI.Label("", 11.5, brush: UI.Dim);
    int? _brightness;
    bool _reading, _writing, _outputs;
    long _lastLight;
    string? _signature;

    static StackPanel Line(params UIElement[] parts)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0,0,0,8) };
        foreach (var part in parts) line.Children.Add(part);
        return line;
    }

    protected override UIElement Build()
    {
        if (compact)
        {
            Draw(null, null, null, null, false, [], []);
            return new ScrollViewer { Content = _left, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
        var root = new DockPanel();
        root.Children.Add(new Border { Width = 362, Padding = new(12,10,4,5), Margin = new(0,0,12,0),
            CornerRadius = new(16), Background = UI.Card, Child = _left });
        _right.Children.Add(Line(UI.Pill("App mixer", () => Select(false)), UI.Pill("Outputs", () => Select(true)),
            UI.Pill("Voicemeeter", () => Context.ShowTab("voicemeeter"))));
        _right.Children.Add(_status);
        _scroll.Content = _devices;
        _scroll.Margin = new(0,5,0,0);
        var mixer = new DockPanel();
        DockPanel.SetDock(_right, Dock.Top);
        mixer.Children.Add(_right);
        mixer.Children.Add(_scroll);
        root.Children.Add(mixer);
        Draw(null, null, null, null, false, [], []);
        return root;
    }

    void Select(bool outputs)
    {
        _outputs = outputs;
        _scroll.ScrollToTop();
        Refresh();
    }

    void Settings(string page) { Context.Collapse(); ToolsMenu.WindowsSettings(page); }

    public override void Refresh()
    {
        _signature = null;
        _lastLight = 0;
        Tick();
    }

    public override void Tick()
    {
        if (_reading || _writing || App.SensitiveHidden || Mouse.LeftButton == MouseButtonState.Pressed) return;
        _ = Read();
    }

    async Task Read()
    {
        _reading = true;
        try
        {
            Radio? wifi = null, bluetooth = null;
            try
            {
                var radios = await Radio.GetRadiosAsync();
                wifi = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
                bluetooth = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            }
            catch { /* Show links when the radios are inaccessible. */ }
            if (_lastLight == 0 || Environment.TickCount64 - _lastLight > 15000)
            {
                _lastLight = Environment.TickCount64;
                _ = ReadBrightness();
            }
            var data = await Task.Run(() => (compact ? new List<AudioDevice>() : AudioService.GetOutputDevices(), compact ? new List<OutputAudio>() : AudioService.GetOutputsWithApps(),
                AudioService.GetVolume(), AudioService.IsMuted()));
            if (_writing || App.SensitiveHidden || Mouse.LeftButton == MouseButtonState.Pressed) return;
            var (devices, sessions, volume, muted) = data;
            Guid? mode = PowerModes.Current();
            var signature = $"{wifi?.State}|{bluetooth?.State}|{SystemToggles.ConnectionName()}|{mode}|{volume}|{muted}|{_brightness}|{_outputs}|" +
                string.Join("|", devices) + string.Join("|", sessions.SelectMany(s => s.Apps.Select(a => $"{s.Name}:{a.ProcessId}:{a.Name}:{a.Muted}:{a.Volume}:{a.Sessions.Count}")));
            if (signature == _signature) return;
            _signature = signature;
            Draw(wifi, bluetooth, mode, volume, muted, devices, sessions);
        }
        catch { _status.Text = "Device unavailable. Open Windows sound settings."; }
        finally { _reading = false; }
    }

    bool _lightBusy;
    async Task ReadBrightness()
    {
        if (_lightBusy) return;
        _lightBusy = true;
        try { _brightness = await BrightnessService.GetAsync(); }
        catch { _brightness = null; }
        finally { _lightBusy = false; }
    }

    async Task Change(Func<Task> action, string fallback)
    {
        if (_writing || App.SensitiveHidden) return;
        _writing = true;
        try { await action(); }
        catch { Settings(fallback); }
        finally { _writing = false; Refresh(); }
    }

    Button Wireless(string name, Radio? radio, string page)
    {
        var state = radio?.State;
        bool on = state == RadioState.On;
        string label = state is RadioState.On or RadioState.Off ? on ? "on" : "off" : "settings";
        return UI.Pill($"{name} · {label}", () =>
        {
            if (radio == null || state is not (RadioState.On or RadioState.Off)) { Settings(page); return; }
            _ = Change(async () =>
            {
                if (await Radio.RequestAccessAsync() == RadioAccessStatus.Allowed)
                {
                    await SystemToggles.SetAsync(radio, !on);
                    if (radio.State == (on ? RadioState.Off : RadioState.On)) return;
                }
                Settings(page);
            }, page);
        }, primary: on);
    }

    internal void Draw(Radio? wifi, Radio? bluetooth, Guid? power, int? volume, bool muted,
        List<AudioDevice> devices, List<OutputAudio> sessions)
    {
        _left.Children.Clear();
        _left.Children.Add(Line(Wireless("Wi-Fi", wifi, "network-wifi"), Wireless("Bluetooth", bluetooth, "bluetooth"),
            UI.Round("\uE701", 28, () => Settings("network-status"), SystemToggles.ConnectionName()),
            UI.Round("\uE702", 28, () => Settings("bluetooth"), "Bluetooth devices")));
        _left.Children.Add(volume is int level ? Level("Output", level, v => AudioService.SetVolume(v), muted,
            () => { AudioService.SetMuted(!muted); Refresh(); }) : Line(UI.Pill("No output · Sound settings", () => Settings("sound"))));
        _left.Children.Add(_brightness is int light ? Level("Brightness", light, v =>
        {
            _ = Change(async () =>
            {
                await BrightnessService.SetAsync(v);
                _brightness = await BrightnessService.GetAsync();
                if (_brightness == null || Math.Abs(_brightness.Value - v) > 5) Settings("display");
            }, "display");
        }) : Line(UI.Pill("Brightness · Display settings", () => Settings("display"), "\uE706")));
        _left.Children.Add(power == null ? Line(UI.Pill("Power settings", () => Settings("powersleep"))) :
            Line(PowerModes.Choices.Select(choice => UI.Pill(choice.Name, () =>
            {
                if (!PowerModes.Set(choice.Id)) Settings("powersleep");
                Refresh();
            }, primary: power == choice.Id)).ToArray()));
        _left.Children.Add(Line(UI.Pill("Night light", () => Settings("nightlight")), UI.Pill("Cast", Cast),
            UI.Pill("Pick colour", Pick, "\uE790")));
        _left.Children.Add(Line(UI.Pill("Tray", () => Context.ShowTab("tray"), "\uE9F5"),
            UI.Pill("Sound", () => Settings("sound")), UI.Pill("Display", () => Settings("display"))));

        if (compact) return;
        _devices.Children.Clear();
        _status.Text = _outputs ? "Choose the default output for apps and calls" :
            devices.FirstOrDefault(d => d.IsDefault) is { } deviceDefault ? $"Default · {deviceDefault.Name}" : "No default sound output";
        if (_outputs)
        {
            foreach (var device in devices)
            {
                var text = UI.Label(device.Name, 12.5, device.IsDefault, device.IsDefault ? UI.Accent : UI.Text);
                var line = new DockPanel { Children = { UI.Glyph(device.IsDefault ? "\uE73E" : "\uE767"), text } };
                text.Margin = new(10,0,0,0);
                var button = new Button { Template = UI.Bare(), Content = new Border { Child = line, Background = UI.Card,
                    CornerRadius = new(10), Padding = new(10) }, Margin = new(0,0,4,5), ToolTip = device.Name, Cursor = Cursors.Hand };
                button.Click += (_, _) =>
                {
                    if (!AudioService.SetDefaultOutput(device.Id)) Settings("sound");
                    Refresh();
                };
                _devices.Children.Add(button);
            }
        }
        else foreach (var session in sessions.Where(o => o.Apps.Count > 0))
        {
            _devices.Children.Add(UI.Label(session.Name, 11, true, UI.Dim));
            foreach (var app in session.Apps)
                _devices.Children.Add(Level(app.Name, (int)Math.Round(app.Volume * 100), v => AudioService.SetAppVolume(app, v / 100f),
                    app.Muted, () => { AudioService.SetAppMuted(app, !app.Muted); Refresh(); }));
        }
        if (_devices.Children.Count == 0)
            _devices.Children.Add(UI.Pill(_outputs ? "Find audio devices" : "No apps · Windows mixer", () => Settings(_outputs ? "sound" : "apps-volume")));
    }

    UIElement Level(string name, int initial, Action<int> set, bool muted = false, Action? toggle = null)
    {
        var row = new DockPanel { Margin = new(0,0,8,7), Height = 31 };
        var label = UI.Label(name, 12.5, true);
        label.Width = 95;
        label.ToolTip = name;
        label.Margin = new(8,0,4,0);
        var value = UI.Label(initial + "%", 12, brush: UI.Dim);
        value.Width = 42;
        value.TextAlignment = TextAlignment.Right;
        DockPanel.SetDock(value, Dock.Right);
        row.Children.Add(value);
        row.Children.Add(UI.Round(toggle == null ? "\uE706" : muted ? "\uE74F" : "\uE767", 28, toggle ?? (() => Settings("display")),
            toggle == null ? "All supported displays" : (muted ? "Unmute " : "Mute ") + name, muted));
        row.Children.Add(label);
        var slider = new Slider { Maximum = 100, Value = initial, IsMoveToPointEnabled = true,
            VerticalAlignment = VerticalAlignment.Center, Foreground = UI.Accent, IsSnapToTickEnabled = true };
        slider.SetResourceReference(FrameworkElement.StyleProperty, "FlatSlider");
        System.Windows.Automation.AutomationProperties.SetName(slider, name);
        bool pending = false;
        void Commit()
        {
            if (!pending || App.SensitiveHidden) return;
            pending = false;
            set((int)slider.Value);
            _signature = null;
        }
        slider.ValueChanged += (_, _) =>
        {
            pending = true;
            value.Text = $"{slider.Value:0}%";
            if (Mouse.LeftButton != MouseButtonState.Pressed) Commit();
        };
        slider.AddHandler(Mouse.MouseUpEvent, new MouseButtonEventHandler((_, _) => Commit()), true);
        slider.LostMouseCapture += (_, _) => Commit();
        row.Children.Add(slider);
        return row;
    }

    async void Cast()
    {
        Context.Collapse();
        await Task.Delay(250);
        if (App.SensitiveHidden || Keyboard.Modifiers != ModifierKeys.None) return;
        WmNative.keybd_event(0x5B,0,0,0);
        WmNative.keybd_event(0x4B,0,0,0);
        WmNative.keybd_event(0x4B,0,2,0);
        WmNative.keybd_event(0x5B,0,2,0);
    }

    async void Pick()
    {
        Context.Collapse();
        await Task.Delay(250);
        if (!App.SensitiveHidden) new DesktopPicker().Show();
    }
}
