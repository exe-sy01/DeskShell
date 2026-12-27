#if WPF_RUST
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using DeskShell.Files;
using DeskShell.Services;
using DeskShell.Viewer;

namespace DeskShell;

// Isolated hybrid build only. The installed shell's program, mutex and profile are separate.
internal sealed class WpfRust : IDisposable
{
    internal const string Profile = "DeskShell-WPF-Rust";
    internal static string Executable => Path.Combine(AppContext.BaseDirectory,"DeskShellRust.exe");
    readonly Process _child;
    static readonly UTF8Encoding Utf8 = new(false, true);

    internal WpfRust()
    {
        _child = Process.Start(new ProcessStartInfo(Executable)
        {
            UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--wpf-backend" },
            RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8
        }) ?? throw new IOException("Cannot start the Rust worker.");
    }

    void Stop()
    {
        try { if (!_child.HasExited) _child.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        try { _child.StandardInput.Close(); } catch (IOException) { }
        if (!_child.WaitForExit(250)) Stop();
        _child.Dispose();
    }

    string Read() => _child.StandardOutput.ReadLine() ?? throw new IOException("The Rust worker disconnected.");

    internal static List<FolderEntry> List(string folder, bool hidden, bool gallery, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var worker = new WpfRust();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var registration = deadline.Token.Register(worker.Stop);
        try
        {
            worker._child.StandardInput.WriteLine(JsonSerializer.Serialize(new
            {
                op = gallery ? "gallery" : "folder", path = Path.GetFullPath(folder), hidden
            }));
            var entries = new List<FolderEntry>();
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                var line = worker.Read();
                if (line == "null") break;
                using var item = JsonDocument.Parse(line);
                var row = item.RootElement;
                var attrs = (FileAttributes)row[1].GetUInt32();
                var name = row[0].GetString()!;
                if (string.IsNullOrEmpty(name) || name is "." or ".." || Path.GetFileName(name) != name)
                    throw new InvalidDataException("Invalid directory entry");
                entries.Add(new(name, (attrs & FileAttributes.Directory) != 0, row[2].GetInt64(),
                    DateTime.FromFileTime(row[3].GetInt64()), attrs));
            }
            TraceSuccess(gallery ? "gallery" : "folder", entries.Count);
            return entries;
        }
        finally { cancel.ThrowIfCancellationRequested(); }
    }

    internal MachineSample Sample()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var registration = timeout.Token.Register(Stop);
        _child.StandardInput.WriteLine("{\"op\":\"sample\"}");
        var sample = JsonSerializer.Deserialize<MachineSample>(Read()) ?? throw new IOException("Empty sample");
        if (sample.List.Count != sample.Processes) throw new IOException("Incomplete process snapshot");
        TraceSuccess("sample", sample.Processes);
        return sample;
    }

    internal SystemStats Overview()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var registration = timeout.Token.Register(Stop);
        _child.StandardInput.WriteLine("{\"op\":\"overview\"}");
        var v = JsonSerializer.Deserialize<double[]>(Read());
        if (v is not { Length: 5 } || v[3] <= 0) throw new IOException("Invalid system totals");
        TraceSuccess("overview", v.Length);
        return new(v[0], v[1], v[2], v[3], null, v[4]);
    }

    static readonly HashSet<string> Reported = new();
    static void TraceSuccess(string operation, int count)
    {
        lock (Reported)
            if (Reported.Add(operation)) Log.Info($"Rust {operation} ready ({count} rows, host {Environment.ProcessId})");
    }

    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length == 0)
        {
            args = Path.GetFileNameWithoutExtension(Environment.ProcessPath) switch
            {
                "DeskShell Settings" => ["--settings"],
                "DeskShell Task Manager" => ["--tasks"],
                "DeskShell Viewer" => ["--viewer"],
                "DeskShell Notch" => ["--notch"],
                _ => ["--files", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)]
            };
        }
        Environment.SetEnvironmentVariable("DESKSHELL_PREVIEW_ROUTES", null);
        Environment.SetEnvironmentVariable("DESKSHELL_FILES_INSTANCE",Profile);
        Environment.SetEnvironmentVariable("DESKSHELL_TERMINAL_INSTANCE",Profile);
        if (!File.Exists(Executable))
        {
            MessageBox.Show("Keep DeskShellRust.exe beside DeskShell.exe. Extract the entire preview folder first.", Profile);
            return;
        }
        Directory.CreateDirectory(Settings.Folder);
        if (args[0] is "--files" or "--open")
        {
            FilesHost.Run(args);
            return;
        }
        if (args[0] == "--viewer") { ViewerHost.Run(args[1..]); return; }
        if (args[0] == "--terminal") { Terminal.TerminalHost.Run(args); return; }
        if (args[0] is "--settings" or "--tasks" or "--notch" or "--notch-check")
        {
            var app = new PreviewApp(args[0]);
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnLastWindowClose;
            app.Run();
        }
    }

    internal sealed class PreviewApp(string mode) : App
    {
        FileSystemWatcher? watcher;
        protected override void OnStartup(StartupEventArgs e)
        {
            // Skip shell registration, update checks, appbars and system-wide hooks.
            LoadPreview();
            ThemeManager.Start();
            if (mode is "--notch" or "--notch-check")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                StartNotchPreview(mode == "--notch-check");
                return;
            }
            if(mode=="--settings")
            {
                ShowSettings();
                Log.Info($"WPF settings ready (host {Environment.ProcessId})");
                return;
            }
            var tasks = new TaskManagerWindow();
            watcher = Settings.Watch(Dispatcher, () => {
                LoadPreview();
                ThemeManager.Refresh();
                tasks.ApplyLayout(Settings.TaskManagerStyle);
            });
            tasks.Closed += (_,_) => watcher.Dispose();
            tasks.Show();
        }
    }
}
internal sealed class PreviewSampler : IDisposable
{
    readonly object gate = new();
    WpfRust? rust;
    ProcessSampler? fallback;
    bool closed;
    public MachineSample Sample()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (fallback != null) return fallback.Sample();
            try { return (rust ??= new WpfRust()).Sample(); }
            catch (Exception ex)
            {
                Log.Error("Rust sample fallback", ex);
                rust?.Dispose();
                rust = null;
                fallback = new ProcessSampler();
                return fallback.Sample();
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            closed = true;
            rust?.Dispose();
            fallback?.Dispose();
        }
    }
}

public partial class App
{
    internal void StartNotchPreview(bool check)
    {
        var config = ManagedShell.ShellManager.DefaultShellConfig;
        config.EnableTasksService = true;
        config.AutoStartTasksService = true;
        config.EnableTrayService = false;
        config.AutoStartTrayService = false;
        Shell = new ManagedShell.ShellManager(config);
        Zones = new WindowManagement.ZoneManager();
        _apps = new AppIndex();
        _clipboard = new ClipboardHistory(new ClipStore(Path.Combine(Settings.Folder,"ClipboardPins")));
        var screen = WindowManagement.ZoneManager.ScreenAtCursor();
        var notch = new Notch.NotchWindow(Shell,screen,Media,_clipboard,_apps);
        _notches.Add(notch);
        Exit += (_,_) =>
        {
            Notch.StatsHolder.Release();
            _clipboard.Dispose();
            Media.Dispose();
            Zones.Dispose();
            Shell.Dispose();
        };
        if (check)
        {
            using var worker = new WpfRust();
            _ = worker.Overview();
            _ = worker.Overview();
            notch.ForceClose();
            Shutdown();
            return;
        }
        _apps.Start();
        notch.Show();
        notch.ToggleTab("home");
    }
    internal static void LoadPreview() => Settings = Settings.ReadOnly() ?? new Settings { ShowWindowsTaskbar=true, AutoInstallSpicetify=false };
    internal bool SavePreview(Settings updated)
    {
        if (!updated.TrySave()) return false;
        Settings=updated;
        ThemeManager.Refresh(true);
        _taskManager?.ApplyLayout(updated.TaskManagerStyle);
        foreach (var notch in _notches) notch.RefreshTabs();
        return true;
    }
}
#endif
