using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace DeskShell;

/// <summary>Tracks one monitor in physical pixels, even while the dock's HWND is hidden.</summary>
internal sealed class DockAutoHide : IDisposable
{
    readonly Window _window;
    readonly DockSystemPanel _system;
    readonly Rectangle _edge, _band;
    readonly DispatcherTimer _pointer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
    bool? _showing;
    long _leaveAt;

    internal DockAutoHide(Window window, DockSystemPanel system, Rectangle bounds, double scale, double height, string zone)
    {
        _window = window;
        _system = system;
        _edge = RevealArea(bounds, scale, zone);
        _band = Rectangle.FromLTRB(bounds.Left, bounds.Bottom - (int)Math.Ceiling((height + 5) * scale), bounds.Right, bounds.Bottom);
        _pointer.Tick += (_, _) => CheckPointer();
    }

    internal static Rectangle RevealArea(Rectangle bounds, double scale, string zone)
    {
        var third = bounds.Width / 3;
        var (left, right) = zone switch
        {
            "left" => (bounds.Left, bounds.Left + third),
            "centre" => (bounds.Left + third, bounds.Right - third),
            "right" => (bounds.Right - third, bounds.Right),
            _ => (bounds.Left, bounds.Right)
        };
        return Rectangle.FromLTRB(left, bounds.Bottom - (int)Math.Ceiling(3 * scale), right, bounds.Bottom);
    }

    internal void Update(bool fullscreen, bool autoHide)
    {
        if (fullscreen || !autoHide)
        {
            _pointer.Stop();
            SetVisible(!fullscreen, immediate: fullscreen);
            return;
        }
        if (_pointer.IsEnabled) return;
        _leaveAt = 0;
        _pointer.Start();
        CheckPointer();
    }

    void CheckPointer()
    {
        if (!Native.GetCursorPos(out var cursor)) return;
        var menu = Mouse.Captured is ContextMenu { PlacementTarget: { } target } && Window.GetWindow(target) == _window;
        Track(cursor.X, cursor.Y, Environment.TickCount64, menu || _system.IsFlyoutOpen || _window.IsMouseCaptureWithin);
    }

    internal void Track(int x, int y, long now, bool interacting)
    {
        if (!_pointer.IsEnabled) return;
        // Once revealed, allow travel across the gap between the app and system pills.
        // Re-entering during a fade reverses it without another trip to the edge.
        var inBand = _window.IsVisible && _window.Opacity > 0 && _band.Contains(x, y);
        if (_edge.Contains(x, y) || inBand || interacting)
        {
            _leaveAt = now + 300;
            SetVisible(true);
        }
        else if (now >= _leaveAt) SetVisible(false);
    }

    void SetVisible(bool show, bool immediate = false)
    {
        if (_showing == show && !immediate) return;
        var animate = !immediate && _showing.HasValue && SystemParameters.ClientAreaAnimation;
        _showing = show;
        var from = _window.Opacity;
        var to = show ? 1.0 : 0.0;
        _window.BeginAnimation(UIElement.OpacityProperty, null);
        _window.Opacity = to;
        if (!animate || from == to)
        {
            _window.Visibility = show ? Visibility.Visible : Visibility.Hidden;
            return;
        }

        var fade = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(show ? 140 : 180))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        if (!show) fade.Completed += (_, _) =>
        {
            if (_showing == false) _window.Visibility = Visibility.Hidden;
        };
        _window.BeginAnimation(UIElement.OpacityProperty, fade);
        if (show) _window.Visibility = Visibility.Visible;
    }

    public void Dispose()
    {
        _pointer.Stop();
        _showing = null;
        _window.BeginAnimation(UIElement.OpacityProperty, null);
    }
}
