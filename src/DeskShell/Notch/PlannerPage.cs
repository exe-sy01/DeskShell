using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DeskShell.Services;

namespace DeskShell.Notch;

sealed class PlannerPage(NotchContext c, Planner? store = null) : NotchPage(c)
{
    public override string Id => "planner";
    public override string Title => "Planner";
    public override string Glyph => "\uE787";

    enum Mode { Task, Event, Calendars }
    readonly Planner _planner = store ?? Planner.Current;
    readonly StackPanel _form = new(), _items = new();
    readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly TextBlock _status = UI.Label("", 12, brush: UI.Dim);
    Mode _mode;
    bool _history;
    int _limit = 50;
    long _minute;
    string? _confirm;

    protected override UIElement Build()
    {
        var root = new DockPanel();
        var card = new Border { Width = 282, Background = UI.Card, CornerRadius = new(16), Padding = new(13), Child = _form, Margin = new(0,0,14,0) };
        root.Children.Add(card);
        _scroll.Content = _items;
        root.Children.Add(_scroll);
        root.Loaded += (_, _) => { _planner.Changed += Refresh; Refresh(); };
        root.Unloaded += (_, _) => { _planner.Changed -= Refresh; _confirm = null; };
        Edit(Mode.Task);
        return root;
    }

    void Edit(Mode mode, Plan? plan = null)
    {
        _mode = mode;
        _confirm = null;
        _form.Children.Clear();
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0,0,0,12) };
        foreach (var choice in Enum.GetValues<Mode>())
            tabs.Children.Add(UI.Pill(choice.ToString(), () => Edit(choice), primary: mode == choice));
        _form.Children.Add(tabs);
        bool feeds = mode == Mode.Calendars, task = mode == Mode.Task;
        var field = UI.Field(feeds ? "HTTPS calendar link (.ics)" : task ? "What needs doing?" : "Event name", out var title);
        field.Height = 36;
        title.Padding = new Thickness(0);
        Typing(title).MaxLength = feeds ? 2048 : 256;
        title.Text = plan?.Title ?? "";
        _form.Children.Add(field);
        var date = UI.Field(task ? "Due date (optional)" : "When?", out var when);
        date.Height = 36;
        when.Padding = new Thickness(0);
        Typing(when).MaxLength = 80;
        when.Text = plan?.Start?.ToString(plan.AllDay ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm") ?? "";
        date.Margin = new(0,7,0,0);
        if (!feeds) _form.Children.Add(date);
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Height = 46;
        _status.Margin = new(1,7,0,5);
        _form.Children.Add(_status);
        void Preview()
        {
            _status.Text = feeds ? "Links are saved in plain text on this PC. Read-only feeds refresh every 30 minutes."
                : string.IsNullOrWhiteSpace(when.Text) ? "Try tomorrow at 3pm, next Friday, in 45 minutes or 2027-01-05 14:30."
                : PlanTime.TryParse(when.Text, DateTime.Now, out var start, out var allDay)
                    ? start.ToString(allDay ? "dddd d MMM yyyy '· All day'" : "dddd d MMM yyyy · HH:mm")
                    : "Check the date and time.";
        }
        when.TextChanged += (_, _) => Preview();
        Preview();
        void Save()
        {
            if (App.SensitiveHidden) return;
            var name = title.Text.Trim();
            if (feeds)
            {
                if (!_planner.Subscribe(name)) { _status.Text = "Check the HTTPS link and avoid duplicates. Up to eight feeds."; return; }
            }
            else
            {
                if (name.Length == 0) { _status.Text = "Give it a name first."; return; }
                DateTime? start = null;
                bool allDay = false;
                if (!task || !string.IsNullOrWhiteSpace(when.Text))
                {
                    if (!PlanTime.TryParse(when.Text, DateTime.Now, out var value, out allDay))
                    { _status.Text = "Enter a valid date or time."; return; }
                    start = value;
                }
                var entry = new Plan(plan?.Id ?? Guid.NewGuid(), name, start, task, plan?.Done ?? false, allDay);
                if (!_planner.Put(entry)) { _status.Text = "Couldn’t save the entry."; return; }
                _history = !entry.Upcoming(DateTime.Now);
            }
            Edit(mode);
            _scroll.ScrollToTop();
        }
        title.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Save(); } };
        when.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Save(); } };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(UI.Pill(feeds ? "Subscribe" : plan == null ? "Add " + mode.ToString().ToLowerInvariant() : "Save changes", Save, primary: true));
        if (plan != null) actions.Children.Add(UI.Pill("Cancel", () => Edit(mode)));
        if (feeds) actions.Children.Add(UI.Pill("Sync now", () => _ = _planner.Sync()));
        _form.Children.Add(actions);
        Refresh();
    }

    public override void Tick()
    {
        if (_minute != DateTime.Now.Ticks / TimeSpan.TicksPerMinute) Refresh();
    }

    public override void Refresh()
    {
        var now = DateTime.Now;
        _minute = now.Ticks / TimeSpan.TicksPerMinute;
        _items.Children.Clear();
        bool feeds = _mode == Mode.Calendars;
        var top = new DockPanel { Margin = new(0,0,0,6) };
        if (!feeds)
        {
            var toggle = UI.Pill(_history ? "Agenda" : "Past & done", () =>
            {
                _history = !_history;
                _limit = 50;
                _confirm = null;
                Refresh();
                _scroll.ScrollToTop();
            });
            DockPanel.SetDock(toggle, Dock.Right);
            top.Children.Add(toggle);
        }
        top.Children.Add(UI.Label(feeds ? "Subscriptions" : _history ? "Past & done" : "Agenda", 16, true));
        _items.Children.Add(top);
        if (_planner.Problem is { } issue) _items.Children.Add(UI.Label(issue, 12, brush: UI.Accent));
        if (_planner.Syncing) _items.Children.Add(UI.Label("Refreshing calendars…", 12, brush: UI.Dim));
        if (feeds)
        {
            if (_planner.Feeds.Count == 0) _items.Children.Add(UI.Label("No calendars connected", brush: UI.Dim));
            foreach (var link in _planner.Feeds)
                Row(new Uri(link).Host, "Read-only calendar", link, () => _planner.Unsubscribe(link));
            return;
        }
        var list = (_history ? _planner.Entries.Where(x => !x.Upcoming(now)).OrderByDescending(x => x.Start) :
            _planner.Agenda(now)).Take(_limit + 1).ToList();
        if (list.Count == 0) _items.Children.Add(UI.Label(_history ? "No past entries" : "All clear. Add a task or event on the left.", brush: UI.Dim));
        foreach (var p in list.Take(_limit))
            Row(p.Title, p.When + (p.Source != null ? " · " + p.Source : p.Done ? " · Done" : ""), p.Id.ToString(),
                () => _planner.Remove(p.Id), p);
        if (list.Count > _limit) _items.Children.Add(UI.Pill("Show more", () => { _limit += 50; Refresh(); }));
    }

    void Row(string title, string subtitle, string key, Func<bool> remove, Plan? plan = null)
    {
        var row = new DockPanel { Margin = new(0,3,6,4) };
        if (plan?.Source == null)
        {
            var delete = _confirm == key ? UI.Pill("Remove?", () =>
            {
                _confirm = null;
                if (remove()) Edit(_mode);
                else _status.Text = "Couldn’t remove this item.";
            }) : UI.Round("\uE74D", 28, () => { _confirm = key; Refresh(); }, "Remove");
            DockPanel.SetDock(delete, Dock.Right);
            row.Children.Add(delete);
            if (plan != null)
            {
                var edit = UI.Round("\uE70F", 28, () => Edit(plan.Todo ? Mode.Task : Mode.Event, plan), "Edit");
                edit.Margin = new(5,0,6,0);
                DockPanel.SetDock(edit, Dock.Right);
                row.Children.Add(edit);
            }
        }
        FrameworkElement icon = plan is { Todo: true }
            ? UI.Round(plan.Done ? "\uE73E" : "\uEA3A", 30, () =>
            {
                if (!_planner.Put(plan with { Done = !plan.Done })) _status.Text = "Couldn’t save the change.";
                else Edit(_mode);
            }, plan.Done ? "Reopen" : "Mark done")
            : UI.Glyph("\uE787", 16, UI.Accent);
        icon.Width = 30;
        icon.Margin = new(0,0,10,0);
        row.Children.Add(icon);
        var words = new StackPanel { ToolTip = title };
        words.Children.Add(UI.Label(title, 13, true));
        words.Children.Add(UI.Label(subtitle, 11.5, brush: UI.Dim));
        row.Children.Add(words);
        _items.Children.Add(row);
    }
}
