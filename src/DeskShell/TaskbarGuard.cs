using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace DeskShell;

/// <summary>
/// Makes sure the Windows taskbar always comes back, even if DeskShell crashes or is killed.
/// The main process writes a marker file and starts a small watchdog copy of itself. A clean
/// exit deletes the marker; if the watchdog sees the main process die while the marker is still
/// its parent's, it shows the taskbar again and gives Windows back the screen space.
/// DeskShell never changes the taskbar's own settings, so there is nothing else to undo.
/// </summary>
internal static class TaskbarGuard
{
    static readonly string MarkerPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShell", "taskbar-hidden.txt");

    static Process? _watchdog;
    static string? _ownedMarker;

    public static bool IsReady => _watchdog is { HasExited: false };

    /// <summary>Requires the watchdog to acquire a parent process handle before hiding the taskbar.</summary>
    public static bool TryArm()
    {
        if (IsReady) return true;
        Disarm();
        try
        {
            var readyName = $"DeskShell.Watchdog.{Guid.NewGuid():N}";
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, readyName);
            _ownedMarker = $"{Environment.ProcessId}:{readyName}";
            Directory.CreateDirectory(Path.GetDirectoryName(MarkerPath)!);
            File.WriteAllText(MarkerPath, _ownedMarker);
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            if (string.Equals(Path.GetFileNameWithoutExtension(start.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(TaskbarGuard).Assembly.Location);
            start.ArgumentList.Add("--watchdog");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            start.ArgumentList.Add(readyName);
            _watchdog = Process.Start(start);
            if (_watchdog != null && ready.WaitOne(TimeSpan.FromSeconds(2)) && IsReady) return true;
            Log.Info("Taskbar watchdog did not become ready; leaving the Windows taskbar visible");
        }
        catch (Exception ex)
        {
            Log.Error("Could not start the taskbar watchdog", ex);
        }
        Disarm();
        return false;
    }

    /// <summary>Call after a clean shutdown has restored the taskbar.</summary>
    public static void Disarm()
    {
        ClearMarker(_ownedMarker);
        _ownedMarker = null;
        _watchdog?.Dispose();
        _watchdog = null;
    }

    /// <summary>Entry point for the watchdog process.</summary>
    public static void RunWatchdog(int parentPid, string readyName)
    {
        try
        {
            using var parent = Process.GetProcessById(parentPid);
            _ = parent.SafeHandle;
            using (var ready = EventWaitHandle.OpenExisting(readyName)) ready.Set();
            parent.WaitForExit();
        }
        catch (Exception ex) when (ex is ArgumentException or WaitHandleCannotBeOpenedException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return;
        }

        // Give a clean shutdown a moment to delete the marker.
        Thread.Sleep(1500);
        // Only act if the marker is still our parent's; a newer DeskShell may already own it.
        var marker = $"{parentPid}:{readyName}";
        if (!OwnsMarker(marker)) return;

        Log.Info("DeskShell exited without cleaning up; restoring the Windows taskbar");
        Restore();
        ClearMarker(marker);
    }

    public static void Restore()
    {
        try
        {
            TaskbarHider.ShowAll();
            ResetWorkAreas();

            // Ask tray apps to re-add their icons to Explorer's tray.
            PostMessage(Native.HWND_BROADCAST, RegisterWindowMessage("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Log.Error("Restoring the taskbar failed", ex);
        }
        finally
        {
            Disarm();
        }
    }

    /// <summary>Hands every monitor's full area back and tells Explorer, so it re-reserves its taskbar space.</summary>
    public static void ResetWorkAreas()
    {
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var full = info.rcMonitor;
                SystemParametersInfo(0x002F /* SPI_SETWORKAREA */, 0, ref full, 0);
            }
            return true;
        }, IntPtr.Zero);
        PostMessage(Native.HWND_BROADCAST, 0x001A /* WM_SETTINGCHANGE */, new IntPtr(0x002F), IntPtr.Zero);
    }

    static bool OwnsMarker(string? marker)
    {
        try { return marker != null && File.ReadAllText(MarkerPath) == marker; }
        catch { return false; }
    }

    static void ClearMarker(string? marker)
    {
        try { if (OwnsMarker(marker)) File.Delete(MarkerPath); }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(int action, int param, ref RECT rect, int winIni);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
