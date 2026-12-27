using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskShell;
using DeskShell.Services;
using DeskShell.Viewer;
using DeskShell.WindowManagement;
using ManagedShell;
using ManagedShell.AppBar;
using ManagedShell.WindowsTasks;
using Rectangle = System.Drawing.Rectangle;

internal static class IslandSmoke
{
    internal static void Run(Action<bool,string> check)
    {
        var folder = Directory.CreateTempSubdirectory("ds-islands");
        try
        {
            CheckEditor(folder.FullName, check);
            var json = Path.Combine(folder.FullName, "data.json");
            File.WriteAllText(json, """{"github":{"user":"test","contributions":125},"limits":[{"name":"Plan","used":25,"total":100},null,{"name":"Bad","used":1,"total":0}]}""");
            var data = DockData.Read(json);
            check(data?.Contributions == "test · 125" && data.Usage.Single().Contains("25"), "Local data ignores missing and invalid limits");
            File.WriteAllText(json, "{");
            check(DockData.Read(json) == null, "Partial local data remains editable");
            var screen = new Rectangle(-2400,-300,2400,1600);
            check(SnipPreview.Origin(screen, 1.5, 80, 400) == (-1500,-180), "Snip preview anchors below the notch at 150% DPI on a negative-origin screen");
            var reveal = DockAutoHide.RevealArea(screen, 1.25, "centre", true);
            check(reveal == new Rectangle(-1600,-300,800,4), "Top edge reveal area at 125%");
            var target = DockPreview.Target(screen,-2320,1290,new(0,0,600,400),1.5);
            check(target.Left == -2400 && target.Top == 700 && target.Right == -1500 && target.Bottom == 1300,
                "Window scales between monitors and stays inside the destination work area");
            var layout = new FloatingLayout(Enabled:true, Top:true, Calm:true).Toggle("storage", true).Toggle("ram", false)
                .Move("storage","apps");
            var settings = new Settings { Floating = layout, DockStyle = new DockLayout(Overlap:true) }.Clone();
            check(!new Settings().Floating.Enabled && settings.Floating == layout && layout.Ordered[0] == "storage" &&
                layout.Shows("storage") && !layout.Shows("ram") && !layout.Motion && settings.DockStyle.AutoHidesOn(1,null),
                "Compact default and persistent island order, visibility, calm mode and overlap");
            CheckDock(check);
        }
        finally { folder.Delete(true); }
    }

    static void CheckEditor(string folder, Action<bool,string> check)
    {
        check(QuickActions.Find("snip", false).First().Name.Contains("screenshot"), "Snip action in search");
        var bitmap = BitmapSource.Create(400,200,144,144,PixelFormats.Bgr32,null,new byte[400*200*4],1600);
        bitmap.Freeze();
        var synthetic = new DataObject();
        synthetic.SetImage(bitmap);
        check(ClipStore.Read(synthetic, false) == null && ClipStore.Read(synthetic, false, true)?.Picture?.IsFrozen == true,
            "Explicit screenshot works independently of media history");
        synthetic.SetData("ExcludeClipboardContentFromMonitorProcessing", 1);
        check(ClipStore.Read(synthetic, true, true) == null, "Private clipboard markers suppress screenshots");
        var editor = new AnnotationWindow(bitmap) { ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -10000, Left = -10000 };
        var preview = new SnipPreview(Clip.FromPicture(bitmap), () => throw new Exception("Unexpected edit"));
        var foreground = WmNative.GetForegroundWindow();
        try
        {
            preview.Show();
            editor.Show();
            DrawerSmoke.Pump(80);
            check(preview.IsVisible && WmNative.GetForegroundWindow() == foreground, "Preview does not steal focus");
            Snapshot(editor, "editor");
            Snapshot(preview, "preview");
            var board = (MarkupCanvas)((Viewbox)((Border)((DockPanel)editor.Content).Children[2]).Child).Child;
            foreach (var name in new[] { "Pen","Highlighter","Line","Box","Ellipse","Text" })
            {
                board.Tool = name;
                board.Caption = "Example";
                board.Start(new(20 + board.Children.Count * 55, 20));
                board.DrawTo(new(70 + (board.Children.Count - 1) * 55, 120));
            }
            board.Step(false);
            check(board.Children.Count == 5 && board.CanRedo, "Annotation undo");
            board.Step(true);
            var result = board.Flatten();
            var pixels = new byte[400*200*4];
            result.CopyPixels(pixels,1600,0);
            check(board.Children.Count == 6 && result.PixelWidth == 400 && result.PixelHeight == 200 &&
                pixels[20 * 1600 + 20*4 + 2] > 100 && pixels[^1] == 255, "Redo and full pixel export under Viewbox scaling");
            var path = Path.Combine(folder,"copy.png");
            var picture = Clip.FromPicture(result);
            picture.WritePicture(path);
            bool protectedCopy = false;
            try { picture.WritePicture(path); } catch (IOException) { protectedCopy = true; }
            check(protectedCopy && File.Exists(path), "Export never overwrites an existing image");
        }
        finally { preview.Close(); editor.Close(); }
    }

    static void CheckWindows(TasksService tasks, Action<bool,string> check)
    {
        var anchor = new Button { Content = "Preview" };
        var fixture = new Window { Title = "Test window", ShowActivated = false, ShowInTaskbar = false,
            Width = 330, Height = 210, Content = anchor, Left = -10000, Top = -10000 };
        var popup = new DockPreview();
        try
        {
            fixture.Show();
            var handle = new WindowInteropHelper(fixture).Handle;
            popup.Open(anchor, [new ApplicationWindow(tasks,handle)], AppBarScreen.FromPrimaryScreen(), false);
            DrawerSmoke.Pump(70);
            check(popup.Live, "DWM registered a live fixture preview");
            var card = (Border)((StackPanel)popup.Content).Children[0];
            card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            check(AltTabHook.CancelDrag != null, "Live thumbnail captures drag and arms Escape");
            AltTabHook.CancelDrag!();
            check(AltTabHook.CancelDrag == null && !popup.IsVisible, "Escape cancellation releases capture and clears the handler");
            check(!popup.Live && WmNative.GetWindowRect(handle, out var old) && old.Left < 0, "Closing a preview releases its thumbnail without moving the window");
            var screens = ZoneManager.ScreensLeftToRight();
            foreach (var screen in screens)
            {
                var area = screen.WorkingArea;
                var pos = DockPreview.Target(area, area.Left+300,area.Top+200,new(0,0,330,210),WmNative.ScaleFor(screen.HMonitor));
                DockPreview.Place(handle,pos,false);
                DrawerSmoke.Pump(40);
                check(WmNative.MonitorFromWindow(handle,2) == screen.HMonitor && !WmNative.IsZoomed(handle), "Placed fixture on " + screen.DeviceName);
            }
            fixture.Opacity = 0;
            var first = screens[0].WorkingArea;
            DockPreview.Place(handle, new(first.Left+25,first.Top+25,first.Left+325,first.Top+225), true);
            check(WmNative.IsZoomed(handle) && WmNative.MonitorFromWindow(handle,2) == screens[0].HMonitor, "Maximised fixture retains its state after placement");
        }
        finally { if (popup.IsVisible) popup.Close(); fixture.Close(); }
    }

    static void CheckDock(Action<bool,string> check)
    {
        var config = ShellManager.DefaultShellConfig;
        config.EnableTrayService = config.AutoStartTrayService = config.AutoStartTasksService = false;
        config.EnableTasksService = true;
        using var manager = new ShellManager(config);
        CheckWindows(manager.TasksService, check);
        var screen = AppBarScreen.FromPrimaryScreen();
        for (int i = 0; i < 3; i++) DockPins.Items.Add(new DockPinItem(new DockPin { Name = "Example" }, null));
        App.Settings.DockStyle = new DockLayout(ShowSystem:false);
        App.Settings.ShowDock = true;
        App.Settings.WeatherCity = "";
        foreach (var floating in new[] { false,true })
        {
            App.Settings.Floating = new FloatingLayout(Enabled:floating, Top:floating, Islands:"apps,date,weather,cpu,ram,storage,network,time");
            var dock = new DockWindow(manager,screen,64);
            try
            {
                dock.Show();
                DrawerSmoke.Pump(200);
                if (floating) Snapshot(dock, "floating");
                check(dock.IsVisible && dock.Pill.ActualWidth > 0 && dock.DockRow.ActualWidth > (floating ? 400 : 10),
                    floating ? "Floating islands rendered" : "Compact dock rendered");
                var centre = dock.DockRow.PointToScreen(new Point(dock.DockRow.ActualWidth/2,dock.DockRow.ActualHeight/2));
                check(Math.Abs(centre.X - screen.Bounds.Left - screen.Bounds.Width/2) <= 3 &&
                    (floating ? Math.Abs(centre.Y - screen.Bounds.Top - (App.IslandInset(screen)+32)*WmNative.ScaleFor(screen.HMonitor)) < 4
                        : centre.Y > screen.Bounds.Bottom - 150), "Centred dock placement and inset");
            }
            finally { dock.AllowClose = true; dock.Close(); }
        }
        CheckOverlap(check);
    }

    static void CheckOverlap(Action<bool,string> check)
    {
        var window = new Window { Width = 300, Height = 60, ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000 };
        var system = new DockSystemPanel(App.Settings, () => []);
        var hit = false;
        using var hide = new DockAutoHide(window, system, new Rectangle(-10000,-10000,1000,800),1,60,"centre",true,40,() => hit);
        App.Settings.Floating = new FloatingLayout(Calm:true);
        try
        {
            window.Show();
            hide.Update(false, true);
            var now = Environment.TickCount64 + 1000;
            hit = true;
            hide.Track(0,0,now,false);
            check(!window.IsVisible, "Window overlap hides the dock");
            hide.Track(-9500,-9999,now+100,false);
            check(window.IsVisible, "Top edge reveals the dock while overlapped");
            hide.Track(0,0,now+500,false);
            hit = false;
            hide.Track(0,0,now+850,false);
            check(window.IsVisible, "Dock returns as soon as overlap clears");
        }
        finally { window.Close(); }
    }

    static void Snapshot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("ISLAND_PREVIEW") is not { } root) return;
        var output = new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
        output.Render(window);
        Clip.FromPicture(output).WritePicture(Path.Combine(root,name + ".png"));
    }
}
