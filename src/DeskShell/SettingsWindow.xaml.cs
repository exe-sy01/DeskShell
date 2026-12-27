using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using DeskShell.Notch;
using DeskShell.Services;
using DeskShell.WindowManagement;

namespace DeskShell;

/// <summary>Settings UI. Edits a copy of the settings and applies it on Save.</summary>
public partial class SettingsWindow : Window
{
    readonly Settings _draft = App.Settings.Clone();

    public SettingsWindow()
    {
        InitializeComponent();
        ThemeManager.FollowFrame(this);
        Load();
#if WPF_RUST
        InstallButton.IsEnabled = false;
        ClaudeConnect.IsEnabled = false;
        PreviewWidgets.IsEnabled = false;
        PreviewRadial.IsEnabled = false;
        PreviewReset.IsEnabled = false;
        InstallNote.Text = "WPF + Rust preview. Settings are saved in the separate preview profile.";
#endif
        AppearanceNav.IsChecked = true;
        DockPins.Items.CollectionChanged += DockPinsChanged;
        App.Instance.NotchTabsChanged += LiveNotchTabsChanged;
        TelegramApi.Changed += UpdateTelegramStatus;
        UpdateTelegramStatus();
        DiscordLink.CallChanged += UpdateDiscordStatus;
        UpdateDiscordStatus();
        App.Instance.Spicetify.Changed += UpdateSpicetifyStatus;
        AutoInstallSpicetify.Checked += (_, _) => UpdateSpicetifyStatus();
        AutoInstallSpicetify.Unchecked += (_, _) => UpdateSpicetifyStatus();
        UpdateSpicetifyStatus();
        Closed += (_, _) =>
        {
            DockPins.Items.CollectionChanged -= DockPinsChanged;
            App.Instance.NotchTabsChanged -= LiveNotchTabsChanged;
            TelegramApi.Changed -= UpdateTelegramStatus;
            TelegramQr.Source = null;
            TelegramHash.Clear();
            TelegramTwoStep.Clear();
            DiscordLink.CallChanged -= UpdateDiscordStatus;
            App.Instance.Spicetify.Changed -= UpdateSpicetifyStatus;
        };
    }

    void UpdateTelegramStatus()
    {
        TelegramApiStatus.Text = TelegramApi.Status;
        var configured = TelegramApi.Configured;
        TelegramSetup.Visibility = configured ? Visibility.Collapsed : Visibility.Visible;
        TelegramDisconnect.Visibility = configured ? Visibility.Visible : Visibility.Collapsed;
        TelegramDisconnect.Content = TelegramApi.Connected ? "Sign out of DeskShell" : "Reset connection";
        TelegramVerification.Visibility = TelegramApi.NeedsPassword ? Visibility.Visible : Visibility.Collapsed;
        TelegramQr.Source = TelegramApi.Link is { } link ? ControlCentre.Qr(link) : null;
        TelegramQr.Visibility = TelegramQr.Source == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void ConnectTelegram_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            int.TryParse(TelegramId.Text, out var id);
            TelegramApi.Connect(id, TelegramHash.Password.Trim());
            TelegramHash.Clear();
        }
        catch (ArgumentException ex) { TelegramApiStatus.Text = ex.Message; }
        catch { TelegramApiStatus.Text = "Could not save the Telegram connection."; }
    }

    async void VerifyTelegram_Click(object sender, RoutedEventArgs e)
    {
        try { await TelegramApi.PasswordAsync(TelegramTwoStep.Password); }
        catch { TelegramApiStatus.Text = "Verification failed. Check your password and connection."; }
        finally { TelegramTwoStep.Clear(); }
    }

    async void DisconnectTelegram_Click(object sender, RoutedEventArgs e)
    {
        TelegramDisconnect.IsEnabled = false;
        try { await TelegramApi.DisconnectAsync(); }
        finally { TelegramDisconnect.IsEnabled = true; }
    }

    void UpdateDiscordStatus() => DiscordStatus.Text = DiscordLink.ConnectionStatus;
    internal void ShowDockPage() => DockNav.IsChecked = true;

    void CheckSpicetify_Click(object sender, RoutedEventArgs e) => App.Instance.Spicetify.Check();

    void UpdateSpicetifyStatus()
    {
#if WPF_RUST
        CheckSpicetify.IsEnabled = false;
        SpicetifyStatus.Text = "The installed desktop keeps its Spotify connection during the preview.";
#else
        bool enabled = AutoInstallSpicetify.IsChecked == true;
        CheckSpicetify.IsEnabled = enabled && App.Settings.AutoInstallSpicetify;
        SpicetifyStatus.Text = enabled != App.Settings.AutoInstallSpicetify
            ? "Save to change automatic setup. Existing extensions stay installed."
            : App.Instance.Spicetify.Status;
#endif
    }

    internal void SyncTiling()
    {
        AutoTileSwitch.IsChecked = App.Settings.AutoTile;
        MasterSwitch.IsChecked = App.Settings.TileMaster;
    }

    internal void ShowBars() => BarsNav.IsChecked = true;

    internal void ShowTelegram()
    {
        ShowBars();
        TelegramConnection.IsExpanded = true;
        Dispatcher.InvokeAsync(() => TelegramConnection.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void Navigate(object sender, RoutedEventArgs e)
    {
        AppearancePage.Visibility = sender == AppearanceNav ? Visibility.Visible : Visibility.Collapsed;
        BarsPage.Visibility = sender == BarsNav ? Visibility.Visible : Visibility.Collapsed;
        ClockPage.Visibility = sender == ClockNav ? Visibility.Visible : Visibility.Collapsed;
        DockPage.Visibility = sender == DockNav ? Visibility.Visible : Visibility.Collapsed;
        ExplorerPage.Visibility = sender == ExplorerNav ? Visibility.Visible : Visibility.Collapsed;
        ViewerPage.Visibility = sender == ViewerNav ? Visibility.Visible : Visibility.Collapsed;
        TasksPage.Visibility = sender == TasksNav ? Visibility.Visible : Visibility.Collapsed;
        WindowsPage.Visibility = sender == WindowsNav ? Visibility.Visible : Visibility.Collapsed;
        GeneralPage.Visibility = sender == GeneralNav ? Visibility.Visible : Visibility.Collapsed;
        if (sender is RadioButton nav && IsLoaded) nav.BringIntoView();
        PageScroll.ScrollToTop();
    }

    void Load()
    {
        StartWithWindows.IsChecked = _draft.StartWithWindows;
        ShellHotkey.Text = _draft.ShellHotkey;
        OverviewHotkey.Text = _draft.OverviewHotkey;
        AppDrawerHotkey.Text = _draft.AppDrawerHotkey;
        WinKeyOpensDrawer.IsChecked = _draft.WinKeyOpensDrawer;
        DockNumberKeys.IsChecked = _draft.DockNumberKeys;
        ClipboardKey.IsChecked = _draft.ClipboardKey;
        QuickSettingsKey.IsChecked = _draft.QuickSettingsKey;
        TrayKey.IsChecked = _draft.TrayKey;
        CodeActions.IsChecked = _draft.CodeActions;
        ClipboardEnabled.IsChecked = _draft.ClipboardEnabled;
        ClipboardMedia.IsChecked = _draft.ClipboardMedia;
        UseDeskShellTaskManager.IsChecked = _draft.UseDeskShellTaskManager;
        UseDeskShellFiles.IsChecked = _draft.UseDeskShellFiles;
        UseDeskShellViewer.IsChecked = _draft.UseDeskShellViewer;
        UseDeskShellTerminal.IsChecked = _draft.UseDeskShellTerminal;
        OpenAllFoldersInDeskShell.IsChecked = _draft.OpenAllFoldersInDeskShell;
        FileSearch.IsChecked = _draft.FileSearch;
        SageOn.IsChecked = _draft.Sage;
        AutoInstallSpicetify.IsChecked = _draft.AutoInstallSpicetify;
        SearchHotkey.Text = _draft.SearchHotkey;
        WorkflowHotkey.Text = _draft.WorkflowHotkey;
        RadialHotkey.Text = _draft.RadialHotkey;
        IslandAppsButton.IsChecked = _draft.Island.AppsButton;
        TelegramNotifications.IsChecked = _draft.Island.TelegramNotifications;
        TelegramPreviews.IsChecked = _draft.Island.TelegramPreviews;
        TelegramCountAlerts.IsChecked = _draft.Island.TelegramCountAlerts;
        IslandDiscordMessages.IsChecked = _draft.Island.DiscordMessages;
        IslandDiscordCalls.IsChecked = _draft.Island.ShowCalls;
        QuitHotkey.Text = _draft.QuitHotkey;
        GameModeOn.IsChecked = _draft.GameMode;
        GameModeDnd.IsChecked = _draft.GameModeDoNotDisturb;
        ShowIsland.IsChecked = _draft.ShowIsland;
        TopStyle.SelectionChanged += (_, _) => HideWindowsBanners.IsEnabled = SongPopups.IsEnabled = !PillChoice.IsSelected;
        TopStyle.SelectedValue = _draft.IslandLook;
        ShellMotionSwitch.IsChecked = _draft.ShellMotion;
        SyncTiling();
        HideWindowsBanners.IsChecked = _draft.Notch.HideWindowsBanners;
        SongPopups.IsChecked = _draft.Notch.SongPopups;
        IslandOnAllMonitors.IsChecked = _draft.IslandOnAllMonitors;
        IslandReserveSpace.IsChecked = _draft.IslandReserveSpace;
        ShowWindowsTaskbar.IsChecked = _draft.ShowWindowsTaskbar;
        ShowDock.IsChecked = _draft.ShowDock;
        DockOnAllMonitors.IsChecked = _draft.DockOnAllMonitors;
        DockHeight.Value = _draft.DockHeight;
        DockVisibility.SelectedIndex = _draft.DockStyle.Overlap ? 3 : _draft.DockStyle.AutoHide ? 2 : _draft.DockStyle.HideWhenMaximised ? 1 : 0;
        LoadFloating(_draft.Floating);
        DockRevealZone.SelectedValue = _draft.DockStyle.RevealZone;
        if (DockRevealZone.SelectedIndex < 0) DockRevealZone.SelectedIndex = 0;
        DockTitles.IsChecked = _draft.DockStyle.WindowTitles;
        DockSystem.IsChecked = _draft.DockStyle.ShowSystem;
        LoadWallpaperSettings();
        SeparateSystem.IsChecked = _draft.DockStyle.SeparateSystem;
        ClockDate.IsChecked = _draft.DockStyle.ShowDate;
        ClockSeconds.IsChecked = _draft.DockStyle.ClockSeconds;
        LoadExplorer(_draft.ExplorerStyle);
        LoadViewer(_draft.ViewerStyle);
        LoadTasks(_draft.TaskManagerStyle);
        WeatherCity.Text = _draft.WeatherCity;
        UpdateRepo.Text = _draft.UpdateRepo;
        ShowInstallState();
        Fahrenheit.IsChecked = _draft.Fahrenheit;
        CustomAltTab.IsChecked = _draft.CustomAltTab;
        RestoreWindowPositions.IsChecked = _draft.RestoreWindowPositions;
        ActiveWindowBorder.IsChecked = _draft.ActiveWindowBorder;
        BorderColor.Text = _draft.BorderColor;
        SnapZones.IsChecked = _draft.SnapZones;
        ZoneGap.Text = _draft.ZoneGap.ToString(CultureInfo.InvariantCulture);
        BuildMonitorLayouts();
        BuildRules();
        BuildTheme();
        BuildBarEditors();
        InitClockEditor();
        ShowClaudeState();
    }

    static readonly BarOrderEditor.Item[] SystemChoices =
    [
        new("tray", "Tray apps"), new("network", "Network"), new("volume", "Volume"), new("battery", "Battery"),
        new("notifications", "Notifications"), new("clock", "Clock and calendar"), new("desktop", "Show desktop"),
        new("darkmode", "Light and dark mode"), new("bluetooth", "Bluetooth settings"), new("settings", "Dock settings")
    ];
    static readonly BarOrderEditor.Item[] NotchChoices = NotchPage.All
        .Where(tab => tab.Id != "call").Select(tab => new BarOrderEditor.Item(tab.Id, tab.Title)).ToArray();
    static readonly BarOrderEditor.Item[] IslandChoices = IslandWindow.PageNames
        .Where(page => page.Key != "call").Select(page => new BarOrderEditor.Item(page.Key, page.Value)).ToArray();

    static IEnumerable<BarOrderEditor.Item> Rows(IEnumerable<string> order, BarOrderEditor.Item[] choices) =>
        order.Distinct().Select(id => choices.FirstOrDefault(choice => Equals(choice.Key, id))).OfType<BarOrderEditor.Item>();

    void BuildBarEditors()
    {
        NotchOrder.Configure("Notch tabs", "Drag or use the arrows. Home stays first.", NotchRows(_draft.Notch.Tabs), NotchChoices, fixedCount: 1);
        BuildIslandOrder();
        SystemOrder.Configure("Button order", "Drag to reorder. Hide a button or add one from the list below.",
            Rows(_draft.DockControls, SystemChoices).DefaultIfEmpty(SystemChoices[0]), SystemChoices);
        DockOrder.Configure("Dock pins", "Reorder pinned items in the dock and the island’s Programs page.", DockRows(DockPins.Items));
    }

    static IEnumerable<BarOrderEditor.Item> NotchRows(IEnumerable<string> tabs) =>
        Rows(tabs.Prepend("home"), NotchChoices);

    void Widgets_Click(object sender, RoutedEventArgs e) => App.Instance.ShowWidgets();
    void Radial_Click(object sender, RoutedEventArgs e) => App.Instance.ToggleRadial();

    void BuildIslandOrder()
    {
        var pages = Rows(_draft.Island.Pages, IslandChoices).DefaultIfEmpty(IslandChoices.First(item => Equals(item.Key, "windows")));
        IslandOrder.Configure("Classic island pages", "Choose what appears as you cycle through the island.", pages, IslandChoices);
    }

    static IEnumerable<BarOrderEditor.Item> DockRows(IEnumerable<DockPinItem> pins) =>
        pins.Select(pin => new BarOrderEditor.Item(pin, pin.Name));

    void LiveNotchTabsChanged()
    {
        if (!NotchOrder.IsEdited) NotchOrder.SetItems(NotchRows(App.Settings.Notch.Tabs));
    }

    void DockPinsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        DockOrder.SetItems(DockRows(DockOrder.IsEdited
            ? DockOrder.Keys.Cast<DockPinItem>().Where(DockPins.Items.Contains).Concat(DockPins.Items).Distinct().ToArray()
            : DockPins.Items));

    // ---------- Claude Code ----------

    void ShowClaudeState()
    {
        var on = Claude.ClaudeSetup.IsInstalled();
        ClaudeConnect.Content = on ? "Disconnect Claude Code" : "Connect Claude Code";
        ClaudeStatus.Text = on ? "Connected" : "Not connected";
    }

    /// <summary>Applies at once (it edits Claude Code's own settings, not DeskShell's).</summary>
    void ClaudeConnect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Claude.ClaudeSetup.IsInstalled())
            {
                Claude.ClaudeSetup.Uninstall();
                ShowClaudeState();
                ClaudeStatus.Text = "Disconnected";
            }
            else
            {
                var backup = Claude.ClaudeSetup.Install(Installer.IsInstalled ? Installer.InstalledExe : Environment.ProcessPath!);
                ShowClaudeState();
                ClaudeStatus.Text = $"Connected (backup: {System.IO.Path.GetFileName(backup)})";
            }
        }
        catch (Exception ex)
        {
            ClaudeStatus.Text = "Couldn't change Claude Code's settings: " + ex.Message;
        }
    }

    // ---------- theme ----------

    bool _themeEdited;
    readonly Dictionary<string, (Border Swatch, TextBox Hex, string Label)> _themeRows = new();
    bool _fillingTheme;

    void BuildTheme()
    {
        ThemePresets.Children.Clear();
        foreach (var (key, label) in ThemeManager.PresetNames)
        {
            var palette = ThemeManager.Resolve(new ThemeSettings { Preset = key });
            var sample = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var colour in new[] { palette.Background, palette.Raised, palette.Accent })
                sample.Children.Add(new Border { Width = 11, Height = 12, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(colour), Margin = new Thickness(0, 0, 2, 0) });
            sample.Children.Add(new TextBlock { Text = label, Margin = new Thickness(5, 0, 0, 0) });
            var chip = new RadioButton
            {
                Style = (Style)FindResource("ChipButton"), Content = sample, GroupName = "ThemePresets",
                IsChecked = _draft.Theme.Preset == key, Margin = new Thickness(0, 0, 7, 7)
            };
            AutomationProperties.SetName(chip, label);
            chip.Checked += (_, _) =>
            {
                if (_draft.Theme.Preset == key) return;
                _draft.Theme.Preset = key;
                ShowThemeColours();
                PreviewTheme();
            };
            ThemePresets.Children.Add(chip);
        }

        ThemeColours.Children.Clear();
        _themeRows.Clear();
        foreach (var (role, label) in ThemeManager.Roles)
        {
            var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new TextBlock { Text = label, Style = (Style)FindResource("Label") };
            var swatch = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Pick a colour" };
            swatch.SetResourceReference(Border.BorderBrushProperty, "StrongEdgeBrush");
            var hex = new TextBox { Style = (Style)FindResource("Field"), ToolTip = "#RRGGBB, or #AARRGGBB for see-through" };
            var reset = new Button { Style = (Style)FindResource("GhostButton"), ToolTip = "Back to the preset's colour", Margin = new Thickness(6, 0, 0, 0),
                Content = new TextBlock { Text = "", Style = (Style)FindResource("Icon"), FontSize = 12 } };
            var picker = new Button { Content = swatch, Style = (Style)FindResource("GhostButton"), ToolTip = $"Pick {label.ToLowerInvariant()} colour" };
            AutomationProperties.SetName(picker, (string)picker.ToolTip);
            AutomationProperties.SetLabeledBy(hex, name);
            AutomationProperties.SetName(reset, $"Reset {label.ToLowerInvariant()} colour");
            Grid.SetColumn(picker, 1);
            Grid.SetColumn(hex, 2);
            Grid.SetColumn(reset, 3);
            grid.Children.Add(name);
            grid.Children.Add(picker);
            grid.Children.Add(hex);
            grid.Children.Add(reset);
            ThemeColours.Children.Add(grid);
            _themeRows[role] = (swatch, hex, label);

            var r = role;
            hex.TextChanged += (_, _) =>
            {
                if (_fillingTheme || !ThemeManager.TryParse(hex.Text, out var colour)) return;
                _draft.Theme.Colors[r] = ThemeManager.ToHex(colour);
                if (r == "accent") ThemeWindowsAccent.IsChecked = _draft.Theme.WindowsAccent = false;
                swatch.Background = new SolidColorBrush(colour);
                hex.FontWeight = FontWeights.SemiBold;
                PreviewTheme();
            };
            reset.Click += (_, _) =>
            {
                _draft.Theme.Colors.Remove(r);
                ShowThemeColours();
                PreviewTheme();
            };
            picker.Click += (_, _) => PickColour(picker, hex);
        }
        ShowThemeColours();
        DrawThemePreview();
    }

    /// <summary>Each colour box shows your own colour, or the preset's.</summary>
    void ShowThemeColours()
    {
        _fillingTheme = true;
        ThemeWindowsAccent.IsChecked = ThemeManager.UsesWindowsAccent(_draft.Theme);
        var p = ThemeManager.Resolve(_draft.Theme);
        foreach (var (role, (swatch, hex, _)) in _themeRows)
        {
            var colour = p.Colour(role);
            hex.Text = ThemeManager.ToHex(colour);
            hex.FontWeight = _draft.Theme.Colors.ContainsKey(role) ? FontWeights.SemiBold : FontWeights.Normal;
            swatch.Background = new SolidColorBrush(colour);
        }
        _fillingTheme = false;
    }

    void PreviewTheme()
    {
        _themeEdited = true;
        DrawThemePreview();
    }

    void DrawThemePreview()
    {
        var theme = _draft.Theme;
        var p = ThemeManager.Resolve(theme);
        ThemeManager.Preview(PalettePreview.Resources, p);
        PreviewTitle.Text = ThemeManager.PresetNames.FirstOrDefault(preset => preset.Key == theme.Preset).Label ?? "Custom palette";
        var surface = ThemePalette.Over(p.Card, p.Background);
        var lowContrast = new[] { ("Text", p.Text), ("Quiet text", p.TextDim) }
            .Where(entry => ThemePalette.Contrast(ThemePalette.Over(entry.Item2, surface), surface) < 4.5 ||
                            ThemePalette.Contrast(ThemePalette.Over(entry.Item2, p.Background), p.Background) < 4.5)
            .Select(entry => entry.Item1).ToArray();
        ThemeContrast.Text = $"{string.Join(" and ", lowContrast)} may be hard to read with these surface colours.";
        ThemeContrast.Visibility = lowContrast.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void ThemeWindowsAccent_Click(object sender, RoutedEventArgs e)
    {
        _draft.Theme.WindowsAccent = ThemeWindowsAccent.IsChecked == true;
        if (!_draft.Theme.WindowsAccent && ThemeManager.UsesWindowsAccent(_draft.Theme))
            _draft.Theme.Colors["accent"] = ThemeManager.ToHex(ThemeManager.Preset(_draft.Theme.Preset).Accent);
        ShowThemeColours();
        PreviewTheme();
    }

    void ResetTheme_Click(object sender, RoutedEventArgs e)
    {
        _draft.Theme.Colors.Clear();
        ShowThemeColours();
        PreviewTheme();
    }

    /// <summary>A small palette under the swatch: greys and a range of hues in four shades.</summary>
    internal static void PickColour(Button swatch, TextBox hex)
    {
        var grid = new UniformGrid { Columns = 10 };
        var colours = new List<Color>();
        for (var i = 0; i < 10; i++) colours.Add(Color.FromRgb((byte)(i * 255 / 9), (byte)(i * 255 / 9), (byte)(i * 255 / 9)));
        double[] hues = [0, 20, 40, 60, 120, 165, 195, 215, 265, 300];
        foreach (var (s, l) in new[] { (0.9, 0.82), (0.85, 0.65), (0.9, 0.5), (0.75, 0.33), (0.6, 0.18) })
            foreach (var h in hues) colours.Add(FromHsl(h, s, l));
        var popup = new Popup { PlacementTarget = swatch, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        foreach (var c in colours)
        {
            var dot = new Border { Width = 19, Height = 19, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(c) };
            var button = new Button { Style = (Style)swatch.FindResource("GhostButton"), Content = dot, Width = 27, Height = 27, ToolTip = ThemeManager.ToHex(c) };
            AutomationProperties.SetName(button, (string)button.ToolTip);
            button.Click += (_, _) =>
            {
                hex.Text = ThemeManager.ToHex(c);
                popup.IsOpen = false;
                swatch.Focus();
            };
            grid.Children.Add(button);
        }
        var box = new Border { Padding = new Thickness(8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = grid, Margin = new Thickness(0, 6, 0, 0) };
        box.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        box.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
        popup.Child = box;
        popup.IsOpen = true;
        ((Button)grid.Children[0]).Focus();
    }

    static Color FromHsl(double h, double s, double l)
    {
        double C(double n)
        {
            var k = (n + h / 30) % 12;
            var a = s * Math.Min(l, 1 - l);
            return l - a * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1));
        }
        return Color.FromRgb((byte)Math.Round(C(0) * 255), (byte)Math.Round(C(8) * 255), (byte)Math.Round(C(4) * 255));
    }

    // ---------- per-monitor zone layouts ----------

    void BuildMonitorLayouts()
    {
        MonitorLayouts.Children.Clear();
        var screens = ZoneManager.ScreensLeftToRight();
        for (var i = 0; i < screens.Count; i++)
        {
            var screen = screens[i];
            MonitorLayouts.Children.Add(new TextBlock
            {
                Text = $"Monitor {i + 1}{(screen.Primary ? " (main)" : "")}  ·  {screen.Bounds.Width}×{screen.Bounds.Height}",
                Margin = new Thickness(0, 10, 0, 6)
            });
            var current = _draft.ZoneLayouts.TryGetValue(screen.DeviceName, out var id) ? id : ZoneManager.Layouts[0].Id;
            var row = new WrapPanel();
            var group = new List<ToggleButton>();
            foreach (var layout in ZoneManager.Layouts)
            {
                var chip = new ToggleButton
                {
                    Style = (Style)FindResource("ChipButton"),
                    Content = layout.Name,
                    IsChecked = layout.Id == current,
                    Margin = new Thickness(0, 0, 6, 6)
                };
                var deviceName = screen.DeviceName;
                var layoutId = layout.Id;
                chip.Click += (_, _) =>
                {
                    _draft.ZoneLayouts[deviceName] = layoutId;
                    foreach (var other in group) other.IsChecked = other == chip;
                };
                group.Add(chip);
                row.Children.Add(chip);
            }
            MonitorLayouts.Children.Add(row);
        }
    }

    // ---------- app rules ----------

    void BuildRules()
    {
        var count = ZoneManager.ScreensLeftToRight().Count;
        RulesNote.Text = $"When an app opens, put it on a monitor (1 = leftmost, you have {count}) and optionally in a zone of that monitor's layout. " +
                         "App is the program name without .exe, as shown in Task Manager's Details tab (e.g. discord, spotify, chrome). Monitor 0 means \"wherever it opens\".";
        Rules.Children.Clear();
        foreach (var rule in _draft.AppRules) Rules.Children.Add(RuleRow(rule));
        if (_draft.AppRules.Count == 0)
        {
            var empty = new TextBlock { Text = "No rules yet.", Margin = new Thickness(0, 0, 0, 4) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
            Rules.Children.Add(empty);
        }
    }

    UIElement RuleRow(AppRule rule)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        GridLength[] widths = [new(1, GridUnitType.Star), new(1, GridUnitType.Star), new(52), new(52), GridLength.Auto, GridLength.Auto, new(40)];
        foreach (var width in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });

        TextBox Field(string text, string tip, Action<string> set, int col)
        {
            var box = new TextBox { Style = (Style)FindResource("Field"), Text = text, ToolTip = tip, Margin = new Thickness(0, 0, 8, 0) };
            box.TextChanged += (_, _) => set(box.Text);
            Grid.SetColumn(box, col);
            grid.Children.Add(box);
            return box;
        }

        Field(rule.App, "App (program name, e.g. discord)", v => rule.App = v.Trim(), 0);
        Field(rule.TitleContains, "Only when the window title contains… (optional)", v => rule.TitleContains = v, 1);
        Field(rule.Monitor.ToString(CultureInfo.InvariantCulture), "Monitor (1 = leftmost, 0 = any)", v => rule.Monitor = int.TryParse(v, out var n) ? n : 0, 2);
        Field(rule.Zone.ToString(CultureInfo.InvariantCulture), "Zone number (0 = none)", v => rule.Zone = int.TryParse(v, out var n) ? n : 0, 3);

        var max = new CheckBox { Style = (Style)FindResource("Switch"), Content = "Max", IsChecked = rule.Maximize, ToolTip = "Maximise", Margin = new Thickness(0, 0, 10, 0) };
        max.Click += (_, _) => rule.Maximize = max.IsChecked == true;
        Grid.SetColumn(max, 4);
        grid.Children.Add(max);

        var top = new CheckBox { Style = (Style)FindResource("Switch"), Content = "On top", IsChecked = rule.AlwaysOnTop, ToolTip = "Always on top", Margin = new Thickness(0, 0, 10, 0) };
        top.Click += (_, _) => rule.AlwaysOnTop = top.IsChecked == true;
        Grid.SetColumn(top, 5);
        grid.Children.Add(top);

        var remove = new Button
        {
            Style = (Style)FindResource("GhostButton"),
            ToolTip = "Remove rule",
            Content = new TextBlock { Text = "", Style = (Style)FindResource("Icon"), FontSize = 13 }
        };
        remove.Click += (_, _) =>
        {
            _draft.AppRules.Remove(rule);
            BuildRules();
        };
        Grid.SetColumn(remove, 6);
        grid.Children.Add(remove);
        return grid;
    }

    void AddRule_Click(object sender, RoutedEventArgs e)
    {
        _draft.AppRules.Add(new AppRule { Monitor = 1 });
        BuildRules();
    }

    // ---------- buttons ----------

    internal void ReadLayouts(Settings draft)
    {
        draft.ShowDock = ShowDock.IsChecked == true;
        draft.DockOnAllMonitors = DockOnAllMonitors.IsChecked == true;
        draft.DockHeight = DockHeight.Value;
        draft.DockStyle = new DockLayout(ShowSystem: DockSystem.IsChecked == true, SeparateSystem: SeparateSystem.IsChecked == true,
            WindowTitles: DockTitles.IsChecked == true, ShowDate: ClockDate.IsChecked == true, ClockSeconds: ClockSeconds.IsChecked == true,
            HideWhenMaximised: DockVisibility.SelectedIndex == 1, AutoHide: DockVisibility.SelectedIndex == 2,
            RevealZone: DockRevealZone.SelectedValue as string ?? "edge", Overlap: DockVisibility.SelectedIndex == 3);
        draft.Floating = _floating;
        draft.DockControls = SaveOrder(SystemOrder, draft.DockControls, SystemChoices);
        draft.Wallpaper = ReadWallpaperSettings();
        draft.UseDeskShellViewer = UseDeskShellViewer.IsChecked == true;
        draft.ExplorerStyle = _explorer with { Sidebar = ExplorerSidebar.IsChecked == true, CommandBar = ExplorerCommands.IsChecked == true,
            StatusBar = ExplorerStatus.IsChecked == true, RowHeight = (int)ExplorerRowHeight.Value, TileWidth = (int)ExplorerTileWidth.Value };
        draft.ViewerStyle = _viewer;
        draft.TaskManagerStyle = _tasks;
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var problems = new List<string>();

        _draft.ShellHotkey = ShellHotkey.Text.Trim();
        _draft.OverviewHotkey = OverviewHotkey.Text.Trim();
        _draft.AppDrawerHotkey = AppDrawerHotkey.Text.Trim();
        _draft.WinKeyOpensDrawer = WinKeyOpensDrawer.IsChecked == true;
        _draft.DockNumberKeys = DockNumberKeys.IsChecked == true;
        _draft.ClipboardKey = ClipboardKey.IsChecked == true;
        _draft.QuickSettingsKey = QuickSettingsKey.IsChecked == true;
        _draft.TrayKey = TrayKey.IsChecked == true;
        _draft.CodeActions = CodeActions.IsChecked == true;
        _draft.ClipboardEnabled = ClipboardEnabled.IsChecked == true;
        _draft.ClipboardMedia = ClipboardMedia.IsChecked == true;
        _draft.UseDeskShellTaskManager = UseDeskShellTaskManager.IsChecked == true;
        _draft.UseDeskShellFiles = UseDeskShellFiles.IsChecked == true;
        _draft.UseDeskShellTerminal = UseDeskShellTerminal.IsChecked == true;
        _draft.OpenAllFoldersInDeskShell = OpenAllFoldersInDeskShell.IsChecked == true;
        _draft.FileSearch = FileSearch.IsChecked == true;
        _draft.Sage = SageOn.IsChecked == true;
        _draft.AutoInstallSpicetify = AutoInstallSpicetify.IsChecked == true;
        _draft.SearchHotkey = SearchHotkey.Text.Trim();
        _draft.WorkflowHotkey = WorkflowHotkey.Text.Trim();
        _draft.RadialHotkey = RadialHotkey.Text.Trim();
        _draft.Island.AppsButton = IslandAppsButton.IsChecked == true;
        _draft.Island.TelegramNotifications = TelegramNotifications.IsChecked == true;
        _draft.Island.TelegramPreviews = TelegramPreviews.IsChecked == true;
        _draft.Island.TelegramCountAlerts = TelegramCountAlerts.IsChecked == true;
        _draft.Island.DiscordMessages = IslandDiscordMessages.IsChecked == true;
        _draft.Island.ShowCalls = IslandDiscordCalls.IsChecked == true;
        _draft.QuitHotkey = QuitHotkey.Text.Trim();
        _draft.StartWithWindows = StartWithWindows.IsChecked == true;
        _draft.GameMode = GameModeOn.IsChecked == true;
        _draft.GameModeDoNotDisturb = GameModeDnd.IsChecked == true;
        _draft.ShowIsland = ShowIsland.IsChecked == true;
        _draft.ShellMotion = ShellMotionSwitch.IsChecked == true;
        _draft.AutoTile = AutoTileSwitch.IsChecked == true;
        _draft.TileMaster = MasterSwitch.IsChecked == true;
        _draft.IslandLook = TopStyle.SelectedValue as string ?? "notch";
        _draft.IslandOnAllMonitors = IslandOnAllMonitors.IsChecked == true;
        _draft.IslandReserveSpace = IslandReserveSpace.IsChecked == true;
        _draft.ShowWindowsTaskbar = ShowWindowsTaskbar.IsChecked == true;
        ReadLayouts(_draft);
        if (_draft.Floating.Enabled && !FloatingLayout.Names.Keys.Any(_draft.Floating.Shows))
            problems.Add("choose at least one floating island");
        if (_draft.Wallpaper is { Enabled: true } sync)
        {
            if (sync.UseProfiles && (sync.LightProfile == "" || sync.DarkProfile == ""))
                problems.Add("enter both display profiles in Dock settings");
            if (!sync.UseProfiles && sync.Displays.Count == 0)
                problems.Add("choose a wallpaper for at least one display in Dock settings");
        }
        _draft.WeatherCity = WeatherCity.Text.Trim();
        _draft.UpdateRepo = UpdateRepo.Text.Trim();
        _draft.Fahrenheit = Fahrenheit.IsChecked == true;
        _draft.CustomAltTab = CustomAltTab.IsChecked == true;
        if (_draft.ShortcutProblem() is { } problem) problems.Add(problem);
        _draft.RestoreWindowPositions = RestoreWindowPositions.IsChecked == true;
        _draft.ActiveWindowBorder = ActiveWindowBorder.IsChecked == true;
        try
        {
            ColorConverter.ConvertFromString(BorderColor.Text.Trim());
            _draft.BorderColor = BorderColor.Text.Trim();
        }
        catch
        {
            problems.Add("border colour should look like #3FB8C2");
        }
        _draft.SnapZones = SnapZones.IsChecked == true;
        if (int.TryParse(ZoneGap.Text, out var gap) && gap is >= 0 and <= 64) _draft.ZoneGap = gap;
        else problems.Add("gap must be 0–64");
        _draft.AppRules.RemoveAll(r => string.IsNullOrWhiteSpace(r.App));
        foreach (var (_, hex, label) in _themeRows.Values)
            if (!ThemeManager.TryParse(hex.Text, out _)) problems.Add($"{label} needs a valid colour");

        if (FaceColour.Text != _draft.Notch.GlowColor && !ThemeManager.TryParse(FaceColour.Text, out _))
            problems.Add("use a valid glow colour such as #8B5CF6");

        if (problems.Count > 0)
        {
            Status.Text = "Not saved: " + string.Join("; ", problems);
            return;
        }

        var live = App.Settings;
        var runtime = live.Clone();
        var updated = _draft.Clone();
        if (!_themeEdited) updated.Theme = runtime.Theme;
        updated.Theme.MatchWindowsMode = MatchWindowsMode.IsChecked == true;
        updated.Tiles = live.Tiles;
        updated.KnownTiles = live.KnownTiles;
        updated.PinnedApps = live.PinnedApps;
        updated.DockPins = DockOrder.Keys.Cast<DockPinItem>().Select(item => item.Pin).ToList();
        updated.Floating = updated.Floating with { Order = live.Floating.Order };
        updated.RecentApps = live.RecentApps;
        updated.IslandPage = live.IslandPage;
        updated.Notch = runtime.Notch;
        ReadClockSettings(updated.Notch);
        updated.Notch.HideWindowsBanners = HideWindowsBanners.IsChecked == true;
        updated.Notch.SongPopups = SongPopups.IsChecked == true;
        if (NotchOrder.IsEdited) updated.Notch.Tabs = SaveOrder(NotchOrder, live.Notch.Tabs, NotchChoices);
        updated.Island.Pages = IslandOrder.IsEdited ? SaveOrder(IslandOrder, live.Island.Pages, IslandChoices) : live.Island.Pages;

        if (!App.Instance.ApplySettings(updated))
        {
            Status.Text = "Couldn’t write settings.json.";
            return;
        }

        if (!_themeEdited)
        {
            _draft.Theme = updated.Clone().Theme;
            BuildTheme();
        }
        _themeEdited = false;
        _draft.Notch = updated.Clone().Notch;
        LoadClockSettings();
        NotchOrder.MarkSaved();
        LiveNotchTabsChanged();
        IslandOrder.MarkSaved();
        DockOrder.MarkSaved();
        SystemOrder.MarkSaved();
        Status.Text = !_draft.ShowWindowsTaskbar && App.Instance.WindowsTaskbarVisible
            ? "Saved. The Windows taskbar is visible because the watchdog is unavailable."
            : "Saved";
    }

    static List<string> SaveOrder(BarOrderEditor editor, IEnumerable<string> current, BarOrderEditor.Item[] choices) =>
        editor.Keys.Cast<string>().Concat(current.Where(id => id != "call" && !choices.Any(choice => Equals(choice.Key, id)))).Distinct().ToList();

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Applies the island design copied from Island Workshop straight away.</summary>
    void PasteIsland_Click(object sender, RoutedEventArgs e)
    {
        string text;
        try { text = Clipboard.GetText(); }
        catch { text = ""; }
        var live = App.Settings;
        var problem = IslandWorkshop.Apply(text, live);
        if (problem != null)
        {
            IslandImportStatus.Text = problem;
            return;
        }
        live.Save();
        App.Instance.RebuildBars("island design pasted");
        // Keep the draft in step so Save doesn't undo it.
        _draft.Island = live.Clone().Island;
        _draft.IslandOnAllMonitors = live.IslandOnAllMonitors;
        _draft.IslandReserveSpace = live.IslandReserveSpace;
        IslandAppsButton.IsChecked = live.Island.AppsButton;
        TelegramNotifications.IsChecked = live.Island.TelegramNotifications;
        TelegramPreviews.IsChecked = live.Island.TelegramPreviews;
        TelegramCountAlerts.IsChecked = live.Island.TelegramCountAlerts;
        IslandDiscordMessages.IsChecked = live.Island.DiscordMessages;
        IslandDiscordCalls.IsChecked = live.Island.ShowCalls;
        IslandOnAllMonitors.IsChecked = live.IslandOnAllMonitors;
        IslandReserveSpace.IsChecked = live.IslandReserveSpace;
        BuildIslandOrder();
        IslandImportStatus.Text = "Applied";
    }

    void ShowInstallState()
    {
        InstallNote.Text = Installer.IsInstalledCopy
            ? $"DeskShell {Installer.VersionText}, installed in {Installer.InstallDir}. Remove it from Settings → Apps → Installed apps."
            : $"DeskShell {Installer.VersionText}, running from {AppContext.BaseDirectory.TrimEnd('\\')}. Installing copies it to {Installer.InstallDir} and adds it to the Start menu and Installed apps.";
        InstallButton.Visibility = Installer.IsInstalledCopy ? Visibility.Collapsed : Visibility.Visible;
        InstallButton.Content = Installer.IsInstalled ? "Install this version over the installed one" : "Install DeskShell";
    }

    void Install_Click(object sender, RoutedEventArgs e)
    {
        // The installer is this exe with --install; it asks this running copy to quit first.
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--install") { UseShellExecute = false });
    }

    async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        // Checks the repo typed here, even before Save.
        UpdateStatus.Text = "Checking…";
        UpdateStatus.Text = await UpdateService.CheckAsync(UpdateRepo.Text);
        if (UpdateService.Available is { } update &&
            string.Equals(update.Repository, UpdateRepo.Text.Trim().Trim('/'), StringComparison.OrdinalIgnoreCase))
            UpdateStatus.Text += ". Open the shell to install it.";
    }

    void ResetTiles_Click(object sender, RoutedEventArgs e)
    {
        App.Instance.ResetTiles();
        _draft.Tiles = Settings.DefaultTiles();
        Status.Text = "Tiles reset";
    }

    void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Settings.FilePath) { UseShellExecute = true });
        }
        catch
        {
            Process.Start("notepad.exe", $"\"{Settings.FilePath}\"");
        }
    }
}
