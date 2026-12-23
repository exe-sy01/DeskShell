using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DeskShell;
using DeskShell.Files;
using DeskShell.Notch;

internal static class LayoutSmoke
{
    internal static void Run(SettingsWindow window, Action<bool, string> require)
    {
        CheckClock(window, require);
        var draft = App.Settings.Clone();
        window.ShowDockPage();
        var order = window.SystemOrder;
        ((ListBox)order.FindName("OrderList")).SelectedIndex = 1;
        ((Button)order.FindName("MoveUp")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        window.SeparateSystem.IsChecked = false;
        window.ClockSeconds.IsChecked = true;
        require(window.DockVisibility.SelectedIndex == 0, "Existing dock layouts keep the dock visible by default");
        window.DockVisibility.SelectedIndex = 1;
        window.DockTitles.IsChecked = false;
        window.DockHeight.Value = 80;
        window.ExplorerNav.IsChecked = true;
        window.ExplorerSidebar.IsChecked = false;
        window.ExplorerStatus.IsChecked = false;
        window.ExplorerCommands.IsChecked = false;
        window.ExplorerTileWidth.Value = 160;
        window.ExplorerRowHeight.Value = 40;
        window.ReadLayouts(draft);
        var clone = draft.Clone();
        require(clone.DockHeight == 80 && clone.DockControls.Take(2).SequenceEqual(new[] { "network", "tray" }) &&
            clone.DockStyle == new DockLayout(SeparateSystem: false, ClockSeconds: true, WindowTitles: false, HideWhenMaximised: true) &&
            clone.ExplorerStyle == new ExplorerLayout(false, false, false, 40, 160) &&
            App.Settings.DockControls[0] == "tray" && App.Settings.ExplorerStyle.Sidebar, "Dock and Explorer settings round-trip without changing live settings");
        var maximised = new HashSet<nint> { 1 };
        require(!App.Settings.DockStyle.AutoHidesOn(1, maximised) &&
            clone.DockStyle.AutoHidesOn(1, maximised) && !clone.DockStyle.AutoHidesOn(2, maximised),
            "Only the dock on the maximised monitor hides when enabled");
        maximised.Clear();
        maximised.Add(2);
        require(!clone.DockStyle.AutoHidesOn(1, maximised) && clone.DockStyle.AutoHidesOn(2, maximised),
            "Moving a maximised window changes which dock hides");
        maximised.Clear();
        require(!clone.DockStyle.AutoHidesOn(2, maximised), "The dock returns when the monitor has no maximised windows");
        window.DockVisibility.SelectedIndex = 2;
        window.DockRevealZone.SelectedValue = "centre";
        window.ReadLayouts(draft);
        var always = draft.Clone().DockStyle;
        require(always.AutoHidesOn(1, maximised) && !always.HideWhenMaximised && always.RevealZone == "centre",
            "Always auto-hide and the reveal area survive a settings round trip");
        var controls = new DockSystemPanel(clone, () => []);
        var buttons = controls.Children.Cast<Button>().ToArray();
        require(buttons.Select(b => b.Tag).SequenceEqual(clone.DockControls) &&
            ((TextBlock)buttons.Single(b => Equals(b.Tag, "clock")).Content).Text.Contains('\n'), "Dock builds the chosen button order and two-line clock");
        clone.DockStyle = clone.DockStyle with { ShowSystem = false };
        require(new DockSystemPanel(clone, () => []).Children.Count == 0, "Dock system strip can be turned off");

        CheckDockHover(require);

        var files = new FilesWindow();
        try
        {
            files.ApplyLayout(draft.ExplorerStyle);
            require(files.SidebarColumn.Width.Value == 0 && files.SidebarSplitter.Visibility == Visibility.Collapsed &&
                files.CommandBar.Visibility == Visibility.Collapsed && files.StatusBar.Visibility == Visibility.Collapsed &&
                (double)files.Resources["DetailsHeight"] == 40 && (double)files.Resources["TileWidth"] == 160,
                "Explorer hides chrome and changes file sizes on an existing window");
            files.ApplyLayout(new ExplorerLayout());
            require(files.SidebarColumn.Width.Value >= 150 && files.CommandBar.Visibility == Visibility.Visible &&
                files.StatusBar.Visibility == Visibility.Visible && (double)files.Resources["TileHeight"] == 140,
                "Restoring Explorer bars preserves a usable sidebar and tile size");
        }
        finally { files.Close(); }
    }

    static void CheckClock(SettingsWindow window, Action<bool, string> require)
    {
        var original = App.Settings.Notch.Face;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -20000;
        window.ShowActivated = false;
        window.Show();
        window.ShowClockPage();
        window.UpdateLayout();
        NotchClockFace Preview() => window.FaceCanvas.Children.OfType<NotchClockFace>().Single();
        require(Preview().Width == 186 && Preview().Height == 34, "Existing profiles keep the original clock size");
        var presets = window.ClockPage.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().ToArray();
        foreach (var preset in presets)
        {
            preset.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            window.UpdateLayout();
            require(Preview().ActualWidth == window.FaceWidth.Value && Preview().ActualHeight == window.FaceHeight.Value,
                $"{preset.Content} clock preview matches the selected size");
        }
        window.FaceHeight.Value = 28;
        window.FaceWidth.Value = 112;
        window.FaceSize.Value = 24;
        window.FaceTwelve.IsChecked = window.FaceSeconds.IsChecked = true;
        window.UpdateLayout();
        var settings = new Settings();
        settings.Notch.GlowColor = "#32BA93";
        settings.Notch.Breathing = false;
        window.ReadClockSettings(settings.Notch);
        var saved = settings.Clone().Notch;
        require(saved.Face.Width == 112 && saved.Face.Height == 40 && saved.Face.Radius <= 20 && saved.Face.TwelveHour &&
            saved.Face.Date && saved.Seconds && saved.Face.FontSize == 24 && saved.Face.Font == "serif", "Compact clock options persist with safe corners");
        require(saved.GlowColor == "#32BA93" && !saved.Breathing && App.Settings.Notch.Face == original,
            "Clock preview is local and preserves live glow edits");
        window.FaceColour.Text = "#DF8321";
        window.FaceWidth.Value = 380;
        window.FaceHeight.Value = 60;
        window.UpdateLayout();
        window.ReadClockSettings(settings.Notch);
        require(settings.Notch.GlowColor == "#DF8321" && Preview().ActualWidth == 380 && Preview().ActualHeight == 60,
            "Wide clock resizes in place and accepts a custom glow");
        var halo = window.FaceCanvas.Children.OfType<GlowStrip>().Single();
        foreach (var mode in GlowSmoke.Modes)
        {
            settings = App.Settings.Clone();
            window.FaceAnimation.SelectedValue = mode;
            window.FaceSpeed.Value = 1.5;
            window.ReadClockSettings(settings.Notch);
            var choice = settings.Clone().Notch;
            require(choice.ActiveGlow == mode && choice.GlowSpeed == 1.5 &&
                halo.IsAnimating == (mode != "steady" && SystemParameters.ClientAreaAnimation),
                $"Glow preview and settings agree for {mode}");
        }
        window.FaceGlow.IsChecked = false;
        require(!halo.IsAnimating && !halo.IsVisible, "Switching off the glow stops its animation");
        window.FaceGlow.IsChecked = true;
        window.ShowDockPage();
        require(!halo.IsAnimating && !halo.IsVisible, "Leaving the preview releases its animation");
        settings.Notch.Face = new ClockFaceStyle(800, 0, 400, 200);
        require(settings.Notch.Face == new ClockFaceStyle(380, 28, 14, 24), "Invalid manual clock dimensions are bounded");
    }

    static void CheckDockHover(Action<bool, string> require)
    {
        // Keep the fixture off-screen and feed the same coordinates the Windows cursor poll would.
        var bounds = new System.Drawing.Rectangle(-22000, -20000, 1920, 1080);
        var edge = DockAutoHide.RevealArea(bounds, 1.5, "centre");
        require(edge == new System.Drawing.Rectangle(-21360, -18925, 640, 5) &&
            DockAutoHide.RevealArea(bounds, 1, "edge").Width == 1920 &&
            DockAutoHide.RevealArea(bounds, 1, "left").Right == edge.Left &&
            DockAutoHide.RevealArea(bounds, 1, "right").Left == edge.Right,
            "Reveal areas use physical screen edges at mixed DPI and negative coordinates");

        var dock = new Window { Width = 340, Height = 64, Left = -22000, Top = -20000, ShowActivated = false,
            ShowInTaskbar = false, WindowStyle = WindowStyle.None, AllowsTransparency = true };
        var system = new DockSystemPanel(new Settings { DockControls = ["clock"] }, () => []);
        dock.Content = system;
        using var hover = new DockAutoHide(dock, system, bounds, 1.5, 64, "centre");
        try
        {
            dock.Show();
            hover.Update(fullscreen: false, autoHide: true);
            var now = Environment.TickCount64 + 10000;
            hover.Track(bounds.Left, bounds.Bottom - 1, now, false);
            require(!dock.IsVisible, "The hidden dock ignores the wrong section of the edge");
            hover.Track(edge.Left + 5, bounds.Bottom - 1, now, false);
            DrawerSmoke.Pump(240);
            require(dock.IsVisible && dock.Opacity == 1, "Hover fades the dock in");
            hover.Track(bounds.Right - 24, bounds.Bottom - 45, now + 400, false);
            hover.Track(0, 0, now + 800, true);
            hover.Track(0, 0, now + 1000, false);
            require(dock.IsVisible, "Crossing to the tray, using a menu and brief pointer exits keep the dock open");
            hover.Track(0, 0, now + 1200, false);
            DrawerSmoke.Pump(270);
            require(!dock.IsVisible && dock.Opacity == 0, "The dock fades out and releases its input area");
            hover.Update(fullscreen: true, autoHide: true);
            hover.Track(edge.Left, edge.Top, now + 2000, false);
            require(!dock.IsVisible, "A fullscreen game suppresses edge reveal");
            hover.Update(fullscreen: false, autoHide: false);
            DrawerSmoke.Pump(240);
            require(dock.IsVisible && dock.Opacity == 1, "Leaving auto-hide restores the dock");
        }
        finally { dock.Close(); }
    }
}
