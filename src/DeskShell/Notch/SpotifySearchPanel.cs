using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DeskShell.Services;

namespace DeskShell.Notch;

/// <summary>Song search replaces the queue list temporarily, keeping its scroll position.</summary>
sealed class SpotifySearchPanel : DockPanel
{
    readonly SpotifyLink _link;
    readonly Action _activate;
    readonly TextBox _query;
    readonly TextBlock _status = UI.Label("", 11.5, brush: UI.Dim);
    readonly StackPanel _rows = new();
    readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Focusable = false
    };
    CancellationTokenSource? _search;
    public SpotifyTrack? Track { get; set; }

    public SpotifySearchPanel(SpotifyLink link, Action activate, Action back)
    {
        _link = link;
        _activate = activate;
        Visibility = Visibility.Collapsed;
        var field = UI.Field("Song or artist", out _query);
        _query.MaxLength = 120;
        AutomationProperties.SetName(_query, "Search Spotify for songs");
        _query.PreviewMouseLeftButtonDown += (_, _) => { _activate(); _query.Focus(); };
        _query.TextChanged += (_, _) => Search(false);
        _query.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Search(true);
        };
        var close = UI.Round("\uE72B", 28, back, "Back to queue");
        close.Margin = new Thickness(0, 0, 5, 0);
        var header = new DockPanel { Children = { close, field } };
        SetDock(header, Dock.Top);
        SetDock(_status, Dock.Top);
        _status.Margin = new Thickness(5, 4, 0, 2);
        _scroll.Content = _rows;
        Children.Add(header);
        Children.Add(_status);
        Children.Add(_scroll);
    }

    public void Open(SpotifyTrack track)
    {
        Track = track;
        Visibility = Visibility.Visible;
        _status.Text = "Search Spotify to add songs";
        _activate();
        Dispatcher.InvokeAsync(() => { if (IsVisible) Keyboard.Focus(_query); }, DispatcherPriority.Input);
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
        Track = null;
        StopSearch();
        _query.Clear();
        _rows.Children.Clear();
    }

    void StopSearch()
    {
        _search?.Cancel();
        _search?.Dispose();
        _search = null;
    }

    async void Search(bool immediate)
    {
        StopSearch();
        _rows.Children.Clear();
        _scroll.ScrollToTop();
        var query = _query.Text.Trim();
        if (Track == null || query.Length == 0)
        {
            _status.Text = "Search Spotify to add songs";
            return;
        }
        var request = _search = new CancellationTokenSource();
        _status.Text = "Searching Spotify…";
        try
        {
            if (!immediate) await Task.Delay(400, request.Token);
            if (_search != request || Track == null) return;
            var songs = await _link.SearchAsync(Track, query, request.Token);
            if (_search != request) return;
            _status.Text = songs switch
            {
                null => "Search failed. Press Enter to retry.",
                [] => "No songs found",
                _ => "Select + to add to queue"
            };
            if (songs != null)
                foreach (var song in songs) AddRow(song, request);
        }
        catch (OperationCanceledException) { }
    }

    void AddRow(SpotifySong song, CancellationTokenSource request)
    {
        var byline = string.Join("  ·  ", new[] { song.Artist, song.Album }.Where(s => s.Length > 0));
        var labels = new StackPanel
        {
            Margin = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"{song.Title}\n{byline}",
            Children = { UI.Label(song.Title, 12.5, bold: true), UI.Label(byline, 11.5, brush: UI.Dim) }
        };
        Button add = null!;
        add = UI.Round("\uE710", 28, Enqueue, $"Add {song.Title} by {song.Artist} to queue");
        SetDock(add, Dock.Right);
        var row = new DockPanel { Height = 44, Children = { add, labels } };
        _rows.Children.Add(row);
        async void Enqueue()
        {
            if (!add.IsEnabled || Track == null || _search != request) return;
            add.IsEnabled = false;
            _status.Text = "Adding to queue…";
            var added = await _link.EnqueueAsync(Track, song);
            if (_search != request) return;
            if (!added)
            {
                _status.Text = "Couldn't add. Check your queue.";
                add.IsEnabled = true;
                return;
            }
            _status.Text = "Added to queue";
            var glyph = (TextBlock)((Border)add.Content).Child;
            glyph.Text = "\uE73E";
            glyph.Foreground = UI.Accent;
            add.ToolTip = "Added to queue";
            AutomationProperties.SetName(add, $"Added {song.Title} to queue");
        }
    }
}
