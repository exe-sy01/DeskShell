using System.Diagnostics.Eventing.Reader;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DeskShell;

internal sealed record Incident(DateTime At, string Category, string Source, int Id, string Details)
{
    internal static string? Classify(string source, int id) => (source, id) switch
    {
        ("Application Error", 1000) or (".NET Runtime", 1026) => "App crashes",
        ("Application Hang", 1002) => "App hangs",
        ("Display", 4101) or ("Microsoft-Windows-Kernel-PnP", 219) => "Drivers",
        ("Microsoft-Windows-WHEA-Logger", 1 or 17 or 18 or 19 or 20 or 46 or 47) => "Hardware",
        ("Microsoft-Windows-Kernel-Power", 41) or ("EventLog", 6008) => "Unexpected shutdowns",
        ("Microsoft-Windows-WER-SystemErrorReporting", 1001) => "Bug checks",
        _ => null
    };

    internal static (List<Incident> Items, List<string> Notices) Read(int days, CancellationToken token)
    {
        var items = new List<Incident>();
        var notices = new List<string>();
        foreach (var log in new[] { "Application", "System" })
        {
            string ids = log == "Application" ? "EventID=1000 or EventID=1002 or EventID=1026" :
                "EventID=41 or EventID=6008 or EventID=4101 or EventID=219 or EventID=1001 or Provider[@Name='Microsoft-Windows-WHEA-Logger']";
            string query = $"*[System[TimeCreated[timediff(@SystemTime) <= {(long)days * 86400000}] and ({ids})]]";
            try
            {
                using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, query) { ReverseDirection = true });
                int count = 0;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    using var entry = reader.ReadEvent();
                    if (entry == null) break;
                    var source = entry.ProviderName ?? "";
                    if (Classify(source, entry.Id) is not { } category || entry.TimeCreated is not { } when) continue;
                    if (++count > 300) { notices.Add($"{log} limited to 300 newest matching events."); break; }
                    string? details;
                    try { details = entry.FormatDescription(); }
                    catch (EventLogException) { details = null; }
                    items.Add(new(when, category, source, entry.Id, details ?? "No event description available."));
                }
            }
            catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or System.Security.SecurityException)
            { notices.Add($"{log} unavailable. {ex.Message}"); }
        }
        return (items.OrderByDescending(i => i.At).ToList(), notices);
    }
}

internal sealed partial class ControlCentre
{
    void Reliability()
    {
        var range = Choose(["Last 7 days", "Last 14 days", "Last 30 days"]);
        var category = Choose(["All events", "App crashes", "App hangs", "Drivers", "Hardware", "Unexpected shutdowns", "Bug checks"], 0, 214);
        var events = new StackPanel();
        var chart = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Height = 88 };
        var info = Label("");
        List<Incident> data = [];
        int days = 7;
        void Render()
        {
            chart.Children.Clear(); events.Children.Clear();
            var incidents = data.Where(d => category.SelectedIndex == 0 || d.Category == (string)category.SelectedItem).ToList();
            var groups = incidents.GroupBy(d => d.At.Date).ToDictionary(g => g.Key, g => g.Count());
            info.Text = $"{incidents.Count} events   ·   {groups.Count} affected days";
            double max = groups.Values.DefaultIfEmpty(1).Max();
            for (int i = days - 1; i >= 0; i--)
            {
                var date = DateTime.Today.AddDays(-i);
                int count = groups.GetValueOrDefault(date);
                chart.Children.Add(new Border { Background = count == 0 ? ThemeManager.Brushes.Edge : ThemeManager.Brushes.Accent,
                    Height = Math.Max(3, count * 82 / max), Margin = new Thickness(2), VerticalAlignment = VerticalAlignment.Bottom,
                    CornerRadius = new CornerRadius(3), ToolTip = $"{date:ddd d MMM}   ·   {count} events" });
            }
            foreach (var entry in incidents)
            {
                var expand = new Expander { Header = $"{entry.At:dd MMM  HH:mm}     {entry.Category}   ·   {entry.Source}   #{entry.Id}",
                    Content = Label(entry.Details, 13), Margin = new Thickness(2, 5, 0, 5) };
                expand.SetResourceReference(ForegroundProperty, "TextBrush");
                events.Children.Add(expand);
            }
        }

        var refresh = Run("Refresh", async token =>
        {
            range.IsEnabled = false;
            try
            {
                days = new[] { 7, 14, 30 }[range.SelectedIndex];
                info.Text = "Reading local event logs…";
                var result = await Task.Run(() => Incident.Read(days, token), token);
                token.ThrowIfCancellationRequested();
                data = result.Items.Where(x => x.At.Date > DateTime.Today.AddDays(-days)).ToList();
                Status(string.Join(" ", result.Notices));
                Render();
            }
            finally { range.IsEnabled = true; }
        }, true);
        category.SelectionChanged += (_, _) => Render();
        range.SelectionChanged += (_, _) => refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Add(Label("Local Application and System logs. Multiple events can describe the same failure."),
            Row(range, category, refresh), Card(info, chart, Label("Oldest to newest    ·    Hover for daily counts", 12)), events);
        refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
