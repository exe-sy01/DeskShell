using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using DeskShell;
using DeskShell.Services;
using DeskShell.WindowManagement;
using ManagedShell.WindowsTasks;

internal static class ShortcutSmoke
{
    internal static void Run(Action<bool, string> check)
    {
        check(Calculator.Evaluate("= (1.25 + 2) * -8") == "-26" &&
            Calculator.Evaluate("200 × 15% + 8 ÷ 4") == "32", "Arithmetic, percentages, decimal points and precedence");
        check(new[] { "1 / 0", "1+bad", "10", "30%xy", "=(3", "=-", new string('-', 1000) }
            .All(q => Calculator.Evaluate(q) == null), "Invalid or oversized expressions produce no action");
        check(QuickActions.WebTarget("GH", "C# & Rust") == "https://github.com/search?q=C%23%20%26%20Rust" &&
            QuickActions.WebTarget("untrusted", "a") == null, "Web targets use explicit prefixes and encoded queries");
        check(!QuickActions.Find("files example", false).Any() && QuickActions.Find("files example", true).Single().Detail == "example",
            "File actions respect the search setting");
        check(QuickActions.Find("settings display", true).First() is { Name: "Display", AfterApps: false } &&
            QuickActions.Find("display", true).First().AfterApps, "Settings lookup leaves ordinary app searches first");
        var drawer = new AppDrawerWindow(new AppIndex());
        try
        {
            drawer.ShowSearch("42 * 3");
            check(drawer.Rows.Items.OfType<DrawerRow>().First().Cells[0] is { IsSelected: true, Name: "126" },
                "Enter in the drawer selects the calculator result");
        }
        finally { drawer.ForceClose(); }

        var dir = Directory.CreateTempSubdirectory("deskshell-timer-");
        string path = Path.Combine(dir.FullName, "session.json");
        try
        {
            FocusTimer.Restore(path);
            var original = App.Settings.Notch.FocusMinutes;
            check(!QuickActions.Find("timer 0", true).Any() && !QuickActions.Find("timer 181", true).Any(), "Timer bounds");
            QuickActions.Find("timer 10", true).Single().Run();
            check(FocusTimer.Current == FocusTimer.Phase.Countdown && FocusTimer.Running && FocusTimer.Text == "10:00",
                "One-shot timer starts from search");
            var running = File.ReadAllText(path);
            FocusTimer.Pause();
            var paused = File.ReadAllText(path);
            FocusTimer.Reset();
            File.WriteAllText(path, paused);
            FocusTimer.Restore(path);
            check(!FocusTimer.Running && FocusTimer.Current == FocusTimer.Phase.Countdown, "Paused timer restores paused");
            File.WriteAllText(path, running);
            FocusTimer.Restore(path);
            check(FocusTimer.Running && FocusTimer.Remaining.TotalSeconds is >= 595 and <= 600, "Restart keeps the running deadline");
            FocusTimer.Skip();
            check(!FocusTimer.Running && FocusTimer.Current == FocusTimer.Phase.Ready, "One-shot timer has no break");
            QuickActions.Find("focus 13", true).Single().Run();
            check(FocusTimer.Current == FocusTimer.Phase.Focus && FocusTimer.Text == "13:00" &&
                App.Settings.Notch.FocusMinutes == original, "Ad hoc focus duration preserves preference");
            FocusTimer.Reset();
            File.WriteAllText(path, JsonSerializer.Serialize(new FocusTimer.Session(FocusTimer.Phase.Countdown, true,
                DateTime.UtcNow.AddMinutes(-1), 60, DateTime.Today, 0)));
            FocusTimer.Restore(path);
            check(!FocusTimer.Running && FocusTimer.Current == FocusTimer.Phase.Ready, "Expired timers do not restart");
        }
        finally { FocusTimer.Reset(); dir.Delete(true); }

        var settings = new Settings { ShowDock = true, DockNumberKeys = true, ShellHotkey = "Win+Shift+D1" };
        check(settings.ShortcutProblem()?.Contains("Dock shortcuts") == true && !new Settings().DockNumberKeys,
            "Number shortcuts are optional and flag conflicts");
        check(AltTabWindow.Matches("desk doc", "Documents", "DeskShell") && !AltTabWindow.Matches("desk book", "Documents", "DeskShell"),
            "Switcher terms match across title and app");
        TestSwitcher(check);
        ClipboardSmoke.Run(check);
    }

    static void TestSwitcher(Action<bool, string> check)
    {
        Window Fixture(string title) => new() { Title = title, ShowActivated = false, ShowInTaskbar = false,
            Width = 240, Height = 140, Top = -10000, Left = -10000 };
        var first = Fixture("Axolotl");
        var second = Fixture("Chickadee");
        var switcher = new AltTabWindow();
        try
        {
            first.Show();
            second.Show();
            var tasks = new TasksService();
            var a = new ApplicationWindow(tasks, new WindowInteropHelper(first).Handle);
            var b = new ApplicationWindow(tasks, new WindowInteropHelper(second).Handle);
            nint picked = 0;
            switcher.Picked += hwnd => picked = hwnd;
            switcher.Open([a,b], 1);
            DrawerSmoke.Pump(90);
            switcher.Input('A'); switcher.Input('X'); switcher.Input('O');
            check(switcher.Selected == a.Handle, "Typing filters disposable live previews");
            switcher.Input('Z');
            check(switcher.Selected == 0, "No match cannot switch to an unrelated window");
            switcher.Input(8); switcher.Input(8); switcher.Input(8); switcher.Input(8);
            switcher.Input('2');
            check(picked == b.Handle, "Number selects the matching preview");
            switcher.Input(0x2E);
            DrawerSmoke.Pump(90);
            check(!first.IsVisible && second.IsVisible && switcher.Selected == b.Handle, "Delete closes only the selected fixture");
        }
        finally { switcher.CloseSwitcher(); switcher.Close(); first.Close(); second.Close(); }
    }
}
