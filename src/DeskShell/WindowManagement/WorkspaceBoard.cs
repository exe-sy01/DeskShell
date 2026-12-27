using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskShell.Notch;
using DeskShell.Services;
using static DeskShell.WindowManagement.WmNative;
using Entry = DeskShell.Services.WorkspaceWindows.Entry;

namespace DeskShell.WindowManagement;

/// <summary>Browse a desktop without switching. DWM draws only the visible page of previews.</summary>
internal sealed class WorkspaceBoard : Grid, IDisposable
{
    readonly nint _hwnd;
    readonly Window _host;
    readonly Action _close;
    readonly WorkspaceWindows _windows = new();
    readonly Func<List<Entry>> _scan;
    internal int PreviewCount => _thumbs.Count;
    readonly DispatcherTimer _poll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(900) };
    readonly Dictionary<Guid, Border> _targets = [];
    readonly List<(Entry Item, Border Root)> _cards = [];
    readonly List<(Border Slot, nint Thumb)> _thumbs = [];
    readonly Dictionary<nint, TextBlock> _titles = [];
    readonly TextBlock _status = UI.Label("", 13, brush: UI.Dim);
    readonly Border _ghost = new() { Width = 192, Height = 120, Background = UI.Raised, CornerRadius = new CornerRadius(12),
        BorderThickness = new Thickness(2), BorderBrush = UI.Accent, Visibility = Visibility.Hidden, IsHitTestVisible = false };
    readonly Canvas _overlay = new() { IsHitTestVisible = false };
    List<Entry> _entries = [];
    Guid _browse;
    int _offset, _page, _selected, _capacity, _slots = 1;
    Entry? _pressed;
    Point _down;
    bool _dragging, _disposed, _fromStrip;
    nint _dragThumb;
    const string Hint = "Drag a window to a workspace    ·    Click to focus    ·    Esc to leave";

    internal WorkspaceBoard(nint hwnd, Window host, Action close, Func<List<Entry>>? scan = null)
    {
        _scan = scan ?? _windows.Scan;
        _hwnd = hwnd;
        _host = host;
        _close = close;
        Background = UI.Background;
        Margin = new Thickness(28, 12, 28, 10);
        _overlay.Children.Add(_ghost);
        _status.Text = Hint;
        _poll.Tick += (_, _) => Refresh();
        SizeChanged += (_, _) => { if (!_disposed) { Cancel(); Build(); } };
        LayoutUpdated += Paint;
        MouseMove += (_, e) => { if (_pressed != null && e.LeftButton == MouseButtonState.Pressed) Track(e.GetPosition(this)); };
        MouseLeftButtonUp += (_, e) => { if (_pressed != null) { e.Handled = true; Release(e.GetPosition(this)); } };
        LostMouseCapture += (_, _) => { if (_pressed != null && !IsMouseCaptured) Cancel(); };
        MouseWheel += (_, e) =>
        {
            if (RowDefinitions.Count < 2) return;
            var direction = -Math.Sign(e.Delta);
            if (_dragging || e.GetPosition(this).Y <= RowDefinitions[0].ActualHeight + RowDefinitions[1].ActualHeight)
                ScrollStrip(direction);
            else ChangePage(direction);
            e.Handled = true;
        };
        DesktopSwitcher.Listen(DesktopChanged);
        _poll.Start();
    }

    void DesktopChanged()
    {
        if (_disposed) return;
        Cancel();
        var ids = DesktopSwitcher.Ids;
        if (!ids.Contains(_browse))
        {
            _browse = ids.ElementAtOrDefault(Math.Max(0, DesktopSwitcher.Current));
            _offset = Math.Max(0, DesktopSwitcher.Current - 1);
            _page = _selected = 0;
        }
        Refresh(true);
    }

    void Refresh(bool force = false)
    {
        if (_disposed || _pressed != null) return;
        if (App.SensitiveHidden || GameMode.Active) { _close(); return; }
        var next = _scan();
        if (!force && next.Count == _entries.Count && next.Zip(_entries).All(pair =>
            pair.First.Handle == pair.Second.Handle && pair.First.Pid == pair.Second.Pid &&
            pair.First.Desktop == pair.Second.Desktop && pair.First.Minimized == pair.Second.Minimized))
        {
            // Music players and editors often change titles. Keep their DWM registrations alive.
            foreach (var entry in next)
                if (_titles.TryGetValue(entry.Handle, out var text) && text.Text != entry.Title)
                {
                    text.Text = entry.Title;
                    AutomationProperties.SetName(_cards.First(x => x.Item.Handle == entry.Handle).Root, entry.Title);
                }
            _entries = next;
            return;
        }
        var selected = _cards.ElementAtOrDefault(_selected).Item?.Handle;
        _entries = next;
        Build();
        var index = _cards.FindIndex(c => c.Item.Handle == selected);
        if (index >= 0) Select(index);
    }

    static DockPanel Heading(string title, params Button[] actions)
    {
        var row = new DockPanel { Margin = new Thickness(6, 0, 6, 0) };
        foreach (var button in actions.Reverse())
        {
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
        }
        row.Children.Add(UI.Label(title, 21, true, font: UI.Display));
        return row;
    }

    void Put(FrameworkElement child, int row)
    {
        SetRow(child, row);
        Children.Add(child);
    }

    void Build()
    {
        if (_disposed || ActualWidth < 200 || ActualHeight < 200) return;
        ClearPreviews();
        Children.Clear();
        _targets.Clear();
        _cards.Clear();
        _titles.Clear();
        RowDefinitions.Clear();
        double stripHeight = Math.Clamp(ActualHeight * .21, 100, 220);
        foreach (double height in new[] { 66, stripHeight, 62, -1, 44 })
            RowDefinitions.Add(new RowDefinition { Height = height < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(height) });
        var ids = DesktopSwitcher.Ids;
        _slots = Math.Clamp((int)(ActualWidth / 210), 2, 8);
        _offset = Math.Clamp(_offset, 0, Math.Max(0, ids.Length - _slots));
        var tools = new List<Button>();
        if (ids.Length > _slots)
        {
            tools.Add(UI.Round("\uE76B", 32, () => ScrollStrip(-1), "Previous workspaces"));
            tools.Add(UI.Round("\uE76C", 32, () => ScrollStrip(1), "Next workspaces"));
        }
        tools.Add(UI.Pill("New desktop", () => { _close(); DesktopSwitcher.Create(); }, "\uE710"));
        tools.Add(UI.Round("\uE711", 32, _close, "Close overview"));
        Put(Heading("Workspaces", tools.ToArray()), 0);
        var strip = new UniformGrid { Rows = 1, HorizontalAlignment = HorizontalAlignment.Center,
            Width = Math.Min(ActualWidth, Math.Min(ids.Length, _slots) * 350) };
        for (var i = _offset; i < Math.Min(ids.Length, _offset + _slots); i++) strip.Children.Add(Target(ids[i], i));
        Put(strip, 1);

        var shown = _entries.Where(e => e.Desktop == _browse).ToArray();
        var maxCols = Math.Clamp((int)(ActualWidth / 260), 2, 6);
        var maxRows = Math.Clamp((int)((ActualHeight - stripHeight - 172) / 170), 1, 4);
        _capacity = maxCols * maxRows;
        _page = Math.Clamp(_page, 0, Math.Max(0, (shown.Length - 1) / _capacity));
        var controls = new List<Button>();
        if (shown.Length > _capacity)
        {
            controls.Add(UI.Pill("Previous", () => ChangePage(-1)));
            controls.Add(UI.Pill("Next", () => ChangePage(1)));
        }
        int number = Array.IndexOf(ids, _browse) + 1;
        controls.Add(UI.Pill("Open workspace", () => Open(_browse), "\uE8A7", true));
        var count = shown.Length > _capacity
            ? $"{_page * _capacity + 1}–{Math.Min(shown.Length, (_page + 1) * _capacity)} of {shown.Length}"
            : $"{shown.Length} window{(shown.Length == 1 ? "" : "s")}";
        Put(Heading($"Workspace {number}   ·   {count}", controls.ToArray()), 2);
        var visible = shown.Skip(_page * _capacity).Take(_capacity).ToArray();
        int cols = Math.Min(maxCols, Math.Max((visible.Length + maxRows - 1) / maxRows, (int)Math.Ceiling(Math.Sqrt(visible.Length))));
        if (cols == 0)
        {
            var empty = UI.Label("Empty workspace  ·  Drag a preview onto its card above", 16, brush: UI.Dim);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            Put(empty, 3);
        }
        else
        {
            int rows = (visible.Length + cols - 1) / cols;
            var grid = new UniformGrid { Columns = cols, Rows = rows, MaxWidth = cols * 680, MaxHeight = rows * 450 };
            foreach (var item in visible) grid.Children.Add(WindowCard(item));
            Put(grid, 3);
        }
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        Put(_status, 4);
        SetRowSpan(_overlay, 5);
        Put(_overlay, 0);
        Select(Math.Clamp(_selected, 0, Math.Max(0, _cards.Count - 1)));
    }

    Border Target(Guid id, int index)
    {
        var entries = _entries.Where(w => w.Desktop == id).ToArray();
        var box = new Border { Background = id == _browse ? UI.Raised : UI.Card, BorderBrush = id == _browse ? UI.Accent : UI.CardEdge,
            BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(17), Padding = new Thickness(12, 8, 12, 10),
            Margin = new Thickness(5), Cursor = Cursors.Hand, ToolTip = "Click to browse · Double-click to open" };
        AutomationProperties.SetName(box, $"Workspace {index + 1}");
        _targets[id] = box;
        var header = new DockPanel { Margin = new Thickness(1, 0, 1, 6) };
        var label = UI.Label(index == DesktopSwitcher.Current ? "Active" : $"{entries.Length}", 12, true,
            index == DesktopSwitcher.Current ? UI.Accent : UI.Dim);
        DockPanel.SetDock(label, Dock.Right);
        header.Children.Add(label);
        header.Children.Add(UI.Label($"Workspace {index + 1}", 14, true));
        DockPanel.SetDock(header, Dock.Top);
        var mini = new UniformGrid { Columns = entries.Length <= 1 ? 1 : 2 };
        foreach (var item in entries.Take(4))
        {
            var tile = Preview(item, true);
            tile.ToolTip = item.Title;
            tile.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount > 1) return;
                e.Handled = true;
                Press(item, e.GetPosition(this), fromStrip: true);
            };
            mini.Children.Add(tile);
        }
        if (entries.Length == 0)
        {
            var empty = UI.Label("Drop here", 13, brush: UI.Dim);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            mini.Children.Add(empty);
        }
        box.Child = new DockPanel { Children = { header, mini } };
        box.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount >= 2) { Open(id); return; }
            Browse(id);
        };
        return box;
    }

    void Browse(Guid id)
    {
        _browse = id;
        _selected = _page = 0;
        _status.Text = Hint;
        Build();
    }

    Border Preview(Entry item, bool mini)
    {
        var slot = new Border { Margin = new Thickness(3), Background = UI.Background, CornerRadius = new CornerRadius(8) };
        if (!item.Minimized && DwmRegisterThumbnail(_hwnd, item.Handle, out var thumb) == 0)
            _thumbs.Add((slot, thumb));
        else
        {
            var text = UI.Label(mini ? item.Title : item.Minimized ? "Minimised" : "Preview unavailable", 12, brush: UI.Dim);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            slot.Child = text;
        }
        return slot;
    }

    Border WindowCard(Entry item)
    {
        var title = new DockPanel { Height = 32, Margin = new Thickness(6, 0, 3, 2) };
        var close = UI.Round("\uE711", 24, () => _windows.Close(item), "Close window");
        DockPanel.SetDock(close, Dock.Right);
        title.Children.Add(close);
        title.Children.Add(_titles[item.Handle] = UI.Label(item.Title, 13, true));
        DockPanel.SetDock(title, Dock.Bottom);
        var root = new Border { Background = UI.Card, BorderBrush = UI.CardEdge, BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(6), Margin = new Thickness(6),
            Cursor = Cursors.Hand, Child = new DockPanel { Children = { title, Preview(item, false) } } };
        AutomationProperties.SetName(root, item.Title);
        int index = _cards.Count;
        _cards.Add((item, root));
        root.MouseEnter += (_, _) => { if (_pressed == null) Select(index); };
        root.MouseLeftButtonDown += (_, e) =>
        {
            if (close.IsMouseOver) return;
            e.Handled = true;
            Press(item, e.GetPosition(this));
        };
        root.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) _windows.Close(item); };
        return root;
    }

    void Select(int index)
    {
        _selected = index;
        for (int i = 0; i < _cards.Count; i++) _cards[i].Root.BorderBrush = i == index ? UI.Accent : UI.CardEdge;
    }

    void ChangePage(int delta)
    {
        if (_pressed != null) return;
        _page += delta;
        _selected = 0;
        Build();
    }

    void ScrollStrip(int delta)
    {
        var next = Math.Clamp(_offset + delta, 0, Math.Max(0, DesktopSwitcher.Ids.Length - _slots));
        if (_offset == next) return;
        _offset = next;
        Build();
        if (_dragging) Track(Mouse.GetPosition(this));
    }

    internal void Press(Entry item, Point point, bool fromStrip = false)
    {
        if (!CaptureMouse()) return;
        _fromStrip = fromStrip;
        _pressed = item;
        _down = point;
    }

    Guid Hit(Point point)
    {
        foreach (var (id, box) in _targets)
            if (new Rect(box.TranslatePoint(new Point(), this), box.RenderSize).Contains(point)) return id;
        return Guid.Empty;
    }

    internal void Track(Point point)
    {
        if (_pressed == null) return;
        if (!_dragging)
        {
            if (Math.Abs(point.X - _down.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(point.Y - _down.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _dragging = true;
            _ghost.Visibility = Visibility.Visible;
            _ghost.Child = null;
            if (_pressed.Minimized || DwmRegisterThumbnail(_hwnd, _pressed.Handle, out _dragThumb) != 0)
                _ghost.Child = UI.Label(_pressed.Title, 12, true);
        }
        var target = Hit(point);
        foreach (var (id, box) in _targets)
        {
            box.BorderBrush = id == target || id == _browse ? UI.Accent : UI.CardEdge;
            box.Background = id == target ? UI.RaisedHover : id == _browse ? UI.Raised : UI.Card;
        }
        _status.Text = target == Guid.Empty || target == _pressed.Desktop
            ? "Drop on a different workspace above  ·  Scroll for more  ·  Esc cancels"
            : $"Release to move to workspace {Array.IndexOf(DesktopSwitcher.Ids, target) + 1}";
        double x = Math.Clamp(point.X + 14, 0, Math.Max(0, ActualWidth - _ghost.Width));
        double y = Math.Clamp(point.Y + 14, 0, Math.Max(0, ActualHeight - _ghost.Height));
        Canvas.SetLeft(_ghost, x);
        Canvas.SetTop(_ghost, y);
        if (_dragThumb != 0) Draw(_dragThumb, new(x + 6, y + 6), _ghost.Width - 12, _ghost.Height - 12);
    }

    internal void Release(Point point)
    {
        var item = _pressed;
        bool drag = _dragging;
        var target = Hit(point);
        Cancel();
        if (item == null) return;
        if (!drag)
        {
            if (_fromStrip) Browse(item.Desktop);
            else Open(item.Desktop, item);
            return;
        }
        if (target == Guid.Empty || target == item.Desktop) return;
        _status.Text = _windows.Move(item, target)
            ? $"Moved to workspace {Array.IndexOf(DesktopSwitcher.Ids, target) + 1}"
            : "Windows could not move that window. Try Task View (Win+Tab).";
        Refresh(true);
    }

    internal void Cancel()
    {
        _pressed = null;
        _dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        _ghost.Visibility = Visibility.Hidden;
        if (_dragThumb != 0) DwmUnregisterThumbnail(_dragThumb);
        _dragThumb = 0;
        _status.Text = Hint;
        foreach (var (id, box) in _targets)
        {
            box.BorderBrush = id == _browse ? UI.Accent : UI.CardEdge;
            box.Background = id == _browse ? UI.Raised : UI.Card;
        }
    }

    async void Open(Guid desktop, Entry? item = null)
    {
        if (App.SensitiveHidden || _disposed) return;
        _close();
        DesktopSwitcher.Select(desktop);
        if (item == null) return;
        for (var i = 0; i < 60 && DesktopSwitcher.Switching; i++) await Task.Delay(50);
        if (DesktopSwitcher.Current >= 0 && DesktopSwitcher.Ids[DesktopSwitcher.Current] == desktop && _windows.Valid(item))
            Activate(item.Handle);
    }

    internal void HandleKey(KeyEventArgs e)
    {
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            if (_pressed != null) Cancel(); else _close();
            return;
        }
        if (_pressed != null) return;
        if (e.Key is Key.PageDown or Key.PageUp) { ChangePage(e.Key == Key.PageDown ? 1 : -1); return; }
        int number = (int)e.Key - (int)Key.D1;
        if (number >= 0 && number < Math.Min(9, DesktopSwitcher.Ids.Length))
        {
            _offset = number / _slots * _slots;
            Browse(DesktopSwitcher.Ids[number]);
            return;
        }
        int n = _cards.Count;
        if (e.Key == Key.Enter) { Open(_browse, n > 0 ? _cards[_selected].Item : null); return; }
        if (n == 0) return;
        if (e.Key is Key.Right or Key.Tab or Key.Down) Select((_selected + 1) % n);
        else if (e.Key is Key.Left or Key.Up) Select((_selected + n - 1) % n);
        else e.Handled = false;
    }

    void Draw(nint thumb, Point pos, double width, double height)
    {
        var origin = TranslatePoint(pos, _host);
        var scale = VisualTreeHelper.GetDpi(_host).DpiScaleX;
        ThumbnailWindow.DrawPreview(thumb, origin.X * scale, origin.Y * scale, width * scale, height * scale);
    }

    void Paint(object? sender, EventArgs e)
    {
        if (_disposed || !IsVisible || !IsLoaded) return;
        foreach (var (slot, thumb) in _thumbs)
            if (slot.IsLoaded && slot.ActualWidth > 1 && slot.ActualHeight > 1)
                Draw(thumb, slot.TranslatePoint(new Point(), this), slot.ActualWidth, slot.ActualHeight);
    }

    void ClearPreviews()
    {
        foreach (var (_, thumb) in _thumbs) DwmUnregisterThumbnail(thumb);
        _thumbs.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _poll.Stop();
        DesktopSwitcher.Unlisten(DesktopChanged);
        LayoutUpdated -= Paint;
        Cancel();
        ClearPreviews();
    }
}
