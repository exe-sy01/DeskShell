using static TdLib.TdApi;
using Updates = TdLib.TdApi.Update;

namespace DeskShell.Services;

// Only active notifications are exposed. Historical snapshots and edits never
// trigger popups, and removals follow Telegram's notification group IDs.
internal sealed class TelegramFeed
{
    readonly Dictionary<long, string> _titles = [];
    readonly Dictionary<int, long> _chats = [];
    readonly Dictionary<(int Group, int Id), ToastItem> _items = [];
    internal IEnumerable<ToastItem> Items => _items.Values.OrderByDescending(t => t.Arrived).Take(60);
    internal void Clear() { _items.Clear(); _chats.Clear(); _titles.Clear(); }

    internal ToastItem? Apply(Updates update, bool preview)
    {
        ToastItem? latest = null;
        switch (update)
        {
            case Updates.UpdateNewChat chat: _titles[chat.Chat.Id] = chat.Chat.Title; break;
            case Updates.UpdateChatTitle title: _titles[title.ChatId] = title.Title; break;
            case Updates.UpdateActiveNotifications snapshot:
                _items.Clear();
                _chats.Clear();
                foreach (var group in snapshot.Groups)
                {
                    _chats[group.Id] = group.ChatId;
                    foreach (var n in group.Notifications) Put(group.Id, n);
                }
                break;
            case Updates.UpdateNotification edit:
                Put(edit.NotificationGroupId, edit.Notification);
                break;
            case Updates.UpdateNotificationGroup change:
                var id = change.NotificationGroupId;
                if (change.TotalCount == 0)
                {
                    _chats.Remove(id);
                    foreach (var key in _items.Keys.Where(k => k.Group == id).ToArray()) _items.Remove(key);
                    break;
                }
                _chats[id] = change.ChatId;
                foreach (var removed in change.RemovedNotificationIds) _items.Remove((id, removed));
                foreach (var n in change.AddedNotifications)
                {
                    var fresh = !_items.ContainsKey((id, n.Id));
                    var item = Put(id, n);
                    if (fresh && !n.IsSilent && change.NotificationSoundId != 0 && item != null &&
                        (latest == null || item.Arrived >= latest.Arrived)) latest = item;
                }
                break;
        }
        return latest;

        ToastItem? Put(int group, Notification n)
        {
            _items.Remove((group, n.Id));
            if (n.Type is not NotificationType.NotificationTypeNewMessage { Message: { IsOutgoing: false } message } incoming)
                return null;
            var visible = preview && incoming.ShowPreview;
            var title = visible ? _titles.GetValueOrDefault(_chats.GetValueOrDefault(group), "New message") : "New message";
            var body = visible ? message.Content switch
            {
                MessageContent.MessageText text => text.Text.Text,
                MessageContent.MessagePhoto photo => photo.Caption?.Text is { Length: > 0 } caption ? caption : "Photo",
                MessageContent.MessageVideo => "Video",
                MessageContent.MessageVoiceNote => "Voice message",
                MessageContent.MessageDocument => "Document",
                MessageContent.MessageSticker => "Sticker",
                _ => "New message"
            } : "";
            return _items[(group, n.Id)] = new ToastItem(TelegramDesktop.AppId, title,
                body.Length > 512 ? body[..512] : body, DateTimeOffset.FromUnixTimeSeconds(n.Date).LocalDateTime);
        }
    }
}
