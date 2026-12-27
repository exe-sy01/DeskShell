using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ManagedShell.AppBar;
using ManagedShell.WindowsTasks;
using static DeskShell.WindowManagement.WmNative;
using Rectangle = System.Drawing.Rectangle;

namespace DeskShell.WindowManagement;

internal sealed class DockPreview : ThumbnailWindow
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(35) };
    ZoneOverlay? _outline;
    Card? _press;
    Point _start;
    WINDOWPLACEMENT _placement;
    double _sourceScale;
    bool _max;
    long _leaveAt;
    int _page;
    internal bool Live => Cards.Any(c => c.Thumb != 0);

    internal void Open(FrameworkElement anchor, ApplicationWindow[] windows, AppBarScreen screen, bool top)
    {
        ShowActivated = false;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7) };
        Content = row;
        var scale = ScaleFor(screen.HMonitor);
        var bounds = screen.Bounds;
        int count = Math.Min(windows.Length, Math.Clamp((int)(bounds.Width / scale / 245), 1, 5));
        void Build()
        {
            ClearCards();
            row.Children.Clear();
            for (int i = _page; i < Math.Min(_page + count, windows.Length); i++)
            {
                var card = MakeCard(windows[i], 230, 158, false);
                card.Root.ToolTip = "Drag to place · Esc to cancel" + (windows.Length > count ? " · Scroll for more" : "");
                card.Root.MouseLeftButtonDown += (_, e) =>
                {
                    if (App.Private || !IsWindow(card.Window.Handle)) return;
                    _placement = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                    if (!GetWindowPlacement(card.Window.Handle, ref _placement)) return;
                    _sourceScale = ScaleFor(MonitorFromWindow(card.Window.Handle, 2));
                    _max = IsZoomed(card.Window.Handle) || IsIconic(card.Window.Handle) && (_placement.flags & 2) != 0;
                    _start = e.GetPosition(this);
                    if (card.Root.CaptureMouse())
                    {
                        _press = card;
                        AltTabHook.CancelDrag = Cancel;
                    }
                };
                card.Root.LostMouseCapture += (_, _) => { if (_press == card) Close(); };
                row.Children.Add(card.Root);
            }
        }
        Build();
        MouseWheel += (_, e) =>
        {
            if (_press != null || count == windows.Length) return;
            _page = Math.Clamp(_page - Math.Sign(e.Delta), 0, windows.Length - count);
            Build();
            UpdateLayout();
            RegisterThumbnails();
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_press is not { } pressed) return;
            UpdateDrag(e.GetPosition(this));
            var hwnd = pressed.Window.Handle;
            var dragging = _outline != null;
            var pos = dragging ? Destination(ZoneManager.ScreenAtCursor()) : default;
            bool commit = !App.Private && IsWindow(hwnd) && GetAsyncKeyState(27) >= 0;
            Close();
            if (!commit) return;
            if (dragging && !Desktop.EmbeddedWindow.IsHosted(hwnd)) Place(hwnd, pos, _max);
            WmNative.Activate(hwnd);
        };
        MouseMove += (_, e) => UpdateDrag(e.GetPosition(this));
        // Release before HWND destruction, which also raises LostMouseCapture.
        Closing += (_, _) =>
        {
            if (AltTabHook.CancelDrag == Cancel) AltTabHook.CancelDrag = null;
            _timer.Stop();
            var captured = _press;
            _press = null;
            captured?.Root.ReleaseMouseCapture();
            _outline?.Close();
            ClearCards();
        };
        _timer.Tick += (_, _) =>
        {
            if (App.Private || GetAsyncKeyState(27) < 0 || !anchor.IsVisible || _press != null && !IsWindow(_press.Window.Handle))
            { Close(); return; }
            if (anchor.IsMouseOver || IsMouseOver || _press != null) _leaveAt = Environment.TickCount64 + 310;
            else if (Environment.TickCount64 >= _leaveAt) Close();
        };
        var center = anchor.PointToScreen(new Point(anchor.ActualWidth / 2, top ? anchor.ActualHeight : 0));
        var w = Math.Min(bounds.Width, (int)Math.Ceiling((230 * count + 14) * scale));
        var h = Math.Min(bounds.Height, (int)Math.Ceiling(172 * scale));
        int x = Math.Clamp((int)center.X - w/2, bounds.Left, bounds.Right - w);
        int y = Math.Clamp((int)center.Y + (top ? 14 : -h-14), bounds.Top, bounds.Bottom - h);
        SourceInitialized += (_, _) => Native.MakeNonActivating(Hwnd);
        PlaceOn(new Rectangle(x,y,w,h));
        UpdateLayout();
        RegisterThumbnails();
        _leaveAt = Environment.TickCount64 + 360;
        _timer.Start();
    }

    internal void Cancel()
    {
        if (IsVisible) Close();
    }

    void UpdateDrag(Point cursor)
    {
        if (_press == null || _outline == null && (cursor - _start).Length < 6) return;
        _outline ??= new ZoneOverlay();
        var target = ZoneManager.ScreenAtCursor();
        var area = target.WorkingArea;
        var r = _max ? new RECT(area.Left, area.Top, area.Right, area.Bottom) : Destination(target);
        _outline.ShowOutline(r);
    }

    RECT Destination(AppBarScreen screen)
    {
        GetCursorPos(out var p);
        return Target(screen.WorkingArea, p.X, p.Y, _placement.rcNormalPosition, ScaleFor(screen.HMonitor) / _sourceScale);
    }

    internal static RECT Target(Rectangle work, int x, int y, RECT normal, double ratio)
    {
        var w = Math.Clamp((int)Math.Round(normal.Width * ratio), Math.Min(120, work.Width), work.Width);
        var h = Math.Clamp((int)Math.Round(normal.Height * ratio), Math.Min(80, work.Height), work.Height);
        int l = Math.Clamp(x - w/2, work.Left, work.Right - w);
        int t = Math.Clamp(y - h/2, work.Top, work.Bottom - h);
        return new RECT(l,t,l+w,t+h);
    }

    internal static void Place(IntPtr hwnd, RECT pos, bool max)
    {
        if (IsIconic(hwnd) || IsZoomed(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        for (int pass = 0; pass < 2; pass++)
            SetWindowPos(hwnd, 0, pos.Left, pos.Top, pos.Width, pos.Height, SWP_NOACTIVATE | SWP_NOZORDER);
        if (max) ShowWindow(hwnd, SW_MAXIMIZE);
    }

    protected override void OnHover(Card card) => Highlight(card);
    protected override void OnPick(Card card) { }
    protected override void OnWindowClosed(ApplicationWindow window) => Close();
}
