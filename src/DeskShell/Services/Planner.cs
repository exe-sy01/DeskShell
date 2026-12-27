using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;

namespace DeskShell.Services;

internal sealed record Plan(Guid Id, string Title, DateTime? Start, bool Todo, bool Done = false,
    bool AllDay = false, DateTime? End = null, string? Source = null)
{
    public string When => Start == null ? "No due date" :
        (Start.Value.Date == DateTime.Today ? "Today" : Start.Value.Date == DateTime.Today.AddDays(1) ? "Tomorrow" : Start.Value.ToString("ddd d MMM"))
        + (AllDay ? " · All day" : Start.Value.ToString(" · HH:mm"));
    internal bool Upcoming(DateTime now) => !Done && (Todo || Start >= now || End > now || AllDay && Start?.Date == now.Date);
}

internal static class PlanTime
{
    internal static bool TryParse(string input, DateTime now, out DateTime start, out bool allDay)
    {
        start = now.Date;
        allDay = false;
        var s = Regex.Replace(input.Trim().ToLowerInvariant(), @"\s+", " ");
        if (s.Length is 0 or > 80 || s == "at") return false;
        var after = Regex.Match(s, @"^in ([0-9]{1,4}) *(m|min|mins|minutes?|h|hrs?|hours?|days?|weeks?)$");
        if (after.Success)
        {
            int n = int.Parse(after.Groups[1].Value);
            start = after.Groups[2].Value[0] switch
            {
                'm' => now.AddMinutes(n), 'h' => now.AddHours(n), 'd' => now.AddDays(n), _ => now.AddDays(n * 7)
            };
            return n > 0;
        }
        s = s.Replace(" at ", " ").Replace("noon", "12:00").Replace("midnight", "00:00");
        var time = Regex.Match(s, @"(?:^| )([0-9]{1,2})(?::([0-9]{2}))? *(am|pm)?$");
        int hour = 0, minute = 0;
        if (time.Success)
        {
            hour = int.Parse(time.Groups[1].Value);
            minute = time.Groups[2].Success ? int.Parse(time.Groups[2].Value) : 0;
            if (hour > 23 || minute > 59) return false;
            if (time.Groups[3].Success)
            {
                if (hour is < 1 or > 12) return false;
                hour = hour % 12 + (time.Groups[3].Value == "pm" ? 12 : 0);
            }
            s = s[..time.Index].Trim();
        }
        else allDay = true;
        if (s is "tomorrow" or "tmr") start = start.AddDays(1);
        else if (s == "next week") start = start.AddDays(7);
        else if (s is not ("" or "today" or "at"))
        {
            var day = s.StartsWith("next ") ? s[5..] : s;
            var names = CultureInfo.InvariantCulture.DateTimeFormat;
            int i = Array.FindIndex(names.DayNames, name => name.Equals(day, StringComparison.OrdinalIgnoreCase));
            if (i < 0) i = Array.FindIndex(names.AbbreviatedDayNames, name => name.Equals(day, StringComparison.OrdinalIgnoreCase));
            if (i >= 0)
            {
                int diff = (7 + i - (int)now.DayOfWeek) % 7;
                start = now.Date.AddDays(diff == 0 && (s.StartsWith("next ") || !allDay && now.TimeOfDay >= new TimeSpan(hour,minute,0)) ? 7 : diff);
            }
            else if (!DateTime.TryParseExact(s, ["yyyy-MM-dd","d/M/yyyy","d MMM yyyy","d MMMM yyyy","d MMM","d MMMM"],
                CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out start)) return false;
        }
        start = start.AddHours(hour).AddMinutes(minute);
        if (s is "" or "at" && start <= now) start = start.AddDays(1);
        return !TimeZoneInfo.Local.IsInvalidTime(start);
    }
}

internal sealed class Planner(string path) : IDisposable
{
    internal static Planner Current { get; } = new(Path.Combine(Settings.Folder, "planner.json"));
    sealed record Data(List<Plan> Entries, List<string> Feeds);
    Data _data = new([], []);
    readonly Dictionary<string, Plan[]> _remote = [];
    readonly HashSet<string> _failed = [];
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(30) };
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    readonly CancellationTokenSource _stop = new();
    bool _invalid;
    internal bool Syncing { get; private set; }
    internal string? Problem => _invalid ? "Couldn’t read planner.json. File left untouched." :
        _failed.Count > 0 ? "Calendar unavailable. Showing any previous results." : null;
    internal IReadOnlyList<string> Feeds => _data.Feeds;
    internal IEnumerable<Plan> Entries => _data.Entries.Concat(_remote.Values.SelectMany(v => v));
    internal IEnumerable<Plan> Agenda(DateTime now) => Entries.Where(x => x.Upcoming(now))
        .OrderBy(x => x.Start ?? DateTime.MaxValue).ThenBy(x => x.Title);
    internal Plan? NextEvent(DateTime now) => Agenda(now).FirstOrDefault(x => !x.Todo && !x.AllDay && x.Start >= now);
    internal event Action? Changed;

    internal void Start()
    {
        try
        {
            if (File.Exists(path))
            {
                var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(path), new JsonSerializerOptions { RespectNullableAnnotations = true });
                if (data is not { Entries: not null, Feeds: not null } || data.Entries.Any(p => p == null || p.Title == null)
                    || data.Feeds.Count > 8 || data.Feeds.Any(f => !ValidFeed(f))) throw new InvalidDataException();
                _data = data;
            }
        }
        catch { _invalid = true; return; }
        _timer.Tick += (_, _) => _ = Sync();
        _timer.Start();
        _ = Sync();
    }

    bool Save(Data next)
    {
        if (_invalid) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(next));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        _data = next;
        Changed?.Invoke();
        return true;
    }

    internal bool Put(Plan entry) => entry.Source == null && !string.IsNullOrWhiteSpace(entry.Title) &&
        Save(_data with { Entries = [.. _data.Entries.Where(x => x.Id != entry.Id), entry] });
    internal bool Remove(Guid id) => Save(_data with { Entries = _data.Entries.Where(x => x.Id != id).ToList() });

    internal static bool ValidFeed(string address) => address is { Length: > 0 and <= 2048 } &&
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.UserInfo == "" && !uri.IsLoopback;

    internal bool Subscribe(string address)
    {
        if (!ValidFeed(address) || _data.Feeds.Count >= 8 || _data.Feeds.Contains(address)) return false;
        if (!Save(_data with { Feeds = [.. _data.Feeds, address] })) return false;
        _ = Sync();
        return true;
    }

    internal bool Unsubscribe(string address)
    {
        if (!Save(_data with { Feeds = _data.Feeds.Where(f => f != address).ToList() })) return false;
        _remote.Remove(address);
        _failed.Remove(address);
        Changed?.Invoke();
        return true;
    }

    internal async Task Sync()
    {
        if (Syncing || _stop.IsCancellationRequested || Feeds.Count == 0 || App.SensitiveHidden) return;
        var snapshot = Feeds;
        Syncing = true;
        Changed?.Invoke();
        try
        {
            foreach (var address in snapshot)
            {
                if (_stop.IsCancellationRequested || App.SensitiveHidden) break;
                try
                {
                    var text = await Http.GetStringAsync(address, _stop.Token);
                    var plans = await Task.Run(() => ParseFeed(text, new Uri(address).Host, DateTime.Now), _stop.Token);
                    if (!Feeds.Contains(address) || _stop.IsCancellationRequested) continue;
                    _remote[address] = plans;
                    _failed.Remove(address);
                }
                catch (Exception) { if (Feeds.Contains(address)) _failed.Add(address); }
            }
        }
        finally
        {
            Syncing = false;
            Changed?.Invoke();
            if (Feeds.Except(snapshot).Any()) _ = Sync();
        }
    }

    internal static Plan[] ParseFeed(string text, string source, DateTime now)
    {
        if (!text.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        var calendar = Ical.Net.Calendar.Load(text) ?? throw new InvalidDataException();
        static DateTime Local(CalDateTime dt) => dt.IsFloating || !dt.HasTime ? dt.Value : dt.AsUtc.ToLocalTime();
        var options = new EvaluationOptions { MaxUnmatchedIncrementsLimit = 1000 };
        var plans = new List<Plan>();
        foreach (var occurrence in calendar.GetOccurrences<CalendarEvent>(new CalDateTime(now.Date.AddDays(-1)), options).Take(1500))
        {
            if (occurrence.Source is not CalendarEvent entry || entry.Status == "CANCELLED") continue;
            var period = occurrence.Period;
            var start = Local(period.StartTime);
            if (start > now.Date.AddDays(90)) break;
            var title = (entry.Summary ?? "Event").ReplaceLineEndings(" ");
            plans.Add(new Plan(Guid.NewGuid(), title[..Math.Min(256,title.Length)], start, false,
                AllDay: !period.StartTime.HasTime, End: period.EffectiveEndTime is { } end ? Local(end) : null, Source: source));
        }
        return plans.ToArray();
    }

    public void Dispose() { _timer.Stop(); _stop.Cancel(); }
}
