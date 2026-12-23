using System.IO;
using System.Windows;
using DeskShell.Services;
using DeskShell.Tiles;
using DeskShell.WindowManagement;
using ManagedShell.AppBar;
using Microsoft.Win32;

namespace DeskShell.Desktop;

public partial class WidgetLibraryWindow : Window
{
    sealed record Choice(string Title, string Target, DesktopWindow? Window = null);
    sealed record Display(AppBarScreen Screen)
    {
        public override string ToString() => Screen.DeviceName.Replace(@"\\.\DISPLAY", "Display ");
    }
    readonly DesktopWidgets _widgets;

    internal WidgetLibraryWindow(DesktopWidgets widgets, string preferredMonitor)
    {
        InitializeComponent();
        ThemeManager.FollowFrame(this);
        _widgets = widgets;
        ThemeManager.Use(Resources);
        var displays = ZoneManager.ScreensLeftToRight().Select(s => new Display(s)).ToList();
        Monitor.ItemsSource = displays;
        Monitor.SelectedItem = displays.FirstOrDefault(d => d.Screen.DeviceName == preferredMonitor) ?? displays.FirstOrDefault();
        Kind.SelectedIndex = 0;
        Reload();
        widgets.Changed += Reload;
        Closed += (_, _) => { widgets.Changed -= Reload; ThemeManager.Release(Resources); };
        Activated += (_, _) => { if (Kind.SelectedIndex == 2) LoadChoices(); };
    }

    void Reload()
    {
        var id = (Saved.SelectedItem as WidgetLayout)?.Id;
        Saved.ItemsSource = _widgets.Items;
        Saved.SelectedItem = _widgets.Items.FirstOrDefault(i => i.Id == id);
        Empty.Visibility = _widgets.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RemoveButton.IsEnabled = Saved.SelectedItem != null;
    }
    void SavedChanged(object sender, RoutedEventArgs e) { if (RemoveButton != null) RemoveButton.IsEnabled = Saved.SelectedItem != null; }
    void KindChanged(object sender, RoutedEventArgs e)
    {
        TargetPane.Visibility = Kind.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        Choices.Visibility = Kind.SelectedIndex == 1 ? Visibility.Collapsed : Visibility.Visible;
        Interactive.Visibility = Kind.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = Kind.SelectedIndex == 2 ? "Interactive mode moves the app into the desktop widget. Release returns it to its previous position." : "";
        LoadChoices();
    }
    void LoadChoices()
    {
        var previous = Choices.SelectedItem as Choice;
        var list = Kind.SelectedIndex == 2 ? NamedWorkspaces.Windows().Select(w => new Choice(w.Label, w.Exe, w)).ToList()
            : TileFactory.Titles.OrderBy(t => t.Value).Select(t => new Choice(t.Value, t.Key)).ToList();
        Choices.ItemsSource = list;
        Choices.SelectedItem = list.FirstOrDefault(c => c == previous) ?? list.FirstOrDefault();
    }
    void BrowseFile(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Choose a file or app", DereferenceLinks = false };
        if (picker.ShowDialog(this) == true) Target.Text = picker.FileName;
    }
    static string? Dropped(IDataObject data)
    {
        if (data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) return files[0];
        return data.GetData(DataFormats.UnicodeText) is string text && Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" ? uri.AbsoluteUri : null;
    }
    void DragTarget(object sender, DragEventArgs e)
    {
        if (Dropped(e.Data) == null) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }
    void DropTarget(object sender, DragEventArgs e)
    {
        if (Dropped(e.Data) is not { } target) return;
        Kind.SelectedIndex = 1;
        Target.Text = target;
        Label.Clear();
        e.Handled = true;
    }
    void BrowseFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog();
        if (picker.ShowDialog(this) == true) Target.Text = picker.FolderName;
    }
    void Add(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Monitor.SelectedItem is not Display display) throw new InvalidOperationException("Choose a display.");
            string title;
            if (Kind.SelectedIndex == 1)
            {
                var value = Environment.ExpandEnvironmentVariables(Target.Text.Trim().Trim('"'));
                var url = Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http";
                if (!url && !File.Exists(value) && !Directory.Exists(value)) throw new InvalidOperationException("Choose an existing file, folder, or an http or https address.");
                if (!url) value = Path.GetFullPath(value);
                title = Label.Text.Trim();
                if (title.Length == 0) title = url ? uri!.Host : new DirectoryInfo(value).Name;
                _widgets.Add(WidgetKind.Target, title, value, null, display.Screen);
            }
            else
            {
                if (Choices.SelectedItem is not Choice choice) throw new InvalidOperationException("Choose a widget source.");
                title = choice.Window?.Title ?? choice.Title;
                _widgets.Add(choice.Window == null ? WidgetKind.Tile : WidgetKind.Window, title, choice.Target, choice.Window, display.Screen,
                    interactive: choice.Window != null && Interactive.IsChecked == true);
            }
            Status.Text = $"Added {title} to {display}.";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    void Remove(object sender, RoutedEventArgs e)
    {
        if (Saved.SelectedItem is not WidgetLayout item) return;
        try { _widgets.Remove(item); Status.Text = $"Removed {item.Title}."; }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
