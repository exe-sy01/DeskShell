using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using DeskShell.Services;
using Microsoft.Win32;

namespace DeskShell.Viewer;

// The drawing surface uses original pixels, even on a scaled display.
internal sealed class MarkupCanvas : Canvas
{
    readonly Stack<UIElement> _redo = [];
    Shape? _stroke;
    Point _origin;
    internal string Tool = "Pen";
    internal Brush Ink = Brushes.OrangeRed;
    internal double Size = 5;
    internal string Caption = "";
    internal event Action? Changed;

    internal MarkupCanvas(BitmapSource source)
    {
        Width = source.PixelWidth;
        Height = source.PixelHeight;
        Background = new ImageBrush(source) { Stretch = Stretch.Fill };
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        MouseLeftButtonDown += (_, e) =>
        {
            Start(e.GetPosition(this));
            if (_stroke != null) CaptureMouse();
        };
        MouseMove += (_, e) => { if (IsMouseCaptured) DrawTo(e.GetPosition(this)); };
        MouseLeftButtonUp += (_, e) => { DrawTo(e.GetPosition(this)); ReleaseMouseCapture(); };
        LostMouseCapture += (_, _) => _stroke = null;
    }

    internal void Start(Point p)
    {
        _origin = p;
        _stroke = null;
        if (Tool == "Text")
        {
            if (string.IsNullOrWhiteSpace(Caption)) return;
            var label = new TextBlock { Text = Caption, Foreground = Ink, FontSize = Size * 5 + 9,
                FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxWidth = Math.Max(1, Width - p.X) };
            SetLeft(label, p.X);
            SetTop(label, p.Y);
            Children.Add(label);
        }
        else
        {
            _stroke = Tool switch
            {
                "Box" => new Rectangle(), "Ellipse" => new Ellipse(),
                "Line" => new Line { X1 = p.X, Y1 = p.Y },
                _ => new Polyline { Points = { p } }
            };
            _stroke.Stroke = Ink;
            _stroke.StrokeThickness = Size * (Tool == "Highlighter" ? 5 : 1);
            _stroke.Opacity = Tool == "Highlighter" ? .38 : 1;
            _stroke.StrokeStartLineCap = _stroke.StrokeEndLineCap = PenLineCap.Round;
            _stroke.StrokeLineJoin = PenLineJoin.Round;
            Children.Add(_stroke);
            DrawTo(p);
        }
        _redo.Clear();
        Changed?.Invoke();
    }

    internal void DrawTo(Point p)
    {
        switch (_stroke)
        {
            case null: break;
            case Polyline path: path.Points.Add(p); break;
            case Line line: line.X2 = p.X; line.Y2 = p.Y; break;
            default:
                var bounds = new Rect(_origin, p);
                SetLeft(_stroke, bounds.Left);
                SetTop(_stroke, bounds.Top);
                _stroke.Width = bounds.Width;
                _stroke.Height = bounds.Height;
                break;
        }
    }

    internal bool CanRedo => _redo.Count > 0;
    internal void Step(bool redo)
    {
        _stroke = null;
        if (redo && CanRedo) Children.Add(_redo.Pop());
        else if (!redo && Children.Count != 0)
        {
            _redo.Push(Children[Children.Count - 1]);
            Children.RemoveAt(Children.Count - 1);
        }
        Changed?.Invoke();
    }

    internal BitmapSource Flatten()
    {
        UpdateLayout();
        var result = new RenderTargetBitmap((int)Width, (int)Height, 96, 96, PixelFormats.Pbgra32);
        result.Render(this);
        result.Freeze();
        return result;
    }
}

internal sealed class AnnotationWindow : Window
{
    internal static Button ActionButton(Panel row, string name, string icon, Action action, bool accent = false)
    {
        var b = new Button { Content = name, Tag = icon, Margin = new Thickness(3),
            Style = (Style)Application.Current.FindResource(accent ? "AccentButton" : "PillButton") };
        b.Click += (_, _) => action();
        row.Children.Add(b);
        return b;
    }

    internal AnnotationWindow(BitmapSource image)
    {
        Title = "DeskShell Viewer  ·  Annotate a copy";
        ThemeManager.FollowFrame(this);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = 1040; Height = 720; MinWidth = 530; MinHeight = 400;
        SetResourceReference(BackgroundProperty, "CardBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        var layout = new DockPanel { Margin = new Thickness(12) };
        Content = layout;
        var tools = new WrapPanel();
        var footer = new WrapPanel { Margin = new Thickness(0,8,0,0) };
        DockPanel.SetDock(tools, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(tools);
        layout.Children.Add(footer);
        var board = new MarkupCanvas(image);
        layout.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(24,24,26)),
            Padding = new Thickness(8), Child = new Viewbox { Child = board } });
        var caption = new TextBox { Width = 240, Height = 30, Margin = new Thickness(4),
            Style = (Style)FindResource("SearchBox"), Tag = "Type, then click the image",
            Visibility = Visibility.Collapsed, ToolTip = "Type a label, then click the picture to place it",
            VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 400 };
        caption.TextChanged += (_, _) => board.Caption = caption.Text;
        var picks = new List<Button>();
        foreach (var (name, glyph) in new[] { ("Pen","\uED63"), ("Highlighter","\uE7E6"), ("Line","\uE738"),
                     ("Box","\uE739"), ("Ellipse","\uEA3A"), ("Text","\uE8D2") })
        {
            picks.Add(ActionButton(tools, name, glyph, () =>
            {
                board.Tool = name;
                foreach (var button in picks)
                    button.Style = (Style)FindResource(Equals(button.Content, name) ? "AccentButton" : "PillButton");
                caption.Visibility = name == "Text" ? Visibility.Visible : Visibility.Collapsed;
                if (name == "Text") caption.Focus();
            }, name == "Pen"));
        }
        var colours = new ComboBox { Width = 90, Height = 32, Margin = new Thickness(6,3,6,3),
            Style = (Style)FindResource("Choices"), ToolTip = "Ink colour" };
        foreach (var brush in new[] { Brushes.OrangeRed, Brushes.Gold, Brushes.DeepSkyBlue, Brushes.LimeGreen,
                     Brushes.HotPink, Brushes.White, Brushes.Black })
            colours.Items.Add(new Border { Background = brush, Width = 38, Height = 14, CornerRadius = new CornerRadius(4) });
        colours.SelectionChanged += (_, _) => board.Ink = ((Border)colours.SelectedItem).Background;
        colours.SelectedIndex = 0;
        tools.Children.Add(colours);
        var width = new Slider { Minimum = 1, Maximum = 28, Value = 5, Width = 110, VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)FindResource("FlatSlider"),
            Margin = new Thickness(8), ToolTip = "Stroke width and text size", AutoToolTipPlacement = AutoToolTipPlacement.TopLeft };
        width.ValueChanged += (_, _) => board.Size = width.Value;
        tools.Children.Add(width);
        tools.Children.Add(caption);
        tools.Margin = new Thickness(0,0,0,8);

        var undo = ActionButton(footer, "Undo", "\uE7A7", () => board.Step(false));
        var redo = ActionButton(footer, "Redo", "\uE7A6", () => board.Step(true));
        undo.IsEnabled = redo.IsEnabled = false;
        board.Changed += () => { undo.IsEnabled = board.Children.Count > 0; redo.IsEnabled = board.CanRedo; };
        var status = new TextBlock { Text = $"{image.PixelWidth} × {image.PixelHeight}", VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12,0,0,0), TextWrapping = TextWrapping.Wrap };
        ActionButton(footer, "Copy", "\uE8C8", () =>
        {
            try { Clipboard.SetImage(board.Flatten()); status.Text = "Copied"; }
            catch (Exception ex) { status.Text = ex.Message; }
        });
        ActionButton(footer, "Save copy", "\uE74E", () =>
        {
            var dialog = new SaveFileDialog { Filter = "PNG image|*.png", FileName = $"Markup-{DateTime.Now:yyyyMMdd-HHmmss}.png",
                OverwritePrompt = false };
            if (dialog.ShowDialog(this) != true) return;
            try { Services.Clip.FromPicture(board.Flatten()).WritePicture(dialog.FileName); status.Text = "Copy saved"; }
            catch (Exception ex) { status.Text = ex.Message; }
        }, true);
        footer.Children.Add(status);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Z or Key.Y && !caption.IsKeyboardFocused)
            {
                board.Step(e.Key == Key.Y);
                e.Handled = true;
            }
        };
    }
}
