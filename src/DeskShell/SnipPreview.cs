using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DeskShell.Services;
using DeskShell.Viewer;
using DeskShell.WindowManagement;

namespace DeskShell;

public partial class App
{
    SnipPreview? _preview;
    readonly HashSet<AnnotationWindow> _markup = [];
    DispatcherTimer? _snipTimer;
    int _snipId;
    internal bool AwaitingSnip => _snipTimer != null;

    void CancelSnip()
    {
        ++_snipId;
        _snipTimer?.Stop();
        _snipTimer = null;
        _preview?.Close();
        if (Private || _quitting)
            foreach (var editor in _markup.ToArray()) editor.Close();
    }

    internal async void Snip()
    {
        CancelSnip();
        int id = _snipId;
        await Task.Delay(250);
        if (Private || _quitting || id != _snipId) return;
        long expires = Environment.TickCount64 + 90000;
        _snipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _snipTimer.Tick += (_, _) =>
        {
            if (Environment.TickCount64 >= expires || WmNative.GetAsyncKeyState(27) < 0) CancelSnip();
        };
        _snipTimer.Start();
        try { Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true }); }
        catch (Exception ex) { CancelSnip(); Log.Error("Could not start the snipping tool", ex); }
    }

    internal void PreviewSnip(Clip clip)
    {
        if (Private || !AwaitingSnip) return;
        CancelSnip();
        _preview = new SnipPreview(clip, () =>
        {
            if (Private) return;
            var previous = WmNative.GetForegroundWindow();
            var editor = new AnnotationWindow(clip.Picture!);
            _markup.Add(editor);
            editor.Closed += (_, _) =>
            {
                _markup.Remove(editor);
                if (!Private && !_quitting && WmNative.IsWindow(previous) &&
                    (WmNative.GetForegroundWindow() == 0 || WmNative.IsOwnWindow(WmNative.GetForegroundWindow())))
                    WmNative.SetForegroundWindow(previous);
            };
            editor.Show();
        });
        _preview.Closed += (_, _) => _preview = null;
        _preview.Show();
    }
}

internal sealed class SnipPreview : Window
{
    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();

    // A cancelled snip must never turn an unrelated copied image into a preview.
    internal static bool FromSnippingTool()
    {
        try
        {
            WmNative.GetWindowThreadProcessId(GetClipboardOwner(), out var pid);
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName.ToLowerInvariant() is "snippingtool" or "screenclippinghost" or "screensketch";
        }
        catch { return false; }
    }

    internal static (int X, int Y) Origin(System.Drawing.Rectangle screen, double dpi, double offset, double width)
        => (screen.Left + (screen.Width - (int)Math.Round(width * dpi)) / 2, screen.Top + (int)Math.Round(offset * dpi));

    internal SnipPreview(Clip clip, Action edit)
    {
        var screen = ZoneManager.ScreenAtCursor();
        var scale = WmNative.ScaleFor(screen.HMonitor);
        Title = "DeskShell screenshot";
        ShowActivated = ShowInTaskbar = false;
        Topmost = AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        Width = Math.Min(390, screen.Bounds.Width / scale);
        Height = 260;
        var panel = new DockPanel();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        var view = new Grid { ClipToBounds = true, Background = Brushes.Black, Margin = new Thickness(3,3,3,8),
            ToolTip = "Drag to share  ·  Scroll to zoom", Cursor = Cursors.Hand };
        var zoom = new ScaleTransform();
        var image = new Image { Source = clip.Picture, Stretch = Stretch.Uniform, RenderTransform = zoom };
        view.Children.Add(image);
        panel.Children.Add(view);
        var frame = new Border { Child = panel, CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(1),
            Padding = new Thickness(10) };
        frame.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "StrongEdgeBrush");
        Content = frame;
        void Zoom(double factor) => zoom.ScaleX = zoom.ScaleY = Math.Clamp(factor, 1, 8);
        AnnotationWindow.ActionButton(actions, "Zoom", "\uE71E", () => Zoom(zoom.ScaleX == 1 ? 2 : 1));
        AnnotationWindow.ActionButton(actions, "Edit", "\uED63", () => { Close(); edit(); }, true);
        AnnotationWindow.ActionButton(actions, "Dismiss", "\uE711", Close);
        view.MouseWheel += (_, e) => Zoom(zoom.ScaleX * (e.Delta > 0 ? 1.3 : 1 / 1.3));
        image.RenderTransformOrigin = new Point(.5,.5);
        Point? start = null;
        bool dragging = false;
        view.MouseLeftButtonDown += (_, e) => { start = e.GetPosition(view); view.CaptureMouse(); };
        view.MouseLeftButtonUp += (_, _) => view.ReleaseMouseCapture();
        view.LostMouseCapture += (_, _) => start = null;
        view.MouseMove += (_, e) =>
        {
            var p = e.GetPosition(view);
            if (view.ActualWidth > 0 && view.ActualHeight > 0)
                image.RenderTransformOrigin = new Point(p.X / view.ActualWidth, p.Y / view.ActualHeight);
            if (start == null || (p - start.Value).Length < 6 || e.LeftButton != MouseButtonState.Pressed || App.Private) return;
            view.ReleaseMouseCapture();
            dragging = true;
            try
            {
                var data = clip.Data();
                var file = Path.Combine(Path.GetTempPath(), $"DeskShell-{Guid.NewGuid():N}.png");
                clip.WritePicture(file);
                _ = Notch.ClipboardPage.DeleteLater(file);
                data.SetFileDropList(new System.Collections.Specialized.StringCollection { file });
                data.SetData("DeskShell.StashDrag", new MemoryStream([1]));
                if (DragDrop.DoDragDrop(view, data, DragDropEffects.Copy) == DragDropEffects.Copy && IsVisible) Close();
            }
            catch (Exception ex) { Log.Error("Could not share screenshot", ex); }
            finally { dragging = false; }
        };
        view.QueryContinueDrag += (_, e) => { if (App.Private || !IsVisible) e.Action = DragAction.Cancel; };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        long dismiss = Environment.TickCount64 + 12000;
        timer.Tick += (_, _) =>
        {
            if (dragging || IsMouseOver) dismiss = Environment.TickCount64 + 12000;
            if (Environment.TickCount64 >= dismiss || App.Private || !dragging && WmNative.GetAsyncKeyState(27) < 0) Close();
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeNonActivating(hwnd);
            var pos = Origin(screen.Bounds, scale, App.IslandInset(screen) + App.TopDockHeight(screen) + 8, Width);
            WmNative.SetWindowPos(hwnd, WmNative.HWND_TOPMOST, pos.X, pos.Y, (int)Math.Round(Width * scale),
                (int)Math.Round(Height * scale), WmNative.SWP_NOACTIVATE);
            timer.Start();
        };
        Closed += (_, _) => timer.Stop();
    }
}
