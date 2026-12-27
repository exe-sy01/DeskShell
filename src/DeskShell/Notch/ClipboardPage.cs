using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DeskShell.Services;

namespace DeskShell.Notch;

sealed class ClipboardPage(NotchContext context) : NotchPage(context)
{
    public override string Id => "clipboard";
    public override string Title => "Clipboard";
    public override string Glyph => "\uE77F";
    readonly TextBox _search = new() { Tag = "Find text or a file…", Style = (Style)Application.Current.FindResource("SearchBox") };
    readonly StackPanel _list = new();
    readonly TextBlock _notice = UI.Label("", 11.5, brush: UI.Dim);
    readonly List<(Clip Clip, Border Box)> _rows = [];
    readonly string[] _filters = ["All", "Text", "Files", "Images"];
    int _filter, _index;
    Button _type = null!;
    ClipStore Store => Context.Clipboard.Store;

    protected override UIElement Build()
    {
        Typing(_search);
        AutomationProperties.SetName(_search, "Search clipboard");
        _search.TextChanged += (_, _) => { _rows.Clear(); Refresh(); };
        _search.PreviewKeyDown += KeyDown;
        var clear = UI.Pill("Clear recent", Context.Clipboard.Clear);
        _type = UI.Pill("All", CycleFilter);
        _type.Width = 84;
        var top = new DockPanel();
        DockPanel.SetDock(clear, Dock.Right);
        DockPanel.SetDock(_type, Dock.Right);
        top.Children.Add(clear);
        top.Children.Add(_type);
        top.Children.Add(_search);
        _search.Margin = new Thickness(0,0,8,0);
        var bar = new StackPanel { Children = { top, _notice } };
        _notice.Margin = new Thickness(3,7,0,9);
        DockPanel.SetDock(bar, Dock.Top);
        var view = new DockPanel { Children = { bar, new ScrollViewer
            { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } };
        view.IsVisibleChanged += (_, _) =>
        {
            if (view.IsVisible) { Store.Changed += Refresh; Refresh(); }
            else { Store.Changed -= Refresh; _rows.Clear(); _list.Children.Clear(); }
        };
        return view;
    }

    internal void FocusSearch()
    {
        _filter = 0;
        _rows.Clear();
        _search.Clear();
        Refresh();
        _search.Focus();
        Keyboard.Focus(_search);
    }

    void CycleFilter()
    {
        _filter = (_filter + 1) % _filters.Length;
        _rows.Clear();
        Refresh();
    }

    void KeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (ctrl && e.Key == Key.Tab) CycleFilter();
        else if (_rows.Count == 0) return;
        else if (e.Key is Key.Up or Key.Down)
        {
            Select(Math.Clamp(_index + (e.Key == Key.Up ? -1 : 1), 0, _rows.Count - 1));
            _rows[_index].Box.BringIntoView();
        }
        else if (e.Key == Key.Enter) Copy(_rows[_index].Clip, !ctrl);
        else if (ctrl && e.Key == Key.P) Pin(_rows[_index].Clip);
        else return;
        e.Handled = true;
    }

    void Select(int index)
    {
        _rows[_index].Box.Background = UI.Raised;
        _index = index;
        _rows[_index].Box.Background = UI.RaisedHover;
    }

    void Pin(Clip clip)
    {
        try { Store.TogglePin(clip); _notice.Text = clip.Pinned ? "Pinned on this PC." : "Removed from saved pins."; }
        catch (Exception e) { _notice.Text = e.Message; }
    }

    void Copy(Clip clip, bool paste)
    {
        if (!Context.Clipboard.Restore(clip)) { _notice.Text = "Clipboard busy. Try again."; return; }
        if (paste) Context.Paste?.Invoke();
        else _notice.Text = "Copied. Drag any row to share it with another app.";
    }

    public override void Refresh()
    {
        _notice.Text = "Enter to paste   ·   Ctrl+Enter to copy   ·   Ctrl+P to pin locally   ·   Ctrl+Tab to filter";
        ((TextBlock)((StackPanel)((Border)_type.Content).Child).Children[0]).Text = _filters[_filter];
        AutomationProperties.SetName(_type, "Filter clipboard, " + _filters[_filter]);
        _list.Children.Clear();
        var selected = _rows.ElementAtOrDefault(_index).Clip;
        _rows.Clear();
        var filter = _filter == 0 ? (ClipKind?)null : (ClipKind)(_filter - 1);
        foreach (var clip in Store.Search(_search.Text.Trim(), filter))
        {
            var pin = UI.Round(clip.Pinned ? "\uE77A" : "\uE718", 28, () => Pin(clip),
                clip.Pinned ? "Unpin from this PC" : "Pin to this PC (saved unencrypted)");
            var remove = UI.Round("\uE711", 28, () =>
            {
                try { Store.Remove(clip); }
                catch (Exception e) { _notice.Text = e.Message; }
            }, "Remove from clipboard history");
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Children = { pin, remove } };
            DockPanel.SetDock(actions, Dock.Right);
            var body = new DockPanel { LastChildFill = true };
            var chip = new Border { Width = 48, Height = 36, CornerRadius = new CornerRadius(6),
                Background = UI.Background, Margin = new Thickness(0,0,12,0) };
            string kind = clip.Kind.ToString();
            if (clip.Picture != null) chip.Child = new Image { Source = clip.Picture, Stretch = Stretch.Uniform };
            else if (clip.Files != null) chip.Child = UI.Glyph("\uE8B7", 17, UI.Dim);
            else if (clip.Text.Length is 7 or 9 && clip.Text[0] == '#' && ThemeManager.TryParse(clip.Text, out var colour))
            { chip.Background = new SolidColorBrush(colour); kind = "Colour"; }
            else
            {
                bool link = Uri.TryCreate(clip.Label, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
                if (link) kind = "Link";
                chip.Child = UI.Glyph(link ? "\uE71B" : "\uE8D2", 16, UI.Dim);
            }
            body.Children.Add(chip);
            body.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children =
                { UI.Label(clip.Label, 13, true), UI.Label(clip.Pinned ? kind + "   ·   Pinned" : kind, 11, brush: UI.Dim) } });
            var row = new Border { Background = UI.Raised, Padding = new Thickness(10,6,8,6), CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0,0,6,5), Child = new DockPanel { Children = { actions, body } } };
            var index = _rows.Count;
            _rows.Add((clip, row));
            body.Background = Brushes.Transparent;
            body.Cursor = Cursors.Hand;
            body.ToolTip = "Click to copy or drag to another app";
            AutomationProperties.SetName(body, kind + " " + clip.Label);
            Point? start = null;
            body.MouseLeftButtonDown += (_, e) => { Select(index); start = e.GetPosition(body); body.CaptureMouse(); };
            body.LostMouseCapture += (_, _) => start = null;
            body.MouseLeftButtonUp += (_, _) =>
            {
                bool clicked = start != null && body.IsMouseOver;
                body.ReleaseMouseCapture();
                if (clicked) Copy(clip, false);
            };
            body.MouseMove += (_, e) =>
            {
                if (start == null || e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(body) - start.Value).Length < 6) return;
                start = null;
                body.ReleaseMouseCapture();
                try
                {
                    var data = clip.Data();
                    if (clip.Picture != null)
                    {
                        var file = Path.Combine(Path.GetTempPath(), $"DeskShell-{Guid.NewGuid():N}.png");
                        clip.WritePicture(file);
                        _ = DeleteLater(file);
                        data.SetFileDropList(new System.Collections.Specialized.StringCollection { file });
                    }
                    data.SetData("DeskShell.StashDrag", new MemoryStream([1]));
                    DragDrop.DoDragDrop(body, data, DragDropEffects.Copy);
                }
                catch (Exception ex) { _notice.Text = ex.Message; }
            };
            _list.Children.Add(row);
        }
        if (_rows.Count == 0) _list.Children.Add(UI.Label("No matches. Copy something or drop files on the notch.", 13, brush: UI.Dim));
        else
        {
            _index = 0;
            Select(Math.Max(0, _rows.FindIndex(r => ReferenceEquals(r.Clip, selected))));
        }
    }

    internal static async Task DeleteLater(string path)
    {
        void Cleanup(object? sender, ExitEventArgs? e)
        {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        var app = Application.Current;
        app.Exit += Cleanup;
        await Task.Delay(TimeSpan.FromMinutes(10));
        app.Exit -= Cleanup;
        Cleanup(null, null);
    }
}
