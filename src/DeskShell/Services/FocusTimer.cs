using System.Media;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace DeskShell.Services;

/// <summary>A focus timer: work for a while (25 minutes by default), then a short break. Shared by every notch.</summary>
public static class FocusTimer
{
    public enum Phase { Ready, Focus, Break, Countdown }

    static DispatcherTimer? _timer;
    static DateTime _endsAt;
    static string? _file;
    internal sealed record Session(Phase Phase, bool Running, DateTime EndsUtc, double Seconds, DateTime Day, int Completed);

    public static Phase Current { get; private set; } = Phase.Ready;
    public static bool Running { get; private set; }
    public static TimeSpan Remaining { get; private set; } = TimeSpan.FromMinutes(App.Settings.Notch.FocusMinutes);
    public static int DoneToday { get; private set; }
    static DateTime _doneDay = DateTime.Today;

    /// <summary>Raised on the UI thread every second while running, and on every change.</summary>
    public static event Action? Changed;

    public static string Status => Current switch
    {
        Phase.Focus => Running ? "Focusing" : "Paused",
        Phase.Break => Running ? "On a break" : "Break paused",
        Phase.Countdown => Running ? "Timer" : "Timer paused",
        _ => DoneToday > 0 ? $"Ready · {DoneToday} done today" : "Ready"
    };

    public static string Text => $"{(int)Remaining.TotalMinutes:00}:{Remaining.Seconds:00}";

    internal static void Restore(string path)
    {
        _file = path;
        if (!File.Exists(path)) return;
        try
        {
            var s = JsonSerializer.Deserialize<Session>(File.ReadAllText(path));
            if (s == null || !Enum.IsDefined(s.Phase)) return;
            DoneToday = s.Day == DateTime.Today ? Math.Max(0, s.Completed) : 0;
            _doneDay = DateTime.Today;
            if (s.Phase == Phase.Ready) return;
            double seconds = s.Running ? (s.EndsUtc - DateTime.UtcNow).TotalSeconds : s.Seconds;
            if (seconds > 180 * 60 + 1) return;
            Current = s.Phase;
            Remaining = Max0(TimeSpan.FromSeconds(seconds));
            if (seconds <= 0)
            {
                // A break that elapsed while the shell was away must not start anew.
                if (Current == Phase.Focus && s.EndsUtc.ToLocalTime().Date == DateTime.Today)
                {
                    DoneToday++;
                    var left = seconds + App.Settings.Notch.BreakMinutes * 60;
                    if (left > 0)
                    {
                        Current = Phase.Break;
                        Remaining = Max0(TimeSpan.FromSeconds(left));
                        Start();
                        return;
                    }
                }
                Reset();
            }
            else if (s.Running) Start();
            else Changed?.Invoke();
        }
        catch (Exception ex) { Log.Error("Could not restore the timer", ex); }
    }

    // Write only on transitions. A running countdown survives a restart using its deadline.
    static void Save()
    {
        if (_file == null) return;
        try
        {
            var session = new Session(Current, Running, _endsAt, Remaining.TotalSeconds, _doneDay, DoneToday);
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(session));
            File.Move(_file + ".tmp", _file, true);
        }
        catch (Exception ex) { Log.Error("Could not save the timer", ex); }
    }

    internal static void StartMinutes(int minutes, bool focus)
    {
        Current = focus ? Phase.Focus : Phase.Countdown;
        Remaining = TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 180));
        Start();
    }

    public static void Toggle()
    {
        if (Running) Pause();
        else Start();
    }

    public static void Start()
    {
        if (Current == Phase.Ready) Current = Phase.Focus;
        _endsAt = DateTime.UtcNow + Remaining;
        Running = true;
        _timer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), Dispatcher.CurrentDispatcher);
        _timer.Start();
        Save();
        Changed?.Invoke();
    }

    public static void Pause()
    {
        if (!Running) return;
        Remaining = Max0(_endsAt - DateTime.UtcNow);
        Running = false;
        _timer?.Stop();
        Save();
        Changed?.Invoke();
    }

    public static void Reset()
    {
        Running = false;
        _timer?.Stop();
        Current = Phase.Ready;
        Remaining = TimeSpan.FromMinutes(App.Settings.Notch.FocusMinutes);
        Save();
        Changed?.Invoke();
    }

    /// <summary>Ends this part now: focus goes to the break, a break back to ready.</summary>
    public static void Skip() => Finish(sound: false);

    public static void SetMinutes(int minutes)
    {
        var updated = App.Settings.Notch;
        updated.FocusMinutes = Math.Clamp(minutes, 1, 180);
        App.Settings.Save();
        if (Current == Phase.Ready && !Running) Remaining = TimeSpan.FromMinutes(updated.FocusMinutes);
        Changed?.Invoke();
    }

    static void Tick()
    {
        Remaining = Max0(_endsAt - DateTime.UtcNow);
        if (Remaining <= TimeSpan.Zero) Finish(sound: true);
        else Changed?.Invoke();
    }

    static void Finish(bool sound)
    {
        if (sound) SystemSounds.Asterisk.Play();
        if (Current == Phase.Focus)
        {
            if (_doneDay != DateTime.Today)
            {
                _doneDay = DateTime.Today;
                DoneToday = 0;
            }
            DoneToday++;
            Current = Phase.Break;
            Remaining = TimeSpan.FromMinutes(App.Settings.Notch.BreakMinutes);
            Start(); // the break runs on its own
            return;
        }
        Reset();
    }

    static TimeSpan Max0(TimeSpan t) => t < TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Ceiling(t.TotalSeconds));
}
