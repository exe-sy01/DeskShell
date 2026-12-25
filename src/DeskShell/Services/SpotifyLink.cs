using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeskShell.Services;

internal sealed record SpotifyTrack(string Title, string Artist, string Album, string Context,
    string Next, bool Saved, bool Shuffle, int Repeat, int DurationMs, string? ControlId, bool CanSave)
{
    internal string Status => string.Join("  ·  ", new[]
    {
        "Spotify", Saved ? "Saved" : null, Shuffle ? "Shuffle" : null,
        Repeat switch { 1 => "Repeat all", 2 => "Repeat one", _ => null }
    }.Where(s => s != null));
}

internal sealed record SpotifyQueueItem(string Id, string Title, string Artist, bool Selectable, bool Movable, bool Removable);
internal sealed record SpotifySong(string Id, string Title, string Artist, string Album);

internal sealed record SpotifyUpdate(SpotifyTrack Track, int PositionMs, double Speed, long Received,
    IReadOnlyList<SpotifyQueueItem>? Queue, string QueueError)
{
    public int Position(long now) => (int)Math.Clamp(PositionMs + (now - Received) * Speed, 0, Track.DurationMs);
}

/// <summary>One Spotify desktop client. Controls are scoped to the current item and socket.</summary>
internal sealed class SpotifyLink : IDisposable
{
    const int Port = 47391;
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _send = new(1, 1);
    readonly ConcurrentDictionary<string, TaskCompletionSource<SpotifySong[]?>> _pending = new();
    volatile WebSocket? _socket;
    volatile SpotifyUpdate? _current;
    public SpotifyUpdate? Current => _current;
    public event Action? Changed;

    public int Start(int port = Port, byte[]? testKey = null)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            listener.Start(2);
            var bound = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = Task.Run(() => ListenAsync(listener, testKey, _stop.Token));
            return bound;
        }
        catch (SocketException ex)
        {
            listener.Dispose();
            Log.Error($"Spotify details unavailable on port {port}", ex);
            return 0;
        }
    }

    public void Dispose() => _stop.Cancel();

    public Task<SpotifySong[]?> SearchAsync(SpotifyTrack track, string query, CancellationToken token) =>
        RequestAsync(track, "search", query.Trim(), token);

    public async Task<bool> EnqueueAsync(SpotifyTrack track, SpotifySong song) =>
        await RequestAsync(track, "enqueue", song.Id, _stop.Token) != null;

    async Task<SpotifySong[]?> RequestAsync(SpotifyTrack track, string action, string input, CancellationToken token)
    {
        if (input.Length is 0 or > 120 || token.IsCancellationRequested) return null;
        var id = Guid.NewGuid().ToString("N");
        var response = new TaskCompletionSource<SpotifySong[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = response;
        try
        {
            if (!await SendAsync(track, action, input, requestId: id).ConfigureAwait(false)) return null;
            return await response.Task.WaitAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { return null; }
        finally { _pending.TryRemove(id, out _); }
    }

    void Reply(JsonElement root)
    {
        if (!_pending.TryGetValue(Field(root, "replyTo"), out var response)) return;
        if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
        {
            response.TrySetResult(null);
            return;
        }
        List<SpotifySong> items = [];
        if (root.TryGetProperty("songs", out var songs) && songs.ValueKind == JsonValueKind.Array)
        {
            foreach (var song in songs.EnumerateArray())
            {
                if (song.ValueKind != JsonValueKind.Object) continue;
                var id = Field(song, "id");
                var title = Field(song, "title");
                if (title.Length == 0 || !Guid.TryParseExact(id, "D", out _)) continue;
                items.Add(new(id, title, Field(song, "artist"), Field(song, "album")));
                if (items.Count == 20) break;
            }
        }
        response.TrySetResult(items.ToArray());
    }

    public Task<bool> CommandAsync(SpotifyTrack track, string action, int? position = null, string? queueId = null,
        string? anchor = null, bool after = false)
    {
        object? value = action switch
        {
            "save" when track.CanSave => !track.Saved,
            "shuffle" => !track.Shuffle,
            "repeat" => (track.Repeat + 1) % 3,
            "seek" when position >= 0 && position < track.DurationMs => position,
            "queue" or "remove" when queueId != null => queueId,
            "move" when queueId != null && anchor != null && anchor != queueId => new { id = queueId, anchor, after },
            _ => null
        };
        return value == null ? Task.FromResult(false) : SendAsync(track, action, value, queueId, anchor);
    }

    async Task<bool> SendAsync(SpotifyTrack track, string action, object value, string? queueId = null,
        string? anchor = null, string? requestId = null)
    {
        var socket = _socket;
        if (socket == null || track.ControlId == null) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(1500);
        try
        {
            await _send.WaitAsync(timeout.Token);
            try
            {
                var current = _current;
                if (_socket != socket || current?.Track.ControlId != track.ControlId) return false;
                if (queueId != null)
                {
                    var item = current.Queue?.FirstOrDefault(row => row.Id == queueId);
                    if (item == null || action == "queue" && !item.Selectable || action == "remove" && !item.Removable ||
                        action == "move" && (!item.Movable || !current.Queue!.Any(row => row.Id == anchor && row.Movable)))
                        return false;
                }
                var message = JsonSerializer.SerializeToUtf8Bytes(new { controlId = track.ControlId, action, value, requestId });
                await socket.SendAsync(message.AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
                return true;
            }
            finally { _send.Release(); }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    static byte[]? ReadKey()
    {
        try
        {
            var key = Convert.FromBase64String(File.ReadAllText(Path.Combine(Settings.Folder, "spicetify.key")));
            return key.Length == 32 ? key : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { return null; }
    }

    async Task ListenAsync(TcpListener listener, byte[]? testKey, CancellationToken stop)
    {
        using (listener)
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync(stop);
                    await ReceiveAsync(client.GetStream(), testKey, stop);
                }
                catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or JsonException)
                {
                    // Reload, missed heartbeat or an invalid message. Drop any stale information.
                }
                catch (Exception ex)
                {
                    Log.Error("Spotify link failed", ex);
                    return;
                }
                finally
                {
                    _socket = null;
                    foreach (var request in _pending.Values) request.TrySetResult(null);
                    Publish(null);
                }
            }
        }
    }

    async Task ReceiveAsync(NetworkStream stream, byte[]? testKey, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(3000);
        if (await LocalWebSocket.HandshakeAsync(stream, ["https://xpui.app.spotify.com"], timeout.Token) == null) return;

        using var socket = WebSocket.CreateFromStream(stream, isServer: true, null, Timeout.InfiniteTimeSpan);
        // A queue update includes up to 100 title/artist pairs. Ordinary heartbeats omit them.
        var buffer = new byte[128 * 1024];
        var first = true;
        var live = stream.Socket.LocalEndPoint is IPEndPoint { Port: Port };
        while (!stop.IsCancellationRequested)
        {
            timeout.CancelAfter(12000);
            var length = 0;
            ValueWebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(buffer.AsMemory(length), timeout.Token);
                if (part.MessageType != WebSocketMessageType.Text) return;
                length += part.Count;
                if (length >= buffer.Length) return;
            } while (!part.EndOfMessage);

            using var json = JsonDocument.Parse(buffer.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 4 });
            var root = json.RootElement;
            if (first)
            {
                first = false;
                if (live) Log.Info("Spicetify connected");
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("challenge", out var challenge)
                    && challenge.ValueKind == JsonValueKind.String && Guid.TryParseExact(challenge.GetString(), "D", out _))
                {
                    var key = live ? ReadKey() : testKey;
                    if (key != null)
                    {
                        var proof = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(challenge.GetString()!));
                        var reply = JsonSerializer.SerializeToUtf8Bytes(new { proof });
                        await socket.SendAsync(reply.AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
                        _socket = socket;
                    }
                    continue;
                }
            }
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("replyTo", out _))
            {
                if (_socket == socket) Reply(root);
                continue;
            }
            var update = Parse(root, _socket == socket);
            if (live && update?.Track.ControlId != null && _current?.Track.ControlId == null)
                Log.Info("Spicetify controls ready");
            if (live && update?.Queue is { Count: > 0 } rows && _current?.Queue is not { Count: > 0 })
                Log.Info(rows.Any(r => r.Movable && r.Removable) ? "Spotify queue ready for reordering and removal" :
                    rows.Any(r => r.Selectable) ? "Spotify queue ready for selection" : "Spotify queue available for display");
            Publish(update);
        }
    }

    void Publish(SpotifyUpdate? update)
    {
        var previous = _current;
        _current = update;
        // Only the visible Music page samples the clock. Don't refresh artwork on heartbeats.
        if (previous?.Track != update?.Track || previous?.Queue != update?.Queue || previous?.QueueError != update?.QueueError)
            Changed?.Invoke();
    }

    static string Field(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: <= 240 } s && !s.Any(char.IsControl) ? s.Trim() : "";

    IReadOnlyList<SpotifyQueueItem>? ReadQueue(JsonElement root, string? controlId)
    {
        if (controlId == null) return null;
        if (!root.TryGetProperty("queue", out var rows))
            return _current?.Track.ControlId == controlId ? _current.Queue : null;
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 100) return null;
        var items = new List<SpotifyQueueItem>();
        var ids = new HashSet<string>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var id = Field(row, "id");
            var title = Field(row, "title");
            if (!Guid.TryParseExact(id, "D", out _) || title.Length == 0 || !ids.Add(id)) continue;
            bool Has(string key) => row.TryGetProperty(key, out var flag) && flag.ValueKind == JsonValueKind.True;
            items.Add(new(id, title, Field(row, "artist"), Has("selectable"), Has("movable"), Has("removable")));
        }
        return items;
    }

    SpotifyUpdate? Parse(JsonElement root, bool controls)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var v)
            || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != 1
            || !root.TryGetProperty("track", out var t) || t.ValueKind != JsonValueKind.Object) return null;

        string Text(string key) => Field(t, key);
        bool Flag(string key) => t.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
        double Number(string key, double max) => t.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out var n) && n >= 0 && n <= max ? n : 0;
        var title = Text("title");
        if (title.Length == 0) return null;
        var id = Text("controlId");
        var track = new SpotifyTrack(title, Text("artist"), Text("album"), Text("context"), Text("next"),
            Flag("saved"), Flag("shuffle"), (int)Number("repeat", 2), (int)Number("durationMs", 86400000),
            controls && Guid.TryParseExact(id, "D", out _) ? id : null, Flag("canSave"));
        return new(track, (int)Number("positionMs", 86400000), Number("speed", 5), Environment.TickCount64,
            ReadQueue(root, track.ControlId), Field(root, "queueError"));
    }
}
