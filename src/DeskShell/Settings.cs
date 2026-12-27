using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using System.Windows.Threading;

namespace DeskShell;

public sealed class TileSetting
{
    public string Id { get; set; } = "";
    public int Width { get; set; } = 1;
    public int Height { get; set; } = 1;

    public TileSetting() { }
    public TileSetting(string id, int width, int height) { Id = id; Width = width; Height = height; }
}

public sealed class PinnedApp
{
    public string Name { get; set; } = "";
    /// <summary>The app's AppsFolder id (AUMID or path), launched through shell:AppsFolder.</summary>
    public string Target { get; set; } = "";
}

/// <summary>Something pinned to the dock.</summary>
public sealed class DockPin
{
    public string Name { get; set; } = "";
    /// <summary>"app" = AppsFolder id (launched via shell:AppsFolder); "exe" = program path; "path" = file, folder or shortcut.</summary>
    public string Kind { get; set; } = "app";
    public string Target { get; set; } = "";
}

/// <summary>"When this app opens, put it here."</summary>
public sealed class AppRule
{
    /// <summary>Process name without .exe, e.g. "discord". Case doesn't matter.</summary>
    public string App { get; set; } = "";
    /// <summary>Optional: only windows whose title contains this text.</summary>
    public string TitleContains { get; set; } = "";
    /// <summary>1 = leftmost monitor, 2 = next one to the right… 0 = leave it where it opens.</summary>
    public int Monitor { get; set; }
    /// <summary>Zone number in that monitor's layout (1-based). 0 = no zone.</summary>
    public int Zone { get; set; }
    public bool Maximize { get; set; }
    public bool AlwaysOnTop { get; set; }
}

/// <summary>How the island looks and behaves. Island Workshop (an artifact) designs these; see <see cref="IslandWorkshop"/>.</summary>
public sealed class IslandStyle
{
    public double Width { get; set; } = 420;
    public double Height { get; set; } = 40;
    /// <summary>Corner rounding as a percentage of half the height (100 = a full pill).</summary>
    public double Roundness { get; set; } = 100;
    /// <summary>"black", "glass" (see-through dark) or "tint" (dark with a touch of the accent colour).</summary>
    public string Surface { get; set; } = "black";
    /// <summary>"none", "subtle" or "accent".</summary>
    public string Edge { get; set; } = "subtle";
    /// <summary>"none", "soft" or "strong".</summary>
    public string Shadow { get; set; } = "soft";
    /// <summary>Gap between the top of the screen and the island.</summary>
    public double TopGap { get; set; } = 8;
    public bool HideFullscreen { get; set; } = true;
    /// <summary>A thin bar until the mouse comes near.</summary>
    public bool Peek { get; set; }

    /// <summary>The pages, in order: notifications, music, windows, programs, clock.</summary>
    public List<string> Pages { get; set; } = ["notifications", "music", "windows", "programs"];
    public bool StartOnLastPage { get; set; } = true;
    /// <summary>The ‹ › arrows: "always", "hover" or "hidden".</summary>
    public string Arrows { get; set; } = "always";
    public bool PageDots { get; set; }
    /// <summary>A button on the island that opens the app drawer.</summary>
    public bool AppsButton { get; set; } = true;
    /// <summary>The wheel scrolls a long row of icons before flipping pages.</summary>
    public bool WheelScrollsIconsFirst { get; set; } = true;

    public bool MusicArt { get; set; } = true;
    public bool MusicArtist { get; set; } = true;
    public bool MusicControls { get; set; } = true;
    public bool MusicBars { get; set; }
    public bool NotificationText { get; set; } = true;
    public bool NotificationCount { get; set; } = true;
    /// <summary>Each island lists every monitor's windows (false: only its own monitor's).</summary>
    public bool WindowsFromAllMonitors { get; set; } = true;
    public bool ActiveWindowTitle { get; set; }
    public double IconSize { get; set; } = 18;

    // Discord voice calls (sent by the AIChat Vencord plugin)
    /// <summary>A Voice call page appears while you're in a Discord call.</summary>
    public bool ShowCalls { get; set; } = true;
    /// <summary>Switch to it when you join a call.</summary>
    public bool JumpToCall { get; set; } = true;
    /// <summary>Don't shrink to the peek bar during a call (otherwise the peek bar shows whoever's talking).</summary>
    public bool CallKeepsOpen { get; set; }

    /// <summary>DMs and direct mentions from Discord (sent by the same plugin) count as notifications.</summary>
    public bool TelegramNotifications { get; set; } = true;
    public bool TelegramCountAlerts { get; set; } = true;
    public bool TelegramPreviews { get; set; } = true;
    public bool DiscordMessages { get; set; } = true;

    // Dynamic moments
    public bool JumpToMusic { get; set; }
    public bool JumpToNotifications { get; set; }
    public bool GrowForNotifications { get; set; }
    public double MomentSeconds { get; set; } = 5;

    // Opening the shell
    /// <summary>"double" (double-click), "single" (click on empty space) or "hover" (rest the mouse on it).</summary>
    public string OpenWith { get; set; } = "double";
    /// <summary>How much the island grows under the mouse, in percent.</summary>
    public double HoverGrow { get; set; } = 2.5;
    public double ExpandMs { get; set; } = 380;
    /// <summary>Overshoot of the expand animation, in percent.</summary>
    public double Bounce { get; set; } = 22;
    /// <summary>How much the screen behind the shell darkens, in percent.</summary>
    public double Dim { get; set; } = 30;
    public double ShellRadius { get; set; } = 28;
    public bool SidePanels { get; set; } = true;

    [JsonIgnore] public double CornerRadius => Height / 2 * Math.Clamp(Roundness, 0, 100) / 100;
    /// <summary>The strip at the top of the screen kept free for the island.</summary>
    [JsonIgnore] public double ReservedHeight => TopGap + Height + 6;
}

/// <summary>One look for everything DeskShell draws: the notch, drawer, shell, File Explorer, Task Manager and settings.</summary>
public sealed class ThemeSettings
{
    public string DockColour { get; set; } = "";
    public string IslandColour { get; set; } = "";
    public const string DefaultPreset = "midnight";
    /// <summary>A DeskShell palette ID, or "windows" to follow Windows' light/dark mode.</summary>
    public string Preset { get; set; } = DefaultPreset;
    /// <summary>Use Windows' accent colour (otherwise the preset's or your own).</summary>
    public bool WindowsAccent { get; set; }
    public bool MatchWindowsMode { get; set; }
    /// <summary>
    /// Your own colours over the preset, by name: background, card, raised, edge, text, textDim, accent.
    /// Each is #RRGGBB or #AARRGGBB. Anything not listed comes from the preset.
    /// </summary>
    public Dictionary<string, string> Colors { get; set; } = new();
}

/// <summary>The collapsed clock, in device-independent pixels. The expanded panel has its own layout.</summary>
public sealed record ClockFaceStyle(int Width = 186, int Height = 34, int Radius = 13, double FontSize = 13.5,
    string Font = "system", bool Bold = true, bool Centred = false, bool Accent = false,
    bool TwelveHour = false, bool Date = false, bool Pet = true, bool Activity = true)
{
    // Keep the closed outline inside both the notification and the expanded panel.
    internal ClockFaceStyle Constrain()
    {
        var height = Math.Clamp(Height, Date ? 40 : 28, 60);
        return this with
        {
            Width = Math.Clamp(Width, 112, 380),
            Height = height,
            Radius = Math.Clamp(Radius, 0, height / 2),
            FontSize = Math.Clamp(FontSize, 11, 24)
        };
    }
}

public sealed record HomePosition(double X, double Y, double Width, double Height)
{
    internal HomePosition Bound()
    {
        var w = Math.Clamp(Width, .17, 1);
        var h = Math.Clamp(Height, .23, 1);
        return new(Math.Clamp(X, 0, 1 - w), Math.Clamp(Y, 0, 1 - h), w, h);
    }
}

/// <summary>The notch: a small clock at the top edge that grows into the Home panel when you rest the mouse on it.</summary>
public sealed class NotchStyle
{
    public bool Freeform { get; set; }
    public Dictionary<int, HomePosition> Positions { get; set; } = new();
    internal HomePosition Position(int slot, int width, int height) => Positions.TryGetValue(slot, out var p) && p != null
        ? p.Bound() : new((slot % 3) / 3d, (slot / 3) / 2d, width / 3d, height / 2d);
    internal static readonly string[] DefaultCards = ["Screen time", "System", "Weather", "Voicemeeter", "Music", "Notes"];
    public string[] HomeCards { get; set; } = [.. DefaultCards];
    public int[] HomeSpans { get; set; } = new int[6];
    internal IEnumerable<(int Slot, int Width, int Height)> HomeLayout()
    {
        var occupied = new HashSet<int>();
        for (var slot = 0; slot < 6; slot++)
        {
            if (occupied.Contains(slot)) continue;
            int span = Math.Clamp(HomeSpans?.ElementAtOrDefault(slot) ?? 0, 0, 5);
            int width = Math.Min(3 - slot % 3, 1 + span % 3);
            int height = Math.Min(2 - slot / 3, 1 + span / 3);
            var cells = from y in Enumerable.Range(0, height) from x in Enumerable.Range(0, width) select slot + y * 3 + x;
            if (cells.Any(occupied.Contains)) width = height = 1;
            else occupied.UnionWith(cells);
            yield return (slot, width, height);
        }
    }
    public ClockFaceStyle Face { get; set => field = value.Constrain(); } = new();
    /// <summary>Colour that breathes along the notch's edges (#RRGGBB).</summary>
    public string GlowColor { get; set; } = "#E040FB";
    public bool Glow { get; set; } = true;
    /// <summary>Legacy motion switch. Turning it off keeps the selected animation for next time.</summary>
    public bool Breathing { get; set; } = true;
    public string GlowAnimation { get; set; } = "breathing";
    public double GlowSpeed { get; set => field = Math.Clamp(value, 0.5, 2); } = 1;
    [JsonIgnore] internal string ActiveGlow => Breathing ? GlowAnimation : "steady";
    /// <summary>Colour of the gauges, bars and the timer in the panel.</summary>
    public string PanelColor { get; set; } = "#FF6A1F";
    /// <summary>How long the mouse rests on the notch before it opens, in milliseconds.</summary>
    public int HoverDelay { get; set; } = 250;
    public bool Seconds { get; set; }
    /// <summary>Tabs in the bar, in order.</summary>
    public List<string> Tabs { get; set; } = ["home", "quick", "planner", "claude", "windows", "system", "clipboard", "notes", "focus", "files", "apps", "weather", "media", "screentime"];
    /// <summary>New notifications (and Discord DMs and mentions) pop out of the notch for a few seconds.</summary>
    public bool Popups { get; set; } = true;
    public double PopupSeconds { get; set; } = 6;
    /// <summary>Switch off Windows' own banners for every app while DeskShell runs (they'd show twice otherwise).</summary>
    public bool HideWindowsBanners { get; set; }
    /// <summary>When a new song starts, it pops out of the notch with back / play-pause / next.</summary>
    public bool SongPopups { get; set; } = true;
    /// <summary>The Notifications tab's Clear: anything that arrived before this is left off its list.</summary>
    public DateTime NotificationsCleared { get; set; }
    public int FocusMinutes { get; set; } = 25;
    public int BreakMinutes { get; set; } = 5;
}

public sealed record WallpaperPair(string LightFile = "", string DarkFile = "");

public sealed record WallpaperSync(bool Enabled = false, bool UseProfiles = false,
    string LightFile = "", string DarkFile = "", string LightProfile = "", string DarkProfile = "")
{
    public Dictionary<string, WallpaperPair> Displays { get; init; } = new();

    internal WallpaperSync BindLegacyPair(string firstDisplay)
    {
        if (Displays.Count != 0 || (LightFile == "" && DarkFile == "")) return this;
        return this with
        {
            Displays = new() { [firstDisplay] = new(LightFile, DarkFile) },
            LightFile = "", DarkFile = ""
        };
    }
}

public sealed record DockLayout(bool ShowSystem = true, bool SeparateSystem = true,
    bool WindowTitles = true, bool ShowDate = true, bool ClockSeconds = false, bool HideWhenMaximised = false,
    bool AutoHide = false, string RevealZone = "edge", bool Overlap = false)
{
    internal bool AutoHidesOn(IntPtr monitor, IReadOnlySet<IntPtr>? maximised) =>
        AutoHide || Overlap || (HideWhenMaximised && maximised?.Contains(monitor) == true);
}

public sealed record ExplorerLayout(bool Sidebar = true, bool CommandBar = true, bool StatusBar = true,
    int RowHeight = 30, int TileWidth = 120, string Palette = "", int NameSize = 13, int IconSize = 20,
    bool Modified = true, bool Type = true, bool Size = true, int PanelWidth = 320,
    int RecentCount = 16, bool HomePins = true, bool HomeDrives = true, string FolderView = "auto",
    string StartFolder = "home", bool TileLabels = true, bool DuplicateTab = true);

public sealed record ViewerLayout(string Palette = "", string Canvas = "dark", bool Filmstrip = true,
    int StripHeight = 58, int TileWidth = 202, bool Labels = true, int Sort = 0, bool AutoCompare = true,
    string Zoom = "fit", int ZoomStep = 18, bool Pixelated = false, bool Wrap = true, int SlideSeconds = 4,
    bool Autoplay = true, bool Animate = true, int Volume = 65, int Speed = 100, bool Loop = false,
    bool AlwaysOnTop = false);

public sealed record TaskManagerLayout(string Palette = "", string StartPage = "Processes", int Interval = 1000,
    string Sort = "Name", bool Descending = false, int RowHeight = 32, bool Cpu = true, bool Memory = true,
    bool Io = true, bool Gpu = true, bool Icons = true, bool Details = true, int DetailsWidth = 330,
    int Heat = 100, bool GraphGrid = true, int GraphThickness = 2, bool AlwaysOnTop = false,
    bool Background = true, bool System = true);

/// <summary>User settings, stored as editable JSON in %APPDATA%\DeskShell\settings.json.</summary>
public sealed class Settings
{
    // Hotkeys
    public string ShellHotkey { get; set; } = "Alt+Space";
    public string OverviewHotkey { get; set; } = "Ctrl+Alt+Up";
    public string QuitHotkey { get; set; } = "Ctrl+Alt+Shift+Q";
    public string AppDrawerHotkey { get; set; } = "Alt+Shift+Space";
    /// <summary>A tap of the Windows key opens the app drawer instead of the Start menu (Win+ shortcuts still work).</summary>
    public bool WinKeyOpensDrawer { get; set; } = true;
    public bool DockNumberKeys { get; set; }
    public bool ClipboardEnabled { get; set; } = true;
    public bool ClipboardMedia { get; set; }
    public bool ClipboardKey { get; set; }
    public bool QuickSettingsKey { get; set; }
    public bool TrayKey { get; set; }
    public bool CodeActions { get; set; }
    [JsonIgnore] internal bool CatchQuick => QuickSettingsKey && ShowIsland && UseNotch;
    [JsonIgnore] internal bool CatchTray => TrayKey && ShowIsland && UseNotch;
    [JsonIgnore] internal bool CatchClipboard => ClipboardKey && ShowIsland && UseNotch;
    /// <summary>Ctrl+Shift+Esc and the Tools menus open DeskShell's Task Manager instead of Windows'.</summary>
    public bool UseDeskShellTaskManager { get; set; } = true;
    /// <summary>Win+E and DeskShell's folder links open DeskShell's file explorer instead of Windows'.</summary>
    public bool UseDeskShellFiles { get; set; } = true;
    /// <summary>Use Viewer for media opened inside DeskShell only. Windows file associations stay untouched.</summary>
    public bool UseDeskShellViewer { get; set; }
    /// <summary>Tools, the app drawer and "Open in Terminal" open DeskShell's terminal instead of Windows Terminal.</summary>
    public bool UseDeskShellTerminal { get; set; } = true;
    /// <summary>Windows opens every folder (from the desktop, other apps…) in DeskShell's file explorer.</summary>
    public bool OpenAllFoldersInDeskShell { get; set; }
    /// <summary>Connect to Sage (PCAssistant) when it's installed: its notch tab, voice pop-ups and approvals. Off: DeskShell ignores it.</summary>
    public bool Sage { get; set; } = true;
    public bool AutoInstallSpicetify { get; set; } = true;
    /// <summary>Search files: an index of every file and folder name on the NTFS drives, kept current (off deletes it).</summary>
    public bool FileSearch { get; set; } = true;
    public string SearchHotkey { get; set; } = "Alt+F";
    public string WorkflowHotkey { get; set; } = "Ctrl+Alt+K";
    public string RadialHotkey { get; set; } = "Ctrl+Alt+R";
    /// <summary>Apps opened from the drawer, most recent first.</summary>
    public List<string> RecentApps { get; set; } = new();

    // Island: the pill at the top of the screen
    public bool ShowIsland { get; set; } = true;
    public bool IslandOnAllMonitors { get; set; }
    /// <summary>Keep a strip at the top free so maximised windows sit below the island.</summary>
    public bool IslandReserveSpace { get; set; } = true;
    /// <summary>The island page last shown: music, notifications, windows or programs.</summary>
    public string IslandPage { get; set; } = "windows";
    public IslandStyle Island { get; set; } = new();
    /// <summary>"notch" (a small clock that grows into the Home panel), "shell" (full-width controls) or "pill" (the classic island with pages).</summary>
    public string IslandLook { get; set; } = "notch";
    public NotchStyle Notch { get; set; } = new();
    public ThemeSettings Theme { get; set; } = new();
    public Dictionary<string, AppearanceProfile> Looks { get; set; } = new();
    public string CentreKey { get; set; } = "Ctrl+Alt+O";
    public string PrivacyKey { get; set; } = "Ctrl+Alt+Shift+P";
    public string TranslateKey { get; set; } = "Ctrl+Alt+T";
    public string ParkKey { get; set; } = "Ctrl+Alt+P";

    [JsonIgnore] public bool UseNotch => IslandLook is "notch" or "shell";
    [JsonIgnore] public bool UseShellBar => IslandLook == "shell";
    [JsonIgnore] internal int TopBarHeight => UseShellBar ? Math.Max(40, Notch.Face.Height) : Notch.Face.Height;

    /// <summary>Leave Windows' own taskbar on screen, with the tray icons, alongside the island.</summary>
    public bool ShowWindowsTaskbar { get; set; }

    // Dock
    /// <summary>The bottom dock (replaced by the island; off unless turned back on).</summary>
    public bool ShowDock { get; set; }
    public bool DockOnAllMonitors { get; set; } = true;
    public double DockHeight { get; set; } = 64;

    public DockLayout DockStyle { get; set; } = new();
    public FloatingLayout Floating { get; set; } = new();
    public List<string> DockControls { get; set; } = ["tray", "network", "volume", "battery", "notifications", "darkmode", "clock", "desktop"];
    public WallpaperSync Wallpaper { get; set; } = new();
    public ExplorerLayout ExplorerStyle { get; set; } = new();
    public ViewerLayout ViewerStyle { get; set; } = new();
    public TaskManagerLayout TaskManagerStyle { get; set; } = new();

    // General
    public bool SetupCompleted { get; set; }
    public bool StartWithWindows { get; set; }
    /// <summary>GitHub repository ("owner/name") whose releases DeskShell updates from. Empty = no update checks.</summary>
    public string UpdateRepo { get; set; } = "";

    // Game mode: while something runs fullscreen
    public bool GameMode { get; set; } = true;
    public bool GameModeDoNotDisturb { get; set; } = true;

    // Weather
    /// <summary>City name for weather. Empty = no weather.</summary>
    public string WeatherCity { get; set; } = "";
    public bool Fahrenheit { get; set; }

    // Shell tiles, in display order. Tiles not listed are hidden.
    public List<TileSetting> Tiles { get; set; } = DefaultTiles();
    public List<PinnedApp> PinnedApps { get; set; } = new();
    /// <summary>Items pinned to the dock, left to right.</summary>
    public List<DockPin> DockPins { get; set; } = new();

    // Window management
    public bool ActiveWindowBorder { get; set; } = true;
    public string BorderColor { get; set; } = "#3FB8C2";
    public bool SnapZones { get; set; } = true;
    public bool ShellMotion { get; set; } = true;
    public bool AutoTile { get; set; }
    public bool TileMaster { get; set; }
    public int ZoneGap { get; set; } = 8;
    /// <summary>Monitor device name → zone layout id.</summary>
    public Dictionary<string, string> ZoneLayouts { get; set; } = new();
    public bool CustomAltTab { get; set; } = true;
    public bool RestoreWindowPositions { get; set; } = true;
    public List<AppRule> AppRules { get; set; } = new();

    /// <summary>One-time changes already applied to this settings file.</summary>
    public List<string> Migrations { get; set; } = new();

    /// <summary>Tiles this settings file already knows about; tiles added in later versions get placed once.</summary>
    public List<string> KnownTiles { get; set; } = new();

    /// <summary>Tiles added after the first release, with where they go in an existing layout (after which tile).</summary>
    static readonly (string Id, int W, int H, string After)[] NewTiles = [("games", 4, 2, "pinned"), ("mixer", 2, 3, "audioout")];

    public static List<TileSetting> DefaultTiles() => new()
    {
        new("pinned", 4, 1),
        new("games", 4, 2),
        new("wifi", 1, 1),
        new("bluetooth", 1, 1),
        new("calendar", 2, 3),
        new("focus", 1, 1),
        new("darkmode", 1, 1),
        new("volume", 2, 1),
        new("media", 2, 1),
        new("audioout", 2, 1),
        new("mixer", 2, 3),
        new("brightness", 2, 1),
        new("stats", 2, 1),
        new("weather", 1, 1),
        new("layouts", 1, 1),
        new("clipboard", 2, 2),
        new("screenshot", 1, 1),
        new("notifications", 2, 2),
        new("tray", 2, 2),
    };

#if WPF_RUST
    internal const string ProfileDirectory = WpfRust.Profile;
#else
    internal const string ProfileDirectory = "DeskShell";
#endif
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ProfileDirectory);

    public static string FilePath => Path.Combine(Folder, "settings.json");

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>Prepare a draft in memory. Only a missing file means a new profile.</summary>
    public static Settings Load() => LoadFrom(FilePath);

    internal static Settings LoadFrom(string path)
    {
        Settings draft;
        try
        {
            draft = ReadFile(path) ?? throw new JsonException("Expected a settings object.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            draft = new Settings();
        }
        draft.PlaceNewTiles();
        draft.Migrate();
        return draft;
    }

    /// <summary>Reads the settings without changing the file (for DeskShell's other processes, like the file explorer).</summary>
    public static Settings? ReadOnly()
    {
        try
        {
            return File.Exists(FilePath) ? ReadFile(FilePath) : null;
        }
        catch
        {
            return null;
        }
    }

    static Settings? ReadFile(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = new StreamReader(file);
        return JsonSerializer.Deserialize<Settings>(reader.ReadToEnd(), JsonOptions);
    }

    /// <summary>Refreshes settings in DeskShell's helper processes after an edit or an atomic replacement.</summary>
    internal static FileSystemWatcher Watch(Dispatcher dispatcher, Action refresh) => WatchFile(FilePath, dispatcher, refresh);

    static FileSystemWatcher WatchFile(string path, Dispatcher dispatcher, Action refresh)
    {
        var watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
        };
        var debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (sender, _) =>
        {
            ((DispatcherTimer)sender!).Stop();
            refresh();
        }, dispatcher);
        debounce.Stop();
        void QueueRefresh(object sender, FileSystemEventArgs e) => dispatcher.BeginInvoke(() =>
        {
            debounce.Stop();
            debounce.Start();
        });
        watcher.Changed += QueueRefresh;
        watcher.Created += QueueRefresh;
        watcher.Renamed += QueueRefresh;
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    void Migrate()
    {
        if (!Migrations.Contains("notch-quick-planner"))
        {
            Migrations.Add("notch-quick-planner");
            foreach (var tab in new[] { "planner", "quick" })
                if (!Notch.Tabs.Contains(tab)) Notch.Tabs.Insert(Math.Min(1, Notch.Tabs.Count), tab);
        }
        if ((Wallpaper.LightFile != "" || Wallpaper.DarkFile != "") &&
            Services.WallpaperDisplay.Connected().FirstOrDefault() is { } first)
            Wallpaper = Wallpaper.BindLegacyPair(first.Id);

        // Add the mode switch once to stock layouts. Respect custom orders and later removals.
        if (!Migrations.Contains("dock-darkmode"))
        {
            Migrations.Add("dock-darkmode");
            if (DockControls.SequenceEqual(new[] { "tray", "network", "volume", "battery", "notifications", "clock", "desktop" }))
                DockControls.Insert(5, "darkmode");
        }
        // The island replaced the dock: switch the dock off once (it can be turned back on).
        if (!Migrations.Contains("island"))
        {
            Migrations.Add("island");
            ShowDock = false;
            ShowIsland = true;
        }
        // The notch replaced the pill as the island's look (the pill stays in settings).
        if (!Migrations.Contains("notch"))
        {
            Migrations.Add("notch");
            IslandLook = "notch";
        }
        // The theme took over the notch's panel colour.
        if (!Migrations.Contains("theme"))
        {
            Migrations.Add("theme");
            if (!string.Equals(Notch.PanelColor, "#FF6A1F", StringComparison.OrdinalIgnoreCase)) Theme.Colors["accent"] = Notch.PanelColor;
        }
        // The notch's Windows tab came later: put it next to Home.
        if (!Migrations.Contains("notch-windows"))
        {
            Migrations.Add("notch-windows");
            if (!Notch.Tabs.Contains("windows")) Notch.Tabs.Insert(Math.Min(1, Notch.Tabs.Count), "windows");
        }
        // The Claude tab came later still: right after Home.
        if (!Migrations.Contains("notch-claude"))
        {
            Migrations.Add("notch-claude");
            if (!Notch.Tabs.Contains("claude")) Notch.Tabs.Insert(Math.Min(1, Notch.Tabs.Count), "claude");
        }
        // Sage (PCAssistant) gets a tab after Claude's, if it's installed.
        if (!Migrations.Contains("notch-sage"))
        {
            Migrations.Add("notch-sage");
            if (DeskShell.Sage.SageLink.Installed && !Notch.Tabs.Contains("sage"))
            {
                var claude = Notch.Tabs.IndexOf("claude");
                Notch.Tabs.Insert(claude >= 0 ? claude + 1 : Math.Min(1, Notch.Tabs.Count), "sage");
            }
        }
        if (!Migrations.Contains("notch-tandem") && File.Exists(DeskShell.Services.TandemWorkflow.Executable))
        {
            Migrations.Add("notch-tandem");
            if (!Notch.Tabs.Contains("tandem")) Notch.Tabs.Insert(Math.Min(1, Notch.Tabs.Count), "tandem");
        }
        // The Notifications tab: right after Home.
        if (!Migrations.Contains("notch-notifications"))
        {
            Migrations.Add("notch-notifications");
            if (!Notch.Tabs.Contains("notifications")) Notch.Tabs.Insert(Math.Min(1, Notch.Tabs.Count), "notifications");
        }
        // Background apps (the tray), with no taskbar to reach them: after Notifications.
        if (!Migrations.Contains("notch-tray"))
        {
            Migrations.Add("notch-tray");
            if (!Notch.Tabs.Contains("tray"))
            {
                var after = Notch.Tabs.IndexOf("notifications");
                Notch.Tabs.Insert(after >= 0 ? after + 1 : Math.Min(1, Notch.Tabs.Count), "tray");
            }
        }
        // A Voicemeeter tab next to Music, if Voicemeeter is installed.
        if (!Migrations.Contains("notch-voicemeeter"))
        {
            Migrations.Add("notch-voicemeeter");
            if (DeskShell.Services.VoicemeeterService.Installed && !Notch.Tabs.Contains("voicemeeter"))
            {
                var music = Notch.Tabs.IndexOf("media");
                Notch.Tabs.Insert(music >= 0 ? music + 1 : Notch.Tabs.Count, "voicemeeter");
            }
        }
        // Search files moved from Ctrl+Alt+F (its first default) to Alt+F.
        if (!Migrations.Contains("search-alt-f"))
        {
            Migrations.Add("search-alt-f");
            if (SearchHotkey == "Ctrl+Alt+F") SearchHotkey = "Alt+F";
        }
    }

    /// <summary>Adds tiles introduced since this layout was saved (once; removing them later sticks).</summary>
    void PlaceNewTiles()
    {
        foreach (var (id, w, h, after) in NewTiles)
        {
            if (KnownTiles.Contains(id)) continue;
            KnownTiles.Add(id);
            if (Tiles.Any(t => t.Id == id)) continue;
            var index = Tiles.FindIndex(t => t.Id == after);
            Tiles.Insert(index < 0 ? 0 : index + 1, new TileSetting(id, w, h));
        }
    }

    public void RecordRecentApp(string target)
    {
        RecentApps.RemoveAll(t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase));
        RecentApps.Insert(0, target);
        if (RecentApps.Count > 6) RecentApps.RemoveRange(6, RecentApps.Count - 6);
        Save();
    }

    public void Save() => TrySave();

    public bool TrySave() => TrySaveTo(FilePath);

    internal bool TrySaveTo(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        var temporary = Path.Combine(folder, $"settings-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, JsonOptions));
            if (File.Exists(path)) File.Replace(temporary, path, destinationBackupFileName: null);
            else File.Move(temporary, path);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Could not write settings.json", ex);
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return false;
        }
    }

    public Settings Clone() => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;

    [JsonIgnore] internal string ActiveSearchHotkey => FileSearch ? SearchHotkey : "";

    internal string? ShortcutProblem()
    {
        (string Name, string Text, bool Optional)[] shortcuts =
        [
            ("Home", ShellHotkey, false), ("App drawer", AppDrawerHotkey, false),
            ("Overview", OverviewHotkey, false), ("Quit", QuitHotkey, false),
            ("File search", ActiveSearchHotkey, true), ("Quick switcher", WorkflowHotkey, true),
            ("Radial menu", RadialHotkey, true), ("Control centre", CentreKey, true),
            ("Privacy", PrivacyKey, true), ("Translation", TranslateKey, true), ("Parking", ParkKey, true)
        ];
        var used = new Dictionary<(uint, uint), string>();
        if (UseDeskShellFiles) used.Add((Native.MOD_WIN, 0x45), "File explorer");
        if (CatchClipboard) used.Add((Native.MOD_WIN, 0x56), "Clipboard");
        if (CatchQuick) used.Add((Native.MOD_WIN, 'A'), "Quick settings");
        if (CatchTray) used.Add((Native.MOD_WIN, 'B'), "Background apps");
        if (ShowDock && DockNumberKeys)
            for (uint key = '1'; key <= '9'; key++)
            {
                used.Add((Native.MOD_WIN, key), "Dock shortcuts");
                used.Add((Native.MOD_WIN | Native.MOD_SHIFT, key), "Dock shortcuts");
            }
        if (UseDeskShellTaskManager) used.Add((Native.MOD_CONTROL | Native.MOD_SHIFT, 0x1B), "Task Manager");
        if (CustomAltTab)
        {
            used.Add((Native.MOD_ALT, 0x09), "Window switcher");
            used.Add((Native.MOD_ALT | Native.MOD_SHIFT, 0x09), "Window switcher");
        }
        foreach (var (name, text, optional) in shortcuts)
        {
            if (optional && string.IsNullOrWhiteSpace(text)) continue;
            if (!TryParseHotkey(text, out var mods, out var key)) return $"Enter a valid shortcut for {name}.";
            if (!used.TryAdd((mods, key), name)) return $"{name} and {used[(mods, key)]} use the same shortcut.";
        }
        return null;
    }

    /// <summary>Parses text like "Ctrl+Alt+Space" into RegisterHotKey modifiers and a virtual key.</summary>
    public static bool TryParseHotkey(string text, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= Native.MOD_CONTROL; break;
                case "alt": modifiers |= Native.MOD_ALT; break;
                case "shift": modifiers |= Native.MOD_SHIFT; break;
                case "win" or "windows": modifiers |= Native.MOD_WIN; break;
                default:
                    if (vk != 0 || raw.Length == 0 || !char.IsLetter(raw[0]) || raw.Contains(',') ||
                        !Enum.TryParse<Key>(raw, true, out var key) ||
                        key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
                            Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return false;
                    vk = (uint)KeyInterop.VirtualKeyFromKey(key);
                    if (vk == 0) return false;
                    break;
            }
        }
        return vk != 0;
    }
}
