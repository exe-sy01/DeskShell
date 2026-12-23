using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskShell.Services;
using DeskShell.Tiles;
using DeskShell.WindowManagement;
using Rectangle = System.Drawing.Rectangle;
using static DeskShell.WindowManagement.WmNative;

namespace DeskShell.Desktop;

internal sealed class WidgetHost : IDisposable
{
    [DllImport("user32.dll")] static extern bool ScreenToClient(nint hwnd, ref POINT p);
    [DllImport("user32.dll")] internal static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern nint GetParent(nint hwnd);
    readonly HwndSource _source;
    readonly nint _parent;
    readonly TileBase? _tile;
    readonly WindowPreview? _preview;
    readonly EmbeddedWindow? _embed;
    readonly DesktopWindow? _target;
    readonly TextBlock? _status;
    DesktopWindow? _failed;
    Rectangle _bounds;
    bool _dragging, _active;
    internal nint Handle => _source.IsDisposed ? 0 : _source.Handle;
    internal void Restack() => _embed?.Fit(_bounds.Width, _bounds.Height);
    internal void PrimePreview() => _preview?.Prime();
    internal bool AttachedTo(nint parent) => parent != 0 && parent == _parent && Handle != 0 && GetParent(Handle) == parent;

    public WidgetHost(nint parent, WidgetLayout item, Func<string, TileBase?> factory, Action<Guid, Rectangle> save,
        string directory, Action<Guid> toggleMode)
    {
        _parent = parent;
        var root = new Grid { ClipToBounds = true, UseLayoutRounding = true };
        root.SetResourceReference(Panel.BackgroundProperty, "CardBrush");
        root.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        root.SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
        root.RowDefinitions.Add(new RowDefinition());
        var label = new TextBlock { Text = item.Title, Margin = new Thickness(10,0,25,0), FontWeight = FontWeights.SemiBold,
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        root.Children.Add(label);
        var grip = new TextBlock { Text = "⠿", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,3,10,0) };
        grip.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
        root.Children.Add(grip);
        var move = ThumbFor("Move widget", Cursors.SizeAll);
        root.Children.Add(move);

        FrameworkElement body;
        if (item.Kind == WidgetKind.Window && item.Source != null)
        {
            var lease = new EmbeddedWindow(directory, item.Id);
            lease.Recover();
            var mode = new Button { Content = item.Interactive ? "Release" : "Use here", Height = 22, Padding = new Thickness(8,0,8,0),
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,0,24,0),
                Style = (Style)Application.Current.FindResource("PillButton"),
                ToolTip = item.Interactive ? "Return the app to its original window" : "Use the app directly inside this widget" };
            label.Margin = new Thickness(10, 0, 100, 0);
            mode.Click += (_, _) => mode.Dispatcher.BeginInvoke(() =>
            {
                try { toggleMode(item.Id); }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Window widget"); }
            });
            root.Children.Add(mode);
            if (item.Interactive)
            {
                _target = item.Source;
                _embed = lease;
                body = _status = new TextBlock { Margin = new Thickness(14), TextWrapping = TextWrapping.Wrap };
            }
            else body = _preview = new WindowPreview(item.Source);
        }
        else if (item.Kind == WidgetKind.Tile && factory(item.Target) is { } tile) body = _tile = tile;
        else if (item.Kind == WidgetKind.Target) body = Target(item);
        else body = new TextBlock { Text = "Widget source unavailable", Margin = new Thickness(12) };
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        var corner = new TextBlock { Text = "◢", FontSize = 12, Opacity = .65, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        Grid.SetRow(corner, 1);
        root.Children.Add(corner);
        var resize = ThumbFor("Resize widget", Cursors.SizeNWSE);
        resize.Width = resize.Height = 20;
        resize.HorizontalAlignment = HorizontalAlignment.Right;
        resize.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetRow(resize, 1);
        root.Children.Add(resize);
        var frame = new Border { BorderThickness = new Thickness(1), Child = root };
        frame.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
        // Create as WS_CHILD from the outset. It can never appear briefly as an app window.
        _source = new HwndSource(new HwndSourceParameters("DeskShell desktop widget · " + item.Title)
        {
            ParentWindow = parent, WindowStyle = 0x40000000 | 0x04000000 | 0x02000000, Width = 1, Height = 1
        });
        try
        {
            _source.SizeToContent = SizeToContent.Manual;
            _source.RootVisual = frame;
            if (_embed != null) _source.AddHook(BeforeDestroy);
            AttachDrag(move, false);
            AttachDrag(resize, true);
        }
        catch { Dispose(); throw; }

        void AttachDrag(Thumb thumb, bool sizing)
        {
            Rectangle original = default;
            POINT start = default;
            thumb.DragStarted += (_, _) => { original = _bounds; GetCursorPos(out start); _dragging = true; };
            thumb.DragDelta += (_, _) =>
            {
                if (!GetCursorPos(out var p)) return;
                int dx = p.X - start.X, dy = p.Y - start.Y;
                Move(sizing ? new Rectangle(original.X, original.Y, Math.Max(150, original.Width + dx), Math.Max(95, original.Height + dy))
                    : new Rectangle(original.X + dx, original.Y + dy, original.Width, original.Height));
            };
            thumb.DragCompleted += (_, e) => { _dragging = false; if (e.Canceled) Move(original); else save(item.Id, _bounds); };
        }
    }

    nint BeforeDestroy(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 2) // WM_DESTROY arrives while the child windows still exist.
        {
            try { _embed?.Release(); }
            catch (Exception ex) { Log.Error("Releasing desktop app before host destruction", ex); }
        }
        return 0;
    }

    static Thumb ThumbFor(string tip, Cursor cursor)
    {
        var element = new FrameworkElementFactory(typeof(Border));
        element.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        return new Thumb { ToolTip = tip, Cursor = cursor, Template = new ControlTemplate(typeof(Thumb)) { VisualTree = element } };
    }

    static FrameworkElement Target(WidgetLayout item)
    {
        var isUrl = Uri.TryCreate(item.Target, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http";
        var open = new Button { Style = (Style)Application.Current.FindResource("GhostButton"), Width = double.NaN, Height = double.NaN,
            ToolTip = item.Target, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        System.Windows.Automation.AutomationProperties.SetName(open, "Open " + item.Title);
        if (!isUrl && File.Exists(item.Target) && Path.GetExtension(item.Target).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff")
        {
            try
            {
                var bitmap = new BitmapImage();
                using var input = File.OpenRead(item.Target);
                bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = 720;
                bitmap.StreamSource = input; bitmap.EndInit(); bitmap.Freeze();
                open.Content = new Image { Source = bitmap, Stretch = Stretch.Uniform };
            }
            catch (Exception ex) { Log.Error("Widget image unavailable", ex); }
        }
        if (open.Content == null)
        {
            var stack = new StackPanel { Margin = new Thickness(14) };
            var icon = new TextBlock { Text = isUrl ? "" : Directory.Exists(item.Target) ? "" : "",
                Style = (Style)Application.Current.FindResource("Icon"), FontSize = 30 };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            stack.Children.Add(icon);
            stack.Children.Add(new TextBlock { Text = isUrl ? uri!.Host : Path.GetFileName(item.Target), Margin = new Thickness(0,8,0,0),
                TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center });
            open.Content = stack;
        }
        open.Click += (_, _) =>
        {
            if (!isUrl && !File.Exists(item.Target) && !Directory.Exists(item.Target)) { MessageBox.Show("The widget target has moved or is unavailable.", item.Title); return; }
            if (Directory.Exists(item.Target)) App.Instance.OpenFolder(item.Target);
            else ToolsMenu.Run(item.Target);
        };
        return open;
    }

    void Move(Rectangle rect)
    {
        var p = new POINT { X = rect.X, Y = rect.Y };
        if (ScreenToClient(_parent, ref p) && SetWindowPos(Handle, 0, p.X, p.Y, rect.Width, rect.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW))
        {
            _bounds = rect;
            _embed?.Fit(rect.Width, rect.Height);
        }
    }

    public void Sync(Rectangle rect)
    {
        if (!_dragging && _bounds != rect) Move(rect);
        if (_embed != null)
        {
            if (_embed.Attached()) { _embed.Fit(_bounds.Width, _bounds.Height); return; }
            var target = WindowPreview.Match(_target!);
            if (target == null) { _failed = null; _status!.Text = "Waiting for the selected app window."; return; }
            if (target == _failed) return;
            try
            {
                _embed.Attach(Handle, target);
                _embed.Fit(_bounds.Width, _bounds.Height);
                _status!.Text = "";
                _failed = null;
            }
            catch (Exception ex)
            {
                Log.Error($"Could not embed {target.Exe}", ex);
                _embed.Release();
                _failed = target;
                _status!.Text = $"This window could not be embedded. {ex.Message} Choose Release to use its preview.";
            }
            return;
        }
        if (_tile == null && _preview == null) return;
        bool exposed = !GameMode.Active && new[] { (.5,.5), (.1,.1), (.9,.1), (.1,.9), (.9,.9) }.Any(pos =>
            WindowFromPoint(new POINT { X = _bounds.X + (int)(_bounds.Width * pos.Item1), Y = _bounds.Y + (int)(_bounds.Height * pos.Item2) }) == Handle);
        if (exposed != _active)
        {
            _active = exposed;
            if (exposed) _tile?.OnOpened(); else _tile?.OnClosed();
        }
        _preview?.Observe(exposed);
    }

    public void Dispose()
    {
        _embed?.Release();
        _tile?.OnClosed();
        _preview?.Dispose();
        if (!_source.IsDisposed) _source.Dispose();
    }
}
