using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using DeskShell.Services;

namespace DeskShell.Notch;

sealed class TandemPage(NotchContext context) : NotchPage(context)
{
    public override string Id => "tandem";
    public override string Title => "Tandem workflow";
    public override string Glyph => "\uE8FD";

    readonly StackPanel _sessions = new();
    readonly Dictionary<string, Button> _rows = [];
    readonly TextBlock _title = UI.Label("", 22, bold: true, font: UI.Display);
    readonly TextBlock _folder = UI.Label("", 12, brush: UI.Dim);
    readonly TextBlock _status = UI.Label("", 12, brush: UI.Dim);
    readonly TextBlock _listStatus = UI.Label("", 12, brush: UI.Dim);
    readonly WrapPanel _actions = new() { Margin = new Thickness(0, 12, 0, 6) };
    List<TandemWorkflow.Session> _recent = [];
    TandemWorkflow.Session? _selected;
    bool _loading, _opening, _readFailed;
    DateTime _nextRead;

    protected override UIElement Build()
    {
        _title.TextWrapping = TextWrapping.Wrap;
        _title.MaxHeight = 62;
        _status.TextWrapping = TextWrapping.Wrap;
        _actions.Children.Add(UI.Pill("Resume chat", () => OpenSelected("chat"), "\uE8BD", primary: true));
        _actions.Children.Add(UI.Pill("Changes", () => OpenSelected("changes")));
        _actions.Children.Add(UI.Pill("Review", () => ShowDeskWorkflow(WorkflowPage.Review)));
        _actions.Children.Add(UI.Pill("Project", () => OpenSelected("project")));
        var open = UI.Pill("Open workflow", () => Open("workflow"), Glyph);
        open.HorizontalAlignment = HorizontalAlignment.Left;
        var tools = new WrapPanel { Children = { UI.Pill("Workspaces", () => ShowDeskWorkflow(WorkflowPage.Workspaces)),
            UI.Pill("Switcher", () => ShowDeskWorkflow(WorkflowPage.Switcher)), open } };
        var detail = new StackPanel { Children = { _title, _folder, _actions, tools, _status } };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var current = UI.CardBox(Glyph, "Current session", new ScrollViewer
            { Content = detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        current.Margin = new Thickness(0, 0, 8, 0);
        grid.Children.Add(current);
        var list = new DockPanel();
        DockPanel.SetDock(_listStatus, Dock.Top);
        list.Children.Add(_listStatus);
        list.Children.Add(new ScrollViewer { Content = _sessions, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var recent = UI.CardBox("\uE81C", "Recent sessions", list);
        Grid.SetColumn(recent, 1);
        grid.Children.Add(recent);
        Select(null);
        ShowListStatus("Loading sessions…");
        return grid;
    }

    public override void Refresh() { _nextRead = DateTime.MinValue; Tick(); }
    public override async void Tick()
    {
        if (_loading || DateTime.UtcNow < _nextRead) return;
        _loading = true;
        try
        {
            var rows = await Task.Run(() => TandemWorkflow.Recent(TandemWorkflow.Database));
            if (!_recent.SequenceEqual(rows)) UpdateRows(rows);
            _readFailed = false;
            ShowListStatus(rows.Count == 0 ? "No recent sessions" : "");
        }
        catch (Exception ex)
        {
            if (!_readFailed) Log.Error("Reading recent Tandem sessions", ex);
            _readFailed = true;
            ShowListStatus("Session list unavailable");
        }
        finally { _loading = false; _nextRead = DateTime.UtcNow.AddSeconds(5); }
    }

    void ShowListStatus(string message)
    {
        _listStatus.Text = message;
        _listStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void UpdateRows(List<TandemWorkflow.Session> rows)
    {
        foreach (var old in _recent.Where(old => !rows.Any(s => s.Id == old.Id)))
            if (_rows.Remove(old.Id, out var removed)) _sessions.Children.Remove(removed);
        for (var i = 0; i < rows.Count; i++)
        {
            var session = rows[i];
            if (!_rows.TryGetValue(session.Id, out var button))
            {
                var row = new Border { Child = UI.Label("", 13), CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(9, 6, 8, 6), BorderThickness = new Thickness(2, 0, 0, 0),
                    BorderBrush = UI.Card, Background = UI.Card };
                button = new Button { Content = row, Template = UI.Bare(), Cursor = Cursors.Hand,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 2) };
                button.Click += (_, _) => Select((TandemWorkflow.Session)button.Tag);
                _rows.Add(session.Id, button);
            }
            if (!Equals(session, button.Tag))
            {
                button.Tag = session;
                button.ToolTip = session.Folder;
                ((TextBlock)((Border)button.Content).Child).Text = session.Title;
                AutomationProperties.SetName(button, session.Title);
            }
            if (_sessions.Children.IndexOf(button) != i)
            {
                _sessions.Children.Remove(button);
                _sessions.Children.Insert(i, button);
            }
        }
        _recent = rows;
        Select(rows.FirstOrDefault(s => s.Id == _selected?.Id) ?? rows.FirstOrDefault());
    }

    void Mark(TandemWorkflow.Session? session, bool selected)
    {
        if (session == null || !_rows.TryGetValue(session.Id, out var button)) return;
        var row = (Border)button.Content;
        row.BorderBrush = selected ? Context.Accent() : UI.Card;
        row.Background = selected ? UI.Raised : UI.Card;
        ((TextBlock)row.Child).FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    void Select(TandemWorkflow.Session? session)
    {
        Mark(_selected, false);
        _selected = session;
        Mark(session, true);
        _title.Text = session?.Title ?? "Open your workspace";
        _title.ToolTip = _title.Text;
        var path = session?.Folder ?? "";
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        _folder.Text = name.Length == 0 ? path : name;
        _folder.ToolTip = path;
        _actions.Visibility = session == null ? Visibility.Collapsed : Visibility.Visible;
        if (!_opening) _status.Text = "";
    }

    void OpenSelected(string view)
    {
        if (_selected != null) Open($"{view} {_selected.Id}");
    }

    void ShowDeskWorkflow(WorkflowPage page)
    {
        Context.Collapse();
        App.Instance.ShowWorkflow(page, _selected?.Id);
    }

    async void Open(string route)
    {
        if (_opening) return;
        _opening = true;
        _status.Text = "Opening Tandem…";
        try { await TandemWorkflow.OpenAsync(route); _status.Text = ""; Context.Collapse(); }
        catch (Exception ex) { _status.Text = ex.Message; Log.Error("Opening Tandem workflow", ex); }
        finally { _opening = false; }
    }
}
