using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskShell.Services;

namespace DeskShell.Notch;

/// <summary>The upcoming tracks beside the player. Keep scroll position through clock and mode changes.</summary>
sealed class SpotifyQueuePanel : Border
{
    readonly SpotifyLink _link;
    readonly SpotifySearchPanel _search;
    readonly DockPanel _head;
    readonly StackPanel _rows = new();
    readonly TextBlock _count = UI.Label("", 11, brush: UI.Dim);
    readonly TextBlock _message = UI.Label("", 11.5, brush: UI.Dim);
    readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Focusable = false
    };
    IReadOnlyList<SpotifyQueueItem>? _items;
    string? _controlId;
    const double RowHeight = 44;
    readonly DispatcherTimer _edgeScroll = new() { Interval = TimeSpan.FromMilliseconds(33) };
    SpotifyTrack? _track;
    int _source = -1, _target = -1;
    double _grab;

    public SpotifyQueuePanel(SpotifyLink link, Action activate)
    {
        _link = link;
        Width = 236;
        Height = 224;
        Margin = new Thickness(16, 0, 0, 0);
        Padding = new Thickness(7, 9, 7, 6);
        Background = UI.Card;
        CornerRadius = new CornerRadius(14);
        Visibility = Visibility.Collapsed;
        var head = _head = new DockPanel { Margin = new Thickness(6, 0, 2, 4) };
        _search = new SpotifySearchPanel(link, activate, () => CloseSearch());
        var find = UI.Pill("Search", OpenSearch, "\uE721");
        find.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(find, Dock.Right);
        head.Children.Add(find);
        DockPanel.SetDock(_count, Dock.Right);
        head.Children.Add(_count);
        head.Children.Add(UI.Label("Queue", 13, bold: true));
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(_message, Dock.Bottom);
        _message.Margin = new Thickness(8, 4, 0, 2);
        _scroll.Content = _rows;
        Child = new DockPanel { LastChildFill = false, Children = { head, _message, _scroll, _search } };
        // Only one body is visible. Both occupy the remaining width in the dock.
        _scroll.Width = _search.Width = Width - Padding.Left - Padding.Right;
        _rows.MouseMove += (_, e) =>
        {
            if (_source >= 0) DragTo(e.GetPosition(_scroll));
        };
        _rows.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_source < 0) return;
            e.Handled = true;
            EndDrag(e.GetPosition(_scroll));
        };
        _rows.LostMouseCapture += (_, _) => { if (_source >= 0 && !_rows.IsMouseCaptured) CancelDrag(); };
        _rows.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (_source < 0) return;
            e.Handled = true;
            CancelDrag();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            CancelDrag();
            CloseSearch();
        };
        _edgeScroll.Tick += (_, _) =>
        {
            if (_source < 0 || Mouse.LeftButton != MouseButtonState.Pressed) { CancelDrag(); return; }
            var point = Mouse.GetPosition(_scroll);
            DragTo(point);
            if (_edgeScroll.IsEnabled)
                _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + (point.Y < 24 ? -9 : 9));
        };
    }

    void OpenSearch()
    {
        if (_track == null) return;
        CancelDrag();
        _head.Visibility = _scroll.Visibility = _message.Visibility = Visibility.Collapsed;
        _search.Open(_track);
    }

    public bool CloseSearch()
    {
        if (_search.Visibility != Visibility.Visible) return false;
        _search.Close();
        _head.Visibility = _scroll.Visibility = Visibility.Visible;
        Message(_link.Current?.QueueError ?? "");
        return true;
    }

    public void Update(SpotifyUpdate? sample)
    {
        var items = sample?.Queue;
        if (items == null) CloseSearch();
        else _search.Track = sample!.Track;
        Visibility = items == null ? Visibility.Collapsed : Visibility.Visible;
        Message(sample?.QueueError ?? "");
        if (_items == items) return;
        CancelDrag();
        _items = items;
        _track = sample?.Track;
        _rows.Children.Clear();
        if (items == null || sample == null) { _controlId = null; return; }
        if (_controlId != sample.Track.ControlId) _scroll.ScrollToTop();
        _controlId = sample.Track.ControlId;
        _count.Text = items.Count.ToString();
        if (items.Count == 0)
        {
            var empty = UI.Label("Nothing queued", 12, brush: UI.Dim);
            empty.Margin = new Thickness(8, 8, 0, 0);
            _rows.Children.Add(empty);
        }
        for (int i = 0; i < items.Count; i++) _rows.Children.Add(Row(sample.Track, items[i], i + 1));
    }

    void Message(string text)
    {
        _message.Text = text;
        _message.Visibility = text.Length == 0 || _search.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void BeginDrag(int source, double grab)
    {
        _source = source;
        _grab = grab;
        _rows.ForceCursor = true;
        var row = (Grid)_rows.Children[source];
        Panel.SetZIndex(row, 1);
        row.Background = UI.Raised;
    }

    internal void DragTo(Point point)
    {
        if (_items == null || _source < 0) return;
        var inside = point.X >= 0 && point.X < _rows.ActualWidth && point.Y >= 0 && point.Y < _scroll.ViewportHeight;
        _edgeScroll.IsEnabled = inside && (point.Y < 24 || point.Y > _scroll.ViewportHeight - 24);
        var dest = inside ? Math.Min((int)((point.Y + _scroll.VerticalOffset) / RowHeight), _items.Count - 1) : -1;
        if (dest >= 0 && !_items[dest].Movable) dest = -1;
        _rows.Cursor = dest < 0 ? Cursors.No : Cursors.SizeNS;
        var moving = _rows.Children[_source];
        ((TranslateTransform)moving.RenderTransform).Y = point.Y + _scroll.VerticalOffset - _source * RowHeight - _grab;
        if (_target == dest) return;
        _target = dest;
        for (int i = 0; i < _items.Count; i++)
        {
            if (i == _source) continue;
            var shift = (TranslateTransform)_rows.Children[i].RenderTransform;
            shift.Y = i > _source && i <= dest ? -RowHeight :
                dest >= 0 && i < _source && i >= dest ? RowHeight : 0;
        }
    }

    void CancelDrag()
    {
        if (_source < 0) return;
        _source = _target = -1;
        _edgeScroll.Stop();
        _rows.Cursor = null;
        _rows.ForceCursor = false;
        if (_rows.IsMouseCaptured) _rows.ReleaseMouseCapture();
        foreach (Grid row in _rows.Children)
        {
            ((TranslateTransform)row.RenderTransform).Y = 0;
            Panel.SetZIndex(row, 0);
            row.Background = null;
        }
    }

    internal async void EndDrag(Point point)
    {
        if (_source < 0) return;
        DragTo(point);
        var from = _source;
        var to = _target;
        CancelDrag();
        if (_track == null || _items == null || from == to || to < 0) return;
        if (!await _link.CommandAsync(_track, "move", queueId: _items[from].Id, anchor: _items[to].Id, after: from < to))
            Message("Queue changed. Try again.");
    }

    Grid Row(SpotifyTrack track, SpotifyQueueItem item, int number)
    {
        var row = new Grid { Height = RowHeight, RenderTransform = new TranslateTransform() };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        var index = UI.Label(number.ToString(), 11, brush: UI.Dim);
        index.HorizontalAlignment = HorizontalAlignment.Center;
        var hoverIcon = UI.Glyph(item.Movable ? "\uE700" : "\uE768", 12, UI.Accent);
        hoverIcon.Visibility = Visibility.Collapsed;
        var leading = new Grid { Width = 22, Margin = new Thickness(0, 0, 3, 0), Children = { index, hoverIcon } };
        DockPanel.SetDock(leading, Dock.Left);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(UI.Label(item.Title, 12.5, bold: true));
        if (item.Artist.Length > 0) labels.Children.Add(UI.Label(item.Artist, 11.5, brush: UI.Dim));
        var face = new Border
        {
            Background = Brushes.Transparent, CornerRadius = new CornerRadius(8), Height = RowHeight,
            Padding = new Thickness(0, 0, 6, 0), Child = new DockPanel { Children = { leading, labels } }
        };
        var name = item.Artist.Length == 0 ? item.Title : $"{item.Title} — {item.Artist}";
        var button = new Button
        {
            Content = face, Template = UI.Bare(), Focusable = false, IsEnabled = item.Selectable || item.Movable,
            Cursor = item.Selectable ? Cursors.Hand : Cursors.Arrow, Opacity = item.Selectable ? 1 : .6,
            ToolTip = item.Movable ? $"{name}\nDrag to reorder" :
                item.Selectable ? $"Play {name}" : "Spotify can't select this entry separately"
        };
        row.Children.Add(button);
        var remove = new Button
        {
            Content = new Border { Width = 26, Height = RowHeight, Background = Brushes.Transparent, Child = UI.Glyph("\uE711", 10, UI.Dim) },
            Template = UI.Bare(), Focusable = false, Cursor = Cursors.Hand, IsEnabled = item.Removable,
            Opacity = item.Removable ? .7 : .22,
            ToolTip = item.Removable ? "Remove from queue" : "Spotify can't remove this entry separately"
        };
        ToolTipService.SetShowOnDisabled(remove, true);
        AutomationProperties.SetName(remove, $"Remove {name} from queue");
        Grid.SetColumn(remove, 1);
        row.Children.Add(remove);
        remove.MouseEnter += (_, _) => { if (item.Removable) remove.Opacity = 1; };
        remove.MouseLeave += (_, _) => remove.Opacity = item.Removable ? .7 : .22;
        remove.Click += async (_, _) =>
        {
            if (!await _link.CommandAsync(track, "remove", queueId: item.Id) && _controlId == track.ControlId)
                Message("Queue changed. Try again.");
        };
        AutomationProperties.SetName(button, $"Queue {number}, {name}");
        ToolTipService.SetShowOnDisabled(button, true);
        if (item.Movable)
        {
            // Let Button handle normal clicks. Transfer capture once a real drag starts,
            // cancelling the pending click so dropping a track never starts playback.
            double pressY = 0;
            button.PreviewMouseLeftButtonDown += (_, e) => pressY = e.GetPosition(row).Y;
            button.PreviewMouseMove += (_, e) =>
            {
                if (!button.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed ||
                    Math.Abs(e.GetPosition(row).Y - pressY) < SystemParameters.MinimumVerticalDragDistance ||
                    !_rows.CaptureMouse()) return;
                BeginDrag(number - 1, pressY);
                DragTo(e.GetPosition(_scroll));
                e.Handled = true;
            };
        }
        void Hover(bool over)
        {
            index.Visibility = over ? Visibility.Collapsed : Visibility.Visible;
            hoverIcon.Visibility = over ? Visibility.Visible : Visibility.Collapsed;
            face.Background = over ? UI.RaisedHover : Brushes.Transparent;
        }
        button.MouseEnter += (_, _) => Hover(true);
        button.MouseLeave += (_, _) => Hover(false);
        button.Click += async (_, _) =>
        {
            if (item.Selectable && !await _link.CommandAsync(track, "queue", queueId: item.Id) && _controlId == track.ControlId)
                Message("Queue changed. Choose again.");
        };
        return row;
    }
}
