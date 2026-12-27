using System.Runtime.InteropServices;
using System.Windows.Threading;
using DeskShell.Services;
using ManagedShell.AppBar;
using ManagedShell.WindowsTasks;
using static DeskShell.WindowManagement.WmNative;

namespace DeskShell.WindowManagement;

/// <summary>Only normal task windows on the current virtual desktop participate.</summary>
internal sealed partial class AutoTiler
{
    internal record Entry(nint Handle, uint Pid, string Title, nint Monitor);
    readonly record struct Key(nint Handle, uint Pid);
    sealed record Placement(RECT Original, RECT Target, long RequestedAt);
    readonly Dictionary<Key, Placement> _placed = [];
    readonly HashSet<Key> _floating = [];
    readonly List<Key> _order = [];
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    readonly DispatcherTimer _pending = new(DispatcherPriority.Background);
    nint _drag;
    internal bool Enabled => App.Settings.ShowIsland && App.Settings.UseShellBar && App.Settings.AutoTile;
    internal bool Managed(nint h) => _placed.Count != 0 && _placed.ContainsKey(Identify(h));
    internal bool Floating(Entry e) => _floating.Contains(new(e.Handle, e.Pid));

    [DllImport("user32.dll")] static extern bool IsHungAppWindow(nint h);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h, int attr, out int value, int size);

    internal AutoTiler()
    {
        // Foreground and task-list changes handle the fast path. Also catch background
        // minimisation, virtual desktop transitions and work area changes.
        _pending.Interval = TimeSpan.FromMilliseconds(180);
        _pending.Tick += (_, _) => { _pending.Stop(); Refresh(); };
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += (_, _) => Refresh();
    }

    static Key Identify(nint h)
    {
        GetWindowThreadProcessId(h, out var pid);
        return new(h, pid);
    }

    internal void Configure()
    {
        if (!Enabled) { Stop(animate: App.Settings.UseShellBar && App.Settings.ShowIsland); return; }
        _timer.Start();
        Request();
    }

    internal void Request()
    {
        if (Enabled && _timer.IsEnabled && !_pending.IsEnabled) _pending.Start();
    }

    internal void BeginMove(nint h)
    {
        _moving.Remove(Identify(h));
        if (Enabled) _drag = h;
    }
    internal void EndMove(nint h)
    {
        _drag = 0;
        if (!Enabled) return;
        var key = Identify(h);
        if (_placed.Remove(key)) _floating.Add(key);
        Request();
    }

    internal void ToggleFloat(Entry e)
    {
        var key = new Key(e.Handle, e.Pid);
        if (_floating.Add(key))
        {
            if (_placed.Remove(key, out var p)) Restore(key, p, animate: true);
        }
        else _floating.Remove(key);
        Refresh();
    }

    internal void Promote(Entry e)
    {
        var key = new Key(e.Handle, e.Pid);
        _floating.Remove(key);
        _order.Remove(key);
        _order.Insert(0, key);
        Refresh();
    }

    internal void Reset()
    {
        _floating.Clear();
        Refresh();
    }

    const long Topmost = 8;
    const int Cloaked = 14;

    static bool Frame(nint h, out RECT frame) =>
        WmNative.DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out frame, Marshal.SizeOf<RECT>()) == 0 || GetWindowRect(h, out frame);

    internal List<Entry> Windows()
    {
        var items = new List<Entry>();
        var windows = App.Instance.Shell?.Tasks.GroupedWindows?.SourceCollection?.OfType<ApplicationWindow>().ToArray() ?? [];
        foreach (var w in windows)
        {
            var h = w.Handle;
            if (!w.ShowInTaskbar || !IsWindowVisible(h) || IsIconic(h) || IsZoomed(h) || IsOwnWindow(h) ||
                !WindowPlacer.CanAutoSize(h) || (GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64() & Topmost) != 0 ||
                Desktop.EmbeddedWindow.SkipPlacement(h) || App.Instance.IsParked(h) || IsHungAppWindow(h) ||
                DwmGetWindowAttribute(h, Cloaked, out int cloaked, sizeof(int)) != 0 || cloaked != 0 ||
                string.IsNullOrWhiteSpace(w.Title) || WindowPlacer.RuleFor(w) != null) continue;
            var key = Identify(h);
            if (NamedWorkspaces.RecentlyPlaced(h))
            {
                _placed.Remove(key);
                _floating.Add(key);
            }
            items.Add(new(h, key.Pid, w.Title, MonitorFromWindow(h, 2)));
        }
        return items;
    }

    internal void Refresh()
    {
        if (!Enabled || DesktopSwitcher.Switching || App.SensitiveHidden || GameMode.Active || _drag != 0 && IsWindow(_drag)) return;
        try
        {
            bool Gone(Key k) => !IsWindow(k.Handle) || Identify(k.Handle) != k;
            _order.RemoveAll(Gone);
            _floating.RemoveWhere(Gone);
            foreach (var key in _placed.Keys.ToArray())
                if (Gone(key) || Desktop.EmbeddedWindow.SkipPlacement(key.Handle) || App.Instance.IsParked(key.Handle))
                    _placed.Remove(key);
            Arrange(Windows());
        }
        catch (Exception ex) { Log.Error("Automatic tiling failed", ex); }
    }

    internal void Arrange(List<Entry> windows)
    {
        foreach (var e in windows)
        {
            var key = new Key(e.Handle, e.Pid);
            if (!_order.Contains(key)) _order.Add(key);
        }
        var screens = AppBarScreen.FromAllScreens();
        foreach (var screen in screens)
        {
            if (App.Fullscreen?.IsCovered(screen.HMonitor) == true) continue;
            var group = windows.Where(e => e.Monitor == screen.HMonitor && !Floating(e))
                .Select(e => new Key(e.Handle, e.Pid)).Distinct().OrderBy(k => _order.IndexOf(k)).ToArray();
            if (group.Length == 0) continue;
            var b = screen.Bounds;
            if (group.Any(k => !_placed.ContainsKey(k) && Frame(k.Handle, out var f) && f.Left <= b.Left && f.Top <= b.Top &&
                f.Right >= b.Right && f.Bottom >= b.Bottom)) continue;
            var a = screen.WorkingArea;
            var scale = ScaleFor(screen.HMonitor);
            var top = Math.Max(a.Top, b.Top + (int)Math.Ceiling(App.IslandInset(screen) * scale));
            var tiles = Layout(new(a.Left, top, a.Right, a.Bottom), group.Length,
                (int)Math.Round(Math.Clamp(App.Settings.ZoneGap, 0, 64) * scale), App.Settings.TileMaster);
            if (tiles.Any(t => t.Width < 240 * scale || t.Height < 140 * scale)) continue;
            for (var i = 0; i < group.Length; i++) Place(group[i], tiles[i]);
        }
    }

    void Place(Key key, RECT target)
    {
        var h = key.Handle;
        if (!Frame(h, out var current) || !GetWindowRect(h, out var outer) || Identify(h) != key) return;
        _placed.TryGetValue(key, out var prior);
        if (prior?.Target.Equals(target) == true &&
            (Near(current, target) || Environment.TickCount64 - prior.RequestedAt < 600)) return;
        // Respect minimum sizes and apps that manage their own geometry instead of fighting them every tick.
        if (prior?.Target.Equals(target) == true)
        {
            _placed.Remove(key);
            _floating.Add(key);
            return;
        }
        int l = current.Left - outer.Left, t = current.Top - outer.Top;
        var bounds = new RECT(target.Left - l, target.Top - t, target.Right + outer.Right - current.Right,
            target.Bottom + outer.Bottom - current.Bottom);
        // A tile can be reclaimed while it is still returning to its floating bounds.
        var original = prior?.Original ?? (_moving.TryGetValue(key, out var returning) ? returning.To : outer);
        _moving.Remove(key);
        if (Near(current, target) || Transition(key, outer, bounds))
            _placed[key] = new(original, target, Environment.TickCount64);
        else _floating.Add(key);
    }

    static bool Near(RECT a, RECT b) => Math.Abs(a.Left - b.Left) <= 3 && Math.Abs(a.Right - b.Right) <= 3 &&
        Math.Abs(a.Top - b.Top) <= 3 && Math.Abs(a.Bottom - b.Bottom) <= 3;

    static bool Move(nint h, RECT r) => SetWindowPos(h, 0, r.Left, r.Top, r.Width, r.Height,
        SWP_NOACTIVATE | SWP_NOZORDER | 0x4000); // SWP_ASYNCWINDOWPOS

    void Restore(Key key, Placement p, bool animate)
    {
        var h = key.Handle;
        bool interrupted = _moving.Remove(key);
        if (Identify(h) != key || Desktop.EmbeddedWindow.SkipPlacement(h) || App.Instance.IsParked(h) ||
            IsIconic(h) || IsZoomed(h) || !Frame(h, out var current) || (!interrupted && !Near(current, p.Target))) return;
        var r = p.Original;
        if (AppBarScreen.FromAllScreens().Any(s => s.WorkingArea.IntersectsWith(new(r.Left, r.Top, r.Width, r.Height))))
        {
            if (animate && GetWindowRect(h, out var outer)) Transition(key, outer, r);
            else Move(h, r);
        }
    }

    internal void Stop() => Stop(animate: false);

    void Stop(bool animate)
    {
        _timer.Stop();
        _pending.Stop();
        foreach (var (key, placement) in _placed) Restore(key, placement, animate);
        if (!animate)
        {
            foreach (var (key, motion) in _moving)
                if (Identify(key.Handle) == key && !IsIconic(key.Handle) && !IsZoomed(key.Handle) &&
                    !Desktop.EmbeddedWindow.SkipPlacement(key.Handle) && !App.Instance.IsParked(key.Handle))
                    Move(key.Handle, motion.To);
            _moving.Clear();
            DetachRendering();
        }
        _placed.Clear();
        _floating.Clear();
        _order.Clear();
        _drag = 0;
    }

    internal static RECT[] Layout(RECT area, int count, int gap, bool master)
    {
        var result = new RECT[count];
        void Split(RECT r, int index, int n)
        {
            if (n == 1) { result[index] = r; return; }
            bool lead = master && index == 0;
            int first = lead ? 1 : (n + 1) / 2;
            double ratio = lead ? 0.56 : (double)first / n;
            var a = r;
            var b = r;
            if (r.Width >= r.Height)
            {
                a.Right = r.Left + (int)((r.Width - gap) * ratio);
                b.Left = a.Right + gap;
            }
            else
            {
                a.Bottom = r.Top + (int)((r.Height - gap) * ratio);
                b.Top = a.Bottom + gap;
            }
            Split(a, index, first);
            Split(b, index + first, n - first);
        }
        if (count > 0) Split(new(area.Left + gap, area.Top + gap, area.Right - gap, area.Bottom - gap), 0, count);
        return result;
    }
}
