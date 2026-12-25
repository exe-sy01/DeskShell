using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskShell;
using DeskShell.Desktop;
using DeskShell.Services;
using DeskShell.WindowManagement;
using static DeskShell.WindowManagement.WmNative;
using static DrawerSmoke;

internal static class CentreSmoke
{
    public static void Run(Action<bool, string> check)
    {
        var settings = new Settings();
        settings.Theme.IslandColour = "#66112233";
        settings.Notch.HomeCards[0] = "Application tabs";
        settings.Notch.HomeSpans[0] = 4;
        settings.Notch.Freeform = true;
        settings.Notch.Positions[0] = new HomePosition(.04, .2, .53, .64);
        settings.Looks["Sample"] = AppearanceProfile.Capture(settings);
        var copy = settings.Clone();
        copy.Notch.HomeCards[0] = "System";
        copy.Looks["Sample"].Apply(copy);
        check(copy.Notch.HomeLayout().SequenceEqual([(0, 2, 2), (2, 1, 1), (5, 1, 1)]), "Resized cards do not overlap and survive profile reload");
        var savedNotch = App.Settings.Notch;
        App.Settings.Notch = copy.Clone().Notch;
        try
        {
            App.Settings.Notch.HomeCards[2] = "Storage visualiser";
            App.Settings.Notch.HomeCards[5] = "Windows reliability";
            var home = new DeskShell.Notch.HomePage(new DeskShell.Notch.NotchContext
            {
                Media = null!, Accent = () => Brushes.SeaGreen, Shell = null!, Apps = null!, Clipboard = null!,
                ShowTab = _ => { }, Collapse = () => { }, Activate = () => { }, BeginAppMenu = _ => { }
            });
            var canvas = (Canvas)home.View;
            canvas.Measure(new Size(732, 244));
            canvas.Arrange(new Rect(0, 0, 732, 244));
            canvas.UpdateLayout();
            check(canvas.Children.Count == 3 && Math.Abs(Canvas.GetLeft(canvas.Children[0]) - 32.28) < .05 &&
                Math.Abs(((Viewbox)canvas.Children[0]).Width - 381.96) < .05, "Freeform layout renders saved position and size in the notch");
        }
        finally { App.Settings.Notch = savedNotch; }
        check(copy.ShortcutProblem() == null && copy.Notch.HomeCards[0] == "Application tabs" && copy.Theme.IslandColour == "#66112233", "Look roundtrip with independent card order and colours");
        check(App.TranslationUrl("a&b?#+%").EndsWith("a%26b%3F%23%2B%25"), "Selection URL treats reserved characters as text");
        check(ControlCentre.Qr("DeskShell ✓").PixelHeight > 100, "Local QR generated");
        check(new[] { 0, 66, 28180, 32768, 65535 }.Select(App.ProgressItem.Percent).SequenceEqual([0, 0, 43, 50, 100]),
            "Windows progress fractions convert to percent");
        var folder = Directory.CreateTempSubdirectory("centre-");
        try
        {
            var sub = folder.CreateSubdirectory("one");
            File.WriteAllBytes(Path.Combine(sub.FullName, "child"), new byte[100]);
            string path = Path.Combine(folder.FullName, "sample.txt");
            File.WriteAllText(path, "sample");
            var scan = StorageScan.Read(folder.FullName, default);
            check(scan.Files == 2 && scan.Items[0].Bytes == 100 && scan.Items[1].Bytes == 6, "Storage drilldown totals");
            var map = StorageScan.Map(scan.Items.ToArray(), new Rect(0, 0, 106, 100)).ToArray();
            check(map.Length == 2 && Math.Abs(map[0].Area.Width - 100) < .01 && map[1].Area.Right == 106, "Treemap area proportional to size");
            using var session = new FileShareSession(IPAddress.Loopback, path);
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
            try { client.GetStringAsync(new Uri(session.Url).GetLeftPart(UriPartial.Authority) + "/wrong").GetAwaiter().GetResult(); throw new Exception("Invalid link accepted"); }
            catch (HttpRequestException) { }
            check(client.GetStringAsync(session.Url).GetAwaiter().GetResult() == "sample" && session.Completion.Wait(1500), "Only the file token works over loopback");
            try { client.GetStringAsync(session.Url).GetAwaiter().GetResult(); throw new Exception("Link reused"); }
            catch (HttpRequestException) { check(true, "Single-use download listener closed"); }
            using var stopped = new FileShareSession(IPAddress.Loopback, path);
            stopped.Dispose();
            check(SpinWait.SpinUntil(() => stopped.Completion.IsCanceled, 2000), "Leaving sharing cancels listener");
        }
        finally { folder.Delete(true); }
        var logs = Incident.Read(7, default);
        check(!logs.Notices.Any(x => x.Contains("unavailable")) && Incident.Classify("Display", 4101) == "Drivers" && Incident.Classify("Other", 41) == null, "Application and System event logs readable with provider filtering");
        foreach (var s in ZoneManager.ScreensLeftToRight())
        {
            var mode = DisplayModes.Current(s.DeviceName);
            var test = mode.Rotate((mode.Rotation + 1) % 4);
            check(mode.Width > 0 && mode.Width == test.Height && DisplayModes.All(s.DeviceName, mode).Length > 0, "Display mode enumeration and orientation math");
            _ = DisplayModes.Hdr(s.DeviceName);
        }

        var window = new ControlCentre { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            foreach (var tool in Enum.GetValues<Tool>())
            {
                window.Navigate(tool);
                Pump(135);
                var pane = (DockPanel)((DockPanel)window.Content).Children[1];
                var message = ((TextBlock)pane.Children[0]).Text;
                check(string.IsNullOrEmpty(message) && window.IsVisible, "Rendered " + tool + " " + message);
                if (tool == Tool.Style && Environment.GetEnvironmentVariable("CENTRE_PREVIEW") is { } folderPath)
                {
                    foreach (int offset in new[] { 0, 790 })
                    {
                        ((ScrollViewer)pane.Children[1]).ScrollToVerticalOffset(offset);
                        Pump(90);
                        var view = (FrameworkElement)window.Content;
                        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(view);
                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                        using var output = File.Create(Path.Combine(folderPath, $"style{offset}.png"));
                        encoder.Save(output);
                    }
                }
            }
        }
        finally { window.Close(); }
        TestFrame(check);
    }

    static void TestFrame(Action<bool, string> check)
    {
        var original = GetForegroundWindow();
        var processes = new List<Process>();
        var files = new List<string>();
        var apps = new List<DesktopWindow>();
        TabFrame? frame = null;
        try
        {
            for (int i = 0; i < 2; i++)
            {
                var exe = Path.Combine(AppContext.BaseDirectory, $"DeskShellFixture-{Guid.NewGuid():N}.exe");
                File.Copy(Path.Combine(AppContext.BaseDirectory, "DeskShell.Smoke.exe"), exe);
                files.Add(exe);
                var process = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true })!;
                processes.Add(process);
                DesktopWindow? app = null;
                check(SpinWait.SpinUntil(() => (app = NamedWorkspaces.Windows().FirstOrDefault(w => w.Pid == process.Id)) != null, 8000), "Opened independent fixture");
                apps.Add(app!);
            }
            var first = apps[0].Hwnd;
            var second = apps[1].Hwnd;
            App.Instance.Park(first, true); Pump(130);
            check(IsIconic(first) && App.Instance.IsParked(first), "Parked a fixture");
            App.Instance.Unpark(first); Pump(130);
            check(!IsIconic(first) && !App.Instance.IsParked(first), "Restored fixture");
            frame = TabFrame.Open(apps);
            Pump(320);
            check(IsWindowVisible(first) && !IsWindowVisible(second) && EmbeddedWindow.IsHosted(first), "Selected tab visible");
            var strip = (StackPanel)((ScrollViewer)((DockPanel)frame.Content).Children[1]).Content;
            ((Button)strip.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(320);
            check(IsWindowVisible(second) && !IsWindowVisible(first), "Switched tab");
            frame.WindowState = WindowState.Minimized; Pump(150);
            check(!IsWindowVisible(second), "Minimised group hides active app");
            frame.WindowState = WindowState.Normal; Pump(250);
            check(IsWindowVisible(second), "Restored group");
            ((Button)((DockPanel)frame.Content).Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(150);
            check(!EmbeddedWindow.IsHosted(second) && IsWindowVisible(second), "Detached app");
            frame.Close(); frame = null; Pump(250);
            check(apps.All(w => IsWindowVisible(w.Hwnd) && !EmbeddedWindow.IsHosted(w.Hwnd)), "Closing frame restores apps without destroying either window");
            frame = TabFrame.Open(apps);
            Pump(250);
            frame.Close(); frame = null; Pump(200);
            check(apps.All(w => IsWindowVisible(w.Hwnd) && !EmbeddedWindow.IsHosted(w.Hwnd)), "Closing frame restores hidden tabs too");
            var recovery = Directory.CreateTempSubdirectory("tab-journal-");
            var id = Guid.NewGuid();
            new EmbeddedWindow(recovery.FullName, id).Attach(first, apps[1]);
            ShowWindow(second, 0);
            new EmbeddedWindow(recovery.FullName, id).Recover();
            Pump(150);
            check(!EmbeddedWindow.IsHosted(second) && IsWindowVisible(second) && !recovery.EnumerateFiles().Any(), "Fresh journal reader recovers interrupted hidden tab");
            recovery.Delete();
        }
        finally
        {
            frame?.Close();
            App.Instance.RestoreParked();
            foreach (var p in processes)
            {
                if (!p.HasExited) { p.CloseMainWindow(); if (!p.WaitForExit(2500)) { p.Kill(); p.WaitForExit(); } }
                p.Dispose();
            }
            foreach (var exe in files) File.Delete(exe);
            if (IsWindow(original)) SetForegroundWindow(original);
        }
    }
}
