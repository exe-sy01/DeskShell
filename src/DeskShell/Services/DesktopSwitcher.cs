using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using DeskShell.WindowManagement;

namespace DeskShell.Services;

/// <summary>One Explorer desktop order shared by all monitors. Desktop identity survives a reorder.</summary>
internal static class DesktopSwitcher
{
    const string Path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
    static readonly DispatcherTimer Timer = new(DispatcherPriority.Background);
    static RegistryKey? _key;
    static AutoResetEvent? _signal;
    static RegisteredWaitHandle? _wait;
    static Guid _destination;
    static long _deadline, _nextStep;
    static event Action? Changed;
    internal static Guid[] Ids { get; private set; } = [];
    internal static int Current { get; private set; } = -1;
    internal static bool Switching => _destination != Guid.Empty;
    internal static bool Animate => App.Settings.ShellMotion && SystemParameters.ClientAreaAnimation;

    static DesktopSwitcher() => Timer.Tick += (_, _) => Read();

    [DllImport("advapi32.dll")]
    static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool subtree, uint filter, SafeWaitHandle signal, bool async);

    static void Watch()
    {
        try
        {
            _key = Registry.CurrentUser.OpenSubKey(Path);
            if (_key == null) return;
            var signal = _signal = new AutoResetEvent(false);
            _wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
                Timer.Dispatcher.BeginInvoke(() =>
                {
                    if (signal != _signal) return;
                    Arm();
                    Read();
                }), null, Timeout.Infinite, false);
            Arm();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException)
        {
            EndWatch();
        }
    }

    static void Arm()
    {
        // Last-set notifications include Task View, keyboard switches and desktop reordering.
        if (RegNotifyChangeKeyValue(_key!.Handle, false, 4, _signal!.SafeWaitHandle, true) != 0) EndWatch();
    }

    static void EndWatch()
    {
        _wait?.Unregister(null);
        _key?.Dispose();
        _signal?.Dispose();
        _wait = null;
        _signal = null;
        _key = null;
    }

    internal static void Listen(Action update)
    {
        if (Changed == null) { Watch(); Read(); }
        Changed += update;
        update();
        Timer.Start();
    }

    internal static void Unlisten(Action update)
    {
        Changed -= update;
        if (Changed != null) return;
        Timer.Stop();
        EndWatch();
        _destination = Guid.Empty;
    }

    internal static Guid[] Decode(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0 || bytes.Length % 16 != 0) return [];
        var ids = new Guid[bytes.Length / 16];
        for (int i = 0; i < ids.Length; i++) ids[i] = new Guid(bytes.AsSpan(i * 16, 16));
        return ids;
    }

    internal static void Read()
    {
        Timer.Interval = TimeSpan.FromMilliseconds(_key == null ? 700 : 5000);
        Guid[] ids;
        int current;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Path);
            ids = Decode(key?.GetValue("VirtualDesktopIDs") as byte[]);
            var bytes = key?.GetValue("CurrentVirtualDesktop") as byte[];
            if (bytes == null)
            {
                using var process = System.Diagnostics.Process.GetCurrentProcess();
                using var session = Registry.CurrentUser.OpenSubKey(
                    $@"Software\Microsoft\Windows\CurrentVersion\Explorer\SessionInfo\{process.SessionId}\VirtualDesktops");
                bytes = session?.GetValue("CurrentVirtualDesktop") as byte[];
            }
            current = bytes is { Length: 16 } ? Array.IndexOf(ids, new Guid(bytes)) : -1;
            if (ids.Length == 1) current = 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException)
        {
            ids = [];
            current = -1;
        }
        if (current != Current || !ids.AsSpan().SequenceEqual(Ids))
        {
            Ids = ids;
            Current = current;
            Changed?.Invoke();
            App.Instance.Tiler.Request();
        }
        if (!Switching) return;
        var index = Array.IndexOf(Ids, _destination);
        var now = Environment.TickCount64;
        if (index < 0 || Current < 0 || Current == index || now >= _deadline)
        {
            _destination = Guid.Empty;
            App.Instance.Tiler.Request();
            return;
        }
        Timer.Interval = TimeSpan.FromMilliseconds(45);
        if (now < _nextStep || Keyboard.Modifiers != ModifierKeys.None) return;
        _nextStep = now + 400;
        Step(index > Current);
    }

    internal static void Select(Guid desktop)
    {
        if (App.SensitiveHidden || GameMode.Active || Keyboard.Modifiers != ModifierKeys.None) return;
        _destination = Guid.Empty;
        Read();
        int target = Array.IndexOf(Ids, desktop);
        if (target < 0 || target == Current) return;
        var direct = NativeDesktops.TrySelect(target, desktop, Animate);
        if (!direct && Current < 0) return;
        _destination = desktop;
        _deadline = Environment.TickCount64 + (direct ? 1300 : 1200 + 500 * Math.Abs(target - Current));
        _nextStep = direct ? long.MaxValue : 0;
        Read();
    }

    internal static void Relative(int direction)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || App.SensitiveHidden || GameMode.Active) return;
        if (Current < 0) { Step(direction > 0); return; }
        int next = Current + direction;
        if (next >= 0 && next < Ids.Length) Select(Ids[next]);
    }

    internal static void Create()
    {
        if (Keyboard.Modifiers != ModifierKeys.None || App.SensitiveHidden || GameMode.Active) return;
        _destination = Guid.Empty;
        SendChord(0x44, 0);
    }

    // Older Explorer builds retain the regular Win+Ctrl+Arrow route.
    static void Step(bool forward) => SendChord(forward ? (byte)0x27 : (byte)0x25, 1);

    static void SendChord(byte key, uint flags)
    {
        WmNative.keybd_event(0x5B, 0, 0, 0);
        WmNative.keybd_event(0x11, 0, 0, 0);
        WmNative.keybd_event(key, 0, flags, 0);
        WmNative.keybd_event(key, 0, flags | 2, 0);
        WmNative.keybd_event(0x11, 0, 2, 0);
        WmNative.keybd_event(0x5B, 0, 2, 0);
    }
}

/// <summary>The animated Explorer interface is build-specific. Never assume its layout on another build.</summary>
internal static partial class NativeDesktops
{
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        void QueryService(in Guid service, in Guid iid, out IManager manager);
    }

    [ComImport, Guid("53F5CA0B-158F-4124-900C-057158060B27"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IManager
    {
        void Slot3(); void MoveViewToDesktop(nint view, IDesktop desktop); void Slot5(); void Slot6();
        void GetDesktops(out IObjects desktops);
        void Slot8();
        void SwitchDesktop(IDesktop desktop);
        void Slot10(); void Slot11(); void Slot12(); void Slot13(); void Slot14(); void Slot15();
        void Slot16(); void Slot17(); void Slot18(); void Slot19(); void Slot20(); void Slot21();
        void SwitchDesktopWithAnimation(IDesktop desktop);
    }

    [ComImport, Guid("92CA9DCD-5622-4bba-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IObjects
    {
        void GetCount(out uint count);
        void GetAt(uint index, in Guid iid, out IDesktop desktop);
    }

    [ComImport, Guid("3F07F4BE-B107-441A-AF0F-39D82529072C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktop
    {
        void Slot3();
        void GetId(out Guid id);
    }

    internal static bool TrySelect(int index, Guid expected, bool animate, bool probe = false) =>
        WithDesktop(index, expected, (_, manager, desktop) =>
        {
            if (probe) return;
            if (animate) manager.SwitchDesktopWithAnimation(desktop);
            else manager.SwitchDesktop(desktop);
        });

    static bool WithDesktop(int index, Guid expected, Action<IServiceProvider, IManager, IDesktop> action)
    {
        if (Environment.OSVersion.Version.Build is not (26100 or 26200)) return false;
        try
        {
            var type = Type.GetTypeFromCLSID(new("C2F03A33-21F5-47FA-B4BB-156362A2F239"))!;
            var shell = (IServiceProvider)Activator.CreateInstance(type)!;
            shell.QueryService(new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B"), typeof(IManager).GUID, out var manager);
            manager.GetDesktops(out var items);
            items.GetCount(out uint count);
            if ((uint)index >= count) return false;
            items.GetAt((uint)index, typeof(IDesktop).GUID, out var desktop);
            desktop.GetId(out var id);
            if (id != expected) return false;
            action(shell, manager, desktop);
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            Log.Error("Explorer desktop operation unavailable", ex);
            return false;
        }
    }
}
