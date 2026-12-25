using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using DeskShell;
using DeskShell.Services;

internal static class WallpaperSmoke
{
    internal static void Run(SettingsWindow window, Action<bool, string> require)
    {
        var draft = new Settings();
        window.ShowDockPage();
        window.ReadLayouts(draft);
        require(draft.DockControls.Contains("darkmode") && !draft.Wallpaper.Enabled &&
            !WallpaperEngine.Targets(draft.Wallpaper, false, []).Any(), "Wallpaper sync starts off");
        window.SyncWallpaper.IsChecked = true;
        window.WallpaperSource.SelectedIndex = 1;
        window.LightProfile.Text = "  Early sun  ";
        window.DarkProfile.Text = "Moon & stars";
        window.ReadLayouts(draft);
        var sync = draft.Clone().Wallpaper;
        require(sync.Enabled && sync.UseProfiles && !App.Settings.Wallpaper.Enabled &&
            window.WallpaperProfiles.Visibility == Visibility.Visible &&
            window.WallpaperFiles.Visibility == Visibility.Collapsed, "Display pairs stay in the settings draft");
        WallpaperDisplay a = new("A", "Main"), b = new("B", "Middle"), c = new("C", "Right");
        var light = WallpaperEngine.Command(WallpaperEngine.Targets(sync, false, [a,b,c]).Single(), "wallpaper32.exe")!;
        var dark = WallpaperEngine.Command(WallpaperEngine.Targets(sync, true, [a,b,c]).Single(), "wallpaper64.exe")!;
        require(!light.UseShellExecute && light.ArgumentList.SequenceEqual(new[] { "-control", "openProfile", "-profile", "Early sun" }) &&
            dark.ArgumentList.Last() == "Moon & stars", "Both display profile names are passed as single arguments");

        var folder = Directory.CreateTempSubdirectory("DeskShell wallpapers ");
        try
        {
            var path = Path.Combine(folder.FullName, "project.json");
            var files = (sync with { UseProfiles = false, LightFile = path }).BindLegacyPair(a.Id);
            require(files.Displays.Count == 1 && files.Displays["A"].LightFile == path &&
                files.BindLegacyPair("C") == files, "The original pair stays on the first monitor after reordering");
            var target = WallpaperEngine.Targets(files, false, [a,b,c]).Single();
            File.WriteAllText(path, """{"type":"scene","title":"Sunrise"}""");
            require(WallpaperEngine.Command(target, "wallpaper64.exe")!.ArgumentList
                .SequenceEqual(new[] { "-control", "openWallpaper", "-file", path, "-monitor", "0" }) &&
                !WallpaperEngine.Targets(files, true, [a,b,c]).Any(), "Only a selected wallpaper can be opened");
            var incomplete = WallpaperEngine.ReadProject(path)!;
            require(incomplete.Preview is { IsValueCreated: false } && incomplete.Thumbnail == null,
                "Missing previews fall back without losing the project");
            File.WriteAllText(Path.Combine(folder.FullName, "preview.jpg"), "truncated");
            require(WallpaperEngine.ReadProject(path)?.Thumbnail == null, "Corrupt artwork does not break the picker");
            files.Displays["B"] = new("light B", "dark B");
            files.Displays["C"] = new("light C", "dark C");
            require(WallpaperEngine.Targets(files, true, [a,b,c]).SequenceEqual(
                new WallpaperEngine.Target[] { new("dark B", 1), new("dark C", 2) }) &&
                WallpaperEngine.Targets(files, true, [a,c]).Single() == new WallpaperEngine.Target("dark C", 1) &&
                WallpaperEngine.Targets(files, false, [c,a]).Last() == new WallpaperEngine.Target(path, 1),
                "Unplugging or reordering monitors reindexes only connected targets, including skipped screens");
            File.WriteAllText(path, """{"type":"application","title":"Unrelated"}""");
            require(WallpaperEngine.Command(target, "wallpaper64.exe") == null, "Application projects are excluded");
            File.WriteAllText(path, "{");
            require(WallpaperEngine.ReadProject(path) == null, "Incomplete Workshop downloads are skipped");

            var saved = Path.Combine(folder.FullName, "settings.json");
            File.WriteAllText(saved, """{"DockControls":["tray","network","volume","battery","notifications","clock","desktop"]}""");
            var stock = Settings.LoadFrom(saved);
            require(stock.DockControls.SequenceEqual(new Settings().DockControls), "Stock docks get the new switch");
            File.WriteAllText(saved, """{"DockControls":["network","clock"]}""");
            require(Settings.LoadFrom(saved).DockControls.SequenceEqual(new[] { "network", "clock" }), "Custom docks keep their button order");
            File.WriteAllText(saved, """{"Wallpaper":{"Enabled":true,"LightFile":"day","DarkFile":"night"}}""");
            var migrated = Settings.LoadFrom(saved);
            require(migrated.Wallpaper.Displays[WallpaperDisplay.Connected()[0].Id] == new WallpaperPair("day", "night") &&
                migrated.TrySaveTo(saved) && Settings.LoadFrom(saved).Wallpaper.Displays.Count == 1,
                "An existing wallpaper pair migrates once and survives restart");
        }
        finally { folder.Delete(true); }

        var theme = new ThemeSettings { Preset = "black", Colors = { ["background"] = "#101015" } };
        var original = ThemeManager.Resolve(theme);
        require(ThemeManager.DisplayPalette(theme, false) == original, "Mode matching is optional");
        theme.MatchWindowsMode = true;
        require(ThemeManager.DisplayPalette(theme, false).IsLight && ThemeManager.DisplayPalette(theme, true) == original,
            "Switching back restores custom colours");
    }

    static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindVisual<T>(child) is { } nested) return nested;
        }
        return null;
    }

    static void CheckThumbnails(ComboBox picker, Action<bool, string> require)
    {
        void WaitFor(Func<bool> ready)
        {
            var clock = Stopwatch.StartNew();
            while (!ready() && clock.Elapsed.TotalSeconds < 3)
            {
                picker.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(10);
            }
        }

        var projects = picker.Items.Cast<WallpaperEngine.Project>().Skip(1).ToArray();
        var row = (ComboBoxItem)picker.ItemContainerGenerator.ContainerFromIndex(1);
        var image = FindVisual<Image>(row)!;
        WaitFor(() => image.Source != null);
        require(image.Source is { IsFrozen: true } && image.ActualWidth >= 48 &&
            ReferenceEquals(image.Source, projects[0].Thumbnail), "A visible wallpaper row shows its own cached thumbnail");
        var loaded = projects.Count(project => project.Preview?.IsValueCreated == true);
        require(projects.Length <= 30 || loaded < 30, $"Opening the picker loaded {loaded} of {projects.Length} previews");
        var grid = (Grid)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(image));
        var tip = (ToolTip)grid.ToolTip;
        tip.PlacementTarget = grid;
        tip.IsOpen = true;
        WaitFor(() => FindVisual<Image>(tip)?.Source != null);
        require(FindVisual<Image>(tip) is { ActualWidth: >= 150 } large &&
            ReferenceEquals(large.Source, image.Source), "Hover preview reuses the same artwork at a larger size");
        tip.IsOpen = false;
        picker.SelectedIndex = 1;
        picker.IsDropDownOpen = false;
        WaitFor(() => FindVisual<Image>(picker)?.Source == projects[0].Thumbnail);
        require(FindVisual<Image>(picker)?.Source == projects[0].Thumbnail, "The closed selector shows the selected wallpaper");
        picker.SelectedIndex = 2;
        picker.SelectedIndex = projects.Length;
        WaitFor(() => projects[^1].Preview?.IsValueCreated == true && FindVisual<Image>(picker)?.Source == projects[^1].Thumbnail);
        require(FindVisual<Image>(picker)?.Source == projects[^1].Thumbnail,
            "Changing selections quickly keeps the final preview");
        picker.SelectedIndex = 0;
        var decoded = Task.Run(() => projects.Count(project => project.Thumbnail is { IsFrozen: true, PixelWidth: <= 160 })).Result;
        require(decoded > 0, $"Decoded {decoded} of {projects.Length} installed previews");
    }

    // Optional check against an installed Steam library. Never send commands or change Windows settings.
    internal static void InstalledLibrary(Action<bool, string> require)
    {
        var window = new SettingsWindow { Left = -30000, Top = -30000, WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false, ShowActivated = false, Width = 790 };
        try
        {
            window.Show();
            window.ShowDockPage();
            window.SyncWallpaper.IsChecked = true;
            var actual = WallpaperDisplay.Connected();
            require(actual.Length > 0 && actual.Select(d => d.Id).Distinct().Count() == actual.Length &&
                actual.SequenceEqual(Task.Run(WallpaperDisplay.Connected).GetAwaiter().GetResult()),
                "Distinct monitor IDs on both threads: " + string.Join(", ", actual.Select(d => $"{d.Label} ({d.Id.Split('#')[0]})")));
            require(actual[0].Label.Contains("Main") && window.DisplayRows.Count == actual.Length,
                "The picker shows all connected displays with the main display first");
            var first = window.DisplayRows[0];
            var timer = Stopwatch.StartNew();
            while (first.Light.Items.Count == 0 && timer.Elapsed.TotalSeconds < 15)
            {
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(20);
            }
            require(first.Light.Items.Count >= 3, window.WallpaperCount.Text);
            first.Light.IsDropDownOpen = true;
            window.UpdateLayout();
            require(first.Light.IsDropDownOpen && first.Light.ActualWidth > 160, "Wallpaper choices fit at minimum settings width");
            CheckThumbnails(first.Light, require);
            WallpaperDisplay a = new("A", "Main"), b = new("B", "Middle"), c = new("C", "Right");
            window.RefreshWallpaperDisplays([a,b,c]);
            var rows = window.DisplayRows;
            require(rows.Count == 3 && rows.All(r => r.Light.SelectedIndex == 0 && r.Dark.SelectedIndex == 0),
                "Three connected screens start with independent unchanged choices");
            rows[0].Light.SelectedIndex = 1;
            rows[0].Dark.SelectedIndex = 2;
            rows[1].Dark.SelectedIndex = 1;
            rows[2].Light.SelectedIndex = 2;
            window.WallpaperSearch.Text = "no results expected 94285505";
            window.RefreshWallpaperDisplays([a,c]);
            require(rows.Count == 2 && rows[1].Display.Id == "C" && rows[1].Light.SelectedIndex > 0,
                "Unplugging the middle screen preserves unsaved choices during search");
            var draft = new Settings();
            window.ReadLayouts(draft);
            var sync = draft.Clone().Wallpaper;
            require(sync.Displays.Count == 3 && sync.Displays["A"].LightFile == sync.Displays["B"].DarkFile &&
                sync.Displays["C"].LightFile == sync.Displays["A"].DarkFile &&
                sync.Displays["A"].LightFile != sync.Displays["A"].DarkFile &&
                WallpaperEngine.Targets(sync, false, [a,c]).All(t => WallpaperEngine.Command(t, "wallpaper64.exe") != null),
                "Saving with two displays retains all three pairs");
            window.WallpaperSearch.Clear();
            window.RefreshWallpaperDisplays([b,c,a]);
            require(rows.Count == 3 && rows[0].Dark.SelectedIndex == 1 && rows[1].Light.SelectedIndex == 2 &&
                rows[2].Light.SelectedIndex == 1 && rows[2].Dark.SelectedIndex == 2,
                "Reconnected displays recover their own choices after reordering");
            rows[0].Dark.SelectedIndex = 0;
            window.ReadLayouts(draft);
            require(!draft.Wallpaper.Displays.ContainsKey("B"), "Leave unchanged removes only the selected monitor's last assignment");
        }
        finally { window.Close(); }
    }
}
