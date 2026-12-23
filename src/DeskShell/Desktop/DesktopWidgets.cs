using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using DeskShell.Services;
using DeskShell.Tiles;
using DeskShell.WindowManagement;
using ManagedShell.AppBar;

namespace DeskShell.Desktop;

internal sealed class DesktopWidgets : IDisposable
{
    readonly WidgetLibrary _library;
    readonly Dictionary<Guid, WidgetHost> _hosts = [];
    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Func<string, TileBase?> _makeTile;
    readonly string _directory;
    nint _desktop;
    readonly WinEvent _changedOrder;
    readonly List<nint> _hooks = [];
    bool _restackPending, _disposed;
    public IReadOnlyList<WidgetLayout> Items => _library.Items;
    public event Action? Changed;

    public DesktopWidgets(string path, Func<string, TileBase?> makeTile)
    {
        _library = new(path);
        _directory = Path.GetDirectoryName(path)!;
        _makeTile = makeTile;
        _changedOrder = OrderChanged;
        _watch.Tick += (_, _) => Refresh();
        Refresh();
    }

    delegate void WinEvent(nint hook, uint evt, nint hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint first, uint last, nint dll, WinEvent callback, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint hook);
    void WatchOrder(bool enabled)
    {
        if (enabled && _hooks.Count == 0)
        {
            foreach (var (first, last) in new (uint, uint)[] { (3, 3), (0x16, 0x17), (0x8004, 0x8004), (0x800B, 0x800B) })
            {
                var hook = SetWinEventHook(first, last, 0, _changedOrder, 0, 0, 0);
                if (hook != 0) _hooks.Add(hook);
            }
        }
        if (enabled) return;
        foreach (var hook in _hooks) UnhookWinEvent(hook);
        _hooks.Clear();
    }
    void OrderChanged(nint hook, uint evt, nint hwnd, int obj, int child, uint thread, uint time)
    {
        if (_disposed || _restackPending || child != 0 || (evt == 0x8004 && obj != 0 && obj != -4) ||
            (evt == 0x800B && (obj != 0 || !EmbeddedWindow.IsHosted(hwnd)))) return;
        _restackPending = true;
        _watch.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            _restackPending = false;
            if (_disposed) return;
            foreach (var host in _hosts.Values)
            {
                try { host.Restack(); }
                catch (Exception ex) { Log.Error("Positioning a desktop window widget", ex); }
            }
        });
    }

    // Explorer owns the icon view on both classic and layered Windows desktops.
    // Each widget is a small child alongside the icon list, so empty desktop space stays Explorer's.
    [DllImport("user32.dll")] static extern nint GetShellWindow();
    internal static nint DesktopView()
    {
        var shell = GetShellWindow();
        if (shell == 0) return 0;
        WmNative.GetWindowThreadProcessId(shell, out var explorer);
        foreach (var hwnd in WmNative.ZOrder().Keys)
        {
            if (WmNative.ClassName(hwnd) is not ("Progman" or "WorkerW")) continue;
            WmNative.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != explorer) continue;
            var view = Native.FindWindowEx(hwnd, 0, "SHELLDLL_DefView", null);
            if (view != 0 && WmNative.IsWindowVisible(view)) return view;
        }
        return 0;
    }

    public void Refresh()
    {
        WatchOrder(Items.Any(w => w.Interactive));
        if (Items.Count == 0) { _watch.Stop(); return; }
        _watch.Start();
        if (_desktop == 0 || !WmNative.IsWindowVisible(_desktop) || WmNative.ClassName(_desktop) != "SHELLDLL_DefView")
            _desktop = DesktopView();
        var parent = _desktop;
        var screens = ZoneManager.ScreensLeftToRight();
        foreach (var item in Items)
        {
            if (_hosts.TryGetValue(item.Id, out var host) && !host.AttachedTo(parent))
            {
                host.Dispose();
                _hosts.Remove(item.Id);
                host = null;
            }
            if (parent == 0 || screens.Count == 0) continue;
            try
            {
                if (host == null)
                {
                    host = new WidgetHost(parent, item, _makeTile, CommitBounds, _directory, ToggleMode);
                    _hosts.Add(item.Id, host);
                }
                var monitor = screens.FirstOrDefault(s => s.DeviceName == item.Monitor) ?? AppBarScreen.FromPrimaryScreen();
                host.Sync(item.Bounds(monitor.WorkingArea));
            }
            catch (Exception ex) { Log.Error($"Desktop widget {item.Title}", ex); }
        }
    }

    public void Add(WidgetKind kind, string title, string target, DesktopWindow? source, AppBarScreen monitor, bool interactive = false)
    {
        if (DesktopView() == 0) throw new InvalidOperationException("Windows Explorer's desktop is unavailable. Try again when it returns.");
        var area = monitor.WorkingArea;
        WmNative.GetDpiForMonitor(monitor.HMonitor, 0, out var dpi, out _);
        var scale = dpi > 0 ? dpi / 96d : 1d;
        var offset = (int)((20 + 34 * (Items.Count(w => w.Monitor == monitor.DeviceName) % 7)) * scale);
        interactive &= kind == WidgetKind.Window && source != null;
        var width = (int)((interactive ? 940 : 320) * scale);
        var height = (int)((interactive ? 650 : 205) * scale);
        var item = new WidgetLayout(Guid.NewGuid(), kind, title, target, monitor.DeviceName, 0, 0, 0, 0, source, interactive)
            .Place(monitor, new Rectangle(area.Right - width - offset, area.Top + offset, width, height));
        var previous = Items;
        _library.Save(Items.Append(item));
        Refresh();
        if (!_hosts.TryGetValue(item.Id, out var host))
        {
            _library.Save(previous);
            throw new InvalidOperationException("The widget could not attach to the desktop. Try again when Explorer is ready.");
        }
        host.PrimePreview();
        Changed?.Invoke();
    }

    void CommitBounds(Guid id, Rectangle bounds)
    {
        var screens = ZoneManager.ScreensLeftToRight();
        var monitor = screens.OrderByDescending(s => { var hit = Rectangle.Intersect(bounds, s.Bounds); return (long)hit.Width * hit.Height; }).First();
        try { _library.Save(Items.Select(w => w.Id == id ? w.Place(monitor, bounds) : w)); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Could not save widget position"); }
        Refresh();
    }

    public void Remove(WidgetLayout item)
    {
        DropHost(item.Id);
        _library.Save(Items.Where(w => w.Id != item.Id));
        WatchOrder(Items.Any(w => w.Interactive));
        if (Items.Count == 0) _watch.Stop();
        Changed?.Invoke();
    }

    void DropHost(Guid id)
    {
        if (!_hosts.TryGetValue(id, out var host)) return;
        host.Dispose();
        _hosts.Remove(id);
    }

    internal void ToggleMode(Guid id)
    {
        var item = Items.FirstOrDefault(w => w.Id == id && w.Kind == WidgetKind.Window);
        if (item == null) return;
        var next = item with { Interactive = !item.Interactive };
        if (next.Interactive)
        {
            // A small capture is readable as a thumbnail, but an app needs space for its controls.
            var monitor = ZoneManager.ScreensLeftToRight().FirstOrDefault(s => s.DeviceName == item.Monitor);
            if (monitor != null)
            {
                var rect = item.Bounds(monitor.WorkingArea);
                var scale = WmNative.ScaleFor(monitor.HMonitor);
                rect.Width = Math.Max(rect.Width, (int)(800 * scale));
                rect.Height = Math.Max(rect.Height, (int)(550 * scale));
                next = next.Place(monitor, rect);
            }
        }
        DropHost(id);
        try { _library.Save(Items.Select(w => w.Id == id ? next : w)); }
        finally { Refresh(); }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        WatchOrder(false);
        _watch.Stop();
        foreach (var host in _hosts.Values)
        {
            try { host.Dispose(); }
            catch (Exception ex) { Log.Error("Could not release a desktop widget during shutdown", ex); }
        }
        _hosts.Clear();
    }
}
