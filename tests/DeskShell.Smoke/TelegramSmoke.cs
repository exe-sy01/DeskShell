using DeskShell.Services;
using TdLib;
using static TdLib.TdApi;
using Updates = TdLib.TdApi.Update;

internal static class TelegramSmoke
{
    internal static void Run(Action<bool, string> check)
    {
        using (var client = new TdClient())
        {
            client.Execute(new SetLogVerbosityLevel { NewVerbosityLevel = 0 });
            var state = client.ExecuteAsync(new GetAuthorizationState()).WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            check(state is AuthorizationState.AuthorizationStateWaitTdlibParameters, "TDLib initialized without account data");
        }
        var feed = new TelegramFeed();
        var incoming = new NotificationType.NotificationTypeNewMessage
        {
            ShowPreview = true,
            Message = new Message { Content = new MessageContent.MessageText { Text = new FormattedText { Text = "Test body" } } }
        };
        var n = new Notification { Id = 3, Date = 1000, Type = incoming };
        feed.Apply(new Updates.UpdateChatTitle { ChatId = 4, Title = "Fixture" }, true);
        var group = new Updates.UpdateNotificationGroup
        {
            ChatId = 4, NotificationGroupId = 1, NotificationSoundId = -1, TotalCount = 1,
            AddedNotifications = [n], RemovedNotificationIds = []
        };
        check(feed.Apply(group, true) is { Title: "Fixture", Body: "Test body" }, "New Telegram notification");
        check(feed.Apply(group, true) == null && feed.Items.Count() == 1, "Duplicate suppressed");
        incoming.ShowPreview = false;
        feed.Apply(new Updates.UpdateNotification { NotificationGroupId = 1, Notification = n }, true);
        check(feed.Items.Single() is { Title: "New message", Body: "" }, "Telegram preview privacy applied on edit");
        incoming.ShowPreview = true;
        var snapshot = new Updates.UpdateActiveNotifications { Groups = [new NotificationGroup { Id = 1, ChatId = 4, Notifications = [n] }] };
        check(feed.Apply(snapshot, false) == null && feed.Items.Single().Body == "", "Snapshot is quiet and respects local privacy");
        group.TotalCount = 0;
        feed.Apply(group, true);
        check(!feed.Items.Any(), "Notification removal");
        group.TotalCount = 1;
        n.IsSilent = true;
        check(feed.Apply(group, true) == null && feed.Items.Any(), "Silent notification stays in list");
    }
}
