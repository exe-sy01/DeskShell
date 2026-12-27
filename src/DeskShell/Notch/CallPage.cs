using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using DeskShell.Services;

namespace DeskShell.Notch;

sealed class CallPage(NotchContext context) : NotchPage(context)
{
    public override string Id => "call";
    public override string Title => "Voice call";
    public override string Glyph => "\uE95B";

    readonly TextBlock _channel = UI.Label("", 18, true, font: UI.Display);
    readonly TextBlock _server = UI.Label("", 12, brush: UI.Dim);
    readonly TextBlock _count = UI.Label("", 13, true);
    readonly TextBlock _talking = UI.Label("", 12, brush: UI.Dim);
    readonly TextBlock _notice = UI.Label("", 11.5, brush: UI.Dim);
    readonly StackPanel _self = new(), _people = new();
    readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal };
    readonly Dictionary<string, Person> _rows = [];
    readonly Button _mic = ControlButton();
    readonly Button _deaf = ControlButton();
    readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    VoiceCall? _current;
    Person? _me;
    string? _problem;

    protected override UIElement Build()
    {
        var left = new DockPanel();
        _server.Margin = new Thickness(0,3,0,0);
        var info = new StackPanel { Children = { _channel, _server } };
        DockPanel.SetDock(info, Dock.Top);
        left.Children.Add(info);
        _mic.Click += (_, _) => { if (_current?.Self is { } me) Change("mic", me.Id, !me.SelfMuted); };
        _deaf.Click += (_, _) => { if (_current?.Self is { } me) Change("deaf", me.Id, !me.SelfDeafened); };
        _mic.Margin = new Thickness(0,0,6,0);
        _actions.Children.Add(_mic);
        _actions.Children.Add(_deaf);
        _notice.TextWrapping = TextWrapping.Wrap;
        _notice.Margin = new Thickness(0,7,0,0);
        var foot = new StackPanel { Children = { _actions, _notice } };
        DockPanel.SetDock(foot, Dock.Bottom);
        left.Children.Add(foot);
        _self.VerticalAlignment = VerticalAlignment.Center;
        left.Children.Add(_self);

        var panel = new Border { Background = UI.Card, BorderBrush = UI.CardEdge, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(17), Padding = new Thickness(15,12,15,12), Width = 276,
            Margin = new Thickness(0,0,16,0), Child = left };
        var header = new DockPanel { Margin = new Thickness(3,3,10,7) };
        DockPanel.SetDock(_talking, Dock.Right);
        header.Children.Add(_talking);
        header.Children.Add(_count);
        DockPanel.SetDock(header, Dock.Top);
        _scroll.Content = _people;
        var list = new DockPanel { Children = { header, _scroll } };
        var page = new DockPanel { Children = { panel, list } };
        page.Loaded += (_, _) => { DiscordLink.CallChanged += Refresh; Refresh(); };
        page.Unloaded += (_, _) => DiscordLink.CallChanged -= Refresh;
        return page;
    }

    static Button ControlButton() => new() { Style = (Style)Application.Current.FindResource("PillButton"),
        MinWidth = 95, Height = 33, Padding = new Thickness(11,0,11,0) };

    static void StyleButton(Button button, bool active, string label, string icon, string hint, bool enabled)
    {
        button.Tag = icon;
        button.Content = label;
        button.ToolTip = hint;
        AutomationProperties.SetName(button, hint);
        button.IsEnabled = enabled;
        button.Opacity = enabled ? 1 : .52;
        button.Style = (Style)Application.Current.FindResource(active ? "AccentButton" : "PillButton");
    }

    internal static Border FriendBadge() => new()
    {
        Background = UI.Raised, Padding = new Thickness(7,2,7,2), CornerRadius = new CornerRadius(7),
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(7,0,0,0), Child = UI.Label("Friend", 10.5, true, UI.Accent)
    };

    sealed class Person
    {
        readonly Border _face = new() { Margin = new Thickness(0,0,10,0) };
        readonly TextBlock _name = UI.Label("", 13, true);
        readonly TextBlock _status = UI.Label("", 11.5);
        readonly Border _friend = FriendBadge();
        readonly Button? _local;
        VoicePeer? _peer;
        internal readonly DockPanel Row = new() { Height = 52, Margin = new Thickness(3,0,8,2) };

        internal Person(Action<VoicePeer>? change)
        {
            Row.Children.Add(_face);
            if (change != null)
            {
                _local = ControlButton();
                _local.Margin = new Thickness(8,0,0,0);
                _local.Click += (_, _) => { if (_peer != null) change(_peer); };
                DockPanel.SetDock(_local, Dock.Right);
                Row.Children.Add(_local);
            }
            _name.MaxWidth = change == null ? 174 : 177;
            _status.Margin = new Thickness(0,2,0,0);
            var identity = new StackPanel { Orientation = Orientation.Horizontal, Children = { _name, _friend } };
            Row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { identity, _status } });
        }

        internal void Show(VoicePeer peer, bool available, bool busy)
        {
            if (peer != _peer)
            {
                _peer = peer;
                _face.Child = Avatars.Make(peer, _local == null ? 44 : 38);
                _name.Text = _local == null ? "You · " + peer.Name : peer.Name;
                _name.ToolTip = peer.Name;
                _friend.Visibility = peer.Friend ? Visibility.Visible : Visibility.Collapsed;
                _status.Text = peer.Status;
                _status.ToolTip = peer.Status;
                _status.Foreground = peer.Speaking && !peer.Muted ? Avatars.Talking : UI.Dim;
            }
            if (_local == null) return;
            _local.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            var action = peer.LocalMuted ? "Unmute" : "Mute";
            StyleButton(_local, peer.LocalMuted, action, peer.LocalMuted ? "\uE767" : "\uE74F",
                $"{action} {peer.Name} for you", !busy);
        }
    }

    async void Change(string action, string target, bool value)
    {
        if (_current is not { Controls: true } call || DiscordLink.Busy(call.Client)) return;
        _problem = null;
        var success = await DiscordLink.SetVoice(call, action, target, value);
        if (_current?.Client != call.Client || _current.ChannelId != call.ChannelId) return;
        _problem = success ? null : "Change unconfirmed. Check Discord.";
        Refresh();
    }

    public override void Refresh()
    {
        var call = DiscordLink.Call;
        if (call?.Client != _current?.Client || call?.ChannelId != _current?.ChannelId || call?.SelfId != _current?.SelfId)
        {
            _problem = null;
            _people.Children.Clear();
            _rows.Clear();
            _self.Children.Clear();
            _me = null;
            _scroll.ScrollToTop();
        }
        _current = call;
        _channel.Text = call?.Channel ?? "No voice call";
        _channel.ToolTip = _channel.Text;
        var client = call?.Process switch { "DiscordPTB" => "Discord PTB", "DiscordCanary" => "Discord Canary", _ => "Discord" };
        _server.Text = call == null ? "" : string.Join(" · ", new[] { call.Server, client }.Where(t => !string.IsNullOrEmpty(t)));
        _server.ToolTip = _server.Text;
        _actions.Visibility = call?.Controls == true ? Visibility.Visible : Visibility.Collapsed;
        if (call == null)
        {
            _count.Text = _talking.Text = "";
            _notice.Text = "Join a call in Discord to see people here.";
            return;
        }

        bool busy = DiscordLink.Busy(call.Client);
        if (call.Self is { } me)
        {
            if (_me == null)
            {
                _me = new Person(null);
                _self.Children.Add(_me.Row);
            }
            _me.Show(me, call.Controls, busy);
            StyleButton(_mic, me.SelfMuted, me.SelfMuted ? "Unmute" : "Mute", "\uE720",
                me.SelfDeafened ? "Undeafen first" : me.SelfMuted ? "Unmute my microphone" : "Mute my microphone", !busy && !me.SelfDeafened);
            StyleButton(_deaf, me.SelfDeafened, me.SelfDeafened ? "Undeafen" : "Deafen", "\uE7F6",
                me.SelfDeafened ? "Undeafen myself" : "Deafen myself", !busy);
        }
        _notice.Text = !call.Controls ? "Restart Discord with the updated AIChat plugin to enable controls."
            : busy ? "Waiting for Discord…" : _problem ?? "Muting others only affects your audio.";
        _count.Text = call.Peers.Count == 1 && call.Self != null ? "Only you in this call" : $"{call.Peers.Count} in voice";
        var speaking = call.Peers.Count(p => p.Speaking && !p.Muted);
        _talking.Text = speaking > 0 ? $"{speaking} speaking" : "";
        _talking.Foreground = Avatars.Talking;
        foreach (var id in _rows.Keys.Except(call.Peers.Select(p => p.Id)).ToArray())
        {
            _people.Children.Remove(_rows[id].Row);
            _rows.Remove(id);
        }
        foreach (var peer in call.Peers.Where(p => p.Id != call.SelfId))
        {
            if (!_rows.TryGetValue(peer.Id, out var row))
            {
                row = _rows[peer.Id] = new Person(p => Change("local", p.Id, !p.LocalMuted));
                _people.Children.Add(row.Row);
            }
            row.Show(peer, call.Controls, busy);
        }
    }
}
