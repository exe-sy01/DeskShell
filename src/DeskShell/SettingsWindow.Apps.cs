using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace DeskShell;

public partial class SettingsWindow
{
    ExplorerLayout _explorer = new();
    ViewerLayout _viewer = new();
    TaskManagerLayout _tasks = new();

    // Each editor works on a draft. Rebuilding one page resets only that app.
    sealed class Options(StackPanel panel)
    {
        Style Style(string key) => (Style)panel.FindResource(key);
        public void Heading(string title, string? note = null)
        {
            panel.Children.Add(new TextBlock { Text = title, Style = Style("Section") });
            if (note != null) panel.Children.Add(new TextBlock { Text = note, Style = Style("Note") });
        }

        void Row(string name, FrameworkElement input)
        {
            AutomationProperties.SetName(input, name);
            var row = new Grid { Style = Style("Row"), MinHeight = 30 };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(205) });
            row.ColumnDefinitions.Add(new());
            row.Children.Add(new TextBlock { Text = name, Style = Style("Label"), TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(input, 1);
            row.Children.Add(input);
            panel.Children.Add(row);
        }

        public void Switch(string name, bool value, Action<bool> change)
        {
            var box = new CheckBox { Content = name, IsChecked = value, Style = Style("SettingSwitch"), Margin = new Thickness(0,5,0,6) };
            box.Checked += (_, _) => change(true);
            box.Unchecked += (_, _) => change(false);
            panel.Children.Add(box);
        }

        public void Number(string name, int value, int min, int max, int step, Action<int> change, string unit = " px")
        {
            var slider = new Slider { Style = Style("FlatSlider"), Minimum = min, Maximum = max, TickFrequency = step,
                IsSnapToTickEnabled = true, Value = Math.Clamp(value, min, max), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(slider, name);
            var amount = new TextBlock { Width = 65, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            void Update() { amount.Text = $"{slider.Value:0}{unit}"; change((int)slider.Value); }
            slider.ValueChanged += (_, _) => Update();
            Update();
            DockPanel.SetDock(amount, Dock.Right);
            Row(name, new DockPanel { Children = { amount, slider } });
        }

        public void Choose<T>(string name, T value, Action<T> change, params (T Key, string Text)[] items)
        {
            var menu = new ComboBox { Style = Style("Choices"), ItemsSource = items.Select(i => i.Text).ToArray(), Height = 34 };
            menu.SelectionChanged += (_, _) =>
            {
                if (menu.SelectedIndex >= 0) change(items[menu.SelectedIndex].Key);
            };
            menu.SelectedIndex = Math.Max(0, Array.FindIndex(items, i => Equals(i.Key, value)));
            Row(name, menu);
        }

        public void Theme(string value, Action<string> change)
        {
            var sample = new Border { Padding = new Thickness(14,10,14,10), CornerRadius = new CornerRadius(10), Margin = new Thickness(0,2,0,14) };
            var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
            var swatches = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(swatches, Dock.Right);
            sample.Child = new DockPanel { Children = { swatches, title } };
            (string Key, string Label)[] themes = [("", "Follow DeskShell"), .. ThemeManager.PresetNames.Where(t => t.Key != "windows")];
            Choose("Colour theme", value, key =>
            {
                change(key);
                var p = ThemeManager.AppPalette(key);
                sample.Background = new SolidColorBrush(p.Background);
                title.Foreground = new SolidColorBrush(p.Text);
                title.Text = key == "" ? "DeskShell" : themes.First(t => t.Key == key).Label;
                swatches.Children.Clear();
                foreach (var colour in new[] { p.Card, p.Raised, p.TextDim, p.Text, p.Accent })
                    swatches.Children.Add(new Border { Background = new SolidColorBrush(colour), Width = 30, Height = 22,
                        CornerRadius = new CornerRadius(5), Margin = new Thickness(4,0,0,0) });
            }, themes);
            panel.Children.Add(sample);
        }

        public void Reset(string label, Action reset)
        {
            var button = new Button { Style = Style("PillButton"), Content = label, HorizontalAlignment = HorizontalAlignment.Left,
                Tag = "\uE777", Margin = new Thickness(0,24,0,10) };
            button.Click += (_, _) => reset();
            panel.Children.Add(button);
        }
    }

    void LoadExplorer(ExplorerLayout style)
    {
        _explorer = style;
        ExplorerSidebar.IsChecked = style.Sidebar;
        ExplorerCommands.IsChecked = style.CommandBar;
        ExplorerStatus.IsChecked = style.StatusBar;
        ExplorerRowHeight.Value = style.RowHeight;
        ExplorerTileWidth.Value = style.TileWidth;
        ExplorerTheme.Children.Clear();
        new Options(ExplorerTheme).Theme(style.Palette, v => _explorer = _explorer with { Palette = v });
        ExplorerOptions.Children.Clear();
        var o = new Options(ExplorerOptions);
        o.Number("File name size in details", style.NameSize, 11, 18, 1, v => _explorer = _explorer with { NameSize = v });
        o.Number("Icon size in details", style.IconSize, 14, 30, 2, v => _explorer = _explorer with { IconSize = v });
        o.Number("Preview pane width", style.PanelWidth, 240, 480, 10, v => _explorer = _explorer with { PanelWidth = v });
        o.Switch("Show names under tiles", style.TileLabels, v => _explorer = _explorer with { TileLabels = v });
        o.Heading("Details columns");
        o.Switch("Date modified", style.Modified, v => _explorer = _explorer with { Modified = v });
        o.Switch("File type or search location", style.Type, v => _explorer = _explorer with { Type = v });
        o.Switch("File size", style.Size, v => _explorer = _explorer with { Size = v });
        o.Heading("Folders", "Folders with a saved view keep it. Automatic uses tiles for Pictures and Videos.");
        o.Choose("Default view", style.FolderView, v => _explorer = _explorer with { FolderView = v },
            ("auto","Automatic"), ("details","Details"), ("tiles","Tiles"));
        o.Choose("Starting folder", style.StartFolder, v => _explorer = _explorer with { StartFolder = v },
            ("home","Home"), ("desktop","Desktop"), ("documents","Documents"), ("downloads","Downloads"), ("pictures","Pictures"), ("videos","Videos"));
        o.Switch("Ctrl+T opens the current folder instead of the starting folder", style.DuplicateTab,
            v => _explorer = _explorer with { DuplicateTab = v });
        o.Heading("Home", "Set recent files to zero to hide them.");
        o.Switch("Show pinned folders", style.HomePins, v => _explorer = _explorer with { HomePins = v });
        o.Switch("Show drives", style.HomeDrives, v => _explorer = _explorer with { HomeDrives = v });
        o.Number("Recent files", style.RecentCount, 0, 40, 1, v => _explorer = _explorer with { RecentCount = v }, "");
        o.Reset("Reset Explorer layout", () => LoadExplorer(new()));
    }

    void LoadViewer(ViewerLayout style)
    {
        _viewer = style;
        ViewerOptions.Children.Clear();
        var o = new Options(ViewerOptions);
        o.Theme(style.Palette, v => _viewer = _viewer with { Palette = v });
        o.Choose("Photo background", style.Canvas, v => _viewer = _viewer with { Canvas = v },
            ("dark","Charcoal"), ("black","Black"), ("grey","Neutral grey"), ("white","White"), ("theme","Match theme"), ("check","Transparency grid"));
        o.Switch("Keep Viewer on top", style.AlwaysOnTop, v => _viewer = _viewer with { AlwaysOnTop = v });
        o.Heading("Gallery and filmstrip");
        o.Choose("Sort by", style.Sort, v => _viewer = _viewer with { Sort = v }, (0,"Name A–Z"), (1,"Name Z–A"), (2,"Newest"), (3,"Oldest"));
        o.Number("Gallery tile width", style.TileWidth, 130, 340, 2, v => _viewer = _viewer with { TileWidth = v });
        o.Switch("Show file names in the gallery", style.Labels, v => _viewer = _viewer with { Labels = v });
        o.Switch("Show the filmstrip when opening media", style.Filmstrip, v => _viewer = _viewer with { Filmstrip = v });
        o.Number("Filmstrip height", style.StripHeight, 36, 110, 2, v => _viewer = _viewer with { StripHeight = v });
        o.Heading("Photos and navigation");
        o.Choose("Initial zoom", style.Zoom, v => _viewer = _viewer with { Zoom = v }, ("fit","Fit window"), ("actual","Actual pixels"), ("small","Fit without enlarging"));
        o.Number("Mouse wheel zoom step", style.ZoomStep, 5, 50, 1, v => _viewer = _viewer with { ZoomStep = v }, "%");
        o.Switch("Keep pixel edges sharp when zooming", style.Pixelated, v => _viewer = _viewer with { Pixelated = v });
        o.Switch("Compare automatically when opening two photos", style.AutoCompare, v => _viewer = _viewer with { AutoCompare = v });
        o.Switch("Wrap from the last file to the first", style.Wrap, v => _viewer = _viewer with { Wrap = v });
        o.Number("Time per slide", style.SlideSeconds, 1, 30, 1, v => _viewer = _viewer with { SlideSeconds = v }, " sec");
        o.Heading("Playback");
        o.Switch("Play videos automatically", style.Autoplay, v => _viewer = _viewer with { Autoplay = v });
        o.Switch("Play animated images automatically", style.Animate, v => _viewer = _viewer with { Animate = v });
        o.Switch("Loop videos outside slideshows", style.Loop, v => _viewer = _viewer with { Loop = v });
        o.Number("Starting volume", style.Volume, 0, 100, 1, v => _viewer = _viewer with { Volume = v }, "%");
        o.Choose("Playback speed", style.Speed, v => _viewer = _viewer with { Speed = v },
            (100,"Normal"), (50,"0.5×"), (75,"0.75×"), (125,"1.25×"), (150,"1.5×"), (200,"2×"));
        o.Reset("Reset Viewer settings", () => LoadViewer(new()));
    }

    void LoadTasks(TaskManagerLayout style)
    {
        _tasks = style;
        TaskOptions.Children.Clear();
        var o = new Options(TaskOptions);
        o.Theme(style.Palette, v => _tasks = _tasks with { Palette = v });
        o.Choose("Starting page", style.StartPage, v => _tasks = _tasks with { StartPage = v },
            ("Processes","Processes"), ("Performance","Performance"), ("Startup","Startup apps"), ("Services","Services"));
        o.Choose("Refresh interval", style.Interval, v => _tasks = _tasks with { Interval = v },
            (1000,"1 second"), (500,"Half a second"), (2000,"2 seconds"), (5000,"5 seconds"));
        o.Switch("Keep Task Manager on top", style.AlwaysOnTop, v => _tasks = _tasks with { AlwaysOnTop = v });
        o.Heading("Processes", "Search includes hidden sections. Sorting falls back to name if its column is hidden.");
        o.Choose("Sort by", style.Sort, v => _tasks = _tasks with { Sort = v },
            ("Name","Name"), ("Cpu","CPU"), ("Memory","Memory"), ("Io","I/O"), ("Gpu","GPU"));
        o.Switch("Sort in descending order", style.Descending, v => _tasks = _tasks with { Descending = v });
        o.Switch("Show background processes", style.Background, v => _tasks = _tasks with { Background = v });
        o.Switch("Show Windows processes", style.System, v => _tasks = _tasks with { System = v });
        o.Switch("Show app icons", style.Icons, v => _tasks = _tasks with { Icons = v });
        o.Number("Row height", style.RowHeight, 26, 52, 2, v => _tasks = _tasks with { RowHeight = v });
        o.Switch("Show details on selection", style.Details, v => _tasks = _tasks with { Details = v });
        o.Number("Details pane width", style.DetailsWidth, 270, 440, 10, v => _tasks = _tasks with { DetailsWidth = v });
        o.Heading("Resource columns");
        o.Switch("CPU", style.Cpu, v => _tasks = _tasks with { Cpu = v });
        o.Switch("Memory", style.Memory, v => _tasks = _tasks with { Memory = v });
        o.Switch("I/O", style.Io, v => _tasks = _tasks with { Io = v });
        o.Switch("GPU", style.Gpu, v => _tasks = _tasks with { Gpu = v });
        o.Number("Heat map intensity", style.Heat, 0, 200, 5, v => _tasks = _tasks with { Heat = v }, "%");
        o.Heading("Performance graphs", "Each graph keeps 60 samples. Longer intervals show more history.");
        o.Switch("Show grid lines", style.GraphGrid, v => _tasks = _tasks with { GraphGrid = v });
        o.Number("Line thickness", style.GraphThickness, 1, 5, 1, v => _tasks = _tasks with { GraphThickness = v });
        o.Reset("Reset Task Manager settings", () => LoadTasks(new()));
    }
}
