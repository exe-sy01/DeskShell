using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DeskShell.WindowManagement;
using ManagedShell.AppBar;
using static DeskShell.WindowManagement.WmNative;

namespace DeskShell.Services;

internal sealed record DesktopWindow(long Handle, int Pid, long Started, string Exe, string Title)
{
    [System.Text.Json.Serialization.JsonIgnore] public string Label => $"{Title}  ·  {Path.GetFileNameWithoutExtension(Exe)}";
    [System.Text.Json.Serialization.JsonIgnore] public IntPtr Hwnd => new(Handle);
    public override string ToString() => Label;
}

internal sealed record WorkspacePosition(string Monitor, int Index, double X, double Y, double Width, double Height, bool Maximized)
{
    internal static WorkspacePosition Capture(IntPtr window)
    {
        var screen = ZoneManager.ScreenOf(window);
        var area = screen.WorkingArea;
        if (Desktop.EmbeddedWindow.IsHosted(window) && GetWindowRect(window, out var bounds))
            return new(screen.DeviceName, ZoneManager.ScreensLeftToRight().FindIndex(s => s.DeviceName == screen.DeviceName),
                (bounds.Left - area.Left) / (double)area.Width, (bounds.Top - area.Top) / (double)area.Height,
                bounds.Width / (double)area.Width, bounds.Height / (double)area.Height, false);
        var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(window, ref p)) throw new IOException("The window closed before its position could be saved.");
        var r = p.rcNormalPosition;
        // WINDOWPLACEMENT uses workspace coordinates for normal top-level windows.
        return new(screen.DeviceName, ZoneManager.ScreensLeftToRight().FindIndex(s => s.DeviceName == screen.DeviceName),
            (r.Left - screen.Bounds.Left) / (double)area.Width, (r.Top - screen.Bounds.Top) / (double)area.Height,
            r.Width / (double)area.Width, r.Height / (double)area.Height, IsZoomed(window) || IsIconic(window) && (p.flags & 2) != 0);
    }

    internal static WorkspacePosition OnOtherMonitor(WorkspacePosition editor)
    {
        var screens = ZoneManager.ScreensLeftToRight();
        var screen = screens.FirstOrDefault(s => s.DeviceName != editor.Monitor) ?? screens[0];
        return new(screen.DeviceName, screens.IndexOf(screen), 0.08, 0.08, 0.84, 0.84, true);
    }

    internal void Apply(IntPtr hwnd, IReadOnlyList<AppBarScreen> screens)
    {
        if (Desktop.EmbeddedWindow.IsHosted(hwnd)) return;
        var screen = screens.FirstOrDefault(s => s.DeviceName == Monitor) ?? screens[Math.Clamp(Index, 0, screens.Count - 1)];
        var area = screen.WorkingArea;
        var w = Math.Clamp((int)Math.Round(Width * area.Width), Math.Min(160, area.Width), area.Width);
        var h = Math.Clamp((int)Math.Round(Height * area.Height), Math.Min(100, area.Height), area.Height);
        var left = area.Left + Math.Clamp((int)Math.Round(X * area.Width), 0, area.Width - w);
        var top = area.Top + Math.Clamp((int)Math.Round(Y * area.Height), 0, area.Height - h);
        if (IsIconic(hwnd) || IsZoomed(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        if (!SetWindowPos(hwnd, IntPtr.Zero, left, top, w, h, SWP_NOACTIVATE | SWP_NOZORDER))
            throw new IOException("Windows could not move this window. Check whether the app runs as administrator.");
        if (Maximized) ShowWindow(hwnd, SW_MAXIMIZE);
    }
}

internal sealed record NamedWorkspace(string Name, TandemWorkflow.Session? Session, DesktopWindow Editor,
    WorkspacePosition TandemPosition, WorkspacePosition EditorPosition, string? EditorFolder = null)
{
    public override string ToString() => Name;
}

internal static class NamedWorkspaces
{
    internal static string FilePath => Path.Combine(Settings.Folder, "workspaces.json");
    static readonly SemaphoreSlim Restoring = new(1);
    static (IntPtr Tandem, IntPtr Editor, long At) _lastRestore;

    internal static bool RecentlyPlaced(IntPtr hwnd) =>
        (hwnd == _lastRestore.Tandem || hwnd == _lastRestore.Editor) && Environment.TickCount64 - _lastRestore.At < 3000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder title, int max);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    internal static List<DesktopWindow> Windows()
    {
        var list = new List<DesktopWindow>();
        var title = new StringBuilder(1024);
        foreach (var hwnd in ZOrder().Keys)
        {
            if (!IsWindowVisible(hwnd) || IsOwnWindow(hwnd) || GetWindow(hwnd, 4) != IntPtr.Zero ||
                (GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) != 0 ||
                GetWindowText(hwnd, title, title.Capacity) == 0 ||
                DwmGetWindowAttribute(hwnd, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            GetWindowThreadProcessId(hwnd, out var pid);
            try
            {
                using var p = Process.GetProcessById((int)pid);
                if (p.MainModule?.FileName is { } exe && !string.Equals(exe, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)
                    && ClassName(hwnd) is not ("Progman" or "WorkerW" or "Shell_TrayWnd"))
                    list.Add(new(hwnd.ToInt64(), p.Id, p.StartTime.ToUniversalTime().Ticks, exe, title.ToString()));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return list;
    }

    internal static List<NamedWorkspace> Load(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<List<NamedWorkspace>>(File.ReadAllText(path)) ?? throw new InvalidDataException("Invalid workspace library.")
        : [];

    internal static void Write(string path, List<NamedWorkspace> workspaces)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(workspaces, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static NamedWorkspace Capture(string name, TandemWorkflow.Session? session, DesktopWindow editor, string? editorFolder = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Give this workspace a name.");
        if (!Windows().Any(w => SameWindow(w, editor))) throw new IOException("Choose an open editor window.");
        if (!string.IsNullOrWhiteSpace(editorFolder))
        {
            if (!Path.IsPathFullyQualified(editorFolder) || !Directory.Exists(editorFolder)) throw new IOException("Choose an existing project folder.");
            editorFolder = Path.GetFullPath(editorFolder);
        }
        var position = WorkspacePosition.Capture(editor.Hwnd);
        var tandem = TandemWorkflow.FindWindow(Path.GetFullPath(TandemWorkflow.Executable));
        if (editor.Hwnd == tandem) throw new ArgumentException("Choose your editor as the second window.");
        return new(name.Trim(), session, editor, tandem == IntPtr.Zero ? WorkspacePosition.OnOtherMonitor(position) :
            WorkspacePosition.Capture(tandem), position, editorFolder);
    }

    static bool SameWindow(DesktopWindow a, DesktopWindow b) =>
        a.Handle == b.Handle && a.Pid == b.Pid && a.Started == b.Started && SameExe(a.Exe, b.Exe);
    static bool SameExe(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static DesktopWindow? FindEditor(NamedWorkspace saved, List<DesktopWindow> candidates)
    {
        var folder = saved.EditorFolder ?? saved.Session?.Folder ?? "";
        var project = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        var live = candidates.FirstOrDefault(w => SameWindow(w, saved.Editor));
        // Editors can reuse an HWND for a different project without restarting.
        var trackedProject = project.Length > 0 && SupportsFolder(saved.Editor.Exe) &&
            saved.Editor.Title.Contains(project, StringComparison.OrdinalIgnoreCase);
        if (live != null && (!trackedProject || live.Title.Contains(project, StringComparison.OrdinalIgnoreCase))) return live;
        var exact = candidates.Where(w => w.Title == saved.Editor.Title).ToList();
        if (exact.Count == 1) return exact[0];
        if (folder.Length == 0 && candidates.Count == 1) return candidates[0];
        if (project.Length > 0)
        {
            var matches = candidates.Where(w => w.Title.Contains(project, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 1) return matches[0];
        }
        return null;
    }

    static async Task<DesktopWindow> ResolveEditor(NamedWorkspace saved)
    {
        List<DesktopWindow> Candidates() => Windows().Concat(Desktop.EmbeddedWindow.Windows).Where(w => SameExe(w.Exe, saved.Editor.Exe)).ToList();
        var before = Candidates();
        if (FindEditor(saved, before) is { } matched) return matched;
        var exe = saved.Editor.Exe;
        if (!Path.IsPathFullyQualified(exe) || !File.Exists(exe) || !SameExe(Path.GetExtension(exe), ".exe"))
            throw new FileNotFoundException("The saved editor has moved. Capture the layout again with its new window.");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        var folder = saved.EditorFolder ?? saved.Session?.Folder;
        bool projectEditor = SupportsFolder(exe);
        if (projectEditor && folder is { Length: > 0 })
        {
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("The saved project folder is unavailable.");
            start.ArgumentList.Add("--new-window");
            start.ArgumentList.Add(Path.GetFullPath(folder));
        }
        else if (before.Count != 0)
            throw new IOException("The editor is open with a different window. Open the saved document or capture its new layout.");
        using var process = Process.Start(start) ?? throw new IOException("Windows could not start the editor.");
        for (var i = 0; i < 60; i++)
        {
            await Task.Delay(250);
            var now = Candidates();
            if (FindEditor(saved, now) is { } existing) return existing;
            var fresh = now.Where(w => !before.Any(b => SameWindow(b, w))).ToList();
            if (fresh.Count == 1) return fresh[0];
        }
        throw new IOException("The editor started but its saved window could not be identified.");
    }

    internal static bool SupportsFolder(string exe) => Path.GetFileNameWithoutExtension(exe).ToLowerInvariant()
        is "code" or "code - insiders" or "cursor" or "vscodium" or "windsurf";

    internal static async Task Restore(NamedWorkspace saved)
    {
        if (!await Restoring.WaitAsync(0)) throw new InvalidOperationException("A workspace is already being restored.");
        try
        {
            if (saved.Session != null && !await Task.Run(() => TandemWorkflow.Recent(TandemWorkflow.Database, all: true).Any(s => s.Id == saved.Session.Id)))
                throw new IOException("The saved Tandem session was archived or removed.");
            var editor = await Task.Run(() => ResolveEditor(saved));
            var tandem = await TandemWorkflow.OpenAsync(saved.Session == null ? "workflow" : $"chat {saved.Session.Id}", activate: false);
            if (!Windows().Concat(Desktop.EmbeddedWindow.Windows).Any(w => SameWindow(w, editor))) throw new IOException("The editor window closed during restore.");
            var screens = ZoneManager.ScreensLeftToRight();
            var priorEditor = WorkspacePosition.Capture(editor.Hwnd);
            var priorTandem = WorkspacePosition.Capture(tandem);
            _lastRestore = (tandem, editor.Hwnd, Environment.TickCount64);
            try
            {
                saved.EditorPosition.Apply(editor.Hwnd, screens);
                saved.TandemPosition.Apply(tandem, screens);
            }
            catch
            {
                if (IsWindow(editor.Hwnd)) priorEditor.Apply(editor.Hwnd, screens);
                if (IsWindow(tandem)) priorTandem.Apply(tandem, screens);
                throw;
            }
            // Raise both so the editor is actually visible on its monitor.
            if (!Desktop.EmbeddedWindow.IsHosted(editor.Hwnd)) Activate(editor.Hwnd);
            if (!Desktop.EmbeddedWindow.IsHosted(tandem)) Activate(tandem);
        }
        finally { Restoring.Release(); }
    }
}
