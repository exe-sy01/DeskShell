using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DeskShell.Desktop;
using DeskShell.Services;
using DeskShell.WindowManagement;
using static DeskShell.WindowManagement.WmNative;

namespace DeskShell;

public partial class App
{
    readonly List<Window> _covers = [];
    internal static bool Private { get; private set; }
    [DllImport("user32.dll")] internal static extern bool LockWorkStation();

    internal void TogglePrivacy()
    {
        Private = !Private;
        RefreshParking();
        CoverDisplays();
        ApplyBanners();
    }

    void CoverDisplays()
    {
        var previous = _covers.ToArray();
        _covers.Clear();
        if (Private)
        {
            foreach (var screen in ZoneManager.ScreensLeftToRight())
            {
                var bounds = screen.Bounds;
                var title = new TextBlock { Text = "Privacy mode", FontSize = 28, Foreground = Brushes.White,
                    Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center };
                var cover = new Window
                {
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                    Topmost = true, Background = new SolidColorBrush(Color.FromRgb(16, 18, 24)),
                    Content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Children = { title, ControlCentre.Btn("Resume desktop", TogglePrivacy, true),
                            ControlCentre.Btn("Lock Windows", () => LockWorkStation()) } }
                };
                cover.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Private) TogglePrivacy(); };
                cover.Closing += (_, e) =>
                {
                    if (!_covers.Contains(cover)) return;
                    e.Cancel = true;
                    Dispatcher.BeginInvoke(() => { if (Private) TogglePrivacy(); });
                };
                _covers.Add(cover);
                cover.Show();
                SetWindowPos(new WindowInteropHelper(cover).Handle, HWND_TOPMOST, bounds.Left, bounds.Top, bounds.Width, bounds.Height, SWP_SHOWWINDOW);
            }
        }
        foreach (var old in previous) old.Close();
    }

    sealed record Parked(DesktopWindow App, Window Tab, bool Left, string Monitor);
    readonly List<Parked> _parked = [];
    internal bool IsParked(nint h) => _parked.Any(p => p.App.Hwnd == h);
    void TryParkAtEdge(nint hwnd)
    {
        if (Private || (GetAsyncKeyState(0x12) & 0x8000) == 0 || !GetCursorPos(out var cursor)) return;
        var screen = ZoneManager.ScreenAtCursor();
        if (cursor.X <= screen.Bounds.Left + 5 || cursor.X >= screen.Bounds.Right - 6)
            Park(hwnd, cursor.X <= screen.Bounds.Left + 5);
    }

    internal void Park(nint hwnd, bool left)
    {
        if (Private || IsParked(hwnd) || EmbeddedWindow.IsHosted(hwnd) ||
            NamedWorkspaces.Windows().FirstOrDefault(w => w.Hwnd == hwnd) is not { } app) return;
        var screen = ZoneManager.ScreenOf(hwnd);
        var button = ControlCentre.Btn(Path.GetFileNameWithoutExtension(app.Exe), () => Unpark(hwnd), true);
        button.LayoutTransform = new RotateTransform(left ? -90 : 90);
        button.ToolTip = app.Title;
        button.Margin = default;
        button.Padding = new Thickness(4);
        var tab = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, AllowsTransparency = true, Background = Brushes.Transparent, Content = button };
        tab.Closed += (_, _) => Unpark(hwnd, tabClosed: true);
        ShowWindow(hwnd, 6);
        if (!IsIconic(hwnd)) return;
        _parked.Add(new(app, tab, left, screen.DeviceName));
        tab.Show();
        LayoutParking();
    }

    void LayoutParking()
    {
        if (_parked.Count == 0) return;
        var screens = ZoneManager.ScreensLeftToRight();
        if (screens.Count == 0) return;
        foreach (var group in _parked.GroupBy(p => (Screen: screens.FirstOrDefault(s => s.DeviceName == p.Monitor) ?? screens[0], p.Left)))
        {
            var area = group.Key.Screen.WorkingArea;
            double scale = ScaleFor(group.Key.Screen.HMonitor);
            int w = (int)(28 * scale), h = Math.Min((int)(128 * scale), area.Height / group.Count());
            int y = area.Top + (area.Height - h * group.Count()) / 2;
            foreach (var p in group)
            {
                SetWindowPos(new WindowInteropHelper(p.Tab).Handle, HWND_TOPMOST, group.Key.Left ? area.Left : area.Right - w,
                    y, w, Math.Max(1, h - 3), SWP_NOACTIVATE);
                y += h;
            }
        }
    }

    static bool Alive(DesktopWindow app) => GetWindowThreadProcessId(app.Hwnd, out var pid) != 0 && pid == app.Pid;

    internal void Unpark(nint hwnd, bool focus = true, bool tabClosed = false)
    {
        if (_parked.FirstOrDefault(p => p.App.Hwnd == hwnd) is not { } p) return;
        _parked.Remove(p);
        if (!tabClosed) p.Tab.Close();
        if (Alive(p.App) && IsIconic(hwnd))
        {
            if (focus) WmNative.Activate(hwnd);
            else ShowWindow(hwnd, 4);
        }
        LayoutParking();
    }

    internal void RestoreParked()
    {
        foreach (var p in _parked.ToArray()) Unpark(p.App.Hwnd, false);
    }
    void RefreshParking()
    {
        foreach (var p in _parked.ToArray())
        {
            if (!Alive(p.App) || !IsIconic(p.App.Hwnd)) { Unpark(p.App.Hwnd, false); continue; }
            bool hide = Private || Fullscreen?.IsCovered(MonitorFromWindow(p.App.Hwnd, 2)) == true;
            if (hide && p.Tab.IsVisible) p.Tab.Hide();
            else if (!hide && !p.Tab.IsVisible) p.Tab.Show();
        }
    }
}

internal sealed partial class ControlCentre
{
    void Privacy()
    {
        Add(Card(Label("Cover all displays", 18, true),
            Label($"Use {App.Settings.PrivacyKey} to cover your desktop and suppress DeskShell popups and Windows banners. Press Esc or Resume to return."),
            Label("Other topmost windows and screen capture may still see content. Lock Windows for secure access control."),
            Row(Btn("Cover screens", () => App.Instance.TogglePrivacy(), true), Btn("Lock Windows", () => App.LockWorkStation()))));
    }

    void WindowList(bool tabs)
    {
        var windows = NamedWorkspaces.Windows().Where(w => !EmbeddedWindow.IsHosted(w.Hwnd)).ToArray();
        var choices = new List<(DesktopWindow Window, CheckBox Box)>();
        void Reload() => Navigate(tabs ? Tool.Tabs : Tool.Parking);
        var actions = Row(Btn("Refresh", Reload));
        if (tabs)
        {
            Add(Label("Select two or more windows to share a resizable frame. Closing the frame returns the apps to their previous positions. Custom frames, elevated apps and games may be incompatible."));
            actions.Children.Add(Btn("Group selected", () =>
            {
                var selection = choices.Where(c => c.Box.IsChecked == true).Select(c => c.Window).ToArray();
                if (selection.Length < 2) { Status("Select at least two windows."); return; }
                try { TabFrame.Open(selection); Reload(); }
                catch (Exception ex) { Status(ex.Message); }
            }, true));
        }
        else
        {
            Add(Label($"Press {App.Settings.ParkKey} to park the active window. Or hold Alt while dropping a window at the left or right edge. Click its edge tab to restore it."));
            actions.Children.Add(Btn("Restore all", () => { App.Instance.RestoreParked(); Reload(); }));
        }
        Add(actions);
        foreach (var w in windows)
        {
            bool parked = Application.Current is App app && app.IsParked(w.Hwnd);
            if (tabs)
            {
                if (parked) continue;
                var box = new CheckBox { Content = Label(w.Label), VerticalContentAlignment = VerticalAlignment.Center };
                choices.Add((w, box));
                Add(box);
            }
            else Add(Card(Label(w.Label, 14, true), parked ? Btn("Restore", () => { App.Instance.Unpark(w.Hwnd); Reload(); }) :
                Row(Btn("Park left", () => { App.Instance.Park(w.Hwnd, true); Reload(); }),
                    Btn("Park right", () => { App.Instance.Park(w.Hwnd, false); Reload(); }))));
        }
    }
}

// Each app remains a top-level HWND. The same recovery journals used for desktop
// widgets protect unsaved documents even when the frame process exits abruptly.
internal sealed class TabFrame : Window
{
    static readonly string DirectoryPath = Path.Combine(Settings.Folder, "TabFrames");
    readonly List<(DesktopWindow App, EmbeddedWindow Host)> _tabs = [];
    readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    EmbeddedWindow? _selected;
    bool _syncing;
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out RECT rect);

    internal static void Recover()
    {
        if (!Directory.Exists(DirectoryPath)) return;
        foreach (var file in Directory.GetFiles(DirectoryPath, "widget-*.restore"))
            if (Guid.TryParse(Path.GetFileNameWithoutExtension(file)[7..], out var id))
                try { new EmbeddedWindow(DirectoryPath, id).Recover(); }
                catch (Exception e) { Log.Error("Tab recovery failed", e); }
    }

    internal static TabFrame Open(IEnumerable<DesktopWindow> apps)
    {
        var frame = new TabFrame();
        frame.Show();
        try
        {
            foreach (var app in apps)
            {
                var host = new EmbeddedWindow(DirectoryPath, Guid.NewGuid());
                host.Attach(new WindowInteropHelper(frame).Handle, app);
                frame._tabs.Add((app, host));
            }
            frame.Select(frame._tabs.First().Host);
            frame._timer.Start();
            return frame;
        }
        catch { frame.Close(); throw; }
    }

    TabFrame()
    {
        Title = "DeskShell   /   Tabs";
        Width = 1080; Height = 760; MinWidth = 420; MinHeight = 240;
        ThemeManager.Use(Resources);
        ThemeManager.FollowFrame(this);
        SetResourceReference(BackgroundProperty, "BgBrush");
        var remove = ControlCentre.Btn("Detach", () =>
        {
            if (_selected == null) return;
            try { _selected.Release(); Sync(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Title); }
        });
        DockPanel.SetDock(remove, Dock.Right);
        Content = new DockPanel { VerticalAlignment = VerticalAlignment.Top, Height = 56, Children = { remove,
            new ScrollViewer { Content = _strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled } } };
        _timer.Tick += (_, _) => Sync();
        LocationChanged += (_, _) => Sync();
        SizeChanged += (_, _) => Sync();
        StateChanged += (_, _) => Sync();
        Activated += (_, _) => Dispatcher.BeginInvoke(Sync);
        Closed += (_, _) =>
        {
            _timer.Stop();
            _selected = null;
            foreach (var tab in _tabs)
                try { tab.Host.Release(); }
                catch (Exception e) { Log.Error("Tab detach failed, retained recovery record", e); }
            _tabs.Clear();
            ThemeManager.Release(Resources);
        };
    }

    void Select(EmbeddedWindow selected)
    {
        _selected = selected;
        _strip.Children.Clear();
        foreach (var tab in _tabs)
        {
            bool active = tab.Host == selected;
            if (!active && tab.Host.Attached()) ShowWindow(tab.Host.Window, 0);
            var b = ControlCentre.Btn(Path.GetFileNameWithoutExtension(tab.App.Exe), () => Select(tab.Host), active);
            b.ToolTip = tab.App.Title;
            _strip.Children.Add(b);
        }
        Sync();
        if (_selected == selected && selected.Attached()) WmNative.Activate(selected.Window);
    }

    void Sync()
    {
        if (_selected == null || _syncing) return;
        _syncing = true;
        try
        {
            if (_tabs.RemoveAll(t => !t.Host.Attached()) > 0)
            {
                if (_tabs.Count == 0) { Close(); return; }
                _syncing = false;
                Select(_selected.Window == 0 ? _tabs[0].Host : _selected);
                return;
            }
            var hwnd = _selected.Window;
            if (WindowState == WindowState.Minimized)
            {
                if (IsWindowVisible(hwnd)) ShowWindow(hwnd, 0);
                return;
            }
            if (!IsWindowVisible(hwnd)) ShowWindow(hwnd, 4);
            if (GetClientRect(new WindowInteropHelper(this).Handle, out var r)) _selected.Fit(r.Width, r.Height, 56, 1);
        }
        catch (Exception e) { Log.Error("Tab frame lost its app", e); Close(); }
        finally { _syncing = false; }
    }
}
