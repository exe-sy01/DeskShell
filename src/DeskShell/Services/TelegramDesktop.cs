using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using DeskShell.WindowManagement;

namespace DeskShell.Services;

// Desktop publishes its aggregate badge in the Qt main window title, including
// while minimized to the tray. Message contents only come from Windows toasts.
internal static class TelegramDesktop
{
    internal const string AppId = "Telegram.TelegramDesktop";
    internal static bool IsTelegram(string id) =>
        id.Equals(AppId, StringComparison.OrdinalIgnoreCase) ||
        id.Equals("TelegramDesktop", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("Telegram", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("TelegramMessengerLLP.TelegramDesktop_", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Telegram.TelegramDesktop.", StringComparison.OrdinalIgnoreCase) ||
        id.EndsWith(@"\Telegram.exe", StringComparison.OrdinalIgnoreCase);

    internal static ToastItem? Filter(ToastItem toast, IslandStyle style)
    {
        if (!IsTelegram(toast.AppId)) return toast;
        if (!style.TelegramNotifications) return null;
        return style.TelegramPreviews ? toast : toast with { Title = "New message", Body = "" };
    }

    static int? _desktopCount;
    internal static int? Unread => TelegramApi.Unread ?? _desktopCount;
    internal static event Action? Changed;
    internal static event Action<ToastItem>? Summary;
    static DispatcherTimer? _timer;
    static nint _window;
    static uint _pid;
    static long _lastToast, _lastSummary;
    static int _revision;
    static bool _busy;
    static string _target = AppId;

    internal static void Open() => AppIndex.Launch(_target);

    internal static void Start()
    {
        TelegramApi.Arrived += ApiToast;
        TelegramApi.Changed += ApiChanged;
        TelegramApi.Start();
        NotificationWatcher.Arrived += Toast;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background,
            (_, _) => Refresh(), Dispatcher.CurrentDispatcher);
        Refresh();
    }

    internal static void Stop()
    {
        TelegramApi.Arrived -= ApiToast;
        TelegramApi.Changed -= ApiChanged;
        TelegramApi.Stop();
        _timer?.Stop();
        _timer = null;
        ++_revision;
        NotificationWatcher.Arrived -= Toast;
    }

    static void ApiToast(ToastItem toast) => Summary?.Invoke(toast);
    static void ApiChanged() { ++_revision; Changed?.Invoke(); }

    static void Toast(ToastItem toast)
    {
        if (!IsTelegram(toast.AppId)) return;
        if (toast.AppId.StartsWith("TelegramMessengerLLP.TelegramDesktop_", StringComparison.OrdinalIgnoreCase))
            _target = toast.AppId;
        _lastToast = Environment.TickCount64;
        ++_revision;
    }

    internal static bool Increased(int? before, int? after) => before.HasValue && after > before;

    static async void Refresh()
    {
        if (_busy || _timer == null) return;
        _busy = true;
        try
        {
            var enabled = App.Settings.Island.TelegramNotifications && !App.SensitiveHidden && !NotificationWatcher.Paused;
            var before = _desktopCount;
            int? count = null;
            if (enabled && !TelegramApi.Connected)
            {
                if (_window == 0 || WmNative.GetWindowThreadProcessId(_window, out var owner) == 0 || owner != _pid)
                    (_window, _pid) = await Task.Run(FindWindow);
                if (_timer == null) return;
                if (_window != 0 && !App.SensitiveHidden && !NotificationWatcher.Paused)
                    count = ReadCount(_window);
            }
            _timer.Interval = TimeSpan.FromSeconds(_window == 0 ? 15 : 3);
            if (count == before) return;
            _desktopCount = count;
            Changed?.Invoke();
            var version = ++_revision;
            if (!Increased(before, count) || !App.Settings.Island.TelegramCountAlerts) return;
            // Give Windows time to supply the actual toast. Coalesce bursts.
            await Task.Delay(1400);
            long now = Environment.TickCount64;
            if (TelegramApi.Connected || version != _revision || App.SensitiveHidden || NotificationWatcher.Paused ||
                !App.Settings.Island.TelegramNotifications || !App.Settings.Island.TelegramCountAlerts ||
                (_lastToast != 0 && now - _lastToast < 8000) ||
                (_lastSummary != 0 && now - _lastSummary < 30000) || ReadCount(_window) != count) return;
            _lastSummary = now;
            Summary?.Invoke(new ToastItem(AppId, "New activity", $"{count:N0} unread", DateTime.Now));
        }
        catch (Exception e) { Log.Error("Could not refresh Telegram badge", e); }
        finally { _busy = false; }
    }

    internal static (nint Window, uint Pid) FindWindow()
    {
        var ids = new HashSet<uint>();
        foreach (var process in Process.GetProcessesByName("Telegram"))
            using (process) ids.Add((uint)process.Id);
        if (ids.Count != 0)
            foreach (var hwnd in WmNative.ZOrder().Keys)
            {
                WmNative.GetWindowThreadProcessId(hwnd, out var pid);
                if (ids.Contains(pid) && WmNative.ClassName(hwnd).Contains("QWindow") && ReadCount(hwnd) != null)
                    return (hwnd, pid);
            }
        return default;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(nint hwnd, StringBuilder text, int capacity);

    internal static int? ReadCount(nint hwnd)
    {
        var text = new StringBuilder(256);
        return GetWindowText(hwnd, text, text.Capacity) > 0 ? ParseCount(text.ToString()) : null;
    }

    internal static int? ParseCount(string title)
    {
        if (title == "Telegram") return 0;
        // An open chat replaces the app name with a localized title and a dash.
        // Only parse the final badge. Never retain the chat title.
        const string prefix = "Telegram (";
        int start = title.LastIndexOf(" – (", StringComparison.Ordinal);
        if (start >= 0) start += 4;
        else if (title.StartsWith(prefix, StringComparison.Ordinal)) start = prefix.Length;
        else return null;
        return title.EndsWith(')') && int.TryParse(title.AsSpan(start, title.Length - start - 1), out int n)
            && n >= 0 ? n : null;
    }
}
