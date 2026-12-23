using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using DeskShell.WindowManagement;
using Microsoft.Data.Sqlite;

namespace DeskShell.Services;

internal static class TandemWorkflow
{
    internal sealed record Session(string Id, string Title, string Folder);

    // The portable build can live anywhere. TANDEM_EXE takes precedence over the local checkout.
    internal static string Executable => Environment.GetEnvironmentVariable("TANDEM_EXE") ?? @"D:\code stuff\Tandem\Tandem.exe";
    internal static string Database => Path.Combine(Environment.GetEnvironmentVariable("TANDEM_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tandem"), "tandem.db");

    internal static List<Session> Recent(string database, bool all = false)
    {
        var list = new List<Session>();
        if (!File.Exists(database)) return list;
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 1
        }.ToString());
        db.Open();
        using var query = db.CreateCommand();
        query.CommandText = "SELECT id, title, cwd FROM sessions WHERE archived = 0 ORDER BY updated DESC, id" + (all ? "" : " LIMIT 24");
        using var reader = query.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0) && Guid.TryParse(reader.GetString(0), out var id))
                list.Add(new Session(id.ToString(), reader.IsDBNull(1) ? "Untitled session" : reader.GetString(1),
                    reader.IsDBNull(2) ? "" : reader.GetString(2)));
        }
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CopyData { public nuint Tag; public int Length; public IntPtr Data; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr sender, ref CopyData data,
        uint flags, uint timeout, out nuint result);

    internal static unsafe bool Send(IntPtr window, string route)
    {
        var bytes = Encoding.UTF8.GetBytes(route);
        fixed (byte* buffer = bytes)
        {
            var data = new CopyData { Tag = 0x44535731, Length = bytes.Length, Data = (IntPtr)buffer };
            return SendMessageTimeout(window, 0x004A, IntPtr.Zero, ref data, 2, 1000, out var result) != IntPtr.Zero && result == 1;
        }
    }

    static readonly SemaphoreSlim LaunchGate = new(1);
    static Process? _launched;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);

    internal static IntPtr FindWindow(string executable)
    {
        var matches = new HashSet<uint>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
        {
            using (process)
            {
                try
                {
                    if (string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                        matches.Add((uint)process.Id);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        if (matches.Count == 0) return IntPtr.Zero;
        var title = new StringBuilder(128);
        var alternatives = new List<IntPtr>();
        foreach (var window in WmNative.ZOrder().Keys)
        {
            WmNative.GetWindowThreadProcessId(window, out var pid);
            if (!matches.Contains(pid) || !WmNative.IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero ||
                (WmNative.GetWindowLongPtr(window, WmNative.GWL_EXSTYLE).ToInt64() & WmNative.WS_EX_TOOLWINDOW) != 0 ||
                WmNative.ClassName(window) is "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS" ||
                GetWindowText(window, title, title.Capacity) == 0) continue;
            if (title.ToString() == "Tandem") return window;
            alternatives.Add(window);
        }
        // Frontmost unowned application window when the refactor gives it a project-specific title.
        if (alternatives.Count > 0) return alternatives[0];
        return Desktop.EmbeddedWindow.Windows.FirstOrDefault(w => string.Equals(w.Exe, executable, StringComparison.OrdinalIgnoreCase))?.Hwnd ?? 0;
    }

    internal static async Task<IntPtr> OpenAsync(string route, bool activate = true)
    {
        await LaunchGate.WaitAsync();
        try
        {
            var executable = Path.GetFullPath(Executable);
            var window = FindWindow(executable);
            if (window == IntPtr.Zero && (_launched == null || _launched.HasExited))
            {
                if (!File.Exists(executable)) throw new FileNotFoundException("Set TANDEM_EXE to your Tandem executable.");
                _launched?.Dispose();
                _launched = Process.Start(new ProcessStartInfo(executable)
                    { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false, CreateNoWindow = true });
            }

            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(20))
            {
                if (window == IntPtr.Zero)
                {
                    if (_launched?.HasExited == true) throw new InvalidOperationException("Tandem closed during startup.");
                    window = FindWindow(executable);
                }
                if (window != IntPtr.Zero)
                {
                    if (await Task.Run(() => Send(window, route)))
                    {
                        if (activate && !Desktop.EmbeddedWindow.IsHosted(window)) WmNative.Activate(window);
                        return window;
                    }
                    if (!WmNative.IsWindow(window)) window = IntPtr.Zero;
                    else if (timer.Elapsed > TimeSpan.FromSeconds(5)) break;
                }
                await Task.Delay(200);
            }
            throw new InvalidOperationException("Tandem did not accept the request. Open the workflow-enabled build and try again.");
        }
        finally { LaunchGate.Release(); }
    }
}
