using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DeskShell.Services;
using DeskShell.WindowManagement;

namespace DeskShell;

internal static class DisplayModes
{
    // Unicode DEVMODEW. Retain the driver's remaining fields when testing a mode.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    internal struct Mode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(84)] public int Rotation;
        [FieldOffset(168)] public int Depth;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
        [FieldOffset(184)] public int Hz;
        public override string ToString() => $"{Width} × {Height}    ·    {Hz} Hz";
        internal Mode Rotate(int rotation)
        {
            var mode = this;
            if ((rotation & 1) != (Rotation & 1)) (mode.Width, mode.Height) = (Height, Width);
            mode.Rotation = rotation;
            mode.Fields = 0x80 | 0x80000 | 0x100000 | 0x400000;
            return mode;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string name, int index, ref Mode mode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsEx(string name, ref Mode mode, nint window, uint flags, nint parameter);
    internal static Mode Current(string name)
    {
        Mode mode = new() { Size = 220 };
        if (!EnumDisplaySettings(name, -1, ref mode)) throw new InvalidOperationException("Display is unavailable.");
        return mode;
    }
    internal static Mode[] All(string name, Mode current)
    {
        var modes = new List<Mode> { current };
        for (int i = 0; ; i++)
        {
            Mode mode = new() { Size = 220 };
            if (!EnumDisplaySettings(name, i, ref mode)) break;
            if (mode.Depth == current.Depth && mode.Hz > 1) modes.Add(mode);
        }
        return modes.DistinctBy(m => (m.Width, m.Height, m.Hz)).OrderByDescending(m => m.Width).ThenByDescending(m => m.Height).ThenByDescending(m => m.Hz).ToArray();
    }
    internal static bool Change(string name, Mode mode, bool persist = false) =>
        ChangeDisplaySettingsEx(name, ref mode, 0, 2, 0) == 0 && ChangeDisplaySettingsEx(name, ref mode, 0, persist ? 1u : 0u, 0) == 0;

    // DISPLAYCONFIG_PATH_INFO, SOURCE_DEVICE_NAME and advanced colour packets.
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    struct DisplayPath
    {
        [FieldOffset(0)] public long Source;
        [FieldOffset(8)] public uint SourceId;
        [FieldOffset(20)] public long Target;
        [FieldOffset(28)] public uint TargetId;
    }
    [StructLayout(LayoutKind.Explicit, Size = 84)]
    unsafe struct Packet
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(4)] public uint Size;
        [FieldOffset(8)] public long Adapter;
        [FieldOffset(16)] public uint Id;
        [FieldOffset(20)] public fixed char Name[32];
        [FieldOffset(20)] public uint Flags;
    }
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] DisplayPath[] buffer, ref uint modes, [Out] byte[] modeBuffer, nint topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref Packet packet);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(ref Packet packet);

    internal static unsafe bool? Hdr(string name, bool? set = null)
    {
        if (GetDisplayConfigBufferSizes(2, out uint paths, out uint modes) != 0) return null;
        var buffer = new DisplayPath[paths];
        if (QueryDisplayConfig(2, ref paths, buffer, ref modes, new byte[modes * 64], 0) != 0) return null;
        var matches = new List<DisplayPath>();
        foreach (var path in buffer.Take((int)paths))
        {
            Packet source = new() { Type = 1, Size = 84, Adapter = path.Source, Id = path.SourceId };
            if (DisplayConfigGetDeviceInfo(ref source) == 0 && new string(source.Name, 0, 32).TrimEnd('\0') == name) matches.Add(path);
        }
        if (matches.Count != 1) return null;
        var p = matches[0];
        Packet info = new() { Type = 15, Size = 36, Adapter = p.Target, Id = p.TargetId };
        bool modern = DisplayConfigGetDeviceInfo(ref info) == 0;
        if (!modern)
        {
            info.Type = 9; info.Size = 32;
            if (DisplayConfigGetDeviceInfo(ref info) != 0) return null;
        }
        if ((info.Flags & (modern ? 16u : 1u)) == 0 || (info.Flags & 8) != 0) return null;
        if (set == null) return (info.Flags & (modern ? 32u : 2u)) != 0;
        info.Type = modern ? 16u : 10u;
        info.Size = 24;
        info.Flags = set.Value ? 1u : 0u;
        return DisplayConfigSetDeviceInfo(ref info) == 0 ? set : null;
    }
}

internal sealed partial class ControlCentre
{
    void Displays()
    {
        var screens = ZoneManager.ScreensLeftToRight();
        var selector = Choose(screens.Select((s, i) => $"Display {i + 1}   ·   {s.DeviceName}"), 0, 274);
        var panel = new StackPanel();
        var confirm = new StackPanel();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        Action? undo = null;
        int seconds = 0;
        var countdown = Label("");
        void Finish(bool keep)
        {
            timer.Stop();
            if (!keep) undo?.Invoke();
            undo = null;
            confirm.Children.Clear();
            selector.IsEnabled = panel.IsEnabled = true;
        }
        _leave += () => Finish(false);
        timer.Tick += (_, _) =>
        {
            countdown.Text = $"Reverting in {--seconds} seconds";
            if (seconds <= 0) Finish(false);
        };
        var token = _lifetime.Token;
        int version = 0;
        async void SelectDisplay()
        {
            int id = ++version;
            panel.Children.Clear();
            if (selector.SelectedIndex < 0) return;
            var s = screens[selector.SelectedIndex];
            var name = s.DeviceName;
            try
            {
                var current = DisplayModes.Current(name);
                var modes = DisplayModes.All(name, current);
                var choice = Choose(modes.Cast<object>(), Array.IndexOf(modes, current), 235);
                var orientation = Choose(["Landscape", "Portrait", "Landscape flipped", "Portrait flipped"], current.Rotation, 190);
                void Test()
                {
                    if (choice.SelectedItem is not DisplayModes.Mode requested || orientation.SelectedIndex < 0) return;
                    var mode = requested.Rotate(orientation.SelectedIndex);
                    var original = DisplayModes.Current(name);
                    if (!DisplayModes.Change(name, mode)) { Status("Windows declined this display mode."); return; }
                    undo = () => { if (!DisplayModes.Change(name, original.Rotate(original.Rotation))) Status("Windows could not restore the previous mode. Check Display settings."); };
                    selector.IsEnabled = panel.IsEnabled = false;
                    seconds = 15; countdown.Text = "Reverting in 15 seconds";
                    confirm.Children.Add(Card(countdown, Row(Btn("Keep", () =>
                    {
                        bool saved = DisplayModes.Change(name, mode, true);
                        Finish(saved);
                        if (!saved) Status("Could not save this display mode.");
                        SelectDisplay();
                    }, true), Btn("Revert now", () => Finish(false)))));
                    timer.Start();
                    _scroll.ScrollToTop();
                }
                panel.Children.Add(Card(Label("Resolution, refresh rate and orientation", 16, true),
                    Row(choice, orientation), Row(Run("Test for 15 seconds", _ => { Test(); return Task.CompletedTask; }, true))));
                bool? hdr = DisplayModes.Hdr(name);
                panel.Children.Add(hdr == null ? Label("HDR control unavailable on this output.") :
                    Card(Label("HDR / advanced colour", 16, true), Btn(hdr == true ? "Turn off" : "Turn on", () =>
                    {
                        Status(DisplayModes.Hdr(name, !hdr) == null ? "Windows declined the change." : "Colour mode updated.");
                        SelectDisplay();
                    })));
                var hardware = Label("Reading DDC/CI capabilities…");
                panel.Children.Add(hardware);
                foreach (var code in new byte[] { 0x10, 0x12, 0x60 })
                {
                    var value = await BrightnessService.MonitorValue(s.HMonitor, code);
                    if (token.IsCancellationRequested || id != version) return;
                    if (value == null) continue;
                    async Task Write(int number)
                    {
                        var result = await BrightnessService.MonitorValue(s.HMonitor, code, number);
                        if (!token.IsCancellationRequested && id == version) Status(result == null ? "Monitor declined this command." : "Command sent.");
                    }
                    if (code == 0x60)
                    {
                        var input = Choose(["DisplayPort 1", "DisplayPort 2", "HDMI 1", "HDMI 2"], value is >= 15 and <= 18 ? value.Value - 15 : -1);
                        panel.Children.Add(Card(Label($"Input source   ·   VCP {value:X2}", 16, true),
                            Label("Only choose an input your monitor supports. You may need its hardware buttons to switch back."),
                            Row(input, Run("Switch input", async _ =>
                            {
                                if (input.SelectedIndex >= 0 && MessageBox.Show(this, "Switch the monitor input? This can disconnect the display.", "Input source", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                                    await Write(input.SelectedIndex + 15);
                            }))));
                    }
                    else
                    {
                        var slider = new Slider { Width = 252, Value = value.Value, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
                        slider.SetResourceReference(StyleProperty, "FlatSlider");
                        var number = Label($"{value}%");
                        slider.ValueChanged += (_, _) => number.Text = $"{slider.Value:0}%";
                        panel.Children.Add(Card(Label(code == 0x10 ? "Brightness" : "Contrast", 16, true),
                            Row(slider, number, Run("Set", _ => Write((int)Math.Round(slider.Value))))));
                    }
                }
                hardware.Text = "Only controls reported by your monitor appear below. Enable DDC/CI in its menu if necessary.";
            }
            catch (Exception ex) { if (!token.IsCancellationRequested) Status(ex.Message); }
        }
        selector.SelectionChanged += (_, _) => SelectDisplay();
        Add(confirm, Row(selector, Btn("Refresh", () => Navigate(Tool.Displays)), Run("Windows display settings", _ =>
        { App.Browser("ms-settings:display"); return Task.CompletedTask; })), panel);
        SelectDisplay();
    }
}
