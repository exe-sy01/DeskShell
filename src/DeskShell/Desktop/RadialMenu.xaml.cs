using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DeskShell.WindowManagement;

namespace DeskShell.Desktop;

public partial class RadialMenu : Window
{
    readonly List<Button> _actions = [];
    Action? _choice;
    bool _closing;

    public RadialMenu((string Title, string Glyph, Action Run)[] actions)
    {
        InitializeComponent();
        ThemeManager.Use(Resources);
        for (int i = 0; i < actions.Length; i++)
        {
            var action = actions[i];
            double step = 2 * Math.PI / actions.Length, angle = -Math.PI / 2 + i * step;
            var sector = new Button { Tag = Sector(angle - step/2 + .012, angle + step/2 - .012),
                Template = (ControlTemplate)FindResource("Wedge"), Cursor = Cursors.Hand, FocusVisualStyle = null };
            var label = new StackPanel { Width = 94 };
            var glyph = new TextBlock { Style = (Style)FindResource("Icon"), Text = action.Glyph, FontSize = 22 };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            label.Children.Add(glyph);
            var title = new TextBlock { Text = action.Title, TextAlignment = TextAlignment.Center, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,3,0,0) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            label.Children.Add(title);
            var canvas = new Canvas { IsHitTestVisible = false };
            Canvas.SetLeft(label, 160 + 105 * Math.Cos(angle) - 47);
            Canvas.SetTop(label, 160 + 105 * Math.Sin(angle) - 20);
            canvas.Children.Add(label);
            sector.Content = canvas;
            AutomationProperties.SetName(sector, action.Title);
            sector.Click += (_, _) => { _choice = action.Run; Dismiss(); };
            Wheel.Children.Insert(Wheel.Children.Count - 1, sector);
            _actions.Add(sector);
        }
        PreviewKeyDown += (_, e) =>
        {
            int index = _actions.FindIndex(b => b.IsKeyboardFocused);
            if (e.Key == Key.Escape) Dismiss();
            else if (e.Key is Key.Left or Key.Up) _actions[(index <= 0 ? _actions.Count : index) - 1].Focus();
            else if (e.Key is Key.Right or Key.Down) _actions[(index + 1) % _actions.Count].Focus();
            else if (e.Key >= Key.D1 && (int)e.Key - (int)Key.D1 < actions.Length) { _choice = actions[e.Key - Key.D1].Run; Dismiss(); }
            else return;
            e.Handled = true;
        };
        Deactivated += (_, _) => Dismiss();
        Closed += (_, _) => { ThemeManager.Release(Resources); if (_choice != null) Dispatcher.BeginInvoke(_choice); };
    }
    static Geometry Sector(double a, double b)
    {
        static string Point(double angle, int radius) => string.Create(CultureInfo.InvariantCulture, $"{160 + radius * Math.Cos(angle):F3},{160 + radius * Math.Sin(angle):F3}");
        return Geometry.Parse($"M {Point(a,153)} A 153,153 0 0 1 {Point(b,153)} L {Point(b,50)} A 50,50 0 0 0 {Point(a,50)} Z");
    }
    public void Open()
    {
        var area = ZoneManager.ScreenAtCursor();
        WmNative.GetCursorPos(out var p);
        WmNative.GetDpiForMonitor(area.HMonitor, 0, out uint dpi, out _);
        int side = (int)Math.Round(320 * (dpi == 0 ? 1d : dpi / 96d));
        var bounds = area.WorkingArea;
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        void Position() => WmNative.SetWindowPos(hwnd, WmNative.HWND_TOPMOST,
            Math.Clamp(p.X - side/2, bounds.Left, Math.Max(bounds.Left, bounds.Right - side)),
            Math.Clamp(p.Y - side/2, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - side)), side, side, WmNative.SWP_NOACTIVATE);
        Position();
        Show();
        Position();
        Activate();
        _actions[0].Focus();
    }
    void CancelClick(object sender, RoutedEventArgs e) => Dismiss();
    public void Dismiss() { if (_closing) return; _closing = true; Close(); }
}
