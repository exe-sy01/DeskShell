using System.Runtime.InteropServices;
using System.Text;
using DeskShell.WindowManagement;
using static DeskShell.WindowManagement.WmNative;

namespace DeskShell.Services;

internal static partial class NativeDesktops
{
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IViewProvider
    {
        void QueryService(in Guid service, in Guid iid, out IViews collection);
    }

    [ComImport, Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IViews
    {
        void Slot3(); void Slot4(); void Slot5();
        void GetViewForHwnd(nint hwnd, out nint view);
    }

    internal static bool MoveView(nint hwnd, Guid target) =>
        WithDesktop(Array.IndexOf(DesktopSwitcher.Ids, target), target, (shell, manager, desktop) =>
        {
            var iid = typeof(IViews).GUID;
            ((IViewProvider)shell).QueryService(iid, iid, out var views);
            views.GetViewForHwnd(hwnd, out var view);
            if (view == 0) throw new COMException("No desktop view for the window.");
            try { manager.MoveViewToDesktop(view, desktop); }
            finally { Marshal.Release(view); }
        });
}

/// <summary>Enumerate all desktops, including windows Explorer cloaks on inactive desktops.</summary>
internal sealed class WorkspaceWindows
{
    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktopManager
    {
        void IsWindowOnCurrentVirtualDesktop(nint hwnd, out int current);
        [PreserveSig] int GetWindowDesktopId(nint hwnd, out Guid id);
    }

    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint hwnd, StringBuilder text, int length);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);

    internal sealed record Entry(nint Handle, uint Pid, Guid Desktop, string Title, bool Minimized);
    IDesktopManager? _manager;

    internal Guid DesktopOf(nint hwnd)
    {
        try
        {
            _manager ??= (IDesktopManager)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new("AA509086-5CA9-4C25-8F95-589D3C07B48A"))!)!;
            if (_manager.GetWindowDesktopId(hwnd, out var id) >= 0) return id;
        }
        catch (COMException) { _manager = null; }
        return Guid.Empty;
    }

    static bool Eligible(nint h)
    {
        if (!IsWindowVisible(h) || IsOwnWindow(h) || Desktop.EmbeddedWindow.SkipPlacement(h) || App.Instance.IsParked(h)) return false;
        var style = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
        return (style & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) == 0 &&
            (GetWindow(h, 4) == 0 || (style & 0x40000) != 0) &&
            ClassName(h) is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow");
    }

    internal List<Entry> Scan()
    {
        var entries = new List<Entry>();
        var title = new StringBuilder(512);
        foreach (var h in ZOrder().Keys)
        {
            if (!Eligible(h) || GetWindowText(h, title, title.Capacity) == 0) continue;
            var id = DesktopOf(h);
            if (id == Guid.Empty || !DesktopSwitcher.Ids.Contains(id)) continue;
            // Ignore app-cloaked background views. Shell-cloaked windows on sibling desktops belong here.
            if (DwmGetWindowAttribute(h, 14, out int cloak, sizeof(int)) == 0 && (cloak & 1) != 0) continue;
            GetWindowThreadProcessId(h, out var pid);
            entries.Add(new(h, pid, id, title.ToString(), IsIconic(h)));
        }
        return entries;
    }

    internal bool Valid(Entry item) => !App.SensitiveHidden && Eligible(item.Handle) &&
        GetWindowThreadProcessId(item.Handle, out var pid) != 0 && pid == item.Pid && DesktopOf(item.Handle) == item.Desktop;

    internal bool Move(Entry item, Guid target)
    {
        if (target == item.Desktop || !DesktopSwitcher.Ids.Contains(target) || !Valid(item)) return false;
        if (!NativeDesktops.MoveView(item.Handle, target)) return false;
        App.Instance.Tiler.Request();
        return DesktopOf(item.Handle) == target;
    }

    internal void Close(Entry item)
    {
        if (Valid(item)) PostMessageW(item.Handle, 0x0010, 0, 0);
    }
}
