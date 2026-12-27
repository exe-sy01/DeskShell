using System.IO;
using File = System.IO.File;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Threading;
using TdLib;
using static TdLib.TdApi;
using Auth = TdLib.TdApi.AuthorizationState;
using Updates = TdLib.TdApi.Update;

namespace DeskShell.Services;

// One TDLib session owned by the shell. Never import Telegram Desktop's session.
internal static class TelegramApi
{
    sealed record Credentials(int Id, string Hash, byte[] Key);
    static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Path.GetFileName(Settings.Folder), "Telegram");
    static readonly string Profile = Path.Combine(Root, "client.dat");
    static readonly TelegramFeed Feed = new();
    static TdClient? _client;
    static Dispatcher? _ui;
    static Credentials? _credentials;
    static bool _parametersSent, _qrRequested, _forget;
    static int? _count;
    static DateTime _started;
    internal static string Status { get; private set; } = "Using Telegram Desktop";
    internal static string? Link { get; private set; }
    internal static bool NeedsPassword { get; private set; }
    internal static bool Connected { get; private set; }
    internal static bool Started => _client != null;
    internal static bool Configured => File.Exists(Profile);
    internal static int? Unread => Connected ? _count : null;
    internal static event Action? Changed;
    internal static event Action? FeedChanged;
    internal static event Action<ToastItem>? Arrived;
    internal static ToastItem[] Recent => Connected && !App.SensitiveHidden && App.Settings.Island.TelegramNotifications
        ? Feed.Items.Select(t => TelegramDesktop.Filter(t, App.Settings.Island)).OfType<ToastItem>().ToArray() : [];

    static void Report(string value)
    {
        Status = value;
        Changed?.Invoke();
    }

    internal static void Start()
    {
        if (!Configured || Started) return;
        try
        {
            var data = ProtectedData.Unprotect(File.ReadAllBytes(Profile), null, DataProtectionScope.CurrentUser);
            try { _credentials = JsonSerializer.Deserialize<Credentials>(data) ?? throw new InvalidDataException(); }
            finally { CryptographicOperations.ZeroMemory(data); }
            _ui = Dispatcher.CurrentDispatcher;
            _started = DateTime.Now;
            _client = new TdClient();
            _client.UpdateReceived += Receive;
            _client.Execute(new SetLogVerbosityLevel { NewVerbosityLevel = 0 });
            Report("Connecting to Telegram…");
            ReadState(_client);
        }
        catch
        {
            Stop();
            Report("Could not load the Telegram session. Check the installation or reset the connection.");
        }
    }

    static async void ReadState(TdClient client)
    {
        try
        {
            var state = await client.ExecuteAsync(new GetAuthorizationState());
            if (client == _client && !_parametersSent) Authorize(client, state);
        }
        catch { if (client == _client) Report("Could not start Telegram. Reset the connection and try again."); }
    }

    internal static void Connect(int id, string hash)
    {
        if (Started || Configured) return;
        if (id <= 0 || hash.Length != 32 || !hash.All(Uri.IsHexDigit))
            throw new ArgumentException("Enter your numeric API ID and 32-character API hash.");
        Directory.CreateDirectory(Root);
        var data = JsonSerializer.SerializeToUtf8Bytes(new Credentials(id, hash, RandomNumberGenerator.GetBytes(32)));
        try { File.WriteAllBytes(Profile, ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(data); }
        Start();
    }

    internal static async Task PasswordAsync(string password)
    {
        if (_client != null && NeedsPassword)
            await _client.ExecuteAsync(new CheckAuthenticationPassword { Password = password });
    }

    internal static async Task DisconnectAsync()
    {
        if (_client is { } client && Connected)
        {
            Report("Signing out…");
            try { await client.ExecuteAsync(new LogOut()).WaitAsync(TimeSpan.FromSeconds(12)); }
            catch { if (client == _client) Report("Sign-out failed. Check your connection and try again."); return; }
            return;
        }
        Stop();
        Forget();
    }

    static void Forget()
    {
        try { File.Delete(Profile); Report("Using Telegram Desktop"); }
        catch { Report("Could not remove the local connection. Try again."); }
    }

    internal static void Stop()
    {
        var client = _client;
        _client = null;
        if (client != null)
        {
            client.UpdateReceived -= Receive;
            try { client.Dispose(); } catch { Log.Info("Telegram session shutdown was interrupted."); }
        }
        _credentials = null;
        _parametersSent = _qrRequested = _forget = Connected = NeedsPassword = false;
        Link = null;
        _count = null;
        Feed.Clear();
        FeedChanged?.Invoke();
    }

    static void Receive(object? sender, Updates update)
    {
        if (update is not (Updates.UpdateAuthorizationState or Updates.UpdateUnreadMessageCount or
            Updates.UpdateActiveNotifications or Updates.UpdateNotificationGroup or Updates.UpdateNotification or
            Updates.UpdateNewChat or Updates.UpdateChatTitle)) return;
        var client = _client;
        if (client == null || _ui == null || _ui.HasShutdownStarted) return;
        _ui.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (client != _client) return;
            try { Handle(client, update); }
            catch { Log.Info("Skipped an unsupported Telegram update."); }
        });
    }

    static async void Authorize(TdClient client, Auth state)
    {
        try
        {
            Link = null;
            NeedsPassword = false;
            switch (state)
            {
                case Auth.AuthorizationStateWaitTdlibParameters when !_parametersSent:
                    _parametersSent = true;
                    var config = _credentials!;
                    var database = Path.Combine(Root, Convert.ToHexString(SHA256.HashData(config.Key))[..16]);
                    await client.ExecuteAsync(new SetTdlibParameters
                    {
                        DatabaseDirectory = database, FilesDirectory = database, DatabaseEncryptionKey = config.Key,
                        UseMessageDatabase = true, UseChatInfoDatabase = true, UseFileDatabase = true,
                        ApiId = config.Id, ApiHash = config.Hash, SystemLanguageCode = "en",
                        DeviceModel = "DeskShell for Windows", SystemVersion = Environment.OSVersion.VersionString,
                        ApplicationVersion = "1.0"
                    });
                    break;
                case Auth.AuthorizationStateWaitPhoneNumber when !_qrRequested:
                    _qrRequested = true;
                    await client.ExecuteAsync(new RequestQrCodeAuthentication { OtherUserIds = [] });
                    break;
                case Auth.AuthorizationStateWaitOtherDeviceConfirmation qr:
                    Link = qr.Link;
                    Report("On your phone, open Telegram → Settings → Devices → Link Desktop Device and scan this code.");
                    break;
                case Auth.AuthorizationStateWaitPassword:
                    NeedsPassword = true;
                    Report("Enter your Telegram two-step verification password.");
                    break;
                case Auth.AuthorizationStateReady:
                    await client.ExecuteAsync(new SetOption { Name = "notification_group_count_max",
                        Value = new OptionValue.OptionValueInteger { Value = 20 } });
                    if (client != _client) return;
                    Connected = true;
                    Report("Connected to the Telegram API");
                    FeedChanged?.Invoke();
                    break;
                case Auth.AuthorizationStateLoggingOut:
                    _forget = true;
                    Connected = false;
                    Report("Signing out…");
                    break;
                case Auth.AuthorizationStateClosed:
                    var forget = _forget;
                    Stop();
                    if (forget) Forget();
                    else Report("Telegram session closed. Reconnect from settings.");
                    break;
                case Auth.AuthorizationStateClosing:
                case Auth.AuthorizationStateWaitTdlibParameters:
                case Auth.AuthorizationStateWaitPhoneNumber:
                    break;
                default: Report("This sign-in requires another step. Complete account setup in Telegram and retry."); break;
            }
        }
        catch
        {
            if (client == _client) Report("Telegram could not complete setup. Check your credentials and connection, then reset and retry.");
        }
    }

    static void Handle(TdClient client, Updates update)
    {
        switch (update)
        {
            case Updates.UpdateAuthorizationState auth: Authorize(client, auth.AuthorizationState); return;
            case Updates.UpdateUnreadMessageCount { ChatList: ChatList.ChatListMain } badge:
                _count = badge.UnreadCount;
                Changed?.Invoke();
                return;
        }
        var newest = Feed.Apply(update, App.Settings.Island.TelegramNotifications && App.Settings.Island.TelegramPreviews && !App.SensitiveHidden);
        if (update is Updates.UpdateNewChat or Updates.UpdateChatTitle) return;
        FeedChanged?.Invoke();
        if (Connected && newest != null && newest.Arrived >= _started.AddSeconds(-1) && !App.SensitiveHidden &&
            !NotificationWatcher.Paused && TelegramDesktop.Filter(newest, App.Settings.Island) is { } toast)
            Arrived?.Invoke(toast);
    }
}
