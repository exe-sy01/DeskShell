using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace DeskShell.Notch;

/// <summary>The small click-through glow window isolates animation from the clock and open panel.</summary>
sealed class NotchGlow : Window
{
    readonly GlowStrip _strip = new();
    IntPtr _hwnd;

    public NotchGlow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        IsHitTestVisible = false;
        Left = Top = -20000;
        Width = Height = 1;
        Title = "DeskShell Notch Glow";
        Content = _strip;
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            // Click-through and never focused: the notch underneath gets the mouse.
            WindowManagement.WmNative.AddExStyle(_hwnd, 0x20 /* TRANSPARENT */ | 0x80 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */);
        };
    }

    public void Configure(NotchStyle style) =>
        _strip.Configure(UI.Parse(style.GlowColor, Color.FromRgb(0xE0, 0x40, 0xFB)), style.ActiveGlow, style.GlowSpeed);

    public void SetContour(double barWidth, double x = 0, double width = 0, double height = 0, double ear = 0, double radius = 0) =>
        _strip.SetContour(barWidth, x, width, height, ear, radius);

    public void SetEdge(Geometry edge) => _strip.SetEdge(edge);

    /// <summary>Puts the glow exactly over the notch (physical pixels) and above it.</summary>
    public void PlaceOver(int x, int y, int w, int h, double width, double height)
    {
        Width = width;
        Height = height;
        if (_hwnd == IntPtr.Zero) return;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }
}
