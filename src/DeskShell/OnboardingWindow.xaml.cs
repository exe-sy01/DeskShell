using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DeskShell;

/// <summary>Edits the startup draft before App publishes it or starts any shell services.</summary>
public partial class OnboardingWindow : Window
{
    readonly Settings _draft;
    readonly string _path;
    readonly StackPanel[] _pages;
    int _page;
    string _themeName = "";

    internal OnboardingWindow(Settings draft, string path)
    {
        _draft = draft;
        _path = path;
        InitializeComponent();
        _pages = [LayoutPage, ToolsPage, KeysPage, ReviewPage];
        DataContext = draft;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        SizeChanged += (_, _) => Sidebar.Visibility = ActualWidth >= 880 && ActualHeight >= 530
            ? Visibility.Visible : Visibility.Collapsed;
        SourceInitialized += (_, _) => UpdateTitleBar();
        (draft.ShowIsland ? draft.UseShellBar ? ShellBarChoice : draft.UseNotch ? Notch : Pill : NoTop).IsChecked = true;
        BuildThemes();
        ShowPage(0);
    }

    void BuildThemes()
    {
        var original = _draft.Theme;
        var custom = original.Colors.Count != 0 || original.WindowsAccent ||
                     !ThemeManager.PresetNames.Any(p => p.Key == original.Preset);
        if (custom) AddTheme("Saved", original, true);
        foreach (var (id, name) in ThemeManager.PresetNames)
            AddTheme(name, new ThemeSettings { Preset = id }, !custom && id == original.Preset);
    }

    void AddTheme(string name, ThemeSettings theme, bool selected)
    {
        var palette = ThemeManager.Resolve(theme);
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new Ellipse { Width = 11, Height = 11, Margin = new Thickness(0, 0, 6, 0),
            Fill = new SolidColorBrush(palette.Accent), Stroke = new SolidColorBrush(palette.Background) });
        label.Children.Add(new TextBlock { Text = name });
        var button = new RadioButton { Content = label, Style = (Style)FindResource("Choice") };
        AutomationProperties.SetName(button, name);
        button.Checked += (_, _) =>
        {
            _themeName = name;
            _draft.Theme = theme;
            ThemeManager.Preview(Resources, palette);
            UpdateTitleBar();
        };
        Themes.Children.Add(button);
        button.IsChecked = selected;
    }

    void UpdateTitleBar() => ThemeManager.ApplyFrame(new WindowInteropHelper(this).Handle, ThemeManager.Resolve(_draft.Theme));

    void LayoutChanged(object sender, RoutedEventArgs e)
    {
        _draft.ShowIsland = sender != NoTop;
        if (_draft.ShowIsland) _draft.IslandLook = sender == ShellBarChoice ? "shell" : sender == Notch ? "notch" : "pill";
        AllScreens.IsEnabled = Reserve.IsEnabled = _draft.ShowIsland;
        ShowLayoutTip();
    }

    void ShowLayoutTip()
    {
        (TipTitle.Text, Tip.Text) = !_draft.ShowIsland
            ? ("A clear top edge", "Use the Home shortcut to open your tiles and controls. You’ll choose that shortcut in step 3.")
            : _draft.UseShellBar
                ? ("Meet Shell", "Switch desktops, open apps and control music from the top bar. Hover over the clock to open Home.")
            : _draft.UseNotch
                ? ("Meet the notch", "Rest your pointer on the clock to open Home. Switch tabs to see your windows, music and notifications.")
                : ("Meet the island", "Scroll over the pill to move between pages for your apps, music and notifications.");
    }

    void ShowPage(int page)
    {
        _page = page;
        for (var i = 0; i < _pages.Length; i++)
        {
            _pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
            ((Border)Steps.Children[i]).SetResourceReference(Border.BackgroundProperty, i <= page ? "AccentBrush" : "EdgeBrush");
        }
        Problem.Text = "";
        PageScroll.ScrollToTop();
        Progress.Text = $"STEP {page + 1} OF {_pages.Length}";
        Back.Visibility = page == 0 ? Visibility.Collapsed : Visibility.Visible;
        var review = page == _pages.Length - 1;
        Next.Content = review ? "Enable DeskShell" : "Continue";
        Next.Tag = review ? "\uE73E" : "\uE72A";
        Next.IsDefault = !review;
        switch (page)
        {
            case 0:
                Heading.Text = "Set up your desktop";
                Intro.Text = "Preview your layout and colours. DeskShell stays off until you enable it.";
                ShowLayoutTip();
                break;
            case 1:
                Heading.Text = "Choose your tools";
                Intro.Text = "Turn off any controls you’d like Windows to keep.";
                TipTitle.Text = "Find apps and files";
                Tip.Text = "Use the drawer to find installed apps. With file search on, DeskShell also keeps a local index of file and folder names.";
                break;
            case 2:
                Heading.Text = "Set your shortcuts";
                Intro.Text = "Type a combination like Alt+Space or Ctrl+Shift+K in each field.";
                TipTitle.Text = "Keep a way back";
                Tip.Text = "The Quit shortcut closes DeskShell and brings back the Windows taskbar. You can also quit from the shell panel.";
                break;
            case 3:
                Heading.Text = "Review your setup";
                Intro.Text = "Enable DeskShell to save these settings and start it now.";
                TipTitle.Text = "Back to Windows";
                Tip.Text = $"Press {_draft.QuitHotkey} to quit DeskShell and restore the Windows taskbar.";
                Review();
                break;
        }
        if (IsLoaded) _pages[page].MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    void Review()
    {
        var top = !_draft.ShowIsland ? "No top bar" : _draft.UseShellBar ? "Shell" : _draft.UseNotch ? "Clock notch" : "Classic island";
        if (_draft.ShowIsland) top += _draft.IslandOnAllMonitors ? " on all monitors" : " on the main monitor";
        var bottom = _draft.ShowWindowsTaskbar ? "Windows taskbar visible" : "Windows taskbar hidden";
        var dock = _draft.ShowDock ? _draft.DockOnAllMonitors ? "dock on all monitors" : "dock on the main monitor" : "dock off";
        LayoutSummary.Text = $"{_themeName}  ·  {top}\n{bottom}, {dock}";
        if (!_draft.ShowIsland && !_draft.ShowDock && !_draft.ShowWindowsTaskbar)
            LayoutSummary.Text += "\nAll bars are hidden. Use your shortcuts to get around.";
        if (_draft.ShowDock && _draft.ShowWindowsTaskbar)
            LayoutSummary.Text += "\nThe dock and Windows taskbar may overlap at the bottom.";

        var tools = new List<string>();
        if (_draft.WinKeyOpensDrawer) tools.Add("Windows key");
        if (_draft.CustomAltTab) tools.Add("Alt+Tab");
        if (_draft.UseDeskShellTaskManager) tools.Add("Ctrl+Shift+Esc");
        if (_draft.UseDeskShellFiles) tools.Add(_draft.OpenAllFoldersInDeskShell ? "Win+E and all folders" : "Win+E");
        if (_draft.UseDeskShellTerminal) tools.Add("Terminal");
        ToolsSummary.Text = (tools.Count == 0 ? "Keep Windows controls" : string.Join("  ·  ", tools))
            + $"\nFile search {(_draft.FileSearch ? "on" : "off")}  ·  Game mode {(!_draft.GameMode ? "off" : _draft.GameModeDoNotDisturb ? "with Do Not Disturb" : "on")}";
        KeysSummary.Text = $"Home   {_draft.ShellHotkey}      Apps   {_draft.AppDrawerHotkey}\nQuit   {_draft.QuitHotkey}";
    }

    void GoBack(object sender, RoutedEventArgs e) => ShowPage(_page - 1);

    void ShortcutEdited(object sender, TextChangedEventArgs e) => Problem.Text = "";

    void GoNext(object sender, RoutedEventArgs e)
    {
        if (_pages[_page] == KeysPage && _draft.ShortcutProblem() is { } problem)
        {
            Problem.Text = problem;
            return;
        }
        if (_pages[_page] != ReviewPage)
        {
            ShowPage(_page + 1);
            return;
        }

        var previouslyCompleted = _draft.SetupCompleted;
        _draft.SetupCompleted = true;
        if (!_draft.TrySaveTo(_path))
        {
            _draft.SetupCompleted = previouslyCompleted;
            Problem.Text = "Couldn’t save settings.json. Check folder permissions and try again. DeskShell is still off.";
            return;
        }
        DialogResult = true;
    }
}
