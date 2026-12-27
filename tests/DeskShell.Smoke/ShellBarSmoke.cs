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
using ManagedShell.AppBar;
using DeskShell.WindowManagement;
using System.Windows.Interop;
using System.Windows.Threading;
using static DeskShell.WindowManagement.WmNative;

internal static class ShellBarSmoke
{
    static void CheckPlacement(Action<bool, string> require)
    {
        var main = new Window { MinWidth = 700, MinHeight = 480 };
        var fixedSize = new Window { ResizeMode = ResizeMode.NoResize };
        var dialog = new Window();
        try
        {
            var hwnd = new WindowInteropHelper(main).EnsureHandle();
            dialog.Owner = main;
            require(WindowPlacer.CanAutoSize(hwnd), "Resizable main window keeps placement history");
            require(!WindowPlacer.CanAutoSize(new WindowInteropHelper(fixedSize).EnsureHandle()),
                "Fixed-size windows excluded from placement history");
            require(!WindowPlacer.CanAutoSize(new WindowInteropHelper(dialog).EnsureHandle()),
                "Owned dialog excluded even with a resize border");
            var scale = VisualTreeHelper.GetDpi(main).DpiScaleX;
            require(!WindowPlacer.AcceptsSize(hwnd, 388, 664) &&
                WindowPlacer.AcceptsSize(hwnd, (int)(920 * scale), (int)(562 * scale)),
                "Saved bounds respect the window's current minimum");
        }
        finally { dialog.Close(); fixedSize.Close(); main.Close(); }
    }

    static void CheckContour(Action<bool, string> require)
    {
        var glow = new NotchGlow { Width = 800, Height = 214 };
        var strip = (GlowStrip)glow.Content;
        glow.SetContour(800, 89, 300, 200, 11, 20);
        strip.Configure(Colors.White, "steady", 1);
        glow.Show();
        try
        {
            var pixels = new byte[800 * 214 * 4];
            byte Alpha(int x, int y) => pixels[4 * (800 * y + x) + 3];
            void Render()
            {
                strip.UpdateLayout();
                var bitmap = new RenderTargetBitmap(800, 214, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(strip);
                bitmap.CopyPixels(pixels, 3200, 0);
            }
            foreach (var effect in new[] { "steady", "scanner", "laser", "aurora", "ripple", "heartbeat" })
            {
                strip.Configure(Colors.White, effect, 1);
                Render();
                require(Alpha(250, 7) == 0 && Alpha(40, 7) > 0 && Alpha(600, 7) > 0 &&
                    Alpha(100, 110) > 0 && Alpha(400, 110) > 0 && Alpha(250, 207) > 0, effect + " traces the opening");
            }
            if (SystemParameters.ClientAreaAnimation)
            {
                strip.Configure(Colors.White, "scanner", 2);
                bool moving = false;
                for (int i = 0; i < 40 && !moving; i++)
                {
                    DrawerSmoke.Pump(40);
                    Render();
                    moving = Math.Abs(Alpha(100, 40) - Alpha(100, 170)) > 50;
                }
                require(moving, "Scanner travels along the vertical side");
            }
            glow.SetContour(800);
            Render();
            require(Alpha(250, 7) > 0 && Alpha(100, 110) == 0 && Alpha(250, 207) == 0, "Flat glow restored");
        }
        finally { glow.Close(); }
    }

    internal static void Run(Action<bool, string> require)
    {
        require(TelegramDesktop.ParseCount("Telegram (1002)") == 1002 && TelegramDesktop.ParseCount("Telegram") == 0 &&
            TelegramDesktop.ParseCount("\u200eChat – (123)") == 123 && TelegramDesktop.ParseCount("Chat (12)") == null && TelegramDesktop.ParseCount("Telegram (-1)") == null, "Telegram badge parsing");
        require(!TelegramDesktop.Increased(null, 15) && !TelegramDesktop.Increased(18, 15) &&
            TelegramDesktop.Increased(15, 16), "Telegram only alerts on increases after the initial reading");
        var toast = new ToastItem(TelegramDesktop.AppId, "Test sender", "Test body", DateTime.Now);
        var style = new IslandStyle();
        require(TelegramDesktop.Filter(toast, style) == toast, "Telegram preview");
        style.TelegramPreviews = false;
        require(TelegramDesktop.Filter(toast, style) is { Title: "New message", Body: "" }, "Telegram hides sender and message");
        style.TelegramNotifications = false;
        require(TelegramDesktop.Filter(toast, style) == null && TelegramDesktop.Filter(toast with { AppId = "Other" }, style) != null,
            "Disabling Telegram leaves other notifications alone");
        if (Environment.GetEnvironmentVariable("DESKSHELL_TEST_TELEGRAM") == "1")
            require(TelegramDesktop.ReadCount(TelegramDesktop.FindWindow().Window) != null, "Telegram Desktop live badge detected");
        CheckPlacement(require);
        CheckContour(require);
        var settings = new Settings { IslandLook = "shell" }.Clone();
        require(settings.UseNotch && settings.UseShellBar && settings.TopBarHeight == 40, "Shell round trip and work area");
        var setup = new OnboardingWindow(settings, Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
        require(setup.ShellBarChoice.IsChecked == true, "Setup recognises a saved Shell profile");
        setup.Pill.IsChecked = true;
        setup.ShellBarChoice.IsChecked = true;
        require(settings.UseShellBar, "Setup selects Shell");
        setup.Close();
        settings.IslandLook = "notch";
        require(settings.UseNotch && !settings.UseShellBar && settings.TopBarHeight == settings.Notch.Face.Height, "Clock layout restored");
        var window = new SettingsWindow();
        window.ShowTelegram();
        require(window.TelegramConnection.IsExpanded && window.TelegramApiStatus.Text.Length > 0, "Telegram setup opens from the Shell flyout");
        window.ShowBars();
        window.TopStyle.SelectedValue = "pill";
        require(!window.SongPopups.IsEnabled, "Classic island disables notch controls");
        window.TopStyle.SelectedValue = "shell";
        require(window.SongPopups.IsEnabled && window.TopStyle.SelectedIndex == 1, "Shell enables notch controls");
        window.Close();

        App.Settings.IslandLook = "shell";
        App.Settings.Notch.Face = new ClockFaceStyle(282, 40, Date: true, Pet: false, Centred: true);
        using var media = new MediaService();
        var screen = AppBarScreen.FromPrimaryScreen();
        var notch = new NotchWindow(null!, screen, media, null!, new AppIndex());
        try
        {
            var resize = typeof(NotchWindow).GetMethod("SetSize", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            resize.Invoke(notch, [false]);
            var fullWidth = notch.Width;
            require(fullWidth > 380 && App.IslandInset(screen) == 42, "Shell reserves the full bar height");
            CheckBarOpenings(notch, require);
            resize.Invoke(notch, [true]);
            require(notch.Width == fullWidth && notch.Height > 380, "Home expands within the bar");
        }
        finally { notch.ForceClose(); App.Settings.IslandLook = "notch"; }

        CheckTiling(screen, require);
        CheckMotion(screen, require);
        var ids = Enumerable.Range(0, 14).Select(_ => Guid.NewGuid()).ToArray();
        require(DesktopSwitcher.Decode(ids.SelectMany(id => id.ToByteArray()).ToArray()).SequenceEqual(ids) &&
            DesktopSwitcher.Decode(new byte[31]).Length == 0, "Explorer desktop ordering and incomplete updates");
        var strip = new WorkspaceStrip(5);
        strip.Display(ids, 12);
        var row = (StackPanel)((Grid)strip.Child).Children[1];
        require(row.Children.Count == 5 && AutomationProperties.GetName(row.Children[3]) == "Workspace 13" &&
            AutomationProperties.GetItemStatus(row.Children[3]) == "Active", "Overflow follows the selected desktop");
        strip.Display([], -1);
        require(row.Children.Count == 2, "Missing workspace data retains previous and next controls");
        foreach (bool right in new[] { false, true })
        {
            var sidebar = new ShellSidebar(screen, right, _ => { });
            var root = (Border)sidebar.Content;
            var bounds = new Size(sidebar.Width, 760);
            root.Measure(bounds);
            root.Arrange(new Rect(bounds));
            root.UpdateLayout();
            require(root.ActualWidth > 280 && root.ActualHeight == 760, $"Sidebar layout {sidebar.Title}");
            if (Environment.GetEnvironmentVariable("DESKSHELL_BAR_PREVIEW") is string directory)
            {
                var image = new RenderTargetBitmap((int)sidebar.Width, 760, 96, 96, PixelFormats.Pbgra32);
                image.Render(root);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(directory, $"sidebar-{right}.png"));
                encoder.Save(file);
            }
            sidebar.Close();
        }

        foreach (int width in new[] { 720, 1280, 1920 })
        {
            string? page = null;
            bool played = false;
            bool? side = null;
            var bar = new ShellBar(width, 40, 186, (id, _) => page = id, () => played = true, right => side = right);
            bar.UpdateMedia(new("Long title for a song that should truncate in the player", "Artist", true, null));
            var workspaces = bar.Children.OfType<Viewbox>().SelectMany(v => ((StackPanel)v.Child).Children.OfType<WorkspaceStrip>()).Single();
            workspaces.Display(ids[..5], 1);
            var buttons = bar.Children.OfType<Viewbox>().SelectMany(v => ((StackPanel)v.Child).Children.OfType<Button>());
            void Click(string name) => buttons.Single(b => AutomationProperties.GetName(b) == name)
                .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Click("Windows and tiling");
            require(side == false, $"Left sidebar button at {width}");
            Click("Media and controls");
            require(side == true, $"Right sidebar button at {width}");
            Click("Play or pause");
            Click("Notifications");
            require(played && page == "notifications", $"Media and notifications at {width}");
            var size = new Size(width, 40);
            bar.Measure(size);
            bar.Arrange(new Rect(size));
            bar.UpdateLayout();
            require(bar.Children.OfType<Viewbox>().All(v => v.ActualWidth <= (width - 186) / 2 - 27), $"Clock stays clear at {width}");
            if (Environment.GetEnvironmentVariable("DESKSHELL_BAR_PREVIEW") is string folder)
            {
                var image = new RenderTargetBitmap(width, 40, 96, 96, PixelFormats.Pbgra32);
                using var stats = new DeskShell.Services.StatsService(false, false);
                bar.UpdateUsage(stats.Sample());
                bar.UpdateVolume();
                var host = new Grid { Children = { bar } };
                var clock = new NotchClockFace(new ClockFaceStyle(Centred: true, Pet: false), false, null, new Pet());
                clock.UpdateTime(DateTime.Now);
                host.Children.Add(clock);
                host.Measure(size);
                host.Arrange(new Rect(size));
                host.UpdateLayout();
                image.Render(host);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(folder, $"bar-{width}.png"));
                encoder.Save(file);
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern nint FindWindow(nint className, string title);

    [System.Runtime.InteropServices.DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    static extern int GetCloaked(nint hwnd, int attr, out int cloaked, int size);

    internal static void RoundTrip(Action<bool, string> require)
    {
        DesktopSwitcher.Read();
        var ids = DesktopSwitcher.Ids;
        int start = DesktopSwitcher.Current;
        require(ids.Length > 1 && start >= 0, "Two existing desktops available");
        int next = start == 0 ? 1 : 0;
        var bar = FindWindow(0, "DeskShell Notch");
        try
        {
            require(NativeDesktops.TrySelect(next, ids[next], DesktopSwitcher.Animate), "Explorer accepted desktop request");
            Thread.Sleep(750);
            DesktopSwitcher.Read();
            require(DesktopSwitcher.Current == next, $"Switched to workspace {next + 1}");
            if (bar != 0 && GetCloaked(bar, 14, out int cloaked, 4) == 0)
                Console.WriteLine($"Shell bar cloaked on destination: {cloaked}");
        }
        finally
        {
            NativeDesktops.TrySelect(start, ids[start], DesktopSwitcher.Animate);
            Thread.Sleep(700);
            DesktopSwitcher.Read();
            require(DesktopSwitcher.Current == start, $"Restored workspace {start + 1}");
        }
    }

    static void CheckBarOpenings(NotchWindow notch, Action<bool, string> require)
    {
        var canvas = (Canvas)notch.Content;
        var bar = canvas.Children.OfType<ShellBar>().Single();
        var face = canvas.Children.OfType<NotchClockFace>().Single();
        var height = bar.Height;
        var before = App.Settings.ShellMotion;
        App.Settings.ShellMotion = false;
        void Layout()
        {
            canvas.Measure(new Size(canvas.Width, canvas.Height));
            canvas.Arrange(new Rect(0, 0, canvas.Width, canvas.Height));
            canvas.UpdateLayout();
        }
        face.UpdateTime(new DateTime(2026, 12, 26, 13, 7, 0));
        Layout();
        require(notch.Height == height && face.Opacity == 1, "Closed Shell is a flat bar");
        var buttons = bar.Children.OfType<Viewbox>().SelectMany(v => ((StackPanel)v.Child).Children.OfType<Button>());
        void Click(string name) => buttons.Single(b => AutomationProperties.GetName(b) == name)
            .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        foreach (var (id, name) in new[] { ("media", "Media controls"), ("quick", "Quick settings"), ("planner", "Planner"), ("telegram", "Telegram"), ("quick", "Quick settings") })
        {
            if (!buttons.Any(b => AutomationProperties.GetName(b) == name)) continue;
            Click(name);
            Layout();
            var panel = canvas.Children.OfType<Border>().Single(b => b.Child is DockPanel && b.Visibility == Visibility.Visible);
            var left = Canvas.GetLeft(panel);
            var anchor = bar.Anchor(id);
            require(left >= 0 && left + panel.Width <= bar.Width && left <= anchor && anchor <= left + panel.Width &&
                Canvas.GetTop(panel) == height && panel.Opacity == 1 && face.Opacity == 1 &&
                bar.Children.OfType<Viewbox>().All(g => g.IsHitTestVisible && g.Opacity == 1), $"Opening follows {id} and leaves bar interactive");
            if (Environment.GetEnvironmentVariable("DESKSHELL_BAR_PREVIEW") is string directory)
            {
                var image = new RenderTargetBitmap((int)canvas.Width, (int)canvas.Height, 96, 96, PixelFormats.Pbgra32);
                image.Render(canvas);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(directory, $"opening-{id}.png"));
                encoder.Save(file);
            }
        }
        Click("Quick settings");
        Layout();
        require(notch.Height == height, "Second click retracts the opening");
        App.Settings.ShellMotion = before;
    }

    static void CheckMotion(AppBarScreen screen, Action<bool, string> require)
    {
        var start = new RECT(-1800, 40, -1120, 554);
        var end = new RECT(-1040, 180, -128, 920);
        require(AutoTiler.Interpolate(start, end, 0).Equals(start) && AutoTiler.Interpolate(start, end, 1).Equals(end)
            && AutoTiler.Interpolate(start, end, .5).Left == -1135, "Eased movement lands exactly on each edge");
        if (!DesktopSwitcher.Animate) return;
        var fixture = new Window { Width = 310, Height = 210, Left = 100, Top = 115, Opacity = 0, AllowsTransparency = true,
            Background = Brushes.Transparent, WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false };
        var positions = new HashSet<int>();
        var tiler = App.Instance.Tiler;
        try
        {
            fixture.Show();
            var h = new WindowInteropHelper(fixture).Handle;
            GetWindowRect(h, out var original);
            var entry = new AutoTiler.Entry(h, (uint)Environment.ProcessId, "Motion fixture", screen.HMonitor);
            void Pump(int duration)
            {
                var frame = new DispatcherFrame();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(6) };
                timer.Tick += (_, _) =>
                {
                    GetWindowRect(h, out var r);
                    positions.Add(r.Width);
                    if (watch.ElapsedMilliseconds >= duration) frame.Continue = false;
                };
                timer.Start();
                Dispatcher.PushFrame(frame);
                timer.Stop();
            }
            Pump(160);

            void Record(object? sender, EventArgs e)
            {
                GetWindowRect(h, out var r);

                positions.Add(r.Width);
            }
            tiler.Arrange([entry]);
            CompositionTarget.Rendering += Record;
            Pump(400);
            CompositionTarget.Rendering -= Record;
            GetWindowRect(h, out var final);
            require(positions.Count > 2 && final.Width > original.Width, $"Animated tile sampled {positions.Count} widths");
            tiler.ToggleFloat(entry);
            Pump(400);
            GetWindowRect(h, out var restored);
            require(restored.Equals(original), "Floating animates back to the original bounds");
        }
        finally { tiler.Stop(); fixture.Close(); }
    }

    static void CheckTiling(AppBarScreen screen, Action<bool, string> require)
    {
        foreach (var area in new[] { new RECT(-1920, 40, 0, 1030), new RECT(0, -1600, 900, -60) })
        foreach (bool master in new[] { false, true })
        for (int count = 1; count <= 12; count++)
        {
            var tiles = AutoTiler.Layout(area, count, 9, master);
            if (tiles.Length != count || tiles.Any(t => t.Left < area.Left + 9 || t.Top < area.Top + 9 ||
                t.Right > area.Right - 9 || t.Bottom > area.Bottom - 9 || t.Width <= 0 || t.Height <= 0))
                throw new InvalidOperationException("Tile outside work area");
            for (var i = 0; i < count; i++)
                foreach (var other in tiles.Skip(i + 1))
                    if (Math.Max(tiles[i].Left, other.Left) < Math.Min(tiles[i].Right, other.Right) + 9 &&
                        Math.Max(tiles[i].Top, other.Top) < Math.Min(tiles[i].Bottom, other.Bottom) + 9)
                        throw new InvalidOperationException("Missing inner gap");
        }
        var tiler = App.Instance.Tiler;
        require(!tiler.Enabled, "Tiling is opt-in");
        App.Settings.AutoTile = true;
        require(!tiler.Enabled, "Other top bar styles leave windows alone");
        App.Settings.IslandLook = "shell";
        require(tiler.Enabled, "Shell tiling enabled");
        var fixtures = Enumerable.Range(0, 3).Select(i => new Window
            { Width = 360, Height = 260, ShowActivated = false, ShowInTaskbar = false, Left = 80 + i * 40, Top = 100 }).ToArray();
        try
        {
            var entries = fixtures.Select(w => new AutoTiler.Entry(new WindowInteropHelper(w).EnsureHandle(),
                (uint)Environment.ProcessId, "Fixture", screen.HMonitor)).ToList();
            RECT Bounds(AutoTiler.Entry e) { GetWindowRect(e.Handle, out var r); return r; }
            var originals = entries.Select(Bounds).ToArray();
            tiler.Arrange(entries);
            var first = entries.Select(Bounds).ToArray();
            require(entries.All(e => tiler.Managed(e.Handle)) && !first.SequenceEqual(originals), "Three fixture windows tiled");
            tiler.Arrange(entries);
            require(entries.Select(Bounds).SequenceEqual(first), "Stable layout on refresh");
            tiler.ToggleFloat(entries[0]);
            tiler.Arrange(entries);
            require(Bounds(entries[0]).Equals(originals[0]) && !Bounds(entries[1]).Equals(first[1]), "Float restores and siblings reflow");
            tiler.Promote(entries[2]);
            App.Settings.TileMaster = true;
            tiler.Arrange(entries);
            require(Bounds(entries[2]).Width > Bounds(entries[1]).Width || Bounds(entries[2]).Height > Bounds(entries[1]).Height, "Promote to master");
            tiler.Stop();
            require(entries.Select(Bounds).SequenceEqual(originals), "Disabling restores original bounds");
            tiler.Arrange(entries);
            tiler.BeginMove(entries[0].Handle);
            tiler.EndMove(entries[0].Handle);
            require(tiler.Floating(entries[0]) && !tiler.Managed(entries[0].Handle), "Manual dragging takes priority");
            tiler.Reset();
            require(!tiler.Floating(entries[0]), "Retile clears floating exceptions");
        }
        finally
        {
            tiler.Stop();
            foreach (var w in fixtures) w.Close();
            App.Settings.IslandLook = "notch";
            App.Settings.TileMaster = App.Settings.AutoTile = false;
        }
    }
}
