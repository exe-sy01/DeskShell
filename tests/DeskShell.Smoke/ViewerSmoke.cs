using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskShell.Files;
using DeskShell.Viewer;
using Imaging = DeskShell.Viewer.Imaging;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Storage;
using static DrawerSmoke;

internal static class ViewerSmoke
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetMenuString(nint menu, uint id, StringBuilder text, int count, uint flags);
    [DllImport("user32.dll")]
    static extern bool PostMessage(nint hwnd, int msg, nint w, nint l);

    static bool HasViewerCommand(Window owner, string path)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        var source = HwndSource.FromHwnd(hwnd)!;
        var caption = new StringBuilder(128);
        nint Inspect(nint h, int msg, nint menu, nint l, ref bool handled)
        {
            if (msg == 0x117) // WM_INITMENUPOPUP, before the user can select anything
            {
                GetMenuString(menu, 0, caption, caption.Capacity, 0x400);
                PostMessage(h, 0x1f, 0, 0);
            }
            return 0;
        }
        source.AddHook(Inspect);
        try
        {
            using var cancel = new Timer(_ => PostMessage(hwnd, 0x1f, 0, 0), null, 1800, 400);
            ShellMenu.Show(hwnd, Path.GetDirectoryName(path)!, [path], owner.PointToScreen(new Point(50, 100)),
                false, _ => false, [FilesWindow.ViewerCommand([path], false)!]);
            return caption.ToString() == "Open in DeskShell Viewer";
        }
        finally { source.RemoveHook(Inspect); }
    }

    static async Task CreateVideo(string path)
    {
        var folder = await StorageFolder.GetFolderFromPathAsync(path);
        var file = await folder.CreateFileAsync("silent clip.mp4");
        var movie = new MediaComposition();
        movie.Clips.Add(MediaClip.CreateFromColor(Windows.UI.Color.FromArgb(255, 70, 30, 145), TimeSpan.FromSeconds(3)));
        movie.Clips.Add(MediaClip.CreateFromColor(Windows.UI.Color.FromArgb(255, 220, 88, 66), TimeSpan.FromSeconds(4)));
        var result = await movie.RenderToFileAsync(file, MediaTrimmingPreference.Precise,
            MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Vga));
        if (result != Windows.Media.Transcoding.TranscodeFailureReason.None) throw new IOException(result.ToString());
    }

    static void Wait(Func<bool> ready)
    {
        for (int i = 0; i < 120 && !ready(); i++) Pump(65);
        if (!ready()) throw new TimeoutException("Timed out waiting for viewer state");
    }

    static IEnumerable<T> Children<T>(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var item in Children<T>(child)) yield return item;
        }
    }

    static void Click(Button b)
    {
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(85);
    }

    static void Capture(ViewerWindow view, string id)
    {
        if (Environment.GetEnvironmentVariable("VIEWER_PREVIEW") is not { } path) return;
        Pump(180);
        var result = new RenderTargetBitmap((int)view.Root.ActualWidth, (int)view.Root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        result.Render(view.Root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(result));
        using var file = File.Create(Path.Combine(path, id + ".png"));
        png.Save(file);
    }

    public static void Run(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("viewer-smoke-");
        string path = root.FullName;
        string Key(string file) => Path.Combine(path, file);
        var favourites = Key("stars.json");
        var window = new ViewerWindow([], favourites) { ShowActivated = false, Width = 1090, Height = 755, ShowInTaskbar = false };
        try
        {
            check(ViewerHost.Supports("FLOWER.HEIC") && ViewerHost.Video("file.Mp4") && !ViewerHost.Supports("photo.png.exe"), "Opt-in extension routing");
            check(DeskShell.Files.FilesWindow.ViewerCommand(["a.jpg", "b.mp4"], false)?.Text == "Open in DeskShell Viewer" &&
                DeskShell.Files.FilesWindow.ViewerCommand(["album"], true) != null &&
                DeskShell.Files.FilesWindow.ViewerCommand(["a.jpg", "text.txt"], false) == null,
                "Files menu offers the viewer for folders and media selections only");
            var pixels = new byte[960 * 560 * 4];
            for (int n = 1; n <= 12; n++)
            {
                for (int y = 0; y < 560; y++)
                for (int x = 0; x < 960; x++)
                {
                    int i = (960 * y + x) * 4;
                    pixels[i] = (byte)(90 + 75 * Math.Cos(n + x / 300d));
                    pixels[i + 1] = (byte)(118 + 90 * Math.Sin(y / 180d + n));
                    pixels[i + 2] = (byte)(140 + 100 * Math.Sin(n + (x + y) / 260d));
                    pixels[i + 3] = 255;
                }
                Imaging.Export(Imaging.Bitmap(960, 560, pixels), Key($"Sample {n}.png"));
            }
            File.WriteAllText(Key("ignore.txt"), "test");
            var list = ViewerHost.Collect([Key("Sample 2.png")], default).Select(i => i.Path).ToArray();
            check(list.Length == 12 && list[9] == Key("Sample 10.png"), "Natural sort and sibling discovery");
            check(!ViewerHost.CanOpenByDefault([list[0]], false) && ViewerHost.CanOpenByDefault(list, true),
                "Default Viewer only handles a photo selection when enabled");
            var folder = Directory.CreateDirectory(Key("folder.jpg"));
            check(!ViewerHost.CanOpenByDefault([list[0], Key("ignore.txt")], true) &&
                !ViewerHost.CanOpenByDefault([Key("missing.png")], true) &&
                !ViewerHost.CanOpenByDefault([folder.FullName], true) && !ViewerHost.CanOpenByDefault([], true),
                "Mixed files, missing photos, folders and empty selections bypass Viewer");
            var picture = Imaging.LoadAsync(list[0], default).GetAwaiter().GetResult().First;
            var edited = Imaging.Render(picture, Edits.Clean.Add(new("crop", new Int32Rect(9, 5, 60, 50))).Add(new("rotate")).Add(new("flip")), default);
            check(edited.PixelWidth == 50 && edited.PixelHeight == 60 && Imaging.Sample(edited, 0, 0) == Imaging.Sample(picture, 9, 5),
                "Crop, rotation, flip and pixel sampling");
            var crop = ImageStage.CropBounds(new Point(130, 80), new Point(-90, -90), new Rect(30, 30, 300, 180), 600, 360, 1);
            check(crop == new Int32Rect(100, 0, 100, 100), "Reverse crop stays inside the photo with the selected aspect ratio");
            var mono = Imaging.Render(edited, Edits.Clean with { Saturation = -100 }, default);
            var resized = Imaging.Render(edited, Edits.Clean.Add(new("resize", new Int32Rect(0, 0, 25, 30))), default);
            check(resized.PixelWidth == 25 && resized.PixelHeight == 30, "Resized image uses requested dimensions");
            string pixel = Imaging.Sample(mono, 2, 2);
            check(pixel[1..3] == pixel[3..5] && pixel[1..3] == pixel[5..7] && Imaging.Histogram(mono, default).Sum() == 3000,
                "Monochrome and histogram");
            foreach (string format in new[] { "webp", "jpg", "png" })
            {
                var file = Key("edited." + format);
                Imaging.Export(mono, file);
                var decoded = Imaging.LoadAsync(file, default).GetAwaiter().GetResult().First;
                check(decoded.PixelWidth == 50 && decoded.PixelHeight == 60, "Reopened exported " + format);
                File.Delete(file);
            }
            try { Imaging.Export(mono, list[0]); throw new Exception("Overwrote original"); }
            catch (IOException) { check(true, "Existing images cannot be overwritten"); }
            var gif = new GifBitmapEncoder();
            gif.Frames.Add(BitmapFrame.Create(edited)); gif.Frames.Add(BitmapFrame.Create(mono));
            using (var file = File.Create(Key("animation.gif"))) gif.Save(file);
            check(Imaging.LoadAsync(Key("animation.gif"), default).GetAwaiter().GetResult().Frames.Length == 2, "Animated GIF frames decoded");
            File.Delete(Key("animation.gif"));
            window.Show();
            check(HasViewerCommand(window, list[0]), "Native Windows popup includes the viewer command");
            Capture(window, "welcome");
            window.OpenPaths([path]);
            Wait(() => window.GalleryPane.IsVisible && window.Gallery.Items.Count > 0);
            Pump(700);
            Capture(window, "gallery");
            check(Children<Thumbnail>(window.Gallery).Any(i => i.Source != null), "Gallery thumbnails rendered");
            window.Search.Text = "Sample 10";
            Pump(100);
            check(window.Strip.Items.Count == 1, "Filename filter");
            window.Search.Clear();
            Pump(150);
            var firstButton = Children<Button>(window.Gallery).First(b => b.DataContext is Entry { Name: "Sample 1.png" });
            Click(firstButton);
            Wait(() => window.MainImage.Picture != null);
            check(window.Strip.SelectedIndex == 0 && window.MainImage.Picture!.PixelWidth == 960, "Gallery opens full photo and synchronizes filmstrip");
            Click(window.Heart);
            check(new Favourites(favourites).Read().Contains(list[0]), "Favourite stored separately");
            Click(window.EditButton);
            Click(Children<Button>(window.EditPanel).Single(b => b.Content as string == "Rotate"));
            Wait(() => window.MainImage.Picture!.PixelWidth == 560);
            Capture(window, "edit");
            Click(window.Undo);
            Wait(() => window.MainImage.Picture!.PixelWidth == 960);
            check(window.Redo.IsEnabled, "Edit history undo and redo available");
            Click(window.EditButton);
            window.OpenPaths([list[1], list[3]]);
            Wait(() => window.Reference.Picture != null && window.MainImage.Picture != null);
            window.Reference.Zoom(1.4);
            check(window.MainImage.View == window.Reference.View && window.MainImage.View.Zoom > 1, "Two selected images compare using linked cameras");
            Capture(window, "comparison");
            Click(window.Compare);
            Click(window.Details);
            Wait(() => window.Graph.Children.Count == 80);
            Capture(window, "info");
            Click(Children<Button>(window.Header).First(b => b.ToolTip as string == "Full screen (F11)"));
            check(!window.Header.IsVisible && !window.Strip.IsVisible, "Full-screen photo hides controls");
            Click(Children<Button>(window.Header).First(b => b.ToolTip as string == "Full screen (F11)"));
            check(window.Header.IsVisible && window.Strip.IsVisible, "Full-screen exit restores controls");
            Task.Run(() => CreateVideo(path)).GetAwaiter().GetResult();
            check(ViewerHost.CanOpenByDefault([list[0], Key("silent clip.mp4")], true), "Photos and videos can open together");
            window.OpenPaths([Key("silent clip.mp4")]);
            Wait(() => window.Player?.HasVideo == true && window.Seek.Maximum > 6 || window.Failure.IsVisible);
            if (window.Failure.IsVisible) Console.WriteLine(window.FailureText.Text);
            check(window.Playing && window.Player?.HasVideo == true && window.Seek.Maximum > 6, "Video decoded with duration");
            Wait(() => window.Position.TotalSeconds > .1);
            Click(window.Play);
            window.Seek.Value = 4.5;
            Pump(250);
            check(!window.Playing && Math.Abs(window.Position.TotalSeconds - 4.5) < .5, "Pause and seek on real video");
            Click(window.Rate); Click(window.VolumeButton); Click(window.Repeat);
            check(window.Player!.IsMuted && window.Player.SpeedRatio == 1.25, "Mute and speed controls");
            Capture(window, "movie");
            window.ApplyLayout(new(Canvas: "check", Filmstrip: false, StripHeight: 90, Pixelated: true, Labels: false, Volume: 0, Speed: 200));
            Pump(130);
            check(window.Player.IsMuted && window.Player.SpeedRatio == 1.25 && window.Volume.Value == .65 &&
                !window.Strip.IsVisible && (double)window.Resources["FilmHeight"] == 90 &&
                window.Stage.Background is DrawingBrush && RenderOptions.GetBitmapScalingMode(window.Reference) == BitmapScalingMode.NearestNeighbor,
                "Live Viewer changes preserve playback and update both image stages");
            Click(window.GalleryButton);
            check(window.Player == null, "Returning to gallery releases player");
            var custom = new ViewerWindow([], favourites, new(Autoplay: false, Volume: 22, Speed: 150, Sort: 1, Filmstrip: false))
                { ShowInTaskbar = false, ShowActivated = false };
            try
            {
                custom.Show();
                custom.OpenPaths([Key("silent clip.mp4")]);
                Wait(() => custom.Player?.HasVideo == true && custom.Seek.Maximum > 6 || custom.Failure.IsVisible);
                check(!custom.Playing && custom.Player?.Volume == .22 && custom.Player.SpeedRatio == 1.5 &&
                    custom.Sort.SelectedIndex == 1 && !custom.Strip.IsVisible, "Viewer honours paused start, speed, volume and sort");
            }
            finally { custom.Close(); }
            File.WriteAllText(Key("broken.jpg"), "bad image");
            window.OpenPaths([Key("broken.jpg")]);
            Wait(() => window.Failure.IsVisible);
            check(window.Failure.IsVisible, "Corrupt image offers recovery");
        }
        finally
        {
            window.Close();
            Pump(175);
            root.Delete(true);
        }
    }
}
