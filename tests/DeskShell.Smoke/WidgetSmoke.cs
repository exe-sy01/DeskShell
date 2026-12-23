using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DeskShell;
using DeskShell.Desktop;
using DeskShell.Services;
using DeskShell.WindowManagement;
using static DeskShell.WindowManagement.WmNative;

internal static class WidgetSmoke
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        Console.WriteLine(message);
    }
    static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, uint data, nuint extra);

    static void Drag(nint hwnd, int x, int y, int dx, int dy)
    {
        Check(WidgetHost.WindowFromPoint(new POINT { X = x, Y = y }) == hwnd, "Drag starts on the disposable widget");
        GetCursorPos(out var original);
        try
        {
            SetCursorPos(x, y); Pump(50);
            mouse_event(2, 0, 0, 0, 0); Pump(60);
            SetCursorPos(x + dx, y + dy); Pump(100);
        }
        finally { mouse_event(4, 0, 0, 0, 0); Pump(120); SetCursorPos(original.X, original.Y); }
    }
    public static void Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/DeskShell;component/Theme.xaml") });
        ThemeManager.Refresh();
        var folder = Directory.CreateTempSubdirectory("DeskShell-widget-test-");
        var path = Path.Combine(folder.FullName, "widgets.json");
        var originalForeground = GetForegroundWindow();
        try
        {
            var screens = ZoneManager.ScreensLeftToRight();
            var view = DesktopWidgets.DesktopView();
            Check(view != 0, "Located Explorer desktop view");
            using (var widgets = new DesktopWidgets(path, _ => null))
                foreach (var screen in screens) widgets.Add(WidgetKind.Target, "Widget fixture " + screen.DeviceName, folder.FullName, null, screen);
            using var restored = new DesktopWidgets(path, _ => null);
            Check(restored.Items.Count == screens.Count, "All display layouts survived host disposal and reload");
            var cover = new Window { Title = "DeskShell widget occlusion fixture", Width = 420, Height = 280, Background = Brushes.DarkBlue };
            cover.Show();
            var coverHandle = new WindowInteropHelper(cover).Handle;
            var shell = (dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            try
            {
                foreach (var layout in restored.Items)
                {
                    var screen = screens.Single(s => s.DeviceName == layout.Monitor);
                    var handle = Native.FindWindowEx(view, 0, null, "DeskShell desktop widget · " + layout.Title);
                    Check(handle != 0 && !ZOrder().ContainsKey(handle), $"Widget is a desktop child on {screen.DeviceName}");
                    var rect = layout.Bounds(screen.WorkingArea);
                    GetWindowRect(handle, out var r);
                    Check(Math.Abs(r.Left - rect.X) < 3 && Math.Abs(r.Top - rect.Y) < 3, "Restored physical bounds match the saved display");
                    var center = new POINT { X = r.Left + r.Width / 2, Y = r.Top + r.Height / 2 };
                    if (IsIconic(coverHandle)) ShowWindow(coverHandle, SW_RESTORE);
                    Activate(coverHandle);
                    SetWindowPos(coverHandle, 0, r.Left - 5, r.Top - 5, r.Width + 20, r.Height + 20, SWP_SHOWWINDOW);
                    Pump(250);
                    var front = GetAncestor(WidgetHost.WindowFromPoint(center), GA_ROOT);
                    GetWindowRect(coverHandle, out var actual);
                    Check(front == coverHandle, $"Ordinary app covers the widget (point {center.X},{center.Y}, app {actual.Left},{actual.Top},{actual.Right},{actual.Bottom}, hit {ClassName(front)})");
                    shell.ToggleDesktop();
                    try
                    {
                        nint hit = 0;
                        for (int attempt = 0; attempt < 16; attempt++) { Pump(120); hit = WidgetHost.WindowFromPoint(center); if (hit == handle) break; }
                        Check(hit == handle, $"Show Desktop exposes the widget to mouse input (hit {ClassName(hit)}, root {ClassName(GetAncestor(hit,GA_ROOT))}, covered app minimised {IsIconic(coverHandle)})");
                        Drag(handle, r.Left + 45, r.Top + 12, -72, 52);
                        GetWindowRect(handle, out var moved);
                        Check(moved.Left == r.Left - 72 && moved.Top == r.Top + 52, "Dragging the title moves the widget");
                        Drag(handle, moved.Right - 5, moved.Bottom - 5, 22, 30);
                        GetWindowRect(handle, out var resized);
                        var saved = new WidgetLibrary(path).Items.Single(w => w.Id == layout.Id).Bounds(screen.WorkingArea);
                        Check(resized.Width == moved.Width + 22 && resized.Height == moved.Height + 30 &&
                            saved.Width == resized.Width && saved.Y == resized.Top, "Corner resize and moved position persist");
                    }
                    finally { shell.ToggleDesktop(); Pump(450); }
                }
            }
            finally { cover.Close(); Marshal.FinalReleaseComObject(shell); }
            VerifyPreview();
            int picked = -1;
            var wheel = new RadialMenu(Enumerable.Range(0, 6).Select(i => ("Action " + i, "", (Action)(() => picked = i))).ToArray());
            wheel.Open();
            try
            {
                Pump(150);
                for (int i = 0; i < 6; i++)
                {
                    double a = -Math.PI / 2 + i * Math.PI / 3;
                    var hit = wheel.InputHitTest(new Point(160 + 105 * Math.Cos(a), 160 + 105 * Math.Sin(a))) as DependencyObject;
                    while (hit != null && hit is not Button) hit = VisualTreeHelper.GetParent(hit);
                    Check(hit is Button button && AutomationProperties.GetName(button) == "Action " + i, $"Radial sector {i + 1} hits its own action");
                    if (i == 5) ((Button)hit!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                Pump(100);
                Check(picked == 5 && !wheel.IsVisible, "Radial selection closes and dispatches once");
            }
            finally { wheel.Dismiss(); }
            foreach (var item in restored.Items.ToList()) restored.Remove(item);
            Check(new WidgetLibrary(path).Items.Count == 0, "Removing widgets clears persisted entries");
        }
        finally
        {
            if (IsWindow(originalForeground)) SetForegroundWindow(originalForeground);
            if (File.Exists(path)) File.Delete(path);
            folder.Delete();
        }
    }

    static void VerifyPreview()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, $"DeskShellFixture-{Guid.NewGuid():N}.exe");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "DeskShell.Smoke.exe"), exe);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true })!;
            try
            {
                DesktopWindow? window = null;
                Check(SpinWait.SpinUntil(() => (window = NamedWorkspaces.Windows().FirstOrDefault(w => w.Exe == exe)) != null, 10000), "Disposable preview source opened");
                using var preview = new WindowPreview(window!);
                var img = preview.Children.OfType<Image>().Single();
                for (int i = 0; i < 12 && img.Source == null; i++) { preview.Observe(true); Pump(250); }
                Check(img.Source?.Width > 0, "Windows capture delivered a live source frame");
                preview.Observe(false);
                ShowWindow(window!.Hwnd, SW_SHOWMINIMIZED);
                preview.Observe(true);
                Check(img.Source != null && preview.Children.OfType<TextBlock>().Single().Text.Contains("minimised"), "Minimised source retains a labelled last frame and a restore affordance");
            }
            finally { if (!process.HasExited) { process.CloseMainWindow(); if (!process.WaitForExit(5000)) process.Kill(); } }
        }
        finally { File.Delete(exe); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GuiThread { public int Size, Flags; public nint Active, Focus, Capture, Menu, Move, Caret; public RECT Bounds; }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GuiThread info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint GetProp(nint hwnd, string name);

    internal static void RunHost(string library)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/DeskShell;component/Theme.xaml") });
        using var manager = new DesktopWidgets(library, _ => null);
        app.Run();
    }

    static void CheckInterruptedHost(string path, WidgetLayout item)
    {
        new WidgetLibrary(path).Save([item with { Interactive = true }]);
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "DeskShell.Smoke.exe")) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--widget-test-host");
        start.ArgumentList.Add(path);
        using var host = Process.Start(start)!;
        var window = item.Source!.Hwnd;
        var initialStyle = GetWindowLongPtr(window, -16);
        try
        {
            Check(SpinWait.SpinUntil(() => GetProp(window, $"DeskShell.Embedded.{item.Id:N}") != 0 &&
                (GetWindowLongPtr(window, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) != 0, 8000), "Disposable host attached the fixture before interruption");
        }
        finally { if (!host.HasExited) host.Kill(); host.WaitForExit(); }
        Check(IsWindow(window), "Ending the disposable widget host leaves the app window alive");
        using var recovered = new DesktopWidgets(path, _ => null);
        Check(EmbeddedWindow.IsHosted(window), "A new host recovers the interrupted interactive widget");
        recovered.Remove(recovered.Items.Single());
        Check(GetWindowLongPtr(window, -16) == initialStyle, "Crash recovery preserved the original app frame");
    }

    public static void Interactive(string harness)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/DeskShell;component/Theme.xaml") });
        ThemeManager.Refresh();
        var directory = Directory.CreateTempSubdirectory("DeskShell-input-test-");
        var foreground = GetForegroundWindow();
        GetCursorPos(out var cursor);
        try
        {
            foreach (bool tandem in new[] { false, true })
            {
                string exe = tandem ? Path.Combine(directory.FullName, "TandemWidgetTest.exe") :
                    Path.Combine(AppContext.BaseDirectory, $"DeskShellFixture-{Guid.NewGuid():N}.exe");
                File.Copy(tandem ? harness : Path.Combine(AppContext.BaseDirectory, "DeskShell.Smoke.exe"), exe);
                var start = new ProcessStartInfo(exe) { WorkingDirectory = directory.FullName, UseShellExecute = false, CreateNoWindow = true };
                if (tandem)
                {
                    start.Environment["TANDEM_DATA"] = directory.FullName;
                    start.Environment["TANDEM_OFFLINE"] = "1";
                    start.Environment["TANDEM_VIEW"] = "chat";
                    start.ArgumentList.Add("--design-preview");
                }
                using var process = Process.Start(start)!;
                try
                {
                    DesktopWindow? window = null;
                    Check(SpinWait.SpinUntil(() => (window = NamedWorkspaces.Windows().FirstOrDefault(w => w.Exe == exe && w.Pid == process.Id)) != null, 15000),
                        tandem ? "Isolated Tandem opened" : "Fixture editor opened");
                    Pump(950);
                    GetWindowRect(window!.Hwnd, out var before);
                    var originalStyle = GetWindowLongPtr(window.Hwnd, -16);
                    var file = Path.Combine(directory.FullName, "widgets.json");
                    using var manager = new DesktopWidgets(file, _ => null);
                    var screen = ZoneManager.ScreensLeftToRight()[tandem ? ^1 : 0];
                    manager.Add(WidgetKind.Window, window.Title, window.Exe, window, screen, true);
                    Pump(450);
                    var item = manager.Items.Single();
                    var host = Native.FindWindowEx(DesktopWidgets.DesktopView(), 0, null, "DeskShell desktop widget · " + item.Title);
                    GetWindowRect(host, out var frame);
                    GetWindowRect(window.Hwnd, out var client);
                    Check(host != 0 && EmbeddedWindow.IsHosted(window.Hwnd) && client.Left >= frame.Left && client.Right <= frame.Right + 1 &&
                        client.Top > frame.Top && client.Bottom <= frame.Bottom, $"App is in desktop widget on {screen.DeviceName}");
                    Check((GetWindowLongPtr(window.Hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) != 0, "Source is out of the task switcher while pinned");
                    if (tandem) Check(TandemWorkflow.FindWindow(exe) == window.Hwnd, "Tandem workflow finds hosted instance");
                    var shell = (dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                    bool toggled = false;
                    try
                    {
                        GetWindowRect(window.Hwnd, out var r);
                        var center = new POINT { X = r.Left + r.Width / 2, Y = r.Top + r.Height / 2 };
                        bool HitsApp(POINT p) { GetWindowThreadProcessId(WidgetHost.WindowFromPoint(p), out var pid); return pid == process.Id; }
                        if (!HitsApp(center)) { shell.ToggleDesktop(); toggled = true; Pump(900); }
                        var ui = AutomationElement.FromHandle(window.Hwnd);
                        var condition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
                        AutomationElement? edit = null;
                        for (int i = 0; i < 12 && edit == null; i++)
                        {
                            var fields = ui.FindAll(TreeScope.Descendants, condition).Cast<AutomationElement>().ToList();
                            edit = fields.Where(e => !e.Current.IsOffscreen && !e.Current.IsPassword && e.Current.BoundingRectangle.Width > 20 &&
                                e.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) && !((ValuePattern)vp).Current.IsReadOnly)
                                .OrderByDescending(e => e.Current.BoundingRectangle.Width)
                                .FirstOrDefault(e => HitsApp(new POINT { X = (int)(e.Current.BoundingRectangle.Left + Math.Min(e.Current.BoundingRectangle.Width / 2, 35)),
                                    Y = (int)(e.Current.BoundingRectangle.Top + Math.Min(e.Current.BoundingRectangle.Height / 2, 12)) }));
                            if (edit == null) Pump(200);
                        }
                        Check(edit != null, "Located an editable field in the embedded app");
                        var rect = edit!.Current.BoundingRectangle;
                        var point = new POINT { X = (int)(rect.Left + Math.Min(rect.Width / 2, 35)), Y = (int)(rect.Top + Math.Min(rect.Height / 2, 12)) };
                        Check(HitsApp(point), "Mouse hit belongs to the embedded app");
                        var cover = new Window { Title = "Desktop overlap fixture", Width = 240, Height = 200, ShowInTaskbar = false };
                        cover.Show();
                        try
                        {
                            var coverHandle = new WindowInteropHelper(cover).Handle;
                            var covered = new POINT { X = r.Right - 50, Y = r.Top + 85 };
                            SetWindowPos(coverHandle, 0, r.Right - 180, r.Top + 20, 240, 200, SWP_SHOWWINDOW);
                            Activate(coverHandle);
                            Pump(200);
                            Check(GetAncestor(WidgetHost.WindowFromPoint(covered), GA_ROOT) == coverHandle, "A normal app covers part of the pinned window");
                            Check(HitsApp(point), "Uncovered input field remains clickable");
                            SetCursorPos(point.X, point.Y); Pump(80);
                            mouse_event(2, 0, 0, 0, 0); mouse_event(4, 0, 0, 0, 0); Pump(180);
                            var info = new GuiThread { Size = Marshal.SizeOf<GuiThread>() };
                            GetGUIThreadInfo(0, ref info);
                            GetWindowThreadProcessId(info.Focus, out var focused);
                            Check(focused == process.Id, $"Click put system keyboard focus in the widget (focus {ClassName(info.Focus)})");
                            foreach (char c in "WIDGET")
                            {
                                keybd_event((byte)c, 0, 0, 0); keybd_event((byte)c, 0, 2, 0);
                            }
                            Pump(350);
                            var text = ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
                            Check(text.Contains("widget", StringComparison.OrdinalIgnoreCase), "Physical keyboard input changed the embedded field");
                            Check(GetAncestor(WidgetHost.WindowFromPoint(covered), GA_ROOT) == coverHandle, "Typing in the widget leaves the overlapping app above it");
                        }
                        finally { cover.Close(); }
                    }
                    finally { if (toggled) { shell.ToggleDesktop(); Pump(350); } Marshal.FinalReleaseComObject(shell); }
                    manager.ToggleMode(item.Id);
                    Pump(250);
                    GetWindowRect(window.Hwnd, out var after);
                    Check(GetAncestor(window.Hwnd, GA_ROOT) == window.Hwnd && GetWindowLongPtr(window.Hwnd, -16) == originalStyle &&
                        Math.Abs(after.Left - before.Left) <= 2 && Math.Abs(after.Width - before.Width) <= 2, "Release restores window frame and placement");
                    manager.ToggleMode(item.Id);
                    manager.Dispose();
                    Check(GetAncestor(window.Hwnd, GA_ROOT) == window.Hwnd && IsWindow(window.Hwnd), "Shutting down the widget manager returns the open app");
                    using var restarted = new DesktopWidgets(file, _ => null);
                    Check(EmbeddedWindow.IsHosted(window.Hwnd), "Restart reconnects the saved interactive widget");
                    restarted.Remove(restarted.Items.Single());
                    Check(GetAncestor(window.Hwnd, GA_ROOT) == window.Hwnd, "Removing an interactive widget releases the live app");
                    if (!tandem)
                    {
                        foreach (var state in new[] { SW_MAXIMIZE, SW_SHOWMINIMIZED })
                        {
                            ShowWindow(window.Hwnd, state);
                            restarted.Add(WidgetKind.Window, window.Title, window.Exe, window, screen, true);
                            Check(EmbeddedWindow.IsHosted(window.Hwnd) && !IsIconic(window.Hwnd) && !IsZoomed(window.Hwnd), "Pinned window can receive input regardless of initial show state");
                            restarted.Remove(restarted.Items.Single());
                            Check(state == SW_MAXIMIZE ? IsZoomed(window.Hwnd) : IsIconic(window.Hwnd), "Release restores the prior show state");
                        }
                        ShowWindow(window.Hwnd, SW_RESTORE);
                        CheckInterruptedHost(file, item);
                    }
                }
                finally
                {
                    if (!process.HasExited) { process.CloseMainWindow(); if (!process.WaitForExit(2500)) { process.Kill(); process.WaitForExit(); } }
                    File.Delete(exe);
                }
            }
        }
        finally
        {
            SetCursorPos(cursor.X, cursor.Y);
            if (IsWindow(foreground)) SetForegroundWindow(foreground);
            directory.Delete(true);
        }
    }
}
