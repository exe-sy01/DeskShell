using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DeskShell.Services;
using DeskShell.WindowManagement;

namespace DeskShell;

internal enum WorkflowPage { Workspaces, Switcher, Review }

public partial class WorkflowWindow : Window
{
    sealed record SessionChoice(string Label, TandemWorkflow.Session? Session)
    {
        public override string ToString() => Label;
    }
    sealed record SwitchItem(string Title, string Detail, object Target)
    {
        public override string ToString() => $"{Title}  ·  {Detail}";
    }
    List<TandemWorkflow.Session> _sessions = [];
    List<NamedWorkspace> _workspaces = [];
    List<DesktopWindow> _windows = [];
    SessionReview? _review;
    WorkflowPage _page;
    int _loadVersion, _reviewVersion, _previewVersion;
    bool _loading, _closed, _busy, _readingReview, _reviewDirty;
    CancellationTokenSource? _watch;

    internal WorkflowWindow()
    {
        InitializeComponent();
        ThemeManager.FollowFrame(this);
        Closed += (_, _) => { _closed = true; _watch?.Cancel(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !_busy) { Close(); e.Handled = true; } };
    }

    internal async void OpenPage(WorkflowPage page, string? sessionId = null)
    {
        if (_busy) { Activate(); return; }
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        _page = page;
        var version = ++_loadVersion;
        _reviewVersion++;
        _previewVersion++;
        _readingReview = false;
        _loading = true;
        _watch?.Cancel();
        _reviewDirty = false;
        WorkPane.Visibility = page == WorkflowPage.Workspaces ? Visibility.Visible : Visibility.Collapsed;
        SwitchPane.Visibility = page == WorkflowPage.Switcher ? Visibility.Visible : Visibility.Collapsed;
        ReviewPane.Visibility = page == WorkflowPage.Review ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (button, mode) in new[] { (WorkNav, WorkflowPage.Workspaces), (SwitchNav, WorkflowPage.Switcher), (ReviewNav, WorkflowPage.Review) })
            button.Style = (Style)FindResource(mode == page ? "AccentButton" : "PillButton");
        Heading.Text = page == WorkflowPage.Switcher ? "Quick switcher" : page == WorkflowPage.Review ? "Session review" : "Workspaces";
        Status.Text = "";
        if (page == WorkflowPage.Switcher) { Search.Clear(); Search.Focus(); }
        try
        {
            RefreshWindows();
            try { _workspaces = NamedWorkspaces.Load(NamedWorkspaces.FilePath); }
            catch (Exception ex) { _workspaces = []; Report(ex); }
            BindLibrary();
            var selected = (page == WorkflowPage.Review ? sessionId : null) ?? (ReviewSession.SelectedItem as SessionChoice)?.Session?.Id;
            var saveSelected = (page == WorkflowPage.Workspaces ? sessionId : null) ?? (SaveSession.SelectedItem as SessionChoice)?.Session?.Id;
            List<TandemWorkflow.Session> sessions;
            string? sessionError = null;
            try { sessions = await Task.Run(() => TandemWorkflow.Recent(TandemWorkflow.Database, all: true)); }
            catch (Exception ex) { sessions = []; sessionError = $"Tandem sessions unavailable. {ex.Message}"; }
            if (_closed || version != _loadVersion) return;
            _sessions = sessions;
            var choices = sessions.Select(s => new SessionChoice($"{s.Title}   ·   {s.Folder}", s)).ToList();
            SaveSession.ItemsSource = choices.Prepend(new SessionChoice("Current Tandem session", null)).ToList();
            SaveSession.SelectedItem = (object?)choices.Find(c => c.Session!.Id == saveSelected) ?? SaveSession.Items[0];
            ReviewSession.ItemsSource = choices;
            ReviewSession.SelectedItem = choices.Find(c => c.Session!.Id == selected) ?? choices.FirstOrDefault();
            Filter();
            if (sessionError != null) Status.Text = sessionError;
        }
        catch (Exception ex) { Report(ex); }
        finally
        {
            if (version == _loadVersion && !_closed)
            {
                _loading = false;
                if (page == WorkflowPage.Review) { ReadReview(); WatchReview(); }
            }
        }
    }

    void Nav_Click(object sender, RoutedEventArgs e) =>
        OpenPage(sender == WorkNav ? WorkflowPage.Workspaces : sender == SwitchNav ? WorkflowPage.Switcher : WorkflowPage.Review);

    void RefreshWindows()
    {
        var selected = Editor.SelectedItem as DesktopWindow;
        _windows = NamedWorkspaces.Windows();
        var editors = _windows.Where(w => !string.Equals(w.Exe, Path.GetFullPath(TandemWorkflow.Executable), StringComparison.OrdinalIgnoreCase)).ToList();
        Editor.ItemsSource = editors;
        Editor.SelectedItem = editors.Find(w => w.Handle == selected?.Handle) ??
            editors.FirstOrDefault(w => Path.GetFileNameWithoutExtension(w.Exe).ToLowerInvariant() is "code" or "cursor" or "devenv" or "rider64" or "zed" or "windsurf" or "vscodium");
        CaptureHint.Text = TandemWorkflow.FindWindow(Path.GetFullPath(TandemWorkflow.Executable)) == IntPtr.Zero
            ? "Tandem is closed. It will open maximized on the other available monitor."
            : "Save the current monitor, size and position of both windows.";
    }

    void RefreshWindows_Click(object sender, RoutedEventArgs e) { try { RefreshWindows(); } catch (Exception ex) { Report(ex); } }
    void Editor_Selected(object sender, SelectionChangedEventArgs e)
    {
        FolderPanel.Visibility = Editor.SelectedItem is DesktopWindow w && NamedWorkspaces.SupportsFolder(w.Exe) ? Visibility.Visible : Visibility.Collapsed;
    }
    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the editor project folder" };
        if (picker.ShowDialog(this) == true) ProjectFolder.Text = picker.FolderName;
    }

    void BindLibrary(string? name = null)
    {
        name ??= (Library.SelectedItem as NamedWorkspace)?.Name;
        Library.ItemsSource = _workspaces.OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        Library.SelectedItem = _workspaces.Find(w => w.Name == name) ?? Library.Items.Cast<NamedWorkspace>().FirstOrDefault();
        UpdateLibraryDetail();
    }

    void Library_Selected(object sender, SelectionChangedEventArgs e) => UpdateLibraryDetail();
    void UpdateLibraryDetail()
    {
        var item = Library.SelectedItem as NamedWorkspace;
        RestoreButton.IsEnabled = RemoveButton.IsEnabled = item != null;
        LayoutHint.Text = item == null ? "Arrange your editor, then save your first layout." :
            $"{Path.GetFileNameWithoutExtension(item.Editor.Exe)} on display {item.EditorPosition.Index + 1}   ·   Tandem on display {item.TandemPosition.Index + 1}\n{item.Session?.Title ?? "Current Tandem session"}";
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Editor.SelectedItem is not DesktopWindow editor) throw new InvalidOperationException("Choose the editor window to save.");
            var folder = FolderPanel.IsVisible && !string.IsNullOrWhiteSpace(ProjectFolder.Text) ? ProjectFolder.Text.Trim() : null;
            var saved = NamedWorkspaces.Capture(LayoutName.Text, (SaveSession.SelectedItem as SessionChoice)?.Session, editor, folder);
            var items = NamedWorkspaces.Load(NamedWorkspaces.FilePath);
            var index = items.FindIndex(w => string.Equals(w.Name, saved.Name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                if (MessageBox.Show(this, $"Replace the saved layout “{items[index].Name}”?", "Update workspace",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                items[index] = saved;
            }
            else items.Add(saved);
            NamedWorkspaces.Write(NamedWorkspaces.FilePath, items);
            _workspaces = items;
            BindLibrary(saved.Name);
            Status.Text = $"Saved {saved.Name}.";
        }
        catch (Exception ex) { Report(ex); }
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Library.SelectedItem is not NamedWorkspace item || MessageBox.Show(this, $"Remove “{item.Name}” from saved layouts?",
            "Remove workspace", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            var items = NamedWorkspaces.Load(NamedWorkspaces.FilePath);
            items.RemoveAll(w => w.Name == item.Name);
            NamedWorkspaces.Write(NamedWorkspaces.FilePath, items);
            _workspaces = items;
            BindLibrary();
            Status.Text = "Layout removed.";
        }
        catch (Exception ex) { Report(ex); }
    }

    async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (Library.SelectedItem is NamedWorkspace item) await RunAction(() => NamedWorkspaces.Restore(item), "Restoring windows…");
    }

    async Task RunAction(Func<Task> action, string message)
    {
        if (_busy) return;
        _busy = true;
        IsEnabled = false;
        Status.Text = message;
        try { await action(); if (!_closed) Close(); }
        catch (Exception ex) { if (!_closed) { IsEnabled = true; Activate(); Report(ex); } }
        finally { _busy = false; }
    }

    void Report(Exception ex) { Status.Text = ex.Message; Log.Error("DeskShell workflows", ex); }
    void Search_Changed(object sender, TextChangedEventArgs e) { if (Results != null) Filter(); }
    void Filter()
    {
        var terms = Search.Text.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        bool Matches(string s) => terms.All(t => s.Contains(t, StringComparison.CurrentCultureIgnoreCase));
        var items = _workspaces.Select(w => new SwitchItem(w.Name, $"Workspace  ·  {w.Session?.Folder ?? w.Editor.Title}", w))
            .Concat(_sessions.Select(s => new SwitchItem(s.Title, $"Tandem  ·  {s.Folder}", s)))
            .Concat(_windows.Select(w => new SwitchItem(w.Title, $"Window  ·  {Path.GetFileNameWithoutExtension(w.Exe)}", w)))
            .Where(i => Matches(i.Title + " " + i.Detail))
            .OrderByDescending(i => terms.Length > 0 && i.Title.StartsWith(Search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
        Results.ItemsSource = items;
        Results.SelectedIndex = items.Count > 0 ? 0 : -1;
        if (_page == WorkflowPage.Switcher) Status.Text = items.Count == 0 ? "No matching workspaces, sessions or windows." : "↑ ↓ to select   ·   Enter to open   ·   Esc to dismiss";
    }

    void Result_Selected(object sender, SelectionChangedEventArgs e)
    {
        var target = (Results.SelectedItem as SwitchItem)?.Target;
        Go.IsEnabled = target != null;
        Go.Content = target is NamedWorkspace ? "Restore workspace" : target is TandemWorkflow.Session ? "Resume chat" : "Focus window";
        Changes.Visibility = Inspect.Visibility = target is TandemWorkflow.Session ? Visibility.Visible : Visibility.Collapsed;
    }

    void Search_Key(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down && Results.Items.Count > 0)
        {
            Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Results.Items.Count - 1);
            Results.ScrollIntoView(Results.SelectedItem); e.Handled = true;
        }
        else Results_Key(sender, e);
    }
    void Results_Key(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (Keyboard.Modifiers == ModifierKeys.Control) Changes_Click(sender, e); else Go_Click(sender, e);
        e.Handled = true;
    }
    async void Go_Click(object sender, RoutedEventArgs e)
    {
        switch ((Results.SelectedItem as SwitchItem)?.Target)
        {
            case NamedWorkspace w: await RunAction(() => NamedWorkspaces.Restore(w), "Restoring windows…"); break;
            case TandemWorkflow.Session s: await RunAction(() => TandemWorkflow.OpenAsync($"chat {s.Id}"), "Opening chat…"); break;
            case DesktopWindow window:
                if (NamedWorkspaces.Windows().Any(w => w.Handle == window.Handle && w.Started == window.Started && w.Pid == window.Pid))
                { Close(); WmNative.Activate(window.Hwnd); }
                else { OpenPage(WorkflowPage.Switcher); }
                break;
        }
    }
    async void Changes_Click(object sender, RoutedEventArgs e)
    {
        if ((Results.SelectedItem as SwitchItem)?.Target is TandemWorkflow.Session s)
            await RunAction(() => TandemWorkflow.OpenAsync($"changes {s.Id}"), "Opening changes…");
    }
    void Inspect_Click(object sender, RoutedEventArgs e)
    {
        if ((Results.SelectedItem as SwitchItem)?.Target is TandemWorkflow.Session s) OpenPage(WorkflowPage.Review, s.Id);
    }

    async void WatchReview()
    {
        using var source = new CancellationTokenSource();
        _watch = source;
        try
        {
            await Task.Run(() => TandemReview.Watch(TandemWorkflow.Database, () => Dispatcher.BeginInvoke(() =>
            {
                if (source.IsCancellationRequested || _closed || _page != WorkflowPage.Review) return;
                if (_readingReview) _reviewDirty = true;
                else ReadReview();
            }), source.Token));
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception ex) { if (!source.IsCancellationRequested && !_closed) Report(ex); }
        finally { if (ReferenceEquals(_watch, source)) _watch = null; }
    }
    void ReviewSession_Selected(object sender, SelectionChangedEventArgs e) { if (!_loading && _page == WorkflowPage.Review) ReadReview(); }
    void ReviewRefresh_Click(object sender, RoutedEventArgs e) => OpenPage(WorkflowPage.Review);
    async void ReadReview()
    {
        var version = ++_reviewVersion;
        _readingReview = true;
        var session = (ReviewSession.SelectedItem as SessionChoice)?.Session;
        var prior = session?.Id == _review?.Session ? ReviewRows.SelectedItem as ReviewEntry : null;
        if (prior == null) { _review = null; ReviewRows.ItemsSource = null; Preview.Clear(); PreviewTitle.Text = ""; }
        try
        {
            if (session == null) { ReviewSummary.Text = "No session selected."; return; }
            var review = await Task.Run(() => TandemReview.Load(TandemWorkflow.Database, session.Id));
            if (_closed || version != _reviewVersion) return;
            var sameRows = review.Session == _review?.Session && review.Snapshot == _review.Snapshot &&
                review.Entries.SequenceEqual(_review.Entries);
            _review = review;
            var files = review.Entries.Count(r => r.IsFile);
            var source = review.Snapshot == null ? "Session history" : "Latest snapshot " + review.Snapshot[..Math.Min(review.Snapshot.Length, 8)];
            var checks = review.Entries.Where(r => !r.IsFile).ToList();
            var outcomes = checks.Count == 0 ? "No recorded checks" : string.Join("   ·   ",
                checks.GroupBy(r => r.Detail.Split(' ')[0]).Select(g => $"{g.Count()} {g.Key.ToLowerInvariant()}"));
            ReviewSummary.Text = $"{source}   ·   {files} changed files   ·   {outcomes}";
            if (sameRows) ReadPreview();
            else
            {
                ReviewRows.ItemsSource = review.Entries;
                ReviewRows.SelectedItem = review.Entries.FirstOrDefault(r => r == prior) ?? review.Entries.FirstOrDefault();
            }
            if (review.Entries.Count == 0) PreviewTitle.Text = "No changes or checks recorded yet.";
        }
        catch (Exception ex) { if (!_closed && version == _reviewVersion) { ReviewSummary.Text = "Review unavailable."; Report(ex); } }
        finally
        {
            if (version == _reviewVersion)
            {
                _readingReview = false;
                if (_reviewDirty && !_closed) { _reviewDirty = false; ReadReview(); }
            }
        }
    }
    void ReviewRow_Selected(object sender, SelectionChangedEventArgs e)
    {
        Preview.Clear();
        PreviewTitle.Text = "";
        ReadPreview();
    }
    async void ReadPreview()
    {
        var version = ++_previewVersion;
        if (ReviewRows.SelectedItem is not ReviewEntry entry || _review is not { } review) return;
        PreviewTitle.Text = entry.Title;
        try
        {
            var text = await Task.Run(() => TandemReview.Preview(TandemWorkflow.Database, review, entry));
            if (!_closed && version == _previewVersion && Preview.Text != text) { Preview.Text = text; Preview.ScrollToHome(); }
        }
        catch (Exception ex) { if (!_closed && version == _previewVersion) Report(ex); }
    }
}
