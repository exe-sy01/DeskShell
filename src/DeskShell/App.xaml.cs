using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using DeskShell.Services;
using DeskShell.Desktop;
using DeskShell.WindowManagement;
using ManagedShell;
using ManagedShell.AppBar;
using ManagedShell.Common.Enums;
using Microsoft.Win32;

namespace DeskShell;

public partial class App : Application
{
    public static Settings Settings { get; private set; } = new();
    public static App Instance => (App)Current;

    public ShellManager Shell { get; private set; } = null!;
    public ZoneManager Zones { get; private set; } = null!;
    OverviewWindow? _overview;
    internal OverviewWindow Overview => _overview ??= new OverviewWindow(Shell);

    readonly List<DockWindow> _docks = new();
    readonly List<IslandWindow> _islands = new();
    readonly List<Notch.NotchWindow> _notches = new();
    AppIndex? _apps;
    AppDrawerWindow? _drawer;
    TaskManagerWindow? _taskManager;
    WorkflowWindow? _workflowWindow;
    DesktopWidgets? _widgets;
    WidgetLibraryWindow? _widgetLibrary;
    RadialMenu? _radial;

    /// <summary>Now playing, shared by the island and the shell.</summary>
    public MediaService Media { get; } = new();
    internal SpicetifyInstaller Spicetify { get; } = new();
    ShellWindow? _shellWindow;
    SettingsWindow? _settingsWindow;
    HotkeyManager? _hotkeys;
    TaskbarHider? _hider;
    WorkAreaReserver? _workArea;
    WindowEvents? _events;
    ActiveBorder? _border;
    WindowPlacer? _placer;
    internal AutoTiler Tiler { get; } = new();

    internal bool SetTiling(bool enabled, bool master)
    {
        var previous = (Settings.AutoTile, Settings.TileMaster);
        (Settings.AutoTile, Settings.TileMaster) = (enabled, master);
        if (!Settings.TrySave())
        {
            (Settings.AutoTile, Settings.TileMaster) = previous;
            return false;
        }
        _settingsWindow?.SyncTiling();
        Tiler.Configure();
        Tiler.Refresh();
        return true;
    }
    AltTabController? _altTab;
    ClipboardHistory? _clipboard;
    Mutex? _singleInstance;
    SystemWatcher? _watcher;
    DispatcherTimer? _trimTimer;
    bool _quitting;
    bool _layoutChanging;

    /// <summary>Which monitors a fullscreen or borderless window covers; the docks hide there.</summary>
    public static FullscreenWatcher? Fullscreen { get; private set; }

    public bool IsShellOpen => _shellWindow?.IsOpen == true;
    internal bool WindowsTaskbarVisible => _hider?.IsHiding != true;

    protected override void OnStartup(StartupEventArgs e)
    {
        _singleInstance = new Mutex(true, "DeskShell.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            var saved = Settings.ReadOnly();
            if (e.Args.Contains("--setup") || saved?.SetupCompleted != true)
                MessageBox.Show($"DeskShell is already running. Finish any open setup, or quit the running copy ({saved?.QuitHotkey ?? "Ctrl+Alt+Shift+Q"}) and launch again.",
                    "Set up DeskShell", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        // The installer and updater ask a running DeskShell to quit before replacing its files.
        Installer.ListenForQuitRequests(() => Dispatcher.BeginInvoke(Quit));

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error("Unhandled UI error", ex.Exception);
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            Log.Error("Fatal error", ex.ExceptionObject as Exception);
            if (Shell != null) TaskbarGuard.Restore();
        };
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            Log.Error("Background task failed", ex.Exception);
            ex.SetObserved();
        };

        base.OnStartup(e);
        Log.Info("Starting DeskShell");
        try
        {
            var profile = PrepareSettings(Settings.FilePath, e.Args.Contains("--setup"));
            if (profile == null || _quitting)
            {
                if (!_quitting) Shutdown();
                return;
            }
            Settings = profile;
        }
        catch (Exception ex)
        {
            Log.Error("Could not prepare DeskShell settings", ex);
            MessageBox.Show($"DeskShell couldn't load setup. Check {Settings.FilePath} and try again.\n\n{ex.Message}",
                "DeskShell setup", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        _ = StartShellAsync();
    }

    internal static Settings? PrepareSettings(string path, bool repeatSetup)
    {
        var draft = Settings.LoadFrom(path);
        if (!draft.SetupCompleted || repeatSetup)
            return new OnboardingWindow(draft, path).ShowDialog() == true ? draft : null;
        draft.TrySaveTo(path); // persist migrations on normal launches
        return draft;
    }

    async Task StartShellAsync()
    {
        try
        {
            InitializeShell();
            await FinishStartupAsync();
        }
        catch (Exception ex)
        {
            Log.Error("DeskShell startup failed", ex);
            Quit();
            MessageBox.Show($"DeskShell couldn't start.\n\n{ex.Message}", "DeskShell", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void InitializeShell()
    {
        // Creating %LOCALAPPDATA%\DeskShell\debug turns on ManagedShell's detailed log, for bug hunting.
        var logFolder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShell");
        if (System.IO.File.Exists(System.IO.Path.Combine(logFolder, "debug")))
        {
            var fileLog = new ManagedShell.Common.Logging.Observers.FileLog(System.IO.Path.Combine(logFolder, "managedshell.log"));
            fileLog.Open();
            ManagedShell.Common.Logging.ShellLogger.Severity = ManagedShell.Common.Logging.LogSeverity.Debug;
            ManagedShell.Common.Logging.ShellLogger.Attach(fileLog, false);
        }
        ThemeManager.Start(); // after the settings: the theme is in them
        // Tiles and docks use dynamic resources. Only the notch builds pages from frozen brushes.
        ThemeManager.Changed += () =>
        {
            if (_layoutChanging || _quitting) return;
            for (var i = 0; i < _notches.Count; i++)
            {
                var old = _notches[i];
                var replacement = new Notch.NotchWindow(Shell, old.Screen, Media, _clipboard!, _apps!);
                replacement.Show();
                _notches[i] = replacement;
                _drawer?.ReplaceNotch(old, replacement);
                old.ForceClose();
            }
        };

        var config = ShellManager.DefaultShellConfig;
        config.EnableTasksService = true;
        config.AutoStartTasksService = true;
        config.MultiMonAwareTasksService = true;
        config.TaskIconSize = IconSize.Large;
        config.EnableTrayService = true;
        config.AutoStartTrayService = true;
        Shell = new ShellManager(config);

        _hider = new TaskbarHider(() =>
        {
            HandTrayToWindows();
            ReserveSpace();
        });
    }

    /// <summary>
    /// The rest of startup runs once the screen layout has settled after hiding the taskbar,
    /// so the docks don't claim screen space while it is still changing.
    /// </summary>
    async Task FinishStartupAsync()
    {
        if (Settings.ShowWindowsTaskbar) _ = TaskbarGuard.TryArm();
        else if (!_hider!.Start()) _hider.Stop();
        await WaitForWorkAreaToSettle();
        if (_quitting) return;
        if (WindowsTaskbarVisible) HandTrayToWindows();

        var apps = _apps = new AppIndex();
        apps.Start();
        DockPins.Start(Shell, apps);
        Fullscreen = new FullscreenWatcher();
        Fullscreen.MaximisedChanged += () =>
        {
            if (_quitting || !Settings.ShowDock || !Settings.DockStyle.HideWhenMaximised) return;
            foreach (var dock in _docks) dock.UpdateVisibility();
            ReserveSpace();
        };
        // After a graphics driver reset WPF can leave the island and docks dead; start afresh instead.
        GraphicsResetWatcher.Reset += () =>
        {
            GraphicsResetWatcher.StartReplacement();
            Dispatcher.BeginInvoke(Quit);
        };
        GraphicsResetWatcher.Start();
        _ = Media.StartAsync();
        Spicetify.Configure(Settings.AutoInstallSpicetify);
        NotificationWatcher.Start();
        TelegramDesktop.Start();
        DiscordLink.Start();
        _clipboard = new ClipboardHistory();
        FocusTimer.Restore(System.IO.Path.Combine(Settings.Folder, "timer.json"));
        ScreenTime.Start();
        Planner.Current.Start();
        Claude.ClaudeHub.Start(Dispatcher); // Claude Code sessions report here through their hooks
        if (Settings.Sage && Sage.SageLink.Installed) Sage.SageLink.Start(Dispatcher); // Sage (PCAssistant): optional, only if installed
        CreateBars();
        StartWatchingSystem();

        // Window management
        Zones = new ZoneManager();
        var mru = new WindowMru();
        _border = new ActiveBorder();
        _placer = new WindowPlacer(Shell);
        _events = new WindowEvents();
        StartCentreServices();
        _events.Foreground += hwnd =>
        {
            Fullscreen.CheckSoon();
            Tiler.Request();
            mru.Touch(hwnd);
            _border.OnForeground(hwnd);
        };
        _events.MoveSizeStart += Tiler.BeginMove;
        _events.MoveSizeEnd += Tiler.EndMove;
        _events.MoveSizeStart += Zones.OnMoveSizeStart;
        _events.MoveSizeEnd += hwnd =>
        {
            Zones.OnMoveSizeEnd(hwnd);
            TryParkAtEdge(hwnd);
            Dispatcher.BeginInvoke(() => _placer.Remember(hwnd), DispatcherPriority.Background);
        };
        _altTab = new AltTabController(Shell, mru) { CatchWinKey = Settings.WinKeyOpensDrawer, CatchTaskManagerKey = Settings.UseDeskShellTaskManager, CatchExplorerKey = Settings.UseDeskShellFiles };
        _altTab.WinKeyTapped += ToggleAppDrawer;
        _altTab.CatchClipboard = Settings.CatchClipboard;
        _altTab.CatchQuick = Settings.CatchQuick;
        _altTab.CatchTray = Settings.CatchTray;
        _altTab.CatchDockKeys = Settings.ShowDock && Settings.DockNumberKeys;
        _altTab.TaskManagerKey += () => OpenTaskManagerCore(false);
        _altTab.ExplorerKey += () => OpenFolder(null);
        // Create the large shell only when opened or needed by a desktop tile.
        // The compact notch and app drawer do not need its tile grid or window board.
        try { EnsureWidgets(); }
        catch (Exception ex) { Log.Error("Could not load desktop widgets", ex); }

        BadgeService.Instance.Start(Shell);
        _ = GameLibrary.RefreshAsync();

        // Game mode: while something runs fullscreen, get out of the way and do as little as possible.
        GameMode.Changed += on =>
        {
            GameModeSignal.Set(on); // DeskShell's other processes (the file index) pause too
            BadgeService.Instance.SetPaused(on);
            NotificationWatcher.Paused = on;
            DockPins.SetPaused(on);
            _placer?.SetPaused(on);
            if (!on) return;
            HideShell();
            _drawer?.CloseDrawer();
            if (_overview?.IsOpen == true) _overview.CloseOverview();
            TrimMemorySoon(TimeSpan.FromSeconds(2));
        };

        GameMode.Start(Fullscreen);
        Tiler.Configure();
        // Only accept external commands once their windows are ready.
        var home = new EventWaitHandle(false, EventResetMode.AutoReset, "DeskShell.ToggleHome");
        ThreadPool.RegisterWaitForSingleObject(home, (_, _) => Dispatcher.BeginInvoke(ToggleHome), null, Timeout.Infinite, false);
        var drawer = new EventWaitHandle(false, EventResetMode.AutoReset, "DeskShell.ToggleDrawer");
        ThreadPool.RegisterWaitForSingleObject(drawer, (_, _) => Dispatcher.BeginInvoke(ToggleAppDrawer), null, Timeout.Infinite, false);
        RegisterHotkeys();
        StartupRegistration.Apply(Settings.StartWithWindows);
        ApplyFolderHandler();
        ApplyBanners();
        NotificationWatcher.Arrived += toast =>
        {
            // An app notifying for the first time: its banners go off too.
            if (WindowsBanners.Active) _ = WindowsBanners.HideAsync();
        };
        UpdateService.Start();
        // The file explorer's process starts a little later, in the background, so its first window opens at once.
        // It also keeps the file index for Search files.
        if (Settings.UseDeskShellFiles || Settings.FileSearch)
            _ = Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(20));
                while (!_quitting && GameMode.Active) await Task.Delay(TimeSpan.FromSeconds(30));
                if (!_quitting && (Settings.UseDeskShellFiles || Settings.FileSearch)) Files.FilesHost.Preload();
            });
        TrimMemorySoon(TimeSpan.FromSeconds(15));
    }

    static async Task WaitForWorkAreaToSettle()
    {
        var started = Environment.TickCount64;
        var last = WorkArea();
        var stableSince = Environment.TickCount64;
        while (Environment.TickCount64 - started < 2500)
        {
            await Task.Delay(100);
            var now = WorkArea();
            if (now != last)
            {
                last = now;
                stableSince = Environment.TickCount64;
            }
            else if (Environment.TickCount64 - stableSince >= 400 && Environment.TickCount64 - started >= 300)
            {
                break;
            }
        }
    }

    static (int, int, int, int) WorkArea()
    {
        SystemParametersInfo(0x0030 /* SPI_GETWORKAREA */, 0, out var r, 0);
        return (r.Left, r.Top, r.Right, r.Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    static extern bool SystemParametersInfo(int action, int param, out RECT result, int winIni);

    void RegisterHotkeys()
    {
        _hotkeys?.Dispose();
        _hotkeys = new HotkeyManager();
        // Never let the fallback for Home steal a configured shortcut (especially Quit).
        var homeRegistered = _hotkeys.Register(Settings.ShellHotkey, ToggleHome);
        _hotkeys.Register(Settings.OverviewHotkey, () => Overview.Toggle());
        _hotkeys.Register(Settings.AppDrawerHotkey, ToggleAppDrawer);
        _hotkeys.Register(Settings.QuitHotkey, Quit);
        RegisterCentreKeys(_hotkeys);
        if (!string.IsNullOrWhiteSpace(Settings.ActiveSearchHotkey)) _hotkeys.Register(Settings.ActiveSearchHotkey, () => OpenFileSearch());
        if (!string.IsNullOrWhiteSpace(Settings.WorkflowHotkey)) _hotkeys.Register(Settings.WorkflowHotkey, () => ShowWorkflow(WorkflowPage.Switcher));
        if (!string.IsNullOrWhiteSpace(Settings.RadialHotkey)) _hotkeys.Register(Settings.RadialHotkey, ToggleRadial);
        if (!homeRegistered && Settings.ShellHotkey != "Ctrl+Alt+Space")
            _hotkeys.Register("Ctrl+Alt+Space", ToggleHome);
    }

    /// <summary>Called by the settings window after saving.</summary>
    public bool ApplySettings(Settings updated)
    {
#if WPF_RUST
        if (this is WpfRust.PreviewApp) return SavePreview(updated);
#endif
        // Sage switched off or on: its notch tab goes or comes back with it.
        if (updated.Sage && !Settings.Sage && Sage.SageLink.Installed && !updated.Notch.Tabs.Contains("sage"))
        {
            var claude = updated.Notch.Tabs.IndexOf("claude");
            updated.Notch.Tabs.Insert(claude >= 0 ? claude + 1 : Math.Min(1, updated.Notch.Tabs.Count), "sage");
        }
        var sageChanged = updated.Sage != Settings.Sage;
        var taskbarChanged = updated.ShowWindowsTaskbar != WindowsTaskbarVisible;
        var notchChanged = System.Text.Json.JsonSerializer.Serialize(updated.Notch) != System.Text.Json.JsonSerializer.Serialize(Settings.Notch);
        var islandChanged = System.Text.Json.JsonSerializer.Serialize(updated.Island) != System.Text.Json.JsonSerializer.Serialize(Settings.Island);
        var dockChanged = updated.ShowIsland != Settings.ShowIsland || updated.IslandOnAllMonitors != Settings.IslandOnAllMonitors ||
                          updated.IslandReserveSpace != Settings.IslandReserveSpace || updated.IslandLook != Settings.IslandLook ||
                          notchChanged || islandChanged || sageChanged ||
                          updated.Floating.Enabled && updated.Floating.Shows("weather") &&
                          (updated.WeatherCity != Settings.WeatherCity || updated.Fahrenheit != Settings.Fahrenheit) ||
                          updated.DockStyle != Settings.DockStyle || updated.Floating != Settings.Floating || !updated.DockControls.SequenceEqual(Settings.DockControls) ||
                          updated.ShowDock != Settings.ShowDock || updated.DockOnAllMonitors != Settings.DockOnAllMonitors || Math.Abs(updated.DockHeight - Settings.DockHeight) > 0.5;
        if (!notchChanged) updated.Notch = Settings.Notch;
        if (!islandChanged) updated.Island = Settings.Island;
        if (!updated.TrySave()) return false;

        if (!updated.ActiveWindowBorder) _border?.Reset();
        if (!updated.ClipboardEnabled && Settings.ClipboardEnabled) _clipboard?.Clear();
        else if (!updated.ClipboardMedia && Settings.ClipboardMedia) _clipboard?.Store.Clear(mediaOnly: true);
        Settings = updated;
        Spicetify.Configure(Settings.AutoInstallSpicetify);
        GameMode.ApplySettings();
        DockPins.ApplyOrder(updated.DockPins);
        _layoutChanging = dockChanged;
        try { ThemeManager.Refresh(); }
        finally { _layoutChanging = false; }
        _taskManager?.ApplyLayout(Settings.TaskManagerStyle);
        if (sageChanged)
        {
            if (Settings.Sage && Sage.SageLink.Installed) Sage.SageLink.Start(Dispatcher);
            else Sage.SageLink.Stop();
        }

        RegisterHotkeys();
        if (_altTab != null)
        {
            _altTab.Enabled = Settings.CustomAltTab;
            _altTab.CatchClipboard = Settings.CatchClipboard;
            _altTab.CatchQuick = Settings.CatchQuick;
            _altTab.CatchTray = Settings.CatchTray;
            _altTab.CatchDockKeys = Settings.ShowDock && Settings.DockNumberKeys;
            _altTab.CatchWinKey = Settings.WinKeyOpensDrawer;
            _altTab.CatchTaskManagerKey = Settings.UseDeskShellTaskManager;
            _altTab.CatchExplorerKey = Settings.UseDeskShellFiles;
        }
        StartupRegistration.Apply(Settings.StartWithWindows);
        ApplyFolderHandler();
        ApplyBanners();
        // The explorer's process keeps the file index; it follows the setting from settings.json once it runs.
        if (Settings.FileSearch && !GameMode.Active) Files.FilesHost.Preload();
        _shellWindow?.UpdateHint();
        if (taskbarChanged) ApplyWindowsTaskbar();
        if (dockChanged) RebuildBars("settings changed");
        else if (taskbarChanged) ReserveSpace();
        Tiler.Configure();
        return true;
    }

    internal event Action? NotchTabsChanged;

    internal void DockPage(string tab, IntPtr monitor)
    {
        var notch = _notches.FirstOrDefault(n => n.Screen.HMonitor == monitor) ?? _notches.FirstOrDefault();
        if (notch != null) notch.OpenDockTab(tab);
        else ToggleShell();
    }

    internal void MoveIsland(string source, string target)
    {
        var old = Settings.Floating;
        Settings.Floating = old.Move(source, target);
        if (!Settings.TrySave()) { Settings.Floating = old; return; }
        foreach (var dock in _docks) dock.OrderIslands();
    }

    internal bool UpdateNotchTabs(List<string> tabs)
    {
        var previous = Settings.Notch.Tabs;
        Settings.Notch.Tabs = tabs;
        if (!Settings.TrySave()) { Settings.Notch.Tabs = previous; return false; }
        foreach (var notch in _notches) notch.RefreshTabs();
        NotchTabsChanged?.Invoke();
        return true;
    }

    public void SetWindowsTaskbar(bool show)
    {
        var updated = Settings.Clone();
        updated.ShowWindowsTaskbar = show;
        ApplySettings(updated);
    }

    void ApplyWindowsTaskbar()
    {
        Log.Info(Settings.ShowWindowsTaskbar ? "Showing the Windows taskbar" : "Hiding the Windows taskbar");
        if (Settings.ShowWindowsTaskbar || _hider?.Start() != true)
        {
            _hider?.Stop();
            HandTrayToWindows();
        }
        else
        {
            CallTrayService("Resume");
            AskTrayAppsToReAddIcons();
        }
    }

    /// <summary>Tray apps talk to whichever tray is in front; ours steps back so their icons appear on the Windows taskbar.</summary>
    void HandTrayToWindows()
    {
        CallTrayService("Suspend");
        AskTrayAppsToReAddIcons();
    }

    /// <summary>ManagedShell keeps these internal, so call them by name, like SendTaskbarCreated below.</summary>
    void CallTrayService(string name)
    {
        try
        {
            var method = Shell.TrayService.GetType().GetMethod(name,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (method == null) Log.Error($"ManagedShell's tray has no {name} any more");
            else method.Invoke(Shell.TrayService, null);
        }
        catch (Exception ex)
        {
            Log.Error($"ManagedShell's tray failed to {name}", ex);
        }
    }

    ShellWindow EnsureShell() => _shellWindow ??= new ShellWindow(Shell, _apps!, _clipboard!, Media);

    public void ResetTiles() => EnsureShell().ResetTiles();

    internal void ShowTelegramSetup()
    {
        ShowSettings();
        _settingsWindow?.ShowTelegram();
    }

    public void ShowSettings()
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow();
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null; // release the settings tree and its wallpaper previews
            if (!_quitting) TrimMemorySoon();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    internal void RefreshNotchGlows()
    {
        foreach (var notch in _notches) notch.RefreshGlow();
    }

    internal void ShowClockSettings()
    {
        ShowSettings();
        _settingsWindow?.ShowClockPage();
    }

    internal void ActivateDockSlot(int index, bool launch)
    {
        var monitor = ZoneManager.ScreenAtCursor().HMonitor;
        var dock = _docks.FirstOrDefault(d => d.Screen.HMonitor == monitor) ?? _docks.FirstOrDefault();
        dock?.ActivateSlot(index, launch);
    }

    internal void ShowDockSettings()
    {
        ShowSettings();
        _settingsWindow?.ShowDockPage();
    }

    internal void ShowBarSettings()
    {
        ShowSettings();
        _settingsWindow?.ShowBars();
    }

    /// <summary>Creates the island(s) and dock(s) the settings ask for and reserves their screen space.</summary>
    void CreateBars()
    {
        _workArea ??= new WorkAreaReserver();
        var all = AppBarScreen.FromAllScreens();
        var islandScreens = IslandScreens(all);
        var dockScreens = DockScreens(all);

        foreach (var screen in islandScreens)
        {
            if (Settings.UseNotch)
            {
                var notch = new Notch.NotchWindow(Shell, screen, Media, _clipboard!, _apps!);
                notch.Show();
                _notches.Add(notch);
                continue;
            }
            var island = new IslandWindow(Shell, screen, Media, _apps!);
            island.Show();
            _islands.Add(island);
        }
        foreach (var screen in dockScreens)
        {
            var dock = new DockWindow(Shell, screen, Settings.DockHeight);
            dock.Show();
            _docks.Add(dock);
        }

        ReserveSpace();
    }

    List<AppBarScreen> IslandScreens(List<AppBarScreen> all) => !Settings.ShowIsland ? new List<AppBarScreen>()
        : Settings.IslandOnAllMonitors ? all : all.Where(s => s.Primary).Take(1).ToList();

    List<AppBarScreen> DockScreens(List<AppBarScreen> all) => !Settings.ShowDock ? new List<AppBarScreen>()
        : Settings.DockOnAllMonitors ? all : all.Where(s => s.Primary).Take(1).ToList();

    internal static bool DockAutoHidesOn(IntPtr monitor) =>
        Settings.DockStyle.AutoHidesOn(monitor, Fullscreen?.MaximisedMonitors);

    /// <summary>What the dock or the Windows taskbar covers at the bottom of a screen, in device-independent pixels.</summary>
    public double BottomStrip(AppBarScreen screen)
    {
        var hasDock = Settings.ShowDock && (Settings.DockOnAllMonitors || screen.Primary);
        // A revealed dock overlays the app. Hovering must never resize maximised windows.
        var dock = hasDock && !Settings.Floating.Top && !DockAutoHidesOn(screen.HMonitor) ? Settings.DockHeight : 0.0;
        if (!WindowsTaskbarVisible) return dock;
        return Math.Max(dock, TaskbarHider.BottomStrip(screen.Bounds) / WindowManagement.WmNative.ScaleFor(screen.HMonitor));
    }

    internal static double IslandInset(AppBarScreen screen) =>
        Settings.ShowIsland && (Settings.IslandOnAllMonitors || screen.Primary)
            ? Settings.UseNotch ? Settings.TopBarHeight + 2 : Settings.Island.ReservedHeight : 0;

    internal static double TopDockHeight(AppBarScreen screen) =>
        Settings.ShowDock && Settings.Floating.Top && (Settings.DockOnAllMonitors || screen.Primary) ? Settings.DockHeight : 0;

    void ReserveSpace()
    {
        var all = AppBarScreen.FromAllScreens();
        // Every screen gets its usable area set, so the hidden taskbar's strip goes to windows even where there's no bar.
        _workArea?.Reserve(all.Select(screen => (screen,
            (Settings.IslandReserveSpace || TopDockHeight(screen) > 0 && !DockAutoHidesOn(screen.HMonitor) ? IslandInset(screen) : 0)
            + (DockAutoHidesOn(screen.HMonitor) ? 0 : TopDockHeight(screen)),
            BottomStrip(screen))));
    }

    void CloseBars()
    {
        foreach (var dock in _docks)
        {
            dock.AllowClose = true;
            dock.Close();
        }
        _docks.Clear();
        foreach (var island in _islands) island.ForceClose();
        _islands.Clear();
        foreach (var notch in _notches) notch.ForceClose();
        _notches.Clear();
    }

    /// <summary>
    /// Tray apps register their icons with whichever tray answers first; after Explorer restarts that
    /// can be Explorer's. ManagedShell can ask them all to register again (with its tray, which it
    /// keeps in front); that method isn't public, so call it by name, else broadcast the request ourselves.
    /// </summary>
    void AskTrayAppsToReAddIcons()
    {
        try
        {
            var method = Shell.TrayService.GetType().GetMethod("SendTaskbarCreated",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (method != null)
            {
                method.Invoke(Shell.TrayService, null);
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Error("ManagedShell couldn't ask tray apps to re-add icons", ex);
        }
        PostMessage(new IntPtr(0xffff), RegisterWindowMessage("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>Recreates the island and docks for the current monitors and re-reserves their screen space.</summary>
    public void RebuildBars(string why)
    {
#if WPF_RUST
        if (this is WpfRust.PreviewApp) return;
#endif
        if (_quitting) return;
        Log.Info($"Rebuilding island and docks ({why})");
        HideShell();
        CloseBars();
        CreateBars();
    }

    void StartWatchingSystem()
    {
        _watcher = new SystemWatcher();
        _watcher.LockChanged += locked => { SessionLocked = locked; RefreshPrivacy(); };
        void UpdateDisplays(string reason)
        {
            RebuildBars(reason);
            if (Private) CoverDisplays();
            LayoutParking();
            if (_settingsWindow is { IsLoaded: true })
                _settingsWindow.RefreshWallpaperDisplays(WallpaperDisplay.Connected());
        }
        _watcher.DisplaysChanged += () => UpdateDisplays("displays changed");
        _watcher.Resumed += () => UpdateDisplays("woke from sleep");
        _watcher.ExplorerRestarted += () =>
        {
            // Explorer's new taskbar is hidden by TaskbarHider within a moment; Explorer also reset the
            // usable screen area and tray apps re-registered their icons with it.
            RebuildBars("Explorer restarted");
            var before = Shell.NotificationArea.TrayIcons.Count;
            AskTrayAppsToReAddIcons();
            BadgeService.Instance.AnnounceAllButtons(Shell); // and re-send their badges
            Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(4000);
                Log.Info($"After Explorer restart: {Shell.NotificationArea.TrayIcons.Count} tray icons (had {before})");
                if (WindowsTaskbarVisible) ReserveSpace(); // its new taskbar exists by now
            });
        };
    }

    /// <summary>The notch on <paramref name="screen"/> if there is one (the drawer grows out of it).</summary>
    public Notch.NotchWindow? NotchOn(AppBarScreen screen) => _notches.FirstOrDefault(n => n.Screen.HMonitor == screen.HMonitor);

    internal Tiles.TileBase? CreateTile(string id) =>
        _apps == null ? null : Tiles.TileFactory.Create(id, EnsureShell().TileContext);

    DesktopWidgets EnsureWidgets() => _widgets ??= new DesktopWidgets(System.IO.Path.Combine(Settings.Folder, "widgets.json"), CreateTile);

    public void ShowWidgets()
    {
        try
        {
            if (_widgetLibrary == null)
            {
                _widgetLibrary = new WidgetLibraryWindow(EnsureWidgets(), ZoneManager.ScreenAtCursor().DeviceName);
                _widgetLibrary.Closed += (_, _) => _widgetLibrary = null;
            }
            if (_widgetLibrary.WindowState == WindowState.Minimized) _widgetLibrary.WindowState = WindowState.Normal;
            _widgetLibrary.Show();
            _widgetLibrary.Activate();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Could not open desktop widgets"); }
    }

    public void ToggleRadial()
    {
        if (_radial != null) { _radial.Dismiss(); return; }
        _radial = new RadialMenu([
            ("Widgets", "", ShowWidgets), ("Workspaces", "", () => ShowWorkflow(WorkflowPage.Workspaces)),
            ("Switcher", "", () => ShowWorkflow(WorkflowPage.Switcher)), ("Review", "", () => ShowWorkflow(WorkflowPage.Review)),
            ("Files", "", () => OpenFolder(null)), ("Apps", "", ToggleAppDrawer)
        ]);
        _radial.Closed += (_, _) => _radial = null;
        _radial.Open();
    }

    internal void ShowWorkflow(WorkflowPage page, string? sessionId = null)
    {
        if (_workflowWindow == null)
        {
            _workflowWindow = new WorkflowWindow();
            _workflowWindow.Closed += (_, _) => _workflowWindow = null;
        }
        _workflowWindow.OpenPage(page, sessionId);
    }

    internal static bool SessionLocked { get; private set; }
    internal static bool SensitiveHidden => Private || SessionLocked;

    void RefreshPrivacy()
    {
        foreach (var notch in _notches) notch.RefreshPrivacy();
        foreach (var island in _islands) island.UpdateVisibility();
        if (SensitiveHidden) { _overview?.CloseOverview(); CancelSnip(); }
    }

    internal void ToggleNotchTab(string id)
    {
        if (SensitiveHidden || _notches.Count == 0) return;
        (NotchOn(ZoneManager.ScreenAtCursor()) ?? _notches[0]).ToggleTab(id);
    }

    internal void ShowClipboard()
    {
        if (Private || _notches.Count == 0) return;
        (NotchOn(ZoneManager.ScreenAtCursor()) ?? _notches[0]).OpenClipboard();
    }

    public void ToggleHome()
    {
        if (_notches.Count == 0)
        {
            ToggleShell();
            return;
        }
        var screen = WindowManagement.ZoneManager.ScreenAtCursor();
        (_notches.FirstOrDefault(n => n.Screen.HMonitor == screen.HMonitor) ?? _notches[0]).Toggle();
    }

    public void ToggleShell()
    {
        // From the hotkey: grow out of the island on the screen you're on, if there is one.
        var screen = WindowManagement.ZoneManager.ScreenAtCursor();
        OpenShellFrom(_islands.FirstOrDefault(i => i.Screen.HMonitor == screen.HMonitor));
    }

    /// <summary>Opens the shell out of <paramref name="island"/> (or plainly if null), or closes it if it's open.</summary>
    public void OpenShellFrom(IslandWindow? island)
    {
        if (_apps == null) return;
        var shell = EnsureShell();
        if (shell.IsOpen) shell.CloseShell();
        else
        {
            if (_overview?.IsOpen == true) _overview.CloseOverview();
            shell.OpenShell(island);
        }
    }

    public void HideShell() => _shellWindow?.CloseShell(immediate: true);

    /// <summary>Opens the app drawer on the screen you're on, or closes it.</summary>
    /// <summary>DeskShell's Task Manager, or Windows' if the settings say so.</summary>
    public void OpenTaskManager() => OpenTaskManagerCore(true);

    void OpenTaskManagerCore(bool allowPreview)
    {
        if (!Settings.UseDeskShellTaskManager)
        {
            OpenWindowsTaskManager();
            return;
        }
        HideShell();
        _drawer?.CloseDrawer();
        if (allowPreview && RustPreview.Launch("tasks", [])) return;
        if (_taskManager == null)
        {
            _taskManager = new TaskManagerWindow();
            _taskManager.Closed += (_, _) =>
            {
                _taskManager = null;
                TrimMemorySoon(TimeSpan.FromSeconds(5));
            };
            _taskManager.Show();
        }
        if (_taskManager.WindowState == WindowState.Minimized) _taskManager.WindowState = WindowState.Normal;
        WindowManagement.WmNative.Activate(new System.Windows.Interop.WindowInteropHelper(_taskManager).Handle);
    }

    /// <summary>
    /// Opens a folder (Home if null) in DeskShell's file explorer, or Windows' if the settings say so.
    /// <paramref name="select"/> picks a file in it.
    /// </summary>
    public void OpenFolder(string? path, string? select = null)
    {
        HideShell();
        _drawer?.CloseDrawer();
        if (Settings.UseDeskShellFiles)
        {
            Files.FilesHost.Open(path, select, newWindow: path == null && select == null);
            return;
        }
        var explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        ToolsMenu.Run(explorer, args: select != null ? $"/select,\"{select}\"" : path != null ? $"\"{path}\"" : null);
    }

    /// <summary>DeskShell's terminal (Windows Terminal if the settings say so), in <paramref name="folder"/>, as administrator if asked.</summary>
    public void OpenTerminal(string? folder = null, string? profile = null, bool admin = false)
    {
        HideShell();
        _drawer?.CloseDrawer();
        Terminal.TerminalHost.Open(folder, profile, admin, newWindow: admin, useOwn: Settings.UseDeskShellTerminal);
    }

    /// <summary>Search files (every file and folder, as you type). <paramref name="text"/> starts it with a search; without, the hotkey toggles it.</summary>
    public void OpenFileSearch(string? text = null)
    {
        HideShell();
        _drawer?.CloseDrawer();
        Files.FilesHost.OpenSearch(text);
    }

    /// <summary>Windows' own notification banners are off only while the notch shows notifications instead.</summary>
    public void ApplyBanners()
    {
#if WPF_RUST
        if (this is WpfRust.PreviewApp) return;
#endif
        var hide = Private || Settings.ShowIsland && Settings.UseNotch && Settings.Notch.Popups && Settings.Notch.HideWindowsBanners;
        if (hide) _ = WindowsBanners.HideAsync();
        else WindowsBanners.Restore();
    }

    /// <summary>Windows sends every folder to DeskShell's explorer only while both settings are on.</summary>
    void ApplyFolderHandler()
    {
        var on = Settings.UseDeskShellFiles && Settings.OpenAllFoldersInDeskShell;
        if (on == Files.FolderHandler.IsOurs()) return;
        Files.FolderHandler.Apply(on, Installer.IsInstalledCopy || !Installer.IsInstalled ? Environment.ProcessPath! : Installer.InstalledExe);
    }

    public static void OpenWindowsTaskManager() => ToolsMenu.Run(System.IO.Path.Combine(Environment.SystemDirectory, "taskmgr.exe"));

    public void ToggleAppDrawer()
    {
        if (_apps == null) return;
        _drawer ??= new AppDrawerWindow(_apps);
        if (_drawer.IsOpen)
        {
            _drawer.CloseDrawer();
            return;
        }
        HideShell();
        if (_overview?.IsOpen == true) _overview.CloseOverview();
        _drawer.Open(WindowManagement.ZoneManager.ScreenAtCursor());
    }

    /// <summary>
    /// Hands memory DeskShell isn't using back to Windows a little after the shell closes,
    /// so Task Manager shows what it really needs while idle.
    /// </summary>
    public void TrimMemorySoon(TimeSpan? delay = null)
    {
        _trimTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _trimTimer.Stop();
        _trimTimer.Interval = delay ?? TimeSpan.FromSeconds(4);
        _trimTimer.Tick -= TrimTick;
        _trimTimer.Tick += TrimTick;
        _trimTimer.Start();
    }

    void TrimTick(object? sender, EventArgs e)
    {
        _trimTimer!.Stop();
        if (IsShellOpen) return;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, -1, -1);
    }

    [DllImport("kernel32.dll")]
    static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);

    public void Quit()
    {
#if WPF_RUST
        if (this is WpfRust.PreviewApp)
        {
            if (_quitting) return;
            _quitting = true;
            foreach (var notch in _notches.ToArray()) notch.ForceClose();
            Shutdown();
            return;
        }
#endif
        if (_quitting) return;
        _quitting = true;
        Log.Info("Quitting DeskShell");
        // The installer or Windows may close the setup dialog before any services exist.
        if (Shell == null)
        {
            Shutdown();
            return;
        }
        // If something hangs while shutting down, leave anyway (with the taskbar back) rather than linger
        // half-closed, and say which step it was stuck in.
        new Thread(() =>
        {
            Thread.Sleep(8000);
            Log.Error($"Quitting took too long (stuck in \"{_quitStep}\" for {Environment.TickCount64 - Interlocked.Read(ref _quitStepAt)} ms); exiting");
            TaskbarGuard.Restore();
            Environment.Exit(0);
        }) { IsBackground = true, Name = "DeskShell quit timeout" }.Start();

        // Each step on its own: one that fails doesn't skip the rest.
        var failed = false;
        void Step(string name, Action action)
        {
            _quitStep = name;
            var started = Environment.TickCount64;
            Interlocked.Exchange(ref _quitStepAt, started);
            try { action(); }
            catch (Exception ex)
            {
                failed = true;
                Log.Error($"Quitting: {name} failed", ex);
            }
            var took = Environment.TickCount64 - started;
            if (took > 300) Log.Info($"Quitting: {name} took {took} ms");
        }

        Step("tiling", Tiler.Stop);
        Step("control centre", StopCentreServices);
        Step("Task Manager", () => _taskManager?.Close());
        Step("desktop widgets", () => { _radial?.Dismiss(); _widgetLibrary?.Close(); _widgets?.Dispose(); });
        Step("screen time", ScreenTime.Save);
        Step("planner", Planner.Current.Dispose);
        Step("Claude", Claude.ClaudeHub.Stop); // any waiting requests go back to Claude's own prompt
        Step("Sage", Sage.SageLink.Stop);
        Step("notification banners", WindowsBanners.Restore); // Windows shows its banners again while DeskShell isn't running
        Step("system watcher", () => _watcher?.Dispose());
        Step("Telegram badge", TelegramDesktop.Stop);
        Step("notification watcher", NotificationWatcher.Stop);
        Step("Discord link", DiscordLink.Stop);
        Step("Spicetify setup", Spicetify.Dispose);
        Step("Spotify link", Media.Dispose);
        Step("fullscreen watcher", () => Fullscreen?.Dispose());
        Step("updates", UpdateService.Stop);
        Step("hotkeys", () => _hotkeys?.Dispose());
        Step("game mode", GameMode.Stop);
        Step("Voicemeeter", VoicemeeterService.Disconnect);
        Step("badges", BadgeService.Instance.Stop);
        Step("dock pins", DockPins.Stop);
        Step("Alt+Tab", () => _altTab?.Dispose());
        Step("window events", () => _events?.Dispose());
        Step("active border", () => _border?.Reset());
        Step("window positions", () =>
        {
            _placer?.SaveAll();
            _placer?.Dispose();
        });
        Step("zones", () => Zones?.Dispose());
        Step("snip", CancelSnip);
        Step("clipboard", () => _clipboard?.Dispose());
        Step("overview", () => _overview?.Close());
        Step("settings window", () => _settingsWindow?.Close());
        Step("app drawer", () => _drawer?.ForceClose());
        Step("shell", () => _shellWindow?.ForceClose());
        Step("island and notch", CloseBars);
        Step("app bars", () => Shell.AppBarManager.SignalGracefulShutdown());
        Step("Windows taskbar back", () => _hider?.Stop());
        // After Explorer's taskbar is back, so Explorer reclaims its space when it recalculates.
        Step("screen space", () =>
        {
            _workArea?.Release();
            _workArea?.Dispose();
        });
        Step("ManagedShell", () => Shell.Dispose());
        if (failed)
        {
            Log.Error("Something failed while quitting; restoring the taskbar directly");
            TaskbarGuard.Restore();
        }
        Step("watchdog", TaskbarGuard.Disarm);

        Step("shutting down WPF", Shutdown);
        // Past here the process should simply end; if the timeout still fires, something keeps it alive.
        _quitStep = "exiting after shutdown";
        Interlocked.Exchange(ref _quitStepAt, Environment.TickCount64);
    }

    static volatile string _quitStep = "starting";
    static long _quitStepAt = Environment.TickCount64;

    /// <summary>Called once WPF has stopped: what's left is the process ending (a thread that won't stop would show here).</summary>
    public static void MarkUiClosed()
    {
        _quitStep = "process exit, after the UI closed";
        Interlocked.Exchange(ref _quitStepAt, Environment.TickCount64);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        Quit();
        base.OnSessionEnding(e);
    }
}

/// <summary>Adds or removes DeskShell from the programs Windows starts when you sign in.</summary>
internal static class StartupRegistration
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue("DeskShell", $"\"{Environment.ProcessPath}\"");
            else if (key.GetValue("DeskShell") != null) key.DeleteValue("DeskShell");
        }
        catch (Exception ex)
        {
            Log.Error("Could not update start-with-Windows", ex);
        }
    }
}
