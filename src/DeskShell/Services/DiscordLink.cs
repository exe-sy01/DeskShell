using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DeskShell.Services;

public sealed record VoicePeer(string Id, string Name, string? Avatar, bool Speaking, bool Muted, bool Deafened,
    bool Friend = false, bool LocalMuted = false, bool SelfMuted = false, bool SelfDeafened = false,
    bool Streaming = false, bool Video = false, bool ServerMuted = false, bool ServerDeafened = false)
{
    public string Status => string.Join(" · ", new string?[] {
        LocalMuted ? "Muted for you" : null,
        ServerDeafened ? "Server deafened" : ServerMuted ? "Server muted" : null,
        SelfDeafened ? "Deafened" : SelfMuted ? "Muted" : Speaking ? "Speaking" : null,
        Streaming ? "Sharing screen" : null, Video ? "Camera on" : null
    }.Where(s => s != null).DefaultIfEmpty("Listening"));
}

public sealed record VoiceCall(string Channel, string? Server, IReadOnlyList<VoicePeer> Peers,
    string ChannelId = "", string SelfId = "", bool Controls = false, int Client = 0, string Process = "")
{
    public VoicePeer? Self => Peers.FirstOrDefault(p => p.Id == SelfId);
}

/// <summary>A DM, group DM or direct mention you haven't read yet.</summary>
public sealed record DiscordMessage(string Id, string ChannelId, string? GuildId, string Kind, string? Channel, string? Server,
    string Author, string? Avatar, string Text, bool Quiet, string ClientProcess, DateTime Arrived, bool Friend = false)
{
    /// <summary>"Alex", "Alex · Group name" or "Alex · #general".</summary>
    public string Title => Kind switch
    {
        "dm" => Author,
        "group" => $"{Author} · {Channel ?? "Group"}",
        _ => Channel != null ? $"{Author} · #{Channel}" : Author
    };
}

/// <summary>
/// What's happening in Discord, as reported by the AIChat Vencord plugin (deskshell.ts) over a
/// WebSocket to 127.0.0.1:47390: the voice call you're in (who's speaking, who's muted) and DMs
/// and mentions you haven't read. Only Discord's own pages may connect (checked by their Origin),
/// and new plugins verify the shell before enabling call controls. Older plugins remain read-only.
/// </summary>
public static class DiscordLink
{
    public const int Port = 47390;
    static readonly string[] AllowedOrigins = ["https://discord.com", "https://canary.discord.com", "https://ptb.discord.com"];

    static TcpListener? _listener;
    static CancellationTokenSource? _stop;
    static Dispatcher? _ui;
    static int _nextClient;
    static readonly Dictionary<int, Session> _sessions = [];
    static readonly Dictionary<string, long> _failedPairings = [];
    static byte[]? _key;
    static long _revision;
    // Each connected Discord (stable, PTB, Canary) reports its own call; the latest one wins.
    static readonly Dictionary<int, (VoiceCall? Call, long At)> _clients = new();
    // Discord re-sends the same call many times a second (any voice change in the server fires it); repeats are ignored.
    static readonly Dictionary<int, string> _lastVoiceFrame = new();
    // Which Discord each connection is (its process name), to open messages in the right one
    static readonly Dictionary<int, string> _clientProcesses = new();
    const int MaxMessages = 50;
    static readonly List<DiscordMessage> _messages = new();
    // Several Discords signed in to one account each report the same message
    static readonly HashSet<string> _seenMessages = new();
    static readonly Queue<string> _seenOrder = new();
    static readonly Dictionary<string, ImageSource> AvatarCache = new();

    static volatile bool _inUse;

    /// <summary>
    /// The AIChat plugin has reported in since DeskShell started and Discord messages are on: it brings DMs and
    /// mentions with profile pictures, so Discord's own Windows notifications for them would only be repeats.
    /// </summary>
    public static bool CoversNotifications => _inUse && App.Settings.Island.DiscordMessages;

    internal static string ConnectionStatus
    {
        get
        {
            lock (_clients)
            {
                if (_listener == null) return "Discord bridge offline";
                var states = _clients.Keys.Select(id => _clientProcesses[id] +
                    (_sessions[id].Paired ? " connected" : " read-only · restart Discord after updating AIChat")).ToList();
                foreach (var (name, at) in _failedPairings)
                    if (Environment.TickCount64 - at < 120_000)
                        states.Add($"Pairing incomplete. Quit {name} from its tray menu and reopen it to load the AIChat update.");
                return states.Count > 0 ? string.Join("   ·   ", states) : "Waiting for Equicord’s AIChat plugin";
            }
        }
    }

    /// <summary>A Windows notification id (AUMID) of Discord, PTB or Canary.</summary>
    public static bool IsDiscordApp(string appId) => appId.Contains("discord", StringComparison.OrdinalIgnoreCase);

    /// <summary>The call you're in, or null.</summary>
    public static VoiceCall? Call { get; private set; }

    /// <summary>Raised on the UI thread when the call changes (joined, left, someone speaks…).</summary>
    public static event Action? CallChanged;

    /// <summary>Unread messages, newest first (UI thread only).</summary>
    public static IReadOnlyList<DiscordMessage> Messages => _messages;

    /// <summary>A new message, raised on the UI thread after <see cref="Messages"/> changes.</summary>
    public static event Action<DiscordMessage>? MessageArrived;

    /// <summary>Messages were read, deleted or added.</summary>
    public static event Action? MessagesChanged;

    public static void Start() => Start(Port, null);

    internal static int Start(int port, byte[]? testKey)
    {
        _ui = Dispatcher.CurrentDispatcher;
        lock (_clients) _failedPairings.Clear();
        _stop = new CancellationTokenSource();
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
        }
        catch (SocketException ex)
        {
            Log.Error($"Can't listen for Discord voice calls on port {Port}", ex);
            _listener = null;
            return 0;
        }
        _key = testKey;
        if (port == Port)
        {
            try
            {
                var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShell");
                Directory.CreateDirectory(root);
                var key = RandomNumberGenerator.GetBytes(32);
                File.WriteAllBytes(Path.Combine(root, "discord-voice.key"), key);
                _key = key;
            }
            catch (Exception ex) { Log.Error("Discord pairing unavailable", ex); }
        }
        _ = AcceptLoopAsync(_stop.Token);
        return ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public static void Stop()
    {
        _stop?.Cancel();
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    static async Task AcceptLoopAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested && _listener != null)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(stop).ConfigureAwait(false); }
            catch { return; }
            var id = Interlocked.Increment(ref _nextClient);
            _ = Task.Run(() => ServeAsync(client, id, stop));
        }
    }

    sealed record Pending(string Id, string Channel, string Self, string Target, string Action, bool Value)
    {
        internal readonly TaskCompletionSource<bool> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Accepted;
    }

    sealed class Session(WebSocket socket)
    {
        internal bool Paired;
        internal Pending? Request;
        readonly SemaphoreSlim _write = new(1);

        internal async Task Send(object packet, CancellationToken token)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(packet);
            await _write.WaitAsync(token);
            try { await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, token); }
            finally { _write.Release(); }
        }
    }

    static async Task ServeAsync(TcpClient client, int id, CancellationToken stop)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var opening = CancellationTokenSource.CreateLinkedTokenSource(stop);
                opening.CancelAfter(5000);
                var origin = await LocalWebSocket.HandshakeAsync(stream, AllowedOrigins, opening.Token);
                if (origin == null) return;
                using var socket = WebSocket.CreateFromStream(stream, true, null, Timeout.InfiniteTimeSpan);
                var session = new Session(socket);
                var process = ClientProcess(origin);
                lock (_clients)
                {
                    _clientProcesses[id] = process;
                    _sessions[id] = session;
                }
                var buffer = new byte[128 * 1024];
                while (!stop.IsCancellationRequested)
                {
                    int length = 0;
                    ValueWebSocketReceiveResult part;
                    do
                    {
                        part = await socket.ReceiveAsync(buffer.AsMemory(length), stop);
                        if (part.MessageType != WebSocketMessageType.Text) return;
                        length += part.Count;
                        if (length >= buffer.Length) return;
                    } while (!part.EndOfMessage);
                    try
                    {
                        using var doc = JsonDocument.Parse(buffer.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 10 });
                        var root = doc.RootElement;
                        if (root.ValueKind != JsonValueKind.Object) continue;
                        switch (Text(root, "type"))
                        {
                            case "voice-hello":
                                var nonce = Text(root, "challenge");
                                if (session.Paired || !Guid.TryParseExact(nonce, "D", out _) || _key == null) return;
                                var proof = Convert.ToHexStringLower(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(nonce!)));
                                await session.Send(new { type = "voice-proof", proof }, stop);
                                session.Paired = true;
                                break;
                            case "voice-result":
                                lock (_clients)
                                {
                                    if (session.Request is { } pending && pending.Id == Text(root, "request"))
                                    {
                                        pending.Accepted = Flag(root, "ok");
                                        if (!pending.Accepted) pending.Result.TrySetResult(false);
                                        else CheckResult(pending, _clients.GetValueOrDefault(id).Call);
                                    }
                                }
                                break;
                            case "voice":
                                var raw = root.GetRawText();
                                lock (_clients)
                                {
                                    _inUse = true;
                                    if (!_clients.ContainsKey(id))
                                    {
                                        _failedPairings.Remove(process);
                                        Log.Info($"{process} AIChat connected ({(session.Paired ? "paired" : "read-only")})");
                                    }
                                    if (_lastVoiceFrame.GetValueOrDefault(id) == raw) continue;
                                    _lastVoiceFrame[id] = raw;
                                    var call = ParseCall(root, id, process, session.Paired);
                                    _clients[id] = (call, ++_revision);
                                    if (session.Request is { } request) CheckResult(request, call);
                                }
                                Publish();
                                break;
                            case "message":
                                OnDiscordMessage(id, root);
                                break;
                            case "message-read":
                                var channel = Text(root, "channelId");
                                RemoveMessages(m => m.ChannelId == channel);
                                break;
                            case "message-deleted":
                                var deleted = Text(root, "id");
                                RemoveMessages(m => m.Id == deleted);
                                break;
                        }
                    }
                    catch (JsonException) { continue; }
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
                // Discord closed or reloaded.
            }
            catch (Exception ex) { Log.Error("Discord voice connection failed", ex); }
            finally
            {
                lock (_clients)
                {
                    if (_sessions.Remove(id, out var session))
                    {
                        session.Request?.Result.TrySetResult(false);
                        if (!stop.IsCancellationRequested && session.Paired && !_clients.ContainsKey(id))
                        {
                            var name = _clientProcesses[id];
                            if (!_failedPairings.ContainsKey(name))
                                Log.Info($"{name} AIChat disconnected before sending voice state. Fully quit and reopen Discord after updating.");
                            _failedPairings[name] = Environment.TickCount64;
                        }
                    }
                    _clients.Remove(id);
                    _lastVoiceFrame.Remove(id);
                    _clientProcesses.Remove(id);
                    _inUse = _clients.Count > 0;
                }
                Publish();
            }
        }
    }

    static bool? State(VoiceCall? call, Pending request)
    {
        if (call == null || !call.Controls || call.ChannelId != request.Channel || call.SelfId != request.Self ||
            call.Peers.FirstOrDefault(p => p.Id == request.Target) is not { } peer) return null;
        return request.Action switch
        {
            "mic" when peer == call.Self && !peer.SelfDeafened => peer.SelfMuted,
            "deaf" when peer == call.Self => peer.SelfDeafened,
            "local" when peer != call.Self => peer.LocalMuted,
            _ => null
        };
    }

    static void CheckResult(Pending request, VoiceCall? call)
    {
        if (State(call, request) is not bool value) request.Result.TrySetResult(false);
        else if (request.Accepted && request.Value == value) request.Result.TrySetResult(true);
    }

    internal static bool Busy(int client)
    {
        lock (_clients) return _sessions.GetValueOrDefault(client)?.Request != null;
    }

    internal static async Task<bool> SetVoice(VoiceCall call, string action, string target, bool value)
    {
        var request = new Pending(Guid.NewGuid().ToString("N"), call.ChannelId, call.SelfId, target, action, value);
        Session session;
        lock (_clients)
        {
            if (App.Private || !_sessions.TryGetValue(call.Client, out var current) || current.Request != null ||
                State(_clients.GetValueOrDefault(call.Client).Call, request) is not bool previous || previous == value) return false;
            session = current;
            session.Request = request;
        }
        Publish();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await session.Send(new { type = "voice-control", request = request.Id, channelId = call.ChannelId,
                selfId = call.SelfId, action, target, value }, timeout.Token);
            return await request.Result.Task.WaitAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or InvalidOperationException or OperationCanceledException)
        { return false; }
        finally
        {
            lock (_clients) session.Request = null;
            Publish();
        }
    }


    // ---------- messages ----------

    static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static bool IsSnowflake(string? id) => !string.IsNullOrEmpty(id) && id.Length <= 24 && id.All(char.IsAsciiDigit);

    /// <summary>Discord's own picture servers only; a message can't make DeskShell fetch from anywhere else.</summary>
    static string? SafeAvatar(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && (uri.Host is "cdn.discordapp.com" or "media.discordapp.net" || uri.Host.EndsWith(".discordapp.com", StringComparison.OrdinalIgnoreCase))
            ? url : null;

    static string ClientProcess(string origin) => origin.ToLowerInvariant() switch
    {
        "https://canary.discord.com" => "DiscordCanary",
        "https://ptb.discord.com" => "DiscordPTB",
        _ => "Discord"
    };

    static void OnDiscordMessage(int client, JsonElement root)
    {
        var id = Text(root, "id");
        var channel = Text(root, "channelId");
        var guild = Text(root, "guildId");
        if (!IsSnowflake(id) || !IsSnowflake(channel) || (guild != null && !IsSnowflake(guild))) return;

        var author = root.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
        var isObject = author.ValueKind == JsonValueKind.Object;
        var text = (Text(root, "text") ?? "").ReplaceLineEndings(" ");
        string process;
        lock (_clients) process = _clientProcesses.GetValueOrDefault(client, "Discord");
        var message = new DiscordMessage(id!, channel!, guild, Text(root, "kind") ?? "dm", Text(root, "channel"), Text(root, "server"),
            (isObject ? Text(author, "name") : null) ?? "Someone", isObject ? SafeAvatar(Text(author, "avatar")) : null,
            text.Length > 300 ? text[..300] : text, Flag(root, "quiet"), process, DateTime.Now, isObject && Flag(author, "friend"));

        _ui?.InvokeAsync(() =>
        {
            if (!_seenMessages.Add(message.Id)) return;
            _seenOrder.Enqueue(message.Id);
            while (_seenOrder.Count > 500) _seenMessages.Remove(_seenOrder.Dequeue());
            _messages.Insert(0, message);
            if (_messages.Count > MaxMessages) _messages.RemoveAt(_messages.Count - 1);
            MessageArrived?.Invoke(message);
            MessagesChanged?.Invoke();
        });
    }

    static void RemoveMessages(Predicate<DiscordMessage> match) =>
        _ui?.InvokeAsync(() =>
        {
            if (_messages.RemoveAll(match) > 0) MessagesChanged?.Invoke();
        });

    /// <summary>
    /// Opens a message in the Discord it came from: handing that copy a discord:// link brings it
    /// forward at the message. Windows only knows one Discord as the link's owner (whichever
    /// installed last), so that's the fallback when the right copy can't be found.
    /// </summary>
    public static void Open(DiscordMessage message)
    {
        RemoveMessages(m => m.ChannelId == message.ChannelId);
        var url = $"discord://-/channels/{message.GuildId ?? "@me"}/{message.ChannelId}/{message.Id}";
        try
        {
            var exe = RunningExe(message.ClientProcess);
            if (exe != null)
            {
                var start = new ProcessStartInfo(exe) { UseShellExecute = false };
                foreach (var arg in new[] { "--url", "--", url }) start.ArgumentList.Add(arg);
                Process.Start(start);
                return;
            }
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't open a Discord message", ex);
        }
    }

    static string? RunningExe(string processName)
    {
        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } path) return path;
                }
                catch
                {
                    // can't read this one; try the next
                }
            }
        }
        return null;
    }

    /// <summary>A Discord profile picture, cached for recently seen people.</summary>
    public static ImageSource? Avatar(string? url)
    {
        if (url == null) return null;
        if (AvatarCache.TryGetValue(url, out var cached)) return cached;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(url);
            image.DecodePixelWidth = 64;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            if (AvatarCache.Count >= 256) AvatarCache.Remove(AvatarCache.Keys.First());
            AvatarCache[url] = image;
            return image;
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't load a Discord avatar", ex);
            return null;
        }
    }

    // ---------- voice ----------

    static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    static VoiceCall? ParseCall(JsonElement root, int client, string process, bool paired)
    {
        if (!root.TryGetProperty("channel", out var channel) || channel.ValueKind != JsonValueKind.Object) return null;
        var self = Text(root, "selfId") ?? "";
        var channelId = Text(channel, "id") ?? "";
        var peers = new List<VoicePeer>();
        var seen = new HashSet<string>();
        if (root.TryGetProperty("peers", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in list.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Object || Text(p, "id") is not { } id || !IsSnowflake(id) ||
                    (peers.Count >= 100 && id != self) || !seen.Add(id)) continue;
                bool mine = id == self, local = !mine && Flag(p, "localMuted");
                peers.Add(new VoicePeer(id, Text(p, "name") ?? "Someone", SafeAvatar(Text(p, "avatar")),
                    Flag(p, "speaking"), Flag(p, "muted") || Flag(p, "selfMuted") || local,
                    Flag(p, "deafened") || Flag(p, "selfDeafened"), !mine && Flag(p, "friend"), local,
                    Flag(p, "selfMuted"), Flag(p, "selfDeafened"), Flag(p, "streaming"), Flag(p, "video"),
                    Flag(p, "muted"), Flag(p, "deafened")));
            }
        }
        var controls = paired && Flag(root, "controls") && IsSnowflake(channelId) && seen.Contains(self);
        return new VoiceCall(Text(channel, "name") ?? "Voice call", Text(root, "server"), peers,
            channelId, self, controls, client, process);
    }

    static void Publish() => _ui?.InvokeAsync(() =>
    {
        lock (_clients)
            Call = _clients.Values.Where(c => c.Call != null).OrderByDescending(c => c.At).Select(c => c.Call).FirstOrDefault();
        CallChanged?.Invoke();
    });
}
