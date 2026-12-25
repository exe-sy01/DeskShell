using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskShell.Notch;
using DeskShell.Services;

internal static class SpotifySmoke
{
    public static void Run(Action<bool, string> require)
    {
        using var media = new MediaService();
        var link = media.SpotifyLink;
        var key = RandomNumberGenerator.GetBytes(32);
        var uri = new Uri($"ws://127.0.0.1:{link.Start(0, key)}/");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var changes = 0;
        link.Changed += () => Interlocked.Increment(ref changes);

        using var bad = new ClientWebSocket();
        bad.Options.SetRequestHeader("Origin", "https://example.org");
        try { bad.ConnectAsync(uri, deadline.Token).GetAwaiter().GetResult(); }
        catch (WebSocketException) { }
        require(bad.State != WebSocketState.Open, "Spotify rejects an unrelated browser origin");

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", "https://xpui.app.spotify.com");
        socket.ConnectAsync(uri, deadline.Token).GetAwaiter().GetResult();
        void Send(string message) => socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(message)),
            WebSocketMessageType.Text, true, deadline.Token).GetAwaiter().GetResult();
        JsonElement Receive()
        {
            var bytes = new byte[1024];
            var result = socket.ReceiveAsync(new ArraySegment<byte>(bytes), deadline.Token).GetAwaiter().GetResult();
            return JsonSerializer.Deserialize<JsonElement>(bytes.AsSpan(0, result.Count));
        }
        var challenge = Guid.NewGuid().ToString();
        Send(JsonSerializer.Serialize(new { challenge }));
        require(Receive().GetProperty("proof").GetBytesFromBase64().SequenceEqual(
            HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(challenge))), "DeskShell answers the pairing challenge");

        const string sample = """
            {"version":1,"track":{"title":"Test Song","artist":"A, B","album":"Album","next":"Next — C",
            "context":"Playlist","saved":true,"shuffle":true,"repeat":2,"positionMs":12000,"durationMs":75000,"speed":0,
            "controlId":"10f007d8-e916-4694-ab6c-09001c750927","canSave":true}}
            """;
        Send(sample);
        require(SpinWait.SpinUntil(() => Volatile.Read(ref changes) == 1, 2000), "Spotify delivered a track");
        var update = link.Current!;
        require(update.Position(update.Received + 2000) == 12000 &&
            (update with { Speed = 1 }).Position(update.Received + 2000) == 14000 &&
            (update with { Speed = 1 }).Position(update.Received + 80000) == 75000, "Clock pauses, advances and clamps");
        var track = update.Track;
        require(MediaService.Match("Spotify.exe", "Test  Song", track) == track &&
            MediaService.Match("msedge.exe", track.Title, track) == null &&
            MediaService.Match("Spotify.exe", "Different song", track) == null, "Details follow only the matching Spotify track");
        Send(sample.Replace("12000", "18000"));
        require(SpinWait.SpinUntil(() => link.Current?.PositionMs == 18000, 2000) &&
            Volatile.Read(ref changes) == 1, "Seeks refresh the clock without reloading artwork");

        var page = new MediaPage(new NotchContext
        {
            Media = media, Accent = () => Brushes.SeaGreen, Shell = null!, Apps = null!, Clipboard = null!,
            ShowTab = _ => { }, Collapse = () => { }, Activate = () => { }, BeginAppMenu = _ => { }
        });
        var view = (StackPanel)page.View;
        var words = (StackPanel)view.Children[1];
        var now = new NowPlaying(track.Title, "A", false, null) { Spotify = track };
        page.Show(now);
        view.Measure(new Size(732, double.PositiveInfinity));
        var lines = words.Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
        var timeline = words.Children.OfType<DockPanel>().Single();
        var controls = words.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
        require(view.DesiredSize.Height <= 244 && lines.Contains("A, B  ·  Album") &&
            lines.Contains("Spotify  ·  Saved  ·  Shuffle  ·  Repeat one") &&
            lines.Any(s => s.Contains("Next — C")) && lines.Any(s => s.Contains("Playlist")) &&
            timeline.Children.OfType<TextBlock>().Single().Text == "0:18 / 1:15", "Music tab fits and displays the live details");
        void CheckCommand(string action, string expected)
        {
            var command = Receive();
            require(command.GetProperty("controlId").GetString() == track.ControlId &&
                command.GetProperty("action").GetString() == action && command.GetProperty("value").GetRawText() == expected,
                $"Notch sends {action} for the displayed track");
        }
        void Click(string tip) => controls.Single(b => Equals(b.ToolTip, tip)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click("Remove from Liked Songs");
        CheckCommand("save", "false");
        Click("Turn shuffle off");
        CheckCommand("shuffle", "false");
        Click("Turn repeat off");
        CheckCommand("repeat", "0");
        var midpoint = MediaPage.SeekPosition(100, 200, track.DurationMs);
        require(midpoint == 37500 && MediaPage.SeekPosition(-1, 200, track.DurationMs) == 0 &&
            MediaPage.SeekPosition(300, 200, track.DurationMs) == 74999, "Scrubbing clamps both ends and preserves milliseconds");
        require(link.CommandAsync(track, "seek", midpoint).GetAwaiter().GetResult(), "Seek accepted");
        CheckCommand("seek", "37500");
        require(!link.CommandAsync(track, "seek", -1).GetAwaiter().GetResult() &&
            !link.CommandAsync(track with { ControlId = "stale" }, "save").GetAwaiter().GetResult(), "Out-of-range and stale controls are rejected");
        var entries = Enumerable.Range(0, 100).Select(i => new
        {
            id = Guid.NewGuid().ToString(), title = new string('A', 80), artist = new string('B', 60),
            selectable = i != 1, movable = i != 1, removable = i != 1
        }).ToArray();
        Send(sample[..^1] + ",\"queue\":" + JsonSerializer.Serialize(entries) + "}");
        require(SpinWait.SpinUntil(() => link.Current?.Queue?.Count == 100, 2000), "A large queue arrives intact");
        page.Show(now);
        view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        view.Arrange(new Rect(0, 0, 732, 244));
        view.UpdateLayout();
        var panel = view.Children.OfType<SpotifyQueuePanel>().Single();
        var scroll = ((DockPanel)panel.Child).Children.OfType<ScrollViewer>().Single();
        var list = (StackPanel)scroll.Content;
        Button RowButton(int index, int column) => (Button)((Grid)list.Children[index]).Children[column];
        require(panel.Visibility == Visibility.Visible && view.DesiredSize.Width <= 732 && view.DesiredSize.Height <= 244 &&
            list.Children.Count == 100 && !RowButton(1, 0).IsEnabled && !RowButton(1, 1).IsEnabled && scroll.ScrollableHeight > 0,
            "Queue scrolls inside Music with unavailable entries disabled");
        scroll.ScrollToVerticalOffset(440);
        view.UpdateLayout();
        var rowButton = RowButton(12, 0);
        Send(sample.Replace("12000", "23000"));
        require(SpinWait.SpinUntil(() => link.Current?.PositionMs == 23000, 2000), "Clock update received");
        page.Show(now);
        view.UpdateLayout();
        require(scroll.VerticalOffset == 440 && RowButton(12, 0) == rowButton, "Clock updates preserve the rows and scroll position");
        var main = (DockPanel)panel.Child;
        var header = main.Children.OfType<DockPanel>().First();
        header.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var search = main.Children.OfType<SpotifySearchPanel>().Single();
        var field = search.Children.OfType<DockPanel>().Single().Children.OfType<Grid>().Single().Children.OfType<TextBox>().Single();
        var results = (StackPanel)search.Children.OfType<ScrollViewer>().Single().Content;
        require(search.Visibility == Visibility.Visible && scroll.Visibility == Visibility.Collapsed, "Search opens inside the queue panel");
        field.Text = "discard this";
        field.Text = "Test artist";
        DrawerSmoke.Pump(510);
        var lookup = Receive();
        require(lookup.GetProperty("action").GetString() == "search" && lookup.GetProperty("value").GetString() == "Test artist",
            "Typing sends only the latest search");
        var resultId = Guid.NewGuid().ToString();
        Send(JsonSerializer.Serialize(new { replyTo = lookup.GetProperty("requestId").GetString(), ok = true,
            songs = new[] { new { id = resultId, title = "Fixture song", artist = "Test artist", album = "Album" } } }));
        DrawerSmoke.Pump(150);
        require(results.Children.Count == 1 && link.Current?.Queue?.Count == 100, "Search returns songs without losing the current queue");
        var add = ((DockPanel)results.Children[0]).Children.OfType<Button>().Single();
        add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var enqueue = Receive();
        require(enqueue.GetProperty("action").GetString() == "enqueue" && enqueue.GetProperty("value").GetString() == resultId && !add.IsEnabled,
            "Add sends the result ID once and waits for Spotify");
        Send(JsonSerializer.Serialize(new { replyTo = enqueue.GetProperty("requestId").GetString(), ok = true }));
        DrawerSmoke.Pump(150);
        require(Equals(add.ToolTip, "Added to queue") && page.CloseSearch(), "Successful enqueue is acknowledged in the result row");
        view.UpdateLayout();
        require(scroll.Visibility == Visibility.Visible && scroll.VerticalOffset == 440 && field.Text == "", "Returning clears search and retains queue position");
        rowButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckCommand("queue", JsonSerializer.Serialize(entries[12].id));
        panel.BeginDrag(10, 15);
        panel.DragTo(new Point(80, 105));
        require(((TranslateTransform)list.Children[11].RenderTransform).Y == -44, "Downward drag opens a gap at the destination");
        panel.EndDrag(new Point(80, 105));
        CheckCommand("move", JsonSerializer.Serialize(new { entries[10].id, anchor = entries[12].id, after = true }));
        panel.BeginDrag(13, 15);
        panel.DragTo(new Point(80, 60));
        require(((TranslateTransform)list.Children[11].RenderTransform).Y == 44, "Upward drag previews the new order");
        panel.EndDrag(new Point(80, 60));
        CheckCommand("move", JsonSerializer.Serialize(new { entries[13].id, anchor = entries[11].id, after = false }));
        panel.BeginDrag(12, 15);
        panel.EndDrag(new Point(-5, 25));
        panel.BeginDrag(12, 15);
        panel.EndDrag(new Point(80, 106));
        RowButton(12, 1).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckCommand("remove", JsonSerializer.Serialize(entries[12].id));
        require(!link.CommandAsync(track, "remove", queueId: entries[1].id).GetAwaiter().GetResult() &&
            !link.CommandAsync(track, "move", queueId: entries[2].id, anchor: entries[1].id).GetAwaiter().GetResult(),
            "Ambiguous removes and drag destinations are blocked");
        require(!link.CommandAsync(track, "queue", queueId: entries[1].id).GetAwaiter().GetResult(),
            "Disabled queue entries cannot be selected");
        panel.BeginDrag(12, 15);
        panel.DragTo(new Point(80, 45));
        Send(sample[..^1] + ",\"queue\":[]}");
        require(SpinWait.SpinUntil(() => link.Current?.Queue?.Count == 0, 2000) &&
            !link.CommandAsync(track, "queue", queueId: entries[12].id).GetAwaiter().GetResult(),
            "Clearing the queue invalidates old rows");
        page.Show(now);
        panel.EndDrag(new Point(80, 45));
        require(list.Children.OfType<TextBlock>().Single().Text == "Nothing queued", "Empty queue is labelled");
        Send("""{"version":1,"track":null}""");
        require(SpinWait.SpinUntil(() => link.Current == null, 2000), "No track clears the link");
        page.Show(now with { Spotify = null });
        require(panel.Visibility == Visibility.Collapsed && timeline.Visibility == Visibility.Collapsed && controls.Count(b => b.Visibility == Visibility.Visible) == 3 &&
            words.Children.OfType<TextBlock>().Count(t => t.Visibility == Visibility.Visible) == 2, "Regular media keeps its compact layout");
        Send(sample);
        require(SpinWait.SpinUntil(() => link.Current != null, 2000), "Playback can resume");
        socket.Abort();
        require(SpinWait.SpinUntil(() => link.Current == null, 2000), "Closing Spotify clears stale data");
    }
}
