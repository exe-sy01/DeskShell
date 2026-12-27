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
        RefreshPrivacy();
        foreach (var dock in _docks) dock.UpdateVisibility();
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
            Add(Label("Select at least two windows. Add a label to pin the group to the Shell bar. Closing a pinned group releases its windows and keeps the shortcut."));
            var groups = App.Instance.TabGroups;
            void Change(Action action)
            {
                try { action(); Reload(); }
                catch (Exception ex) { Status(ex.Message); }
            }
            TextBox ShortcutName(string text)
            {
                var field = new TextBox { Text = text, Width = 164, MaxLength = 32, VerticalContentAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 4, 6, 4), ToolTip = "Shell bar label" };
                System.Windows.Automation.AutomationProperties.SetName(field, "Shell bar label");
                return field;
            }
            foreach (var (id, group) in groups.Saved)
            {
                var field = ShortcutName(group.Label);
                var pending = groups.Pending.ContainsKey(id);
                var row = Row(Btn(pending ? "Restore group" : "Show group", () => Change(() => groups.Recall(id)), true),
                    field, Btn(string.IsNullOrEmpty(group.Label) ? "Pin to bar" : "Rename", () => Change(() =>
                    {
                        if (string.IsNullOrWhiteSpace(field.Text)) throw new InvalidOperationException("Enter a shortcut label.");
                        groups.Rename(id, field.Text);
                    })));
                if (!string.IsNullOrEmpty(group.Label))
                    row.Children.Add(Btn("Unpin", () => Change(() => groups.Rename(id, ""))));
                if (pending) row.Children.Add(Btn("Forget", () => Change(() => groups.Forget(id))));
                Add(Card(Label(string.Join("  ·  ", group.Tabs.Select(t => Path.GetFileNameWithoutExtension(t.Exe))), 15, true), row));
            }
            var shortcut = ShortcutName("");
            actions.Children.Add(Label("Bar label (optional)"));
            actions.Children.Add(shortcut);
            actions.Children.Add(Btn("Group selected", () =>
            {
                var selection = choices.Where(c => c.Box.IsChecked == true).Select(c => c.Window).ToArray();
                if (selection.Length < 2) { Status("Select at least two windows."); return; }
                try { groups.Open(selection, shortcut.Text); Reload(); }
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
    readonly TabGroups _groups;
    readonly Guid _id;
    bool _keep = true, _dirty;
    readonly List<(DesktopWindow App, EmbeddedWindow Host)> _tabs = [];
    readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    EmbeddedWindow? _selected;
    bool _syncing;
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out RECT rect);

    internal static TabFrame Open(TabGroups groups, string directory, Guid id, DesktopWindow[] apps, TabGroup? saved, string label = "")
    {
        var frame = new TabFrame(groups, id) { ShowActivated = saved == null };
        frame.Show();
        try
        {
            var hwnd = new WindowInteropHelper(frame).Handle;
            if (saved != null)
            {
                saved.Position.Apply(hwnd, ZoneManager.ScreensLeftToRight());
                if (saved.Minimized) frame.WindowState = WindowState.Minimized;
            }
            foreach (var app in apps)
            {
                var host = new EmbeddedWindow(directory, Guid.NewGuid());
                host.Attach(hwnd, app);
                frame._tabs.Add((app, host));
            }
            frame.Select(frame._tabs[Math.Clamp(saved?.Selected ?? 0, 0, apps.Length - 1)].Host, saved == null);
            if (frame._selected == null) throw new InvalidOperationException("The tab group could not be displayed.");
            frame.SaveGroup(label);
            frame._keep = false;
            frame._timer.Start();
            return frame;
        }
        catch { frame.Close(); throw; }
    }

    void SaveGroup(string label = "")
    {
        if (_selected == null || _tabs.Count == 0) return;
        var position = WorkspacePosition.Capture(new WindowInteropHelper(this).Handle);
        _groups.Save(_id, new TabGroup(_tabs.Select(t => t.App).ToArray(), _tabs.FindIndex(t => t.Host == _selected),
            position, WindowState == WindowState.Minimized, _groups.Saved.GetValueOrDefault(_id)?.Label ?? label));
        _dirty = false;
    }

    void FlushGroup()
    {
        try { SaveGroup(); }
        catch (Exception e) { _dirty = false; Log.Error("Could not save the tab group", e); }
    }

    internal void ToggleFromBar()
    {
        var foreground = WmNative.GetForegroundWindow();
        if (WindowState != WindowState.Minimized &&
            (foreground == _selected?.Window || foreground == new WindowInteropHelper(this).Handle ||
             HwndSource.FromHwnd(foreground)?.RootVisual is Notch.NotchWindow))
            WindowState = WindowState.Minimized;
        else BringBack();
    }

    internal void BringBack()
    {
        WmNative.Activate(new WindowInteropHelper(this).Handle);
        Sync();
        if (_selected?.Attached() == true) WmNative.Activate(_selected.Window);
    }

    internal void CloseForRestart()
    {
        _keep = true;
        FlushGroup();
        Close();
    }

    TabFrame(TabGroups groups, Guid id)
    {
        _groups = groups;
        _id = id;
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
        _timer.Tick += (_, _) => { Sync(); if (_dirty) FlushGroup(); };
        void Changed(object? sender, EventArgs args) { _dirty = true; Sync(); }
        LocationChanged += Changed;
        SizeChanged += Changed;
        StateChanged += Changed;
        Activated += (_, _) => Dispatcher.BeginInvoke(Sync);
        Closing += (_, _) => { if (!_keep && _dirty) FlushGroup(); };
        Closed += (_, _) =>
        {
            _timer.Stop();
            try { _groups.Released(_id, _keep); }
            catch (Exception e) { Log.Error("Could not update the tab group", e); }
            _selected = null;
            foreach (var tab in _tabs)
                try { tab.Host.Release(); }
                catch (Exception e) { Log.Error("Tab detach failed, retained recovery record", e); }
            _tabs.Clear();
            ThemeManager.Release(Resources);
        };
    }

    void Select(EmbeddedWindow selected, bool activate = true)
    {
        _selected = selected;
        _dirty = true;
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
        if (activate && WindowState != WindowState.Minimized && _selected == selected && selected.Attached()) WmNative.Activate(selected.Window);
    }

    void Sync()
    {
        if (_selected == null || _syncing) return;
        _syncing = true;
        try
        {
            // Preserve the whole shortcut if a member exits. Explicit Detach
            // releases its host (Window == 0) and should still edit the group.
            if (!string.IsNullOrEmpty(_groups.Saved.GetValueOrDefault(_id)?.Label) &&
                _tabs.Any(t => t.Host.Window != 0 && !t.Host.Attached()))
            {
                Close();
                return;
            }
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
        catch (Exception e) { Log.Error("Tab frame lost its app", e); _keep = true; Close(); }
        finally { _syncing = false; }
    }
}
