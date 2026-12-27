using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DeskShell.Services;
using DeskShell.WindowManagement;
using ManagedShell.WindowsTasks;

namespace DeskShell;

public partial class DockWindow
{
    DockPreview? _preview;
    readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(360) };
    Button? _hot;
    Button? _pressed;
    object? _moving;
    Point _down;
    bool _drag;
    FrameworkElement? _target;

    static Button? ButtonAt(object source)
    {
        for (var node = source as Visual; node != null; node = VisualTreeHelper.GetParent(node) as Visual)
            if (node is Button b) return b;
        return null;
    }

    void IslandInput(Border border, string key)
    {
        border.PreviewMouseLeftButtonDown += (_, e) =>
        {
            bool alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
            if (!alt && key is "apps" or "system" && ButtonAt(e.OriginalSource) != null) return;
            BeginMove(key, e);
            if (alt || ButtonAt(e.OriginalSource) == null)
            {
                e.Handled = true;
                CaptureMouse();
            }
        };
    }

    void BeginMove(object source, MouseButtonEventArgs e)
    {
        _down = e.GetPosition(this);
        _moving = source;
        _drag = false;
        ClosePreview();
    }

    void EnableDockInput(FloatingLayout layout)
    {
        PinList.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!e.Handled && ButtonAt(e.OriginalSource)?.DataContext is DockPinItem item) BeginMove(item, e);
        };
        PreviewMouseMove += (_, e) =>
        {
            if (_moving == null || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (!_drag && (p - _down).Length < 6) return;
            _drag = true;
            AltTabHook.CancelDrag = CancelMove;
            if (!IsMouseCaptured && !CaptureMouse()) { EndMove(false); return; }
            if (WmNative.GetAsyncKeyState(27) < 0) { EndMove(false); return; }
            Cursor = Cursors.SizeWE;
            FrameworkElement? target = null;
            if (_moving is string)
                target = _islands.Values.FirstOrDefault(b => b.IsVisible && Inside(b, p));
            else
            {
                var local = TranslatePoint(p, PinList);
                if (PinList.InputHitTest(local) is DependencyObject hit)
                    target = ItemsControl.ContainerFromElement(PinList, hit) as FrameworkElement;
                var x = TranslatePoint(p, Apps).X;
                if (x < 10) Apps.LineLeft();
                else if (x > Apps.ActualWidth - 10) Apps.LineRight();
            }
            if (_target != target)
            {
                _target?.ClearValue(OpacityProperty);
                _target = target;
                if (_target != null) _target.Opacity = .5;
            }
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_moving == null) return;
            e.Handled = _drag;
            EndMove(_drag && WmNative.GetAsyncKeyState(27) >= 0);
        };
        LostMouseCapture += (_, e) => { if (e.OriginalSource == this && _moving != null) EndMove(false); };
        if (!layout.Enabled) return;
        _hover.Tick += (_, _) => OpenPreview();
        Apps.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Released) return;
            var button = ButtonAt(e.OriginalSource);
            if (_hot == button) return;
            ClosePreview();
            _hot = button;
            if (button == null) return;
            Animate(button, layout.Magnify ? 1.14 : 1);
            if (layout.Previews && Windows(button).Any())
            {
                ToolTipService.SetIsEnabled(button, false);
                _hover.Start();
            }
        };
        Apps.MouseLeave += (_, _) =>
        {
            _hover.Stop();
            if (_hot != null) Animate(_hot, 1);
            _hot = null;
        };
        Apps.PreviewMouseDown += (_, e) =>
        {
            _hover.Stop();
            _preview?.Close();
            if (ButtonAt(e.OriginalSource) is Button b) Animate(_pressed = b, .9);
        };
        Apps.PreviewMouseUp += (_, e) =>
        {
            if (ButtonAt(e.OriginalSource) is Button b)
            {
                _pressed = null;
                _hot = b.IsMouseOver ? b : null;
                Animate(b, layout.Magnify && b.IsMouseOver ? 1.14 : 1, e.ChangedButton == MouseButton.Middle ||
                    e.ChangedButton == MouseButton.Left && b.DataContext is DockPinItem { IsRunning: false });
            }
        };
    }

    bool Inside(FrameworkElement element, Point p) => new Rect(element.RenderSize).Contains(TranslatePoint(p, element));

    void CancelMove() => EndMove(false);

    void EndMove(bool commit)
    {
        if (AltTabHook.CancelDrag == CancelMove) AltTabHook.CancelDrag = null;
        if (_drag && _pressed != null) { Animate(_pressed, 1); _pressed = null; }
        var source = _moving;
        var target = _target;
        _moving = _target = null;
        _drag = false;
        Cursor = null;
        target?.ClearValue(OpacityProperty);
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (!commit || target == null) return;
        if (source is DockPinItem pin && target.DataContext is DockPinItem other)
            DockPins.Move(pin, DockPins.Items.IndexOf(other));
        if (source is string id && _islands.FirstOrDefault(pair => pair.Value == target).Key is { } key && id != key)
            App.Instance.MoveIsland(id, key);
    }

    static void Animate(Button b, double scale, bool launch = false)
    {
        var style = App.Settings.Floating;
        if (!style.Motion) { b.RenderTransform = Transform.Identity; return; }
        var from = b.RenderTransform.Value.M11;
        b.RenderTransformOrigin = new Point(.5,.5);
        var zoom = new ScaleTransform(scale, scale);
        b.RenderTransform = zoom;
        var easing = new DoubleAnimation(from, scale, TimeSpan.FromMilliseconds(style.Duration(launch ? 330 : 135)))
        {
            EasingFunction = launch ? new BackEase { Amplitude = 1.4, EasingMode = EasingMode.EaseOut }
                : new QuadraticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
        };
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, easing);
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, easing);
    }

    static IEnumerable<ApplicationWindow> Windows(Button b) => b.DataContext switch
    {
        DockPinItem pin => pin.Windows,
        ApplicationWindow window => [window],
        _ => []
    };

    void OpenPreview()
    {
        _hover.Stop();
        if (_disposed || _hot is not { IsMouseOver: true } button || App.Private ||
            !IsVisible || Mouse.Captured != null || Mouse.LeftButton == MouseButtonState.Pressed) return;
        var windows = Windows(button).Where(w => WmNative.IsWindow(w.Handle)).ToArray();
        if (windows.Length == 0) return;
        var preview = _preview = new DockPreview();
        preview.Closed += (_, _) => _preview = null;
        preview.Open(button, windows, Screen, App.Settings.Floating.Top);
    }

    void ClosePreview()
    {
        _hover.Stop();
        if (_hot != null) Animate(_hot, 1);
        _hot = null;
        _preview?.Close();
    }
}
