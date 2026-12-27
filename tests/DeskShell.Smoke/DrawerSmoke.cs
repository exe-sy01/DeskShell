using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskShell;
using DeskShell.Notch;
using DeskShell.Services;
using DeskShell.WindowManagement;
using ManagedShell.AppBar;

internal static class DrawerSmoke
{
    static Color Colour(Brush brush) => ((SolidColorBrush)brush).Color;

    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    internal static void CheckThemes(Action<bool, string> require)
    {
        var original = ThemeManager.Source;
        var drawer = new AppDrawerWindow(new AppIndex()) { ShowActivated = false };
        var workflow = new WorkflowWindow();
        var manager = new TaskManagerWindow();
        try
        {
            drawer.SetNotchLook(true);
            drawer.Morph.Data = NotchShape.Fill(14, 720, 680, NotchWindow.Ear, 28);
            var cell = new DrawerCell("Fixture", () => { }) { IsSelected = true };
            drawer.Rows.ItemsSource = new object[] { new DrawerRow([cell]) };
            drawer.Show();
            drawer.UpdateLayout();
            var power = drawer.Power;
            var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(power);
            ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
            Pump(70);
            require(power.ContextMenu.IsOpen && power.ContextMenu.Items.OfType<MenuItem>().Select(i => i.Header)
                .SequenceEqual(new[] { "Lock", "Sleep", "Restart", "Shut down" }), "One power button opens the four power options");
            power.Dismiss();
            require(!power.ContextMenu.IsOpen && power.ContextMenu.Items.OfType<MenuItem>().Skip(2).All(i => i.StaysOpenOnClick),
                "Power menu can close without choosing an action");
            var button = Descendants<Button>(drawer.Rows).Single();
            var highlight = (Border)button.Template.FindName("Bg", button);
            var title = Descendants<TextBlock>(button).Single(t => t.Text == "Fixture");
            var samples = ThemeManager.PresetNames.Select(p => new ThemeSettings { Preset = p.Key })
                .Append(new ThemeSettings { Preset = "light", Colors = new() {
                    ["background"] = "#FFF1DD", ["edge"] = "#5C3012", ["accent"] = "#973500", ["text"] = "#321504" } });
            foreach (var theme in samples)
            {
                ThemeManager.Source = () => theme;
                ThemeManager.Refresh();
                var p = ThemeManager.Resolve(theme);
                drawer.UpdateLayout();
                var image = new RenderTargetBitmap(780, 720, 96, 96, PixelFormats.Pbgra32);
                image.Render((Visual)drawer.Content);
                var pixel = new byte[4];
                image.CopyPixels(new Int32Rect(390, 360, 1, 1), pixel, 4, 0);
                if (Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]) != p.Background)
                    throw new InvalidOperationException($"Rendered drawer background does not match {p.Background}");
                require(Colour(drawer.Morph.Fill) == p.Background && Colour(drawer.Morph.Stroke) == p.Edge &&
                    Colour(drawer.SearchBox.Foreground) == p.Text && Colour(drawer.SearchBox.CaretBrush) == p.Text &&
                    Colour(title.Foreground) == p.Text && Colour(highlight.BorderBrush) == p.Accent &&
                    Colour(highlight.Background) == Colour((Brush)drawer.FindResource("SelectionBrush")) &&
                    Colour(workflow.Background) == p.Background && Colour(workflow.Editor.Foreground) == p.Text &&
                    Colour(manager.Background) == p.Background, $"Open drawer and windows follow {theme.Preset} ({p.Background})");
                drawer.SetNotchLook(false);
                if (Colour(drawer.Panel.Background) != p.Background || Colour(drawer.Panel.BorderBrush) != p.Edge)
                    throw new InvalidOperationException("Floating drawer has stale colours");
                drawer.SetNotchLook(true);
            }
        }
        finally
        {
            drawer.ForceClose();
            workflow.Close();
            manager.Close();
            ThemeManager.Source = original;
            ThemeManager.Refresh();
        }
    }

    [DllImport("user32.dll")] static extern nint GetFocus();
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(nint hwnd, uint msg, nint key, nint flags);

    internal static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => frame.Continue = false;
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    // Desktop-only test. Send input to the fixture HWND exclusively, never to the user's active app.
    internal static void CheckInput(Action<bool, string> require)
    {
        var owner = new Window { Width = 200, Height = 90, Title = "Focus fixture", Content = new TextBox() };
        var old = WmNative.GetForegroundWindow();
        var style = App.Settings.Notch;
        style.Glow = false;
        style.HoverDelay = 10;
        style.Face = new ClockFaceStyle(296, 54, 24, Date: true, TwelveHour: true);
        style.Seconds = true;
        // The Apps tab does not depend on a real tray service or clipboard listener.
        var notch = new NotchWindow(null!, AppBarScreen.FromPrimaryScreen(), new MediaService(), null!, new AppIndex());
        try
        {
            owner.Show();
            var ownerHandle = new WindowInteropHelper(owner).Handle;
            WmNative.Activate(ownerHandle);
            ((TextBox)owner.Content).Focus();
            notch.Show();
            Pump(80);
            require(notch.Width == 296 + 2 * NotchWindow.Ear + 32 && notch.Height == 54 + 16,
                "Real notch follows the custom face and glow margins");
            var handle = new WindowInteropHelper(notch).Handle;
            var tab = Descendants<Button>(notch).Single(b => AutomationProperties.GetName(b) == "Apps");
            void Hover()
            {
                notch.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
                Pump(255);
            }
            require(WmNative.GetForegroundWindow() == ownerHandle, "Focus fixture is in front before hover");
            Hover();
            if (WmNative.GetForegroundWindow() != ownerHandle)
                Console.WriteLine(WmNative.GetForegroundWindow() == handle ? "Notch took foreground" : "Foreground changed outside the fixture");
            require(WmNative.GetForegroundWindow() == ownerHandle, "Hover keeps the previous app active");
            var edit = Descendants<Button>(notch).Single(b => AutomationProperties.GetName(b) == "Edit bar");
            var actions = (StackPanel)edit.Parent;
            var mode = actions.Children.OfType<Button>().Single(b =>
                AutomationProperties.GetName(b) is "Switch to light mode" or "Switch to dark mode");
            var glyph = (TextBlock)((Border)mode.Content).Child;
            require(mode.IsVisible && mode.ActualWidth >= 30 &&
                mode.TranslatePoint(new Point(mode.ActualWidth, 0), actions).X <= edit.TranslatePoint(new Point(), actions).X,
                "The mode button is visible in the header");
            ModeButton.Refresh(true);
            require(glyph.Text == "\uE706" && AutomationProperties.GetName(mode) == "Switch to light mode",
                "Dark mode offers a labelled sun in the shell");
            ModeButton.Refresh(false);
            require(glyph.Text == "\uE708" && AutomationProperties.GetName(mode) == "Switch to dark mode",
                "Light mode offers a labelled moon in the shell");
            ModeButton.Refresh();
            tab.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(75);
            var box = Descendants<TextBox>(notch).Single(t => AutomationProperties.GetName(t) == "Search apps");
            require(GetFocus() == handle && WmNative.GetForegroundWindow() == handle && box.IsKeyboardFocused,
                "Compact Apps tab takes native and WPF keyboard focus");
            foreach (var c in "note") PostMessage(handle, 0x102, c, 1);
            Pump(75);
            require(box.Text == "note", "Compact search accepts typed text");
            PostMessage(handle, 0x100, 8, 1);
            PostMessage(handle, 0x101, 8, unchecked((int)0xC0000001));
            Pump(75);
            require(box.Text == "not", "Backspace edits the current query");
            box.Text = "timer 19";
            Pump(55);
            require(Descendants<TextBlock>(notch).Any(t => t.Text == "19 min timer" && t.IsVisible),
                "Notch Apps shows quick actions alongside application results");
            PostMessage(handle, 0x100, 27, 1);
            PostMessage(handle, 0x101, 27, unchecked((int)0xC0000001));
            Pump(225);
            require(WmNative.GetForegroundWindow() == ownerHandle &&
                (Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_NOACTIVATE) != 0,
                "Escape restores the prior app and non-activating notch");
            Hover();
            require(WmNative.GetForegroundWindow() == ownerHandle && !box.IsKeyboardFocused, "Hovering back into Apps does not steal focus");
            box.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            Pump(75);
            require(GetFocus() == handle && box.IsKeyboardFocused, "Clicking the compact search field takes focus again");
            notch.Toggle();
            Pump(200);
            notch.Toggle();
            Pump(230);
            require(GetFocus() == handle && box.IsKeyboardFocused && box.Text.Length == 0, "Keyboard reopen starts a new search");
            notch.Toggle();
        }
        finally
        {
            notch.ForceClose();
            owner.Close();
            if (old != 0) Native.SetForegroundWindow(old);
        }
    }
}
