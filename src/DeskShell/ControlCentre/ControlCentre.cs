using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DeskShell.Services;
using DeskShell.WindowManagement;

namespace DeskShell;

internal enum Tool { Style, Storage, Share, Privacy, Parking, Translate, Progress, Displays, Reliability, Tabs }

internal sealed partial class ControlCentre : Window
{
    internal static readonly string[] Titles = ["Customisation", "Storage visualiser", "Quick sharing", "Privacy mode",
        "Window parking", "Quick translation", "App progress", "Monitor controls", "Windows reliability", "Application tabs"];
    readonly StackPanel _page = new();
    readonly ScrollViewer _scroll;
    readonly List<Button> _nav = [];
    CancellationTokenSource _lifetime = new();
    Action? _leave;
    readonly TextBlock _message = Label("");
    internal ControlCentre()
    {
        Title = "DeskShell   /   Control centre";
        Width = 990; Height = 720; MinWidth = 780; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ThemeManager.Use(Resources);
        ThemeManager.FollowFrame(this);
        SetResourceReference(BackgroundProperty, "BgBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        var rail = new StackPanel { Width = 188 };
        rail.Children.Add(Label("Control centre", 20, true));
        rail.Children.Add(Label(App.Settings.CentreKey, 12));
        foreach (var tool in Enum.GetValues<Tool>())
        {
            var button = Btn(Titles[(int)tool], () => Navigate(tool));
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.MinHeight = 35;
            _nav.Add(button);
            rail.Children.Add(button);
        }
        var menu = new ScrollViewer { Content = rail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var pane = new DockPanel { Margin = new Thickness(22, 0, 0, 0) };
        DockPanel.SetDock(_message, Dock.Bottom);
        pane.Children.Add(_message);
        pane.Children.Add(_scroll = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = new DockPanel { Margin = new Thickness(20), Children = { menu, pane } };
        Closed += (_, _) => { Leave(); ThemeManager.Release(Resources); };
    }

    void Leave()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
        var cleanup = _leave;
        _leave = null;
        cleanup?.Invoke();
    }

    internal void Navigate(Tool tool, string? selection = null)
    {
        Leave();
        _lifetime = new();
        _page.Children.Clear();
        _scroll.ScrollToTop();
        Status("");
        for (int i = 0; i < _nav.Count; i++)
            _nav[i].Style = (Style)FindResource(i == (int)tool ? "AccentButton" : "PillButton");
        Add(Label(Titles[(int)tool], 25, true));
        try
        {
            switch (tool)
            {
                case Tool.Style: Customise(); break;
                case Tool.Storage: Storage(); break;
                case Tool.Share: Share(); break;
                case Tool.Privacy: Privacy(); break;
                case Tool.Parking: WindowList(false); break;
                case Tool.Translate: Translate(selection); break;
                case Tool.Progress: ProgressPage(); break;
                case Tool.Displays: Displays(); break;
                case Tool.Reliability: Reliability(); break;
                case Tool.Tabs: WindowList(true); break;
            }
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    void Status(string message) => _message.Text = message;
    void Add(params UIElement[] elements) { foreach (var e in elements) _page.Children.Add(e); }
    static TextBlock Label(string text, double size = 14, bool bold = false)
    {
        var label = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(3, 6, 8, 7),
            VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, bold ? "TextBrush" : "TextDimBrush");
        return label;
    }

    internal static Button Btn(string text, Action click, bool primary = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(2, 4, 6, 4), Padding = new Thickness(8, 0, 12, 0) };
        b.SetResourceReference(FrameworkElement.StyleProperty, primary ? "AccentButton" : "PillButton");
        b.Click += (_, _) => click();
        return b;
    }

    Button Run(string text, Func<CancellationToken, Task> work, bool primary = false)
    {
        var token = _lifetime.Token;
        Button b = null!;
        b = Btn(text, async () =>
        {
            if (token.IsCancellationRequested) return;
            b.IsEnabled = false;
            Status("");
            try { await work(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) Status(ex.Message); }
            finally { b.IsEnabled = true; }
        }, primary);
        return b;
    }

    static WrapPanel Row(params UIElement[] elements)
    {
        var panel = new WrapPanel();
        foreach (var e in elements) panel.Children.Add(e);
        return panel;
    }

    static TextBox Field(string text = "", double width = double.NaN, int lines = 1)
    {
        var box = new TextBox { Text = text, Width = width, MinLines = lines, MaxLines = Math.Max(lines, 8),
            AcceptsReturn = lines > 1, TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(2, 4, 6, 4) };
        box.SetResourceReference(FrameworkElement.StyleProperty, "Field");
        if (lines > 1) box.Height = 25 * lines + 12;
        return box;
    }

    static ComboBox Choose(IEnumerable<object> items, int index = 0, double width = 185)
    {
        var b = new ComboBox { ItemsSource = items, SelectedIndex = index, Width = width, Margin = new Thickness(2, 4, 6, 4) };
        b.SetResourceReference(FrameworkElement.StyleProperty, "Choices");
        return b;
    }

    static Border Card(params UIElement[] elements)
    {
        var stack = new StackPanel();
        foreach (var e in elements) stack.Children.Add(e);
        var box = new Border { CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 5, 8, 6),
            Padding = new Thickness(14, 10, 14, 10), Child = stack };
        box.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        return box;
    }
}

public partial class App
{
    ControlCentre? _centre;
    internal void OpenCentre(Tool tool = Tool.Style, string? selection = null)
    {
        if (Private) return;
        if (_centre == null)
        {
            _centre = new();
            _centre.Closed += (_, _) => _centre = null;
        }
        _centre.Navigate(tool, selection);
        _centre.Show();
        if (_centre.WindowState == WindowState.Minimized) _centre.WindowState = WindowState.Normal;
        _centre.Activate();
    }

    void RegisterCentreKeys(HotkeyManager keys)
    {
        void Bind(string key, Action action)
        {
            if (!string.IsNullOrWhiteSpace(key)) keys.Register(key, action);
        }
        Bind(Settings.CentreKey, () => OpenCentre());
        Bind(Settings.PrivacyKey, TogglePrivacy);
        Bind(Settings.ParkKey, () => Park(WmNative.GetForegroundWindow(), false));
        Bind(Settings.TranslateKey, TranslateSelection);
    }

    internal sealed record ProgressItem(nint Handle, string Name, int State, int Value)
    {
        // ManagedShell forwards the taskbar message's unsigned 16-bit fraction.
        internal static int Percent(int raw) => (int)Math.Round(Math.Clamp(raw, 0, ushort.MaxValue) * 100d / ushort.MaxValue);
        internal string Caption => State switch { 1 => "•••", 4 => "!", 8 => "Ⅱ", _ => $"{Value}%" };
    }
    internal static ProgressItem[] ProgressItems = [];
    internal static event Action? ProgressChanged;
    readonly DispatcherTimer _toolsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    internal readonly TabGroups TabGroups = new(System.IO.Path.Combine(DeskShell.Settings.Folder, "TabFrames"));
    void StartCentreServices()
    {
        TabGroups.Start();
        _toolsTimer.Tick += (_, _) =>
        {
            RefreshParking();
            var items = new List<ProgressItem>();
            foreach (var w in Shell.Tasks.GroupedWindows?.SourceCollection?.OfType<ManagedShell.WindowsTasks.ApplicationWindow>() ?? [])
            {
                int state = (int)w.ProgressState;
                if (state > 0 || w.ProgressValue > 0) items.Add(new(w.Handle, w.Title, state, ProgressItem.Percent(w.ProgressValue)));
            }
            if (ProgressItems.SequenceEqual(items)) return;
            ProgressItems = items.ToArray();
            ProgressChanged?.Invoke();
        };
        _toolsTimer.Start();
    }

    void StopCentreServices()
    {
        TabGroups.Stop();
        _toolsTimer.Stop();
        _centre?.Close();
        if (Private) TogglePrivacy();
        RestoreParked();
        foreach (var frame in Windows.OfType<TabFrame>().ToArray()) frame.CloseForRestart();
    }
}

internal sealed partial class ControlCentre
{
    void ProgressPage()
    {
        Add(Label("Live progress reported by apps to the Windows taskbar. The first active item also appears beside the notch clock."));
        var list = new StackPanel();
        Add(list);
        void Update()
        {
            list.Children.Clear();
            if (App.ProgressItems.Length == 0) list.Children.Add(Card(Label("No tasks reporting progress", 16, true)));
            foreach (var p in App.ProgressItems)
            {
                var bar = new ProgressBar { Height = 7, Value = p.Value, IsIndeterminate = p.State == 1 };
                bar.Foreground = p.State switch { 4 => Brushes.IndianRed, 8 => Brushes.Goldenrod, _ => ThemeManager.Brushes.Accent };
                list.Children.Add(Card(Label(p.Name, 15, true), bar, Row(Label(p.State switch
                {
                    1 => "Working", 4 => "Error", 8 => $"Paused   {p.Value}%", _ => p.Caption
                }), Btn("Switch to app", () => WmNative.Activate(p.Handle)))));
            }
        }
        App.ProgressChanged += Update;
        _leave += () => App.ProgressChanged -= Update;
        Update();
    }
}
