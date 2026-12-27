using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskShell;
using DeskShell.Notch;
using DeskShell.Services;

internal static class DiscordSmoke
{
    internal static void Run(Action<bool,string> check)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        var uri = new Uri($"ws://127.0.0.1:{DiscordLink.Start(0, key)}");
        using var deadline = new CancellationTokenSource(15000);
        using var client = new ClientWebSocket();
        using var old = new ClientWebSocket();
        var page = new CallPage(null!);
        var host = new Window { Top = -10000, Left = -10000, Width = 732, Height = 238, ShowActivated = false,
            ShowInTaskbar = false, WindowStyle = WindowStyle.None, Background = UI.Background, Content = page.View };
        void Wait(Func<bool> match, string what)
        {
            var end = Environment.TickCount64 + 2500;
            do { DrawerSmoke.Pump(25); } while (!match() && Environment.TickCount64 < end);
            check(match(), what);
        }
        void Send(object value, ClientWebSocket? socket = null) =>
            (socket ?? client).SendAsync(new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(value)), WebSocketMessageType.Text,
                true, deadline.Token).GetAwaiter().GetResult();
        JsonElement Read()
        {
            var buffer = new byte[4096];
            var result = client.ReceiveAsync(new ArraySegment<byte>(buffer), deadline.Token).GetAwaiter().GetResult();
            return JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0,result.Count));
        }
        void Frame(bool mic = false, bool deaf = false, bool local = false, bool speaking = true) =>
            Send(new { type = "voice", channel = new { id = "222", name = "Studio" }, server = "DeskShell", selfId = "1", controls = true,
                peers = new object[] {
                    new { id = "1", name = "Alex", selfMuted = mic, selfDeafened = deaf },
                    new { id = "2", name = "Harper", friend = true, localMuted = local, speaking, selfMuted = false, streaming = true },
                    new { id = "3", name = "Jordan", muted = true, avatar = "https://example.org/blocked" },
                    new { id = "4", name = "Morgan", video = true }
                } });
        Button Button(string name) => Find<Button>(host).Single(b => AutomationProperties.GetName(b) == name);
        JsonElement Click(string label, string action, string target, bool value)
        {
            var button = Button(label);
            check(button.IsEnabled, label);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var packet = Read();
            check(packet.GetProperty("action").GetString() == action && packet.GetProperty("target").GetString() == target &&
                packet.GetProperty("value").GetBoolean() == value && packet.GetProperty("selfId").GetString() == "1" &&
                packet.GetProperty("channelId").GetString() == "222", "Command is bound to the call and intended participant");
            return packet;
        }
        void Ack(JsonElement packet, bool ok = true) =>
            Send(new { type = "voice-result", request = packet.GetProperty("request").GetString(), ok });
        bool Ready() => DiscordLink.Call is { } call && !DiscordLink.Busy(call.Client);
        try
        {
            host.Show();
            using (var reload = new ClientWebSocket())
            {
                reload.Options.SetRequestHeader("Origin", "https://ptb.discord.com");
                reload.ConnectAsync(uri, deadline.Token).GetAwaiter().GetResult();
                Send(new { type = "voice-hello", challenge = Guid.NewGuid().ToString() }, reload);
                reload.ReceiveAsync(new ArraySegment<byte>(new byte[4096]), deadline.Token).GetAwaiter().GetResult();
                reload.Abort();
                Wait(() => DiscordLink.ConnectionStatus.Contains("Quit DiscordPTB") && !DiscordLink.CoversNotifications,
                    "Incomplete pairing suggests a full restart without claiming a connection");
            }
            old.Options.SetRequestHeader("Origin", "https://canary.discord.com");
            old.ConnectAsync(uri, deadline.Token).GetAwaiter().GetResult();
            Send(new { type = "voice", channel = new { id = "333", name = "Legacy" }, peers = new[] { new { id = "42", name = "Legacy", selfMuted = true } } },old);
            Wait(() => DiscordLink.Call is { Controls: false, Channel: "Legacy" } c && c.Peers[0].Muted, "Old plugin is read-only and still shows voice state");
            client.Options.SetRequestHeader("Origin", "https://ptb.discord.com");
            client.ConnectAsync(uri, deadline.Token).GetAwaiter().GetResult();
            var challenge = Guid.NewGuid().ToString();
            Send(new { type = "voice-hello", challenge });
            check(Read().GetProperty("proof").GetString() == Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(challenge))),
                "Shell proves local pairing for this connection");
            Frame();
            Wait(() => DiscordLink.Call is { Controls:true, Process:"DiscordPTB" }, "Separate PTB call receives controls");
            check(DiscordLink.ConnectionStatus.Contains("DiscordPTB connected") && !DiscordLink.ConnectionStatus.Contains("Quit DiscordPTB"),
                "First voice state clears the restart warning");
            var call = DiscordLink.Call!;
            check(call.Peers[2] is { Avatar:null, ServerMuted:true, LocalMuted:false } &&
                Find<TextBlock>(host).Count(t => t.IsVisible && t.Text == "Friend") == 1, "Friend badge, server mute and avatar filtering");
            if (Environment.GetEnvironmentVariable("DISCORD_PREVIEW") is { } path)
            {
                var render = new RenderTargetBitmap(732,238,96,96,PixelFormats.Pbgra32);
                render.Render(host);
                Clip.FromPicture(render).WritePicture(path);
            }
            var peer = Button("Mute Harper for you");
            Frame(speaking:false);
            Wait(() => DiscordLink.Call?.Peers[1].Speaking == false && peer == Button("Mute Harper for you"), "Speaking changes preserve the button under the pointer");
            check(!DiscordLink.SetVoice(call,"local","1",true).Result && !DiscordLink.SetVoice(call,"mic","2",true).Result,
                "Remote self controls and local self-mute are rejected");
            var mic = Click("Mute my microphone","mic","1",true);
            Ack(mic);
            DrawerSmoke.Pump(70);
            check(!Ready() && !DiscordLink.SetVoice(call,"mic","1",true).Result, "Acknowledgement alone cannot confirm a change or trigger a duplicate");
            Frame(mic:true);
            Wait(() => Ready() && DiscordLink.Call?.Self?.SelfMuted == true, "Discord confirmed microphone mute");
            var deaf = Click("Deafen myself","deaf","1",true);
            Frame(mic:true,deaf:true);
            Ack(deaf);
            Wait(() => Ready() && !Button("Undeafen first").IsEnabled, "Deafening locks the microphone control");
            var undeaf = Click("Undeafen myself","deaf","1",false);
            Ack(undeaf);
            Frame(mic:true);
            Wait(() => Ready() && DiscordLink.Call?.Self?.SelfDeafened == false, "Undeafening keeps the actual mic state");
            var local = Click("Mute Harper for you","local","2",true);
            Ack(local);
            Frame(mic:true,local:true);
            Wait(() => Ready() && DiscordLink.Call?.Peers[1].LocalMuted == true, "Local mute is independent of server mute");
            var reject = Click("Unmute Harper for you","local","2",false);
            Ack(reject,false);
            Wait(() => Ready() && Find<TextBlock>(host).Any(t => t.Text.Contains("unconfirmed")), "Rejected request leaves current state intact and shows feedback");
            Send(new { type = "message", id = "12", channelId = "33", kind = "dm", text = "Fixture", author = new { name = "Harper", friend = true } });
            Wait(() => DiscordLink.Messages is [{ Friend:true, Text:"Fixture" }], "Message delivery retains Friend status");
            Send(new { type = "message-read", channelId = "33" });
            Wait(() => DiscordLink.Messages.Count == 0, "Message read clears the notification");
            var pending = DiscordLink.SetVoice(DiscordLink.Call!, "mic", "1", false);
            Read();
            client.Abort();
            Wait(() => pending.IsCompleted && !pending.Result && DiscordLink.Call?.Channel == "Legacy", "Disconnect cancels the request and restores the other call");
            old.Abort();
            Wait(() => DiscordLink.Call == null && !DiscordLink.CoversNotifications, "Disconnected bridge releases voice and Windows notifications");
        }
        finally { host.Close(); DiscordLink.Stop(); }
    }

    static IEnumerable<T> Find<T>(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T item) yield return item;
            foreach (var other in Find<T>(child)) yield return other;
        }
    }
}
