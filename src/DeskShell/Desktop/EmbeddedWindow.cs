using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using DeskShell.Services;
using static DeskShell.WindowManagement.WmNative;

namespace DeskShell.Desktop;

// Windows delivers input directly to the selected app. The journal is written before
// changing its HWND and the window property distinguishes it from a recycled handle.
internal sealed class EmbeddedWindow(string directory, Guid id)
{
    const int Style = -16;
    const uint Popup = 0x80000000, Frame = 0x00CF0000;
    const uint FrameChanged = 0x20;
    readonly string _file = Path.Combine(directory, $"widget-{id:N}.restore");
    readonly string _mark = $"DeskShell.Embedded.{id:N}";
    static readonly ConcurrentDictionary<nint, DesktopWindow> Active = new();
    static readonly ConcurrentDictionary<nint, long> Released = new();
    static readonly JsonSerializerOptions Fields = new() { IncludeFields = true };
    sealed record Original(DesktopWindow Window, uint Style, uint ExStyle, WINDOWPLACEMENT Placement);
    Original? _original;
    nint _host;

    [DllImport("user32.dll")] static extern nint GetParent(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd, uint direction);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint hwnd, ref POINT point);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] static extern nint SetLong(nint hwnd, int index, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetProp(nint hwnd, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint GetProp(nint hwnd, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint RemoveProp(nint hwnd, string name);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(nint hwnd);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint hwnd);

    internal static IEnumerable<DesktopWindow> Windows => Active.Values.Where(w => IsWindow(w.Hwnd));
    internal static bool IsHosted(nint hwnd) => Active.ContainsKey(hwnd);
    internal static bool SkipPlacement(nint hwnd) => IsHosted(hwnd) || Released.TryGetValue(hwnd, out var at) && Environment.TickCount64 - at < 3000;
    internal nint Window => _original?.Window.Hwnd ?? 0;
    bool Owns(Original saved) => GetWindowThreadProcessId(saved.Window.Hwnd, out var pid) != 0 &&
        pid == saved.Window.Pid && GetProp(saved.Window.Hwnd, _mark) == 1;

    static void SetBits(nint hwnd, int index, uint value)
    {
        if (SetLong(hwnd, index, unchecked((int)value)) != 0) return;
        var error = Marshal.GetLastPInvokeError();
        if (error != 0) throw new Win32Exception(error);
    }

    internal void Recover()
    {
        if (!File.Exists(_file)) return;
        _original = JsonSerializer.Deserialize<Original>(File.ReadAllText(_file), Fields) ?? throw new IOException("Invalid window restore record.");
        Release();
    }

    internal bool Attached()
    {
        if (_original == null) return false;
        if (Owns(_original)) return true;
        Release();
        return false;
    }

    internal void Attach(nint host, DesktopWindow window)
    {
        var hwnd = window.Hwnd;
        if (IsHosted(hwnd) || GetAncestor(hwnd, GA_ROOT) != hwnd || GetParent(hwnd) != 0 ||
            GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid != window.Pid || IsHungAppWindow(hwnd))
            throw new InvalidOperationException("This window is busy or already hosted.");
        var placement = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref placement)) throw new IOException("Could not save the window position.");
        var saved = new Original(window, (uint)GetWindowLongPtr(hwnd, Style).ToInt64(),
            (uint)GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64(), placement);
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(saved, Fields));
        File.Move(_file + ".tmp", _file, true);
        _original = saved;
        _host = host;
        try
        {
            if (!SetProp(hwnd, _mark, 1)) throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (IsZoomed(hwnd) || IsIconic(hwnd)) ShowWindow(hwnd, 4 /* SW_SHOWNOACTIVATE */);
            // Keep the app independent of the lifetime of Explorer and DeskShell. Destroying a
            // parent HWND also destroys its cross-process children, including unsaved documents.
            SetBits(hwnd, Style, (saved.Style & ~(Frame | 0x21000000u)) | Popup);
            SetBits(hwnd, GWL_EXSTYLE, (saved.ExStyle & ~(0x00040308u | (uint)WS_EX_NOACTIVATE)) | (uint)WS_EX_TOOLWINDOW);
            if (!SetWindowPos(hwnd, new nint(-2), 0, 0, 0, 0, FrameChanged | SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE))
                throw new IOException("Windows declined to change the app frame.");
            Active[hwnd] = window;
        }
        catch { Release(); throw; }
    }

    internal void Fit(int width, int height, int header = 29, int footer = 16)
    {
        if (_original == null || !Owns(_original) || !IsWindow(_host)) return;
        var scale = GetDpiForWindow(_host) / 96d;
        var top = (int)Math.Round(header * scale);
        var bottom = (int)Math.Round(footer * scale);
        var origin = new POINT { X = 1, Y = top };
        if (!ClientToScreen(_host, ref origin)) return;
        int w = Math.Max(1, width - 2), h = Math.Max(1, height - top - bottom);
        var desktop = GetAncestor(_host, GA_ROOT);
        var after = GetWindow(desktop, 3 /* GW_HWNDPREV */);
        // All pinned app windows form one group immediately in front of the icon view.
        var next = GetWindow(Window, 2 /* GW_HWNDNEXT */);
        while (next != 0 && IsHosted(next)) next = GetWindow(next, 2);
        bool inPlace = next == desktop;
        if (IsIconic(Window) || IsZoomed(Window)) ShowWindow(Window, 4);
        bool sameRect = GetWindowRect(Window, out var r) && r.Left == origin.X && r.Top == origin.Y && r.Width == w && r.Height == h;
        if (inPlace && sameRect) return;
        uint flags = SWP_NOACTIVATE | SWP_SHOWWINDOW;
        if (sameRect) flags |= SWP_NOMOVE | SWP_NOSIZE;
        if (inPlace || after == Window) flags |= SWP_NOZORDER;
        if (!SetWindowPos(Window, after, origin.X, origin.Y, w, h, flags)) throw new IOException("Could not fit the app inside its widget.");
    }

    internal void Release()
    {
        if (_original is not { } saved) return;
        var hwnd = saved.Window.Hwnd;
        if (Owns(saved))
        {
            SetBits(hwnd, Style, saved.Style);
            SetBits(hwnd, GWL_EXSTYLE, saved.ExStyle);
            if (!SetWindowPos(hwnd, (saved.ExStyle & 8) != 0 ? HWND_TOPMOST : new nint(-2), 0, 0, 0, 0,
                FrameChanged | SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE)) throw new IOException("Could not restore the app frame.");
            var placement = saved.Placement;
            if (!SetWindowPlacement(hwnd, ref placement)) throw new IOException("Could not restore the app position.");
            foreach (var pair in Released.Where(p => Environment.TickCount64 - p.Value >= 3000)) Released.TryRemove(pair.Key, out _);
            Released[hwnd] = Environment.TickCount64;
            RemoveProp(hwnd, _mark);
        }
        Active.TryRemove(hwnd, out _);
        _original = null;
        File.Delete(_file);
    }
}
