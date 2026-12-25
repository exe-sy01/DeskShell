using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using DeskShell.Services;

namespace DeskShell;

public partial class SettingsWindow
{
    List<WallpaperEngine.Project>? _library;
    bool _scanning;
    internal sealed record DisplayRow(WallpaperDisplay Display, ComboBox Light, ComboBox Dark);
    readonly List<DisplayRow> _displayRows = new();
    internal IReadOnlyList<DisplayRow> DisplayRows => _displayRows;
    readonly Dictionary<string, WallpaperPair> _pairs = new();

    void LoadWallpaperSettings()
    {
        var sync = _draft.Wallpaper;
        foreach (var pair in sync.Displays) _pairs[pair.Key] = pair.Value;
        RefreshWallpaperDisplays(WallpaperDisplay.Connected());
        MatchWindowsMode.IsChecked = _draft.Theme.MatchWindowsMode;
        LightProfile.Text = sync.LightProfile;
        DarkProfile.Text = sync.DarkProfile;
        WallpaperSource.SelectedIndex = sync.UseProfiles ? 1 : 0;
        SyncWallpaper.IsChecked = sync.Enabled;
    }

    WallpaperSync ReadWallpaperSettings()
    {
        RememberSelections();
        return new WallpaperSync(SyncWallpaper.IsChecked == true, WallpaperSource.SelectedIndex == 1,
            LightProfile: LightProfile.Text.Trim(), DarkProfile: DarkProfile.Text.Trim()) { Displays = new(_pairs) };
    }

    void RememberSelections()
    {
        foreach (var row in _displayRows)
        {
            if (row.Light.SelectedValue is not string light || row.Dark.SelectedValue is not string dark) continue;
            if (light.Length == 0 && dark.Length == 0) _pairs.Remove(row.Display.Id);
            else _pairs[row.Display.Id] = new(light, dark);
        }
    }

    internal void RefreshWallpaperDisplays(IReadOnlyList<WallpaperDisplay> displays)
    {
        if (_displayRows.Select(row => row.Display).SequenceEqual(displays) && displays.Count != 0) return;
        RememberSelections();
        DisplayChoices.Children.Clear();
        _displayRows.Clear();
        DisplayCount.Text = displays.Count == 1 ? "1 connected display" : $"{displays.Count} connected displays";
        foreach (var display in displays)
        {
            var heading = new TextBlock { Text = display.Label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) };
            DisplayChoices.Children.Add(heading);
            _displayRows.Add(new(display, Picker("Light mode"), Picker("Dark mode")));

            ComboBox Picker(string mode)
            {
                var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.Children.Add(new TextBlock { Text = mode, Style = (Style)FindResource("Label") });
                var picker = new ComboBox { Style = (Style)WallpaperFiles.FindResource("WallpaperChoice") };
                AutomationProperties.SetName(picker, $"{display.Label}, {mode}");
                Grid.SetColumn(picker, 1);
                grid.Children.Add(picker);
                DisplayChoices.Children.Add(grid);
                return picker;
            }
        }
        FilterWallpapers();
    }

    void WallpaperOptionsChanged(object sender, RoutedEventArgs e)
    {
        var enabled = SyncWallpaper.IsChecked == true;
        var profiles = WallpaperSource.SelectedIndex == 1;
        WallpaperOptions.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        WallpaperProfiles.Visibility = profiles ? Visibility.Visible : Visibility.Collapsed;
        WallpaperFiles.Visibility = profiles ? Visibility.Collapsed : Visibility.Visible;
    }

    async void WallpaperFilesVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!WallpaperFiles.IsVisible || _scanning || _library != null) return;

        _scanning = true;
        WallpaperCount.Text = "Finding installed wallpapers…";
        var library = await Task.Run(() =>
        {
            try { return WallpaperEngine.Library(); }
            catch (Exception ex)
            {
                Log.Error("Scanning Wallpaper Engine projects", ex);
                return null;
            }
        }).ConfigureAwait(false);
        await Dispatcher.InvokeAsync(() =>
        {
            _scanning = false;
            _library = library;
            if (library == null)
                WallpaperCount.Text = "Couldn’t read the Steam library. Try again or use display profiles.";
            else FilterWallpapers();
        });
    }

    void WallpaperSearchChanged(object sender, TextChangedEventArgs e) => FilterWallpapers();

    void FilterWallpapers()
    {
        if (_library == null) return;
        var query = WallpaperSearch.Text.Trim();
        var matches = _library.Where(item => item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            Path.GetFileName(Path.GetDirectoryName(item.File))!.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        RememberSelections();
        var unchanged = new WallpaperEngine.Project("", "Leave unchanged");
        var choices = matches.Prepend(unchanged).ToArray();
        foreach (var row in _displayRows)
        {
            var pair = _pairs.GetValueOrDefault(row.Display.Id);
            Populate(row.Light, pair?.LightFile ?? "");
            Populate(row.Dark, pair?.DarkFile ?? "");
        }
        WallpaperCount.Text = _library.Count == 0 ? "No local wallpapers found. Check Steam or use display profiles."
            : $"{matches.Length} of {_library.Count} wallpapers · Search by title or Workshop ID";

        void Populate(ComboBox picker, string file)
        {
            // Filtering one list must never clear the other mode's selection.
            var selected = file == "" ? unchanged : _library.FirstOrDefault(item =>
                string.Equals(item.File, file, StringComparison.OrdinalIgnoreCase)) ??
                new WallpaperEngine.Project(file, "Unavailable · " + Path.GetFileName(Path.GetDirectoryName(file)));
            picker.ItemsSource = choices.Contains(selected) ? choices : choices.Append(selected).ToArray();
            picker.SelectedItem = selected;
        }
    }
}
