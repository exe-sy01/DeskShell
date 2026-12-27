using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskShell;
using DeskShell.Notch;
using DeskShell.Services;

internal static class PlanningSmoke
{
    internal static void Run(Action<bool,string> check)
    {
        var now = new DateTime(2026, 12, 25, 16, 30, 0);
        foreach (var (input, expected) in new[] {
            ("tomorrow at 2pm", now.Date.AddDays(1).AddHours(14)), ("next Friday 15:30", now.AddDays(7).AddHours(-1)),
            ("in 45 minutes", now.AddMinutes(45)), ("2027-02-05 12am", new DateTime(2027,2,5)),
            ("noon", now.Date.AddHours(36)), ("17:30", now.AddHours(1)) })
            check(PlanTime.TryParse(input, now, out var when, out bool day) && when == expected && !day, input);
        check(PlanTime.TryParse("tomorrow", now, out var date, out var allDay) && date == now.Date.AddDays(1) && allDay,
            "Date without time makes an all-day entry");
        check(new[] { "", "24:61", "tomorrow at 13pm", "2026-02-30", "in 0h", "Thursdayish" }
            .All(s => !PlanTime.TryParse(s,now,out _,out _)), "Reject invalid expressions");
        check(Planner.ValidFeed("https://example.org/test.ics") &&
            new[] { "http://example.org", "https://localhost/", "file:///example", "https://name@example.org/" }.All(s => !Planner.ValidFeed(s)),
            "Subscription URL checks");
        var events = Planner.ParseFeed("""
            BEGIN:VCALENDAR
            VERSION:2.0
            PRODID:-//Test//EN
            BEGIN:VEVENT
            UID:test
            DTSTART:20261225T183000Z
            DTEND:20261225T193000Z
            SUMMARY:Weekly sync
            RRULE:FREQ=WEEKLY;COUNT=4
            EXDATE:20270101T183000Z
            END:VEVENT
            BEGIN:VEVENT
            UID:day
            DTSTART;VALUE=DATE:20261226
            SUMMARY:Day off
            END:VEVENT
            END:VCALENDAR
            """.ReplaceLineEndings("\r\n"), "example.org", now);
        var recurring = events.Where(p => p.Title == "Weekly sync").ToList();
        check(events.Length == 4 && events.Count(x => x.AllDay) == 1 && recurring.Count == 3 &&
            recurring[0].Start == new DateTime(2026,12,25,18,30,0,DateTimeKind.Utc).ToLocalTime() &&
            recurring[1].End == recurring[1].Start?.AddHours(1), "Recurrence, exclusion, local conversion, duration and all-day ICS");
        check(NotificationCode.Find("Verification code 123456") == "123456" && NotificationCode.Find("Order 123456") == null
            && NotificationCode.Find("OTP 1234 or 8765") == null, "One explicit verification code only");
        var settings = new Settings();
        check(!settings.CodeActions && !settings.CatchQuick && !settings.CatchTray &&
            new[] { "quick", "planner" }.All(id => settings.Notch.Tabs.Contains(id) && NotchPage.Create(id,null!).Id == id),
            "New pages registered, shortcut overrides and code actions opt in");
        settings.ShowIsland = true;
        settings.IslandLook = "notch";
        settings.QuickSettingsKey = settings.TrayKey = true;
        settings.ShellHotkey = "Win+A";
        check(settings.ShortcutProblem()?.Contains("Quick settings") == true, "Win+A conflicts are detected");
        settings.ShellHotkey = "Win+B";
        check(settings.ShortcutProblem()?.Contains("Background apps") == true, "Win+B conflicts are detected");
        settings.ShowIsland = false;
        check(!settings.CatchQuick && !settings.CatchTray, "Disabling the notch returns both shortcuts to Windows");
        check(DesktopPicker.Hex(0x00cc8800) == "#0088CC" && DesktopPicker.Hex(uint.MaxValue) == null, "Desktop colour conversion");
        check(!TrayPage.CanClose(Environment.ProcessPath!.Replace("DeskShell.Smoke.exe","DeskShell.exe")) &&
            !TrayPage.CanClose(Path.Combine(Environment.SystemDirectory,"test.exe")), "Protect shell and system tray processes");
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "planner.json");
        using var planner = new Planner(file);
        planner.Start();
        var meeting = new Plan(Guid.NewGuid(), "Design review", DateTime.Today.AddDays(1).AddHours(11), false);
        check(planner.Put(meeting) && !planner.Put(events[0]) && planner.NextEvent(DateTime.Now) == meeting, "Only local events are editable");
        var page = new PlannerPage(null!,planner);
        var host = new Window { Left = -12000, Top = -12000, Width = 732, Height = 260, ShowActivated = false,
            ShowInTaskbar = false, WindowStyle = WindowStyle.None, Background = UI.Background, Content = page.View };
        void Click(string label)
        {
            var button = Find<Button>(host).Single(b => AutomationProperties.GetName(b) == label);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            DrawerSmoke.Pump(40);
        }
        void Preview(string name)
        {
            if (Environment.GetEnvironmentVariable("PLANNING_PREVIEW") is not { } dir) return;
            var bitmap = new RenderTargetBitmap(732,260,96,96,PixelFormats.Pbgra32);
            bitmap.Render(host);
            Clip.FromPicture(bitmap).WritePicture(Path.Combine(dir,name+".png"));
        }
        try
        {
            host.Show();
            DrawerSmoke.Pump(100);
            var fields = Find<TextBox>(host).ToList();
            fields[0].Text = "Return library books";
            fields[1].Text = "tomorrow at 9am";
            Click("Add task");
            check(planner.Entries.Count() == 2 && planner.Agenda(DateTime.Now).First().Todo, "Create a dated task through the notch");
            Preview("planner");
            Click("Mark done");
            Click("Past & done");
            Click("Reopen");
            check(planner.Agenda(DateTime.Now).Count() == 2, "Completed tasks can be restored");
            Click("Agenda");
            Click("Mark done");
            Click("Past & done");
            Click("Remove");
            Click("Remove?");
            check(planner.Entries.Single() == meeting, "Remove after confirmation");
            using var restored = new Planner(file);
            restored.Start();
            check(restored.Entries.Single() == meeting, "Planner survives restart");
            File.WriteAllText(file,"invalid");
            using var broken = new Planner(file);
            broken.Start();
            check(broken.Problem != null && !broken.Put(meeting) && File.ReadAllText(file) == "invalid", "Preserve unreadable planner data");
            var quick = new QuickSettingsPage(null!);
            host.Content = quick.View;
            DrawerSmoke.Pump(100);
            check(Find<Button>(host).Any(b => AutomationProperties.GetName(b).Contains("Sound settings")), "No-device settings fallback");
            quick.Draw(null, null, Guid.Empty, 40, false, [new("test","Speakers",true)],
                [new() { Name = "Speakers", Apps = { new() { ProcessId = 12, Name = "Music", Volume = .7f } } }]);
            DrawerSmoke.Pump(80);
            check(Find<Slider>(host).Select(s => s.Value).SequenceEqual([40d,70d]), "Master and individual session volumes");
            Preview("quick");
            quick.Refresh();
            DrawerSmoke.Pump(1500);
            var mode = PowerModes.Current();
            check(AudioService.Peak() is (null or >= 0 and <= 1) && (mode == null || PowerModes.Choices.Any(c => c.Id == mode)), "Read device capabilities without changing them");
        }
        finally { host.Close(); }
    }

    static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }
}
