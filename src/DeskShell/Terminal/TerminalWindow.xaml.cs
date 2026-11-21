using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using DeskShell.WindowManagement;

namespace DeskShell.Terminal;

/// <summary>A terminal window: tabs of shells, each drawn by its own <see cref="TerminalView"/>.</summary>
public partial class TerminalWindow : Window
{
    readonly ObservableCollection<TermTab> _tabs = new();
    TermTab? _tab;

    public TerminalView? ActiveView => _tab?.View;
    public int TabCount => _tabs.Count;

    public TerminalWindow()
    {
        ThemeManager.Use(Resources);
        InitializeComponent();
        var prefs = TerminalPrefs.Current;
        Width = Math.Max(MinWidth, prefs.Width);
        Height = Math.Max(MinHeight, prefs.Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (prefs.Maximized) WindowState = WindowState.Maximized;
        TabStrip.ItemsSource = _tabs;
        if (TerminalHost.IsElevated) AdminBadge.Visibility = Visibility.Visible;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var on = ThemeManager.IsDark ? 1 : 0;
            WmNative.DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); // frame follows the theme
            var round = 2;
            WmNative.DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int)); // rounded corners
            FitMaximized();
        };
        StateChanged += (_, _) => FitMaximized();
        SizeChanged += (_, _) => FitTabs();
        Activated += (_, _) => _tab?.View.WindowActivationChanged(true);
        Deactivated += (_, _) => _tab?.View.WindowActivationChanged(false);
        Closing += (_, _) => SavePlacement();
        Closed += (_, _) =>
        {
            ThemeManager.Changed -= OnThemeChanged;
            ThemeManager.Release(Resources);
            foreach (var tab in _tabs) tab.Session.Dispose();
        };
        ThemeManager.Changed += OnThemeChanged;
    }

    void OnThemeChanged()
    {
        foreach (var tab in _tabs) tab.View.ApplyTheme();
    }

    void FitMaximized()
    {
        if (WindowState == WindowState.Maximized)
        {
            var t = SystemParameters.WindowResizeBorderThickness;
            Root.Margin = new Thickness(t.Left + 1, t.Top + 1, t.Right + 1, t.Bottom + 1);
            MaximizeGlyph.Text = "";
        }
        else
        {
            Root.Margin = new Thickness(0);
            MaximizeGlyph.Text = "";
        }
    }

    void SavePlacement()
    {
        var prefs = TerminalPrefs.Current;
        prefs.Maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            prefs.Width = ActualWidth;
            prefs.Height = ActualHeight;
        }
        if (_tab != null) prefs.FontSize = _tab.View.FontSize;
        TerminalPrefs.Save();
    }

    // ---------- tabs ----------

    /// <summary>A new tab running <paramref name="profile"/> in <paramref name="folder"/> (your home folder if null).</summary>
    public void NewTab(Profile profile, string? folder)
    {
        var view = new TerminalView { FontSize = TerminalPrefs.Current.FontSize, Visibility = Visibility.Collapsed };
        var tab = new TermTab(new TerminalSession(profile, folder, 120, 30), view);
        Wire(tab);
        Views.Children.Add(view);
        _tabs.Add(tab);
        Activate(tab);
        FitTabs();
    }

    /// <summary>Connects a tab's view to its shell and to this window.</summary>
    void Wire(TermTab tab)
    {
        var view = tab.View;
        var session = tab.Session;
        view.Attach(session);
        view.ScrollChanged += () => { if (tab == _tab && tab.View == view) UpdateScrollbar(); };
        view.ZoomChanged += () =>
        {
            // every tab of the window follows the zoom
            foreach (var other in _tabs) other.View.FontSize = view.FontSize;
            TerminalPrefs.Current.FontSize = view.FontSize;
        };
        // cmd retitles itself for every command it runs: one refresh per burst, after the output
        var titlePending = 0;
        session.Term.TitleChanged += () =>
        {
            if (Interlocked.Exchange(ref titlePending, 1) == 0)
                Dispatcher.BeginInvoke(() =>
                {
                    Interlocked.Exchange(ref titlePending, 0);
                    tab.Refresh();
                }, System.Windows.Threading.DispatcherPriority.Background);
        };
        session.Exited += () => Dispatcher.BeginInvoke(() => { if (tab.Session == session) OnExited(tab); });
    }

    void Activate(TermTab tab)
    {
        if (_tab != null && _tab != tab)
        {
            _tab.IsActive = false;
            _tab.View.Visibility = Visibility.Collapsed;
        }
        _tab = tab;
        tab.IsActive = true;
        tab.View.Visibility = Visibility.Visible;
        UpdateTitle();
        UpdateScrollbar();
        if (FindBox.Visibility == Visibility.Visible) RunFind();
        Dispatcher.BeginInvoke(() => tab.View.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    void CloseTab(TermTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        tab.Session.Dispose();
        Views.Children.Remove(tab.View);
        _tabs.RemoveAt(index);
        if (_tabs.Count == 0)
        {
            _tab = null;
            Close();
            return;
        }
        if (tab == _tab)
        {
            _tab = null;
            Activate(_tabs[Math.Min(index, _tabs.Count - 1)]);
        }
        FitTabs();
        (Application.Current as TerminalApp)?.TrimSoon();
    }

    void OnExited(TermTab tab)
    {
        if (!_tabs.Contains(tab)) return;
        tab.Refresh();
        // a clean exit (typing "exit") closes the tab, like Windows Terminal; otherwise the output stays
        if (tab.Session.ExitCode == 0)
        {
            CloseTab(tab);
            return;
        }
        tab.Session.Note($"[{tab.Session.Profile.Name} ended with code {tab.Session.ExitCode}. Enter starts it again, Ctrl+W closes the tab.]");
    }

    /// <summary>Starts the tab's shell again (after it ended), in the same place.</summary>
    void Restart(TermTab tab)
    {
        var old = tab.Session;
        old.Dispose();
        var session = new TerminalSession(old.Profile, old.Term.WorkingDirectory ?? old.Folder, 120, 30);
        var view = new TerminalView { FontSize = tab.View.FontSize };
        var index = Views.Children.IndexOf(tab.View);
        Views.Children.Remove(tab.View);
        Views.Children.Insert(Math.Max(0, index), view);
        tab.Replace(session, view);
        Wire(tab);
        _tab = null;
        Activate(tab);
    }

    void FitTabs()
    {
        if (_tabs.Count == 0) return;
        // leave room for the badge, the new-tab buttons and the caption buttons
        var room = ActualWidth - 8 - 60 - 140 - (AdminBadge.Visibility == Visibility.Visible ? AdminBadge.ActualWidth + 8 : 0);
        var each = Math.Clamp(room / _tabs.Count - 4, 110, 220);
        foreach (var tab in _tabs) tab.MaxWidth = each;
    }

    void UpdateTitle()
    {
        var title = _tab?.Title ?? "Terminal";
        Title = TerminalHost.IsElevated ? "Administrator: " + title : title;
    }

    void UpdateScrollbar()
    {
        if (_tab == null) return;
        var view = _tab.View;
        Scroller.Maximum = view.ScrollbackCount;
        Scroller.ViewportSize = Math.Max(1, view.VisibleRows);
        Scroller.LargeChange = Math.Max(1, view.VisibleRows - 1);
        Scroller.Value = view.ScrollbackCount - view.Offset;
        Scroller.Visibility = view.ScrollbackCount > 0 ? Visibility.Visible : Visibility.Hidden;
    }

    void Scroller_Scroll(object sender, ScrollEventArgs e)
    {
        if (_tab == null) return;
        _tab.View.ScrollTo(_tab.View.ScrollbackCount - (int)Math.Round(e.NewValue));
    }

    // ---------- profiles ----------

    TermTab? TabOf(object sender) => (sender as FrameworkElement)?.DataContext as TermTab;

    void Tab_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (TabOf(sender) is { } tab) Activate(tab);
    }

    void Tab_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && TabOf(sender) is { } tab) CloseTab(tab);
    }

    void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (TabOf(sender) is { } tab) CloseTab(tab);
    }

    /// <summary>Where a new tab starts: the folder the current tab's shell is in, if it says.</summary>
    string? CurrentFolder => _tab?.Session.Term.WorkingDirectory is { } cwd && Directory.Exists(cwd) ? cwd : _tab?.Session.Folder;

    void NewTab_Click(object sender, RoutedEventArgs e)
    {
        // Shift+click: a new window
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) ((TerminalApp)Application.Current).OpenWindow(DefaultProfile, CurrentFolder, this);
        else NewTab(DefaultProfile, CurrentFolder);
    }

    static Profile DefaultProfile => Profile.Find(TerminalPrefs.Current.DefaultProfile);

    void Profiles_Click(object sender, RoutedEventArgs e)
    {
        var menu = ProfilesButton.ContextMenu!;
        menu.Items.Clear();
        var folder = CurrentFolder;
        foreach (var profile in Profile.All)
        {
            var p = profile;
            var item = new MenuItem { Header = p.Name, InputGestureText = p == DefaultProfile ? "Ctrl+T" : "" };
            item.Click += (_, _) => NewTab(p, folder);
            menu.Items.Add(item);
        }
        if (!TerminalHost.IsElevated)
        {
            menu.Items.Add(new Separator());
            var admins = Profile.All.Where(p => p.Id is "pwsh" or "powershell").Take(1).Concat(Profile.All.Where(p => p.Id == "cmd"));
            foreach (var profile in admins)
            {
                var p = profile;
                var item = new MenuItem { Header = p.Name + " as administrator" };
                item.Click += (_, _) => TerminalHost.Open(folder, p.Id, admin: true, useOwn: true);
                menu.Items.Add(item);
            }
        }
        menu.Items.Add(new Separator());
        var defaults = new MenuItem { Header = "Default for new tabs" };
        foreach (var profile in Profile.All)
        {
            var p = profile;
            var item = new MenuItem { Header = p.Name, IsCheckable = true, IsChecked = p == DefaultProfile };
            item.Click += (_, _) =>
            {
                TerminalPrefs.Current.DefaultProfile = p.Id;
                TerminalPrefs.Save();
            };
            defaults.Items.Add(item);
        }
        menu.Items.Add(defaults);
        var newWindow = new MenuItem { Header = "New window", InputGestureText = "Ctrl+Shift+N" };
        newWindow.Click += (_, _) => ((TerminalApp)Application.Current).OpenWindow(DefaultProfile, folder, this);
        menu.Items.Add(newWindow);
        menu.PlacementTarget = ProfilesButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // ---------- find ----------

    void ShowFind()
    {
        FindBox.Visibility = Visibility.Visible;
        FindText.Focus();
        FindText.SelectAll();
        RunFind();
    }

    void HideFind()
    {
        FindBox.Visibility = Visibility.Collapsed;
        _tab?.View.SetFind("");
        _tab?.View.ClearSelection();
        _tab?.View.Focus();
    }

    void RunFind()
    {
        if (_tab == null) return;
        var count = _tab.View.SetFind(FindText.Text);
        FindCount.Text = FindText.Text.Length == 0 ? "" : count == 0 ? "No results" : count == 1 ? "1 match" : $"{count} matches";
        if (count > 0) _tab.View.FindNext(backwards: true);
    }

    void FindText_TextChanged(object sender, TextChangedEventArgs e)
    {
        _tab?.View.ClearSelection();
        RunFind();
    }

    void FindText_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HideFind();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            _tab?.View.FindNext(backwards: !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            e.Handled = true;
        }
    }

    void FindPrevious_Click(object sender, RoutedEventArgs e) => _tab?.View.FindNext(backwards: true);
    void FindNext_Click(object sender, RoutedEventArgs e) => _tab?.View.FindNext(backwards: false);
    void FindClose_Click(object sender, RoutedEventArgs e) => HideFind();

    // ---------- keys ----------

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_tab == null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        var ctrl = mods.HasFlag(ModifierKeys.Control);
        var shift = mods.HasFlag(ModifierKeys.Shift);
        var alt = mods.HasFlag(ModifierKeys.Alt);
        // Full-screen apps (vim, less) and Linux shells use Ctrl+W, Ctrl+T and Ctrl+F themselves: there
        // only the Ctrl+Shift forms are DeskShell's.
        var appOwnsKeys = _tab.Session.Term.AltScreen || _tab.Session.Profile.IsWsl || _tab.Session.Profile.Id == "gitbash";

        void Handle(Action action)
        {
            e.Handled = true;
            action();
        }

        if (ctrl && !alt)
        {
            switch (key)
            {
                case Key.T when shift || !appOwnsKeys: Handle(() => NewTab(DefaultProfile, CurrentFolder)); return;
                case Key.W when shift || !appOwnsKeys: Handle(() => CloseTab(_tab)); return;
                case Key.F when shift || !appOwnsKeys: Handle(ShowFind); return;
                case Key.N when shift: Handle(() => ((TerminalApp)Application.Current).OpenWindow(DefaultProfile, CurrentFolder, this)); return;
                case Key.Tab:
                    Handle(() => Activate(_tabs[(_tabs.IndexOf(_tab) + (shift ? _tabs.Count - 1 : 1)) % _tabs.Count]));
                    return;
            }
        }
        // Ctrl+Alt+1…9: that tab
        if (ctrl && alt && key is >= Key.D1 and <= Key.D9)
        {
            var index = key - Key.D1;
            if (index < _tabs.Count) Handle(() => Activate(_tabs[index]));
            return;
        }
        if (key == Key.Escape && FindBox.Visibility == Visibility.Visible && !FindText.IsKeyboardFocusWithin)
        {
            Handle(HideFind);
            return;
        }
        if (key == Key.Enter && !ctrl && !alt && _tab.Session.HasExited && _tab.View.IsKeyboardFocusWithin)
        {
            Handle(() => Restart(_tab));
        }
    }

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    public sealed class TermTab : INotifyPropertyChanged
    {
        bool _isActive;
        double _maxWidth = 220;

        public TermTab(TerminalSession session, TerminalView view)
        {
            Session = session;
            View = view;
        }

        public TerminalSession Session { get; private set; }
        public TerminalView View { get; private set; }
        public string Glyph => Session.Profile.Glyph;
        public bool Exited => Session.HasExited;

        /// <summary>What the shell calls itself (its title), unless that's just the path of its program.</summary>
        public string Title
        {
            get
            {
                var title = Session.Term.Title.Trim();
                if (title.StartsWith("Administrator: ", StringComparison.Ordinal)) title = title["Administrator: ".Length..];
                if (title.Length == 0 || title.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || title.Contains("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase))
                    return Session.Profile.Name;
                return title;
            }
        }

        public string Tip => Session.Profile.Name + (Session.Term.Title.Length > 0 ? "\n" + Session.Term.Title : "");

        public bool IsActive
        {
            get => _isActive;
            set { _isActive = value; Changed(); }
        }

        public double MaxWidth
        {
            get => _maxWidth;
            set { _maxWidth = value; Changed(); }
        }

        public void Replace(TerminalSession session, TerminalView view)
        {
            Session = session;
            View = view;
            Refresh();
        }

        public void Refresh()
        {
            Changed(nameof(Title));
            Changed(nameof(Tip));
            Changed(nameof(Glyph));
            Changed(nameof(Exited));
            if (IsActive && Application.Current?.Windows.OfType<TerminalWindow>().FirstOrDefault(w => w._tab == this) is { } window) window.UpdateTitle();
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
