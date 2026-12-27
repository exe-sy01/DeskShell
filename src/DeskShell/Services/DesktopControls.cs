using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DeskShell.WindowManagement;

namespace DeskShell.Services;

internal static class PowerModes
{
    internal static readonly (string Name, Guid Id)[] Choices =
    [
        ("Efficiency", new("961cc777-2547-4f9d-8174-7d86181b8a7a")),
        ("Balanced", Guid.Empty),
        ("Performance", new("ded574b5-45a0-4f42-8737-46345c09c238"))
    ];

    [DllImport("powrprof.dll")] static extern uint PowerGetUserConfiguredACPowerMode(out Guid mode);
    [DllImport("powrprof.dll")] static extern uint PowerGetUserConfiguredDCPowerMode(out Guid mode);
    [DllImport("powrprof.dll")] static extern uint PowerSetUserConfiguredACPowerMode(in Guid mode);
    [DllImport("powrprof.dll")] static extern uint PowerSetUserConfiguredDCPowerMode(in Guid mode);

    internal static Guid? Current()
    {
        try
        {
            Guid id;
            var error = SystemParameters.PowerLineStatus == PowerLineStatus.Offline ?
                PowerGetUserConfiguredDCPowerMode(out id) : PowerGetUserConfiguredACPowerMode(out id);
            if (error == 0 && Choices.Any(c => c.Id == id)) return id;
        }
        catch (EntryPointNotFoundException) { }
        return null;
    }

    internal static bool Set(Guid id)
    {
        if (!Choices.Any(c => c.Id == id)) return false;
        try
        {
            return (SystemParameters.PowerLineStatus == PowerLineStatus.Offline ?
                PowerSetUserConfiguredDCPowerMode(in id) : PowerSetUserConfiguredACPowerMode(in id)) == 0;
        }
        catch (EntryPointNotFoundException) { return false; }
    }
}

internal sealed class DesktopPicker : Window
{
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("gdi32.dll")] static extern uint GetPixel(nint dc, int x, int y);

    internal static string? Hex(uint pixel) => pixel == uint.MaxValue ? null :
        $"#{pixel & 255:X2}{(pixel >> 8) & 255:X2}{(pixel >> 16) & 255:X2}";

    internal DesktopPicker()
    {
        Title = "Click to copy colour · Esc to cancel";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = Topmost = true;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromArgb(1,0,0,0));
        Cursor = Cursors.Cross;
        Loaded += (_, _) =>
        {
            WmNative.SetWindowPos(new WindowInteropHelper(this).Handle, -1, GetSystemMetrics(76), GetSystemMetrics(77),
                GetSystemMetrics(78), GetSystemMetrics(79), WmNative.SWP_SHOWWINDOW);
            Activate();
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Deactivated += (_, _) => { if (IsVisible) Close(); };
        PreviewMouseUp += async (_, e) =>
        {
            bool clicked = WmNative.GetCursorPos(out var point) && e.ChangedButton == MouseButton.Left;
            Close();
            if (!clicked) return;
            await Task.Delay(80);
            if (App.SensitiveHidden) return;
            var dc = GetDC(0);
            if (dc == 0) return;
            uint pixel;
            try { pixel = GetPixel(dc, point.X, point.Y); }
            finally { ReleaseDC(0, dc); }
            if (Hex(pixel) is { } text)
                try { Clipboard.SetText(text); } catch (ExternalException) { }
        };
    }
}
