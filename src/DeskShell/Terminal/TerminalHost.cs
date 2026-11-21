using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DeskShell.Terminal;

/// <summary>
/// DeskShell's terminal runs in its own process ("DeskShell.exe --terminal"), like the file
/// explorer, so nothing a shell or the renderer does can touch the island. One process holds all
/// terminal windows; others hand it requests over a named pipe. It quits with its last window.
/// An elevated terminal is a separate process (and pipe) of its own.
/// </summary>
public static class TerminalHost
{
    /// <summary><paramref name="Profile"/>: a <see cref="Terminal.Profile"/> id, or null for the default.</summary>
    public sealed record Request(string? Folder, string? Profile, bool NewWindow);

    static bool? _elevated;
    public static bool IsElevated => _elevated ??= new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    static string PipeName => $"DeskShell.Terminal.{Environment.UserName}.{Process.GetCurrentProcess().SessionId}" + (IsElevated ? ".admin" : "") +
                              (Environment.GetEnvironmentVariable("DESKSHELL_TERMINAL_INSTANCE") is { Length: > 0 } instance ? "." + instance : "");

    /// <summary>Uninstalling asks terminals to close (updating leaves them running).</summary>
    public const string QuitEventName = "DeskShell.Terminal.QuitRequest";

    /// <summary>Marks a process as a terminal (the installer leaves those running).</summary>
    public static string ProcessMarker(int pid) => $"DeskShell.Terminal.Process.{pid}";

    // ---------- the asking side ----------

    /// <summary>
    /// Opens DeskShell's terminal (a new tab in the window you used last, or a new window), or
    /// Windows Terminal when Settings say so. <paramref name="admin"/> opens an elevated window
    /// through Windows' permission prompt.
    /// </summary>
    public static void Open(string? folder = null, string? profile = null, bool admin = false, bool newWindow = false, bool? useOwn = null)
    {
        useOwn ??= Settings.ReadOnly()?.UseDeskShellTerminal ?? true;
        if (useOwn != true)
        {
            OpenExternal(folder, profile, admin);
            return;
        }
        if (admin && !IsElevated)
        {
            StartProcess(new Request(folder, profile, true), elevated: true);
            return;
        }
        Task.Run(() =>
        {
            var request = new Request(folder, profile, newWindow);
            if (TrySend(request)) return;
            StartProcess(request, elevated: false);
        });
    }

    static bool IsRunning => File.Exists(@"\\.\pipe\" + PipeName);

    static void StartProcess(Request request, bool elevated)
    {
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = elevated };
            var args = new List<string> { "--terminal" };
            if (request.NewWindow) args.Add("--new-window");
            if (request.Profile != null) { args.Add("--profile"); args.Add(request.Profile); }
            if (request.Folder != null) args.Add(request.Folder);
            if (elevated)
            {
                start.Verb = "runas";
                start.Arguments = string.Join(" ", args.Select(Quote));
            }
            else
            {
                foreach (var arg in args) start.ArgumentList.Add(arg);
            }
            Process.Start(start);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // "No" at the permission prompt
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't start the terminal", ex);
        }
    }

    /// <summary>Quotes an argument for a command line (a trailing backslash is doubled so it doesn't escape the quote).</summary>
    static string Quote(string arg) => "\"" + arg.Replace("\"", "\\\"") + (arg.EndsWith('\\') ? "\\" : "") + "\"";

    static bool TrySend(Request request)
    {
        if (!IsRunning) return false;
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1500);
            AllowSetForegroundWindow(-1);
            using var writer = new StreamWriter(pipe);
            writer.WriteLine(JsonSerializer.Serialize(request));
            writer.Flush();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't reach the terminal", ex);
            return false;
        }
    }

    /// <summary>Windows Terminal if it's installed (otherwise the shell's own console window).</summary>
    public static void OpenExternal(string? folder, string? profile, bool admin)
    {
        var wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
        try
        {
            if (profile == null && File.Exists(wt))
            {
                var start = new ProcessStartInfo(wt) { UseShellExecute = true };
                if (folder != null) start.Arguments = $"-d \"{folder.TrimEnd('\\')}\\\\\"";
                if (admin) start.Verb = "runas";
                Process.Start(start);
                return;
            }
            var shell = profile == null ? null : Terminal.Profile.All.FirstOrDefault(p => p.Id == profile);
            var exe = shell?.Executable ?? ToolsMenu.NewestPowerShell();
            var run = new ProcessStartInfo(exe) { UseShellExecute = true, Arguments = shell?.Arguments ?? "" };
            if (folder != null) run.WorkingDirectory = folder;
            if (admin) run.Verb = "runas";
            Process.Start(run);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't open a terminal", ex);
        }
    }

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    // ---------- the terminal process ----------

    /// <summary>"DeskShell.exe --terminal [--new-window] [--profile id] [folder]".</summary>
    public static void Run(string[] args)
    {
        string? folder = null, profile = null;
        var newWindow = false;
        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--new-window": newWindow = true; break;
                case "--profile" when i + 1 < args.Length: profile = args[++i]; break;
                default: folder = args[i]; break;
            }
        }
        var request = new Request(folder, profile, newWindow);
        if (TrySend(request)) return;
        using var mutex = new Mutex(true, PipeName, out var first);
        if (!first)
        {
            for (var i = 0; i < 30; i++)
            {
                Thread.Sleep(100);
                if (TrySend(request)) return;
            }
            return;
        }
        using var marker = new Mutex(false, ProcessMarker(Environment.ProcessId));

        Log.Prefix = "[Terminal] ";
        var app = new TerminalApp();
        app.Startup += (_, _) => app.Begin(request, PipeName);
        app.Run();
        GC.KeepAlive(mutex);
    }
}

/// <summary>The terminal process's WPF application: its windows, the request pipe and the theme.</summary>
public sealed class TerminalApp : Application
{
    readonly List<TerminalWindow> _windows = new();
    TerminalWindow? _lastActive;
    FileSystemWatcher? _settingsWatcher;

    public TerminalApp()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/DeskShell;component/Theme.xaml") });
        DispatcherUnhandledException += (_, e) =>
        {
            Log.Error("Unhandled error in the terminal", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Fatal error in the terminal", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Background task failed", e.Exception);
            e.SetObserved();
        };
    }

    public void Begin(TerminalHost.Request first, string pipeName)
    {
        ThemeSettings? lastTheme = null;
        ThemeManager.Source = () => lastTheme = Settings.ReadOnly()?.Theme ?? lastTheme ?? new ThemeSettings();
        ThemeManager.Start();
        ThemeManager.Use(Resources);
        Files.ShellNative.UseDarkMenus();
        try
        {
            var watcher = new FileSystemWatcher(Settings.Folder, "settings.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size, EnableRaisingEvents = true };
            var debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (s, _) =>
            {
                ((DispatcherTimer)s!).Stop();
                ThemeManager.Refresh();
            }, Dispatcher);
            debounce.Stop();
            watcher.Changed += (_, _) => Dispatcher.BeginInvoke(() => { debounce.Stop(); debounce.Start(); });
            _settingsWatcher = watcher;
        }
        catch (Exception ex)
        {
            Log.Error("Can't follow theme changes", ex);
        }
        TerminalPrefs.Load();
        var quit = new EventWaitHandle(false, EventResetMode.ManualReset, TerminalHost.QuitEventName);
        ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => Dispatcher.BeginInvoke(() =>
        {
            foreach (var window in _windows.ToList()) window.Close();
            Shutdown();
        }), null, Timeout.Infinite, true);
        Handle(first);
        new Thread(() => Listen(pipeName)) { IsBackground = true, Name = "DeskShell terminal requests" }.Start();
    }

    void Listen(string pipeName)
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                pipe.WaitForConnection();
                using var reader = new StreamReader(pipe);
                var line = reader.ReadLine();
                if (line == null) continue;
                var request = JsonSerializer.Deserialize<TerminalHost.Request>(line);
                if (request != null) Dispatcher.BeginInvoke(() => Handle(request));
            }
            catch (Exception ex)
            {
                Log.Error("Terminal request failed", ex);
                Thread.Sleep(200);
            }
        }
    }

    void Handle(TerminalHost.Request request)
    {
        var folder = string.IsNullOrWhiteSpace(request.Folder) ? null : request.Folder;
        var profile = Profile.Find(request.Profile ?? TerminalPrefs.Current.DefaultProfile);
        var target = request.NewWindow ? null : _lastActive ?? _windows.LastOrDefault();
        if (target == null)
        {
            OpenWindow(profile, folder);
            return;
        }
        target.NewTab(profile, folder);
        Bring(target);
    }

    public void OpenWindow(Profile profile, string? folder, TerminalWindow? cascadeFrom = null)
    {
        var window = new TerminalWindow();
        _windows.Add(window);
        window.Activated += (_, _) => _lastActive = window;
        window.Closed += (_, _) =>
        {
            _windows.Remove(window);
            if (_lastActive == window) _lastActive = _windows.LastOrDefault();
            if (_windows.Count == 0)
            {
                _settingsWatcher?.Dispose();
                Shutdown();
            }
        };
        var previous = cascadeFrom ?? _lastActive;
        if (previous is { WindowState: WindowState.Normal })
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = previous.Left + 32;
            window.Top = previous.Top + 32;
        }
        window.NewTab(profile, folder);
        window.Show();
        Bring(window);
        TrimSoon(TimeSpan.FromSeconds(6));
    }

    DispatcherTimer? _trim;

    /// <summary>
    /// Once things settle (a window opened, a tab closed): what starting up or a closed shell left
    /// behind goes back to Windows.
    /// </summary>
    public void TrimSoon(TimeSpan? delay = null)
    {
        _trim ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _trim.Stop();
        _trim.Interval = delay ?? TimeSpan.FromSeconds(3);
        _trim.Tick -= OnTrim;
        _trim.Tick += OnTrim;
        _trim.Start();
    }

    void OnTrim(object? sender, EventArgs e)
    {
        _trim!.Stop();
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, -1, -1);
    }

    [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);

    static void Bring(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        WindowManagement.WmNative.Activate(new WindowInteropHelper(window).Handle);
    }
}

/// <summary>The terminal's own preferences (%APPDATA%\DeskShell\terminal.json): window size, zoom, default shell.</summary>
public sealed class TerminalPrefs
{
    public double Width { get; set; } = 960;
    public double Height { get; set; } = 600;
    public bool Maximized { get; set; }
    public double FontSize { get; set; } = 14;
    public string? DefaultProfile { get; set; }

    static readonly string FilePath = Path.Combine(Settings.Folder, "terminal.json");
    public static TerminalPrefs Current { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath)) Current = JsonSerializer.Deserialize<TerminalPrefs>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't read the terminal's preferences", ex);
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't save the terminal's preferences", ex);
        }
    }
}
