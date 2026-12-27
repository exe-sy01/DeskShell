using System.Diagnostics;
using System.Windows.Media;
using DeskShell.Services;
using static DeskShell.WindowManagement.WmNative;

namespace DeskShell.WindowManagement;

internal sealed partial class AutoTiler
{
    sealed record Motion(RECT From, RECT To, long Started, double Duration);
    readonly Dictionary<Key, Motion> _moving = [];
    readonly List<Key> _finished = [];
    bool _rendering;
    long _lastFrame;

    internal static RECT Interpolate(RECT from, RECT to, double progress)
    {
        var t = Math.Clamp(progress, 0, 1);
        var ease = 1 - Math.Pow(1 - t, 3);
        int Blend(int a, int b) => (int)Math.Round(a + (b - a) * ease);
        return new(Blend(from.Left, to.Left), Blend(from.Top, to.Top),
            Blend(from.Right, to.Right), Blend(from.Bottom, to.Bottom));
    }

    bool Transition(Key key, RECT from, RECT to)
    {
        _moving.Remove(key);
        if (!DesktopSwitcher.Animate || !IsWindowVisible(key.Handle) || Near(from, to))
            return Move(key.Handle, to);

        // Each window starts from its actual outer bounds, even on a mid-flight reversal.
        _moving[key] = new(from, to, Stopwatch.GetTimestamp(), App.Settings.Floating.Duration(235));
        if (!_rendering)
        {
            _rendering = true;
            _lastFrame = 0;
            CompositionTarget.Rendering += RenderTiles;
        }
        return true;
    }

    void RenderTiles(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_lastFrame, now).TotalMilliseconds < 7) return;
        _lastFrame = now;
        _finished.Clear();
        var pause = GameMode.Active || App.SensitiveHidden || DesktopSwitcher.Switching;
        foreach (var (key, motion) in _moving)
        {
            var h = key.Handle;
            if (pause || h == _drag || !IsWindowVisible(h) || IsZoomed(h) || IsIconic(h) || Identify(h) != key ||
                Desktop.EmbeddedWindow.SkipPlacement(h) || App.Instance.IsParked(h) ||
                App.Fullscreen?.IsCovered(MonitorFromWindow(h, 2)) == true ||
                DwmGetWindowAttribute(h, Cloaked, out int cloaked, sizeof(int)) != 0 || cloaked != 0)
            {
                if (_placed.TryGetValue(key, out var pending)) _placed[key] = pending with { Target = default };
                _finished.Add(key);
                continue;
            }
            var progress = DesktopSwitcher.Animate ? Stopwatch.GetElapsedTime(motion.Started, now).TotalMilliseconds / motion.Duration : 1;
            if (!Move(h, Interpolate(motion.From, motion.To, progress)))
            {
                _placed.Remove(key);
                _floating.Add(key);
                _finished.Add(key);
            }
            else if (progress >= 1) _finished.Add(key);
        }
        foreach (var key in _finished) _moving.Remove(key);
        if (_moving.Count == 0) DetachRendering();
    }

    void DetachRendering()
    {
        if (!_rendering) return;
        CompositionTarget.Rendering -= RenderTiles;
        _rendering = false;
    }
}
