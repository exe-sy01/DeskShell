using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using DeskShell;
using DeskShell.Services;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["--workspace-fixture"])
        {
            var window = new Window { Title = "DeskShell overview fixture", ShowActivated = false,
                Width = 340, Height = 220, WindowStyle = WindowStyle.None, AllowsTransparency = true, Opacity = 0,
                Content = new TextBlock { Text = "Workspace preview" } };
            var watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(25) };
            watchdog.Tick += (_, _) => window.Close();
            watchdog.Start();
            new Application().Run(window);
            return;
        }
        if (args is ["--workspace-move"])
        {
            StartSmokeApp();
            ThemeManager.Refresh();
            WorkspaceOverviewSmoke.Run(Require);
            return;
        }
        if (args is ["--workspace-roundtrip"])
        {
            StartSmokeApp();
            ShellBarSmoke.RoundTrip(Require);
            return;
        }
        if (args is ["--workspace-probe"])
        {
            StartSmokeApp();
            DesktopSwitcher.Read();
            var ids = DesktopSwitcher.Ids;
            Require(DesktopSwitcher.Current >= 0, "Current Windows desktop resolved");
            for (int i = 0; i < ids.Length; ++i)
                Require(NativeDesktops.TrySelect(i, ids[i], true, probe: true), $"Workspace {i + 1} matches Explorer");
            return;
        }
        if (args is ["--telegram-api"])
        {
            TelegramSmoke.Run(Require);
            return;
        }
        if (args is ["--shell-bar"])
        {
            StartSmokeApp();
            ThemeManager.Refresh();
            ShellBarSmoke.Run(Require);
            return;
        }
        if (args is ["--planning"])
        {
            StartSmokeApp();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            ThemeManager.Refresh();
            PlanningSmoke.Run(Require);
            return;
        }
        if (args is ["--discord"])
        {
            StartSmokeApp();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            ThemeManager.Refresh();
            DiscordSmoke.Run(Require);
            return;
        }
        if (args is ["--islands"])
        {
            StartSmokeApp();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            ThemeManager.Refresh();
            IslandSmoke.Run(Require);
            return;
        }
        if (args is ["--shortcuts"])
        {
            StartSmokeApp();
            ThemeManager.Refresh();
            ShortcutSmoke.Run(Require);
            return;
        }
        if (args is ["--viewer"])
        {
            StartSmokeApp();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            ThemeManager.Refresh();
            ViewerSmoke.Run(Require);
            return;
        }
        if (args is ["--tab-groups"])
        {
            StartSmokeApp();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            ThemeManager.Refresh();
            CentreSmoke.TestFrame(Require);
            return;
        }
        if (args is ["--centre"])
        {
            StartSmokeApp();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            ThemeManager.Refresh();
            CentreSmoke.Run(Require);
            return;
        }
        if (args is ["--spotify-live-search", var query])
        {
            // Explicit diagnostic while DeskShell is stopped. Metadata only, never edit the queue.
            using var link = new SpotifyLink();
            Require(link.Start() != 0, "Started the Spotify listener");
            Require(SpinWait.SpinUntil(() => link.Current?.Track.ControlId != null, 40000), "Spotify paired");
            var songs = link.SearchAsync(link.Current!.Track, query, CancellationToken.None).GetAwaiter().GetResult();
            Require(songs is { Length: > 0 }, "Spotify returned tracks");
            Console.WriteLine($"{songs!.Length} results, {songs.Count(s => s.Artist.Length > 0)} with artist, {songs.Count(s => s.Album.Length > 0)} with album");
            return;
        }
        if (args is ["--spotify"])
        {
            StartSmokeApp();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            ThemeManager.Refresh();
            SpicetifySetupSmoke.Run(Require);
            SpotifySmoke.Run(Require);
            return;
        }
        if (args is ["--index-idle"])
        {
            SearchMemorySmoke.CheckIdle(Require);
            return;
        }
        if (args is ["--index-memory"])
        {
            SearchMemorySmoke.Measure(Require);
            return;
        }
        if (args is ["--wallpapers"])
        {
            StartSmokeApp();
            ThemeManager.Refresh();
            WallpaperSmoke.InstalledLibrary(Require);
            return;
        }
        if (args is ["--glow"])
        {
            StartSmokeApp();
            ThemeManager.Refresh();
            GlowSmoke.Measure(Require);
            return;
        }
        if (args is ["--notch-input"])
        {
            StartSmokeApp();
            ThemeManager.Refresh();
            DrawerSmoke.CheckInput(Require);
            return;
        }
        if (Path.GetFileName(Environment.ProcessPath)?.StartsWith("DeskShellFixture-", StringComparison.Ordinal) == true)
        {
            new Application().Run(new Window { Title = "Workspace fixture editor", Width = 680, Height = 420, Content = new TextBox() });
            return;
        }
        if (args is ["--desktop-widgets"])
        {
            WidgetSmoke.Run();
            return;
        }
        if (args is ["--interactive-widget", var tandem])
        {
            WidgetSmoke.Interactive(tandem);
            return;
        }
        if (args is ["--widget-test-host", var library])
        {
            WidgetSmoke.RunHost(library);
            return;
        }
        if (args is ["--tandem-workflow", var harness])
        {
            TandemWorkflowSmoke.Run(harness);
            return;
        }
        VerifyUpdates().GetAwaiter().GetResult();
        VerifyMonitorRules();
        VerifyExplorerRecoverySignal();
        SearchMemorySmoke.CheckMerges(Require);
        VerifySettingsUi();
    }

    static async Task VerifyUpdates()
    {
        const string repo = "deskowner/deskshell";
        const string url = "https://github.com/deskowner/deskshell/releases/download/v2.0.0/DeskShell-2.0.0.zip";
        byte[] package = [1, 2, 3, 4];
        var expected = Convert.ToHexString(SHA256.HashData(package));
        UpdateInfo? Read(string? digest, string location = url, string tag = "v2.0.0")
        {
            var release = JsonSerializer.SerializeToElement(new
            {
                tag_name = tag,
                assets = new[] { new { name = "DeskShell-2.0.0.zip", browser_download_url = location, digest } }
            });
            return UpdateService.ReadRelease(release, repo, new Version(1, 0, 0)).Update;
        }
        var digest = "sha256:" + expected;
        Require(Read(digest)?.Sha256 == expected, "GitHub SHA-256 metadata is accepted");
        Require(Read(null) == null && Read("sha256:broken") == null, "Missing and malformed digests are blocked");
        Require(Read(digest, url.Replace("deskowner", "otherowner", StringComparison.Ordinal)) == null, "Downloads are bound to the configured repository");
        Require(Read(digest, url.Replace("github.com", "example.com", StringComparison.Ordinal)) == null, "Non-GitHub download URLs are blocked");
        Require(Read(digest, tag: "v1.0.0") == null, "The installed version is never offered as an update");
        Require(await UpdateService.VerifyArchiveAsync(new MemoryStream(package), expected, default), "Matching package bytes pass");
        Require(!await UpdateService.VerifyArchiveAsync(new MemoryStream([1, 2, 3, 5]), expected, default), "Changed package bytes fail verification");
    }

    static void VerifyMonitorRules()
    {
        var primary = new Rectangle(0, 0, 2560, 1440);
        var secondary = new Rectangle(-1920, -120, 1920, 1080);
        var top = WorkAreaReserver.ToPhysicalPixels(48, 1.5);
        var bottom = WorkAreaReserver.ToPhysicalPixels(64, 1.5);
        var work = WorkAreaReserver.InsetBounds(secondary, top, bottom);
        Require(work == new Rectangle(-1920, -48, 1920, 912), "Mixed DPI reserves scaled strips on a negatively positioned monitor");
        Require(WorkAreaReserver.ToPhysicalPixels(64, 1) == 64, "Primary monitor retains its own scale");
        Require(!FullscreenWatcher.CoversMonitor(work, secondary, maximisedApp: false), "A window in the work area leaves the bars visible");
        Require(FullscreenWatcher.CoversMonitor(secondary, secondary, maximisedApp: false), "A borderless fullscreen window covers its monitor");
        Require(!FullscreenWatcher.CoversMonitor(secondary, primary, maximisedApp: false), "Fullscreen does not cover the other display");
        Require(!FullscreenWatcher.CoversMonitor(secondary, secondary, maximisedApp: true), "A maximized app does not trigger fullscreen");
        Require(!FullscreenWatcher.CoversMonitor(work, secondary, maximisedApp: false), "Leaving fullscreen uncovers the monitor");
    }

    static void VerifyExplorerRecoverySignal()
    {
        var taskbar = new IntPtr(1);
        using var watcher = new SystemWatcher(() => taskbar);
        var restarts = 0;
        watcher.ExplorerRestarted += () => restarts++;
        watcher.OnTaskbarCreated();
        taskbar = IntPtr.Zero;
        watcher.OnTaskbarCreated();
        taskbar = new IntPtr(2);
        watcher.OnTaskbarCreated();
        watcher.OnTaskbarCreated();
        Require(restarts == 0, "Explorer recovery waits for the taskbar to settle");
        var frame = new DispatcherFrame();
        var deadline = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        deadline.Tick += (_, _) => frame.Continue = false;
        deadline.Start();
        Dispatcher.PushFrame(frame);
        deadline.Stop();
        Require(restarts == 1, "A new Explorer taskbar requests one recovery");
    }

    // ShowDialog pumps the dispatcher, including WPF's queued Startup callback.
    // Load the real resources without ever running the user's shell.
    sealed class SmokeApp : App
    {
        protected override void OnStartup(StartupEventArgs e) { }
    }

    static void StartSmokeApp()
    {
        Log.Prefix = "[smoke] ";
        var app = new SmokeApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DeskShell;component/Theme.xaml", UriKind.Relative)
        });
    }

    static void VerifySettingsUi()
    {
        StartSmokeApp();
        OnboardingSmoke.Run(Require);
        ThemeManager.Refresh();
        DrawerSmoke.CheckThemes(Require);
        var savedPalette = ThemeManager.Current;
        var window = new SettingsWindow();
        T Find<T>(string name) where T : class => (T)window.FindName(name);
        var presets = Find<WrapPanel>("ThemePresets").Children.OfType<RadioButton>();
        presets.Single(p => AutomationProperties.GetName(p) == "Porcelain").IsChecked = true;
        Require(Find<TextBlock>("PreviewTitle").Text == "Porcelain" && ThemeManager.Current == savedPalette, "Theme preview remains local until Save");

        LayoutSmoke.Run(window, Require);
        WallpaperSmoke.Run(window, Require);
        Find<RadioButton>("BarsNav").IsChecked = true;
        var notch = Find<BarOrderEditor>("NotchOrder");
        var items = (ListBox)notch.FindName("OrderList");
        items.SelectedIndex = 1;
        ((Button)notch.FindName("MoveDown")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Require(notch.Keys.Take(5).SequenceEqual(new object[] { "home", "planner", "quick", "claude", "windows" }),
            "Notch reorder swaps Quick settings with Planner and preserves Home and existing tabs");
        var settings = new Settings();
        settings.Notch.Tabs = notch.Keys.Cast<string>().ToList();
        Require(settings.Clone().Notch.Tabs.SequenceEqual(settings.Notch.Tabs), "Bar order round-trips through settings JSON");
        window.Close();
    }

    static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine(description);
    }
}
