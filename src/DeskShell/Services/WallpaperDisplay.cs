using System.Runtime.InteropServices;
using ManagedShell.AppBar;

namespace DeskShell.Services;

/// <summary>Keep saved choices on the monitor interface. Only the current desktop order is sent to Wallpaper Engine.</summary>
internal sealed record WallpaperDisplay(string Id, string Label)
{
    internal static WallpaperDisplay[] Connected()
    {
        // Wallpaper Engine's default target is the main screen. Windows may enumerate
        // a secondary screen first. Keep the remaining screens in native order.
        var screens = AppBarScreen.FromAllScreens().OrderByDescending(screen => screen.Primary);
        var result = new List<WallpaperDisplay>();
        foreach (var screen in screens)
        {
            var device = screen.DeviceName;
            var id = MonitorId(device);
            var name = device.Replace(@"\\.\DISPLAY", "Display ", StringComparison.OrdinalIgnoreCase);
            var bounds = screen.Bounds;
            var primary = screen.Primary ? " · Main" : "";
            result.Add(new(id, $"{name}{primary} · {bounds.Width} × {bounds.Height}"));
        }
        return result.ToArray();
    }

    static string MonitorId(string device)
    {
        const uint InterfaceName = 1;
        var monitor = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (uint index = 0; EnumDisplayDevices(device, index, ref monitor, InterfaceName); index++)
            if ((monitor.Flags & 1) != 0 && !string.IsNullOrWhiteSpace(monitor.Id))
                return monitor.Id.ToUpperInvariant();
        // Some remote and virtual displays have no monitor interface.
        return device.ToUpperInvariant();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice info, uint flags);
}
