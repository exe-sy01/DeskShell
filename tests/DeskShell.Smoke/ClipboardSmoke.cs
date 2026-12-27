using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskShell;
using DeskShell.Notch;
using DeskShell.Services;

internal static class ClipboardSmoke
{
    internal static void Run(Action<bool,string> check)
    {
        var root = Directory.CreateTempSubdirectory("deskshell-clipboard-");
        try
        {
            var db = new ClipStore(root.FullName);
            var privateText = new DataObject();
            privateText.SetText("Private text");
            privateText.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream([1,0,0,0]));
            var noHistory = new DataObject();
            noHistory.SetText("Hidden");
            noHistory.SetData("CanIncludeInClipboardHistory", new MemoryStream([0,0,0,0]));
            check(ClipStore.Read(privateText, true) == null && ClipStore.Read(noHistory, true) == null,
                "Private clipboard markers exclude all formats");
            var file = Path.Combine(root.FullName, "read me.txt");
            var files = Clip.FromFiles([file, Path.Combine(root.FullName,"notes.txt")]);
            var image = new WriteableBitmap(50, 30, 96, 96, PixelFormats.Bgra32, null);
            image.Freeze();
            var bitmap = Clip.FromPicture(image);
            check(!new Settings().ClipboardMedia && !new Settings().ClipboardKey &&
                ClipStore.Read(files.Data(), false) == null && ClipStore.Read(bitmap.Data(), false) == null,
                "Media history and Windows shortcut are opt-in");
            var text = new Clip("Remember me");
            db.Add(ClipStore.Read(text.Data(), true)!);
            db.Add(ClipStore.Read(files.Data(), true)!);
            db.Add(ClipStore.Read(bitmap.Data(), true)!);
            db.Add(new("Remember me"));
            check(db.Items.Count == 3 && db.Search("NOTES", ClipKind.Files).Single().Files?.Length == 2 &&
                db.Search("", ClipKind.Image).Single().Picture?.PixelWidth == 50 && !root.EnumerateFiles().Any(),
                "Search, deduplication, file drops and image previews stay in memory");
            foreach (var item in db.Items.ToArray()) db.TogglePin(item);
            for (int i = 0; i < 35; i++) db.Add(new($"History {i}"));
            check(db.Items.Count == 33 && !db.Items.Any(c => c.Text == "History 1"), "History cap preserves pins");
            db.Clear();
            var restored = new ClipStore(root.FullName);
            restored.LoadPins();
            check(restored.Items.Count == 3 && restored.Items.All(c => c.Pinned) &&
                restored.Items.Single(c => c.Kind == ClipKind.Image).Picture?.PixelHeight == 30 &&
                !File.Exists(file), "All pin formats survive restart without copying the original files");
            using var clipboard = new ClipboardHistory(restored);
            var page = new ClipboardPage(new NotchContext
            {
                Shell = null!, Media = new MediaService(), Clipboard = clipboard, Apps = new AppIndex(),
                Accent = () => Brushes.Green, ShowTab = _ => {}, Collapse = () => {}, Activate = () => {},
                BeginAppMenu = _ => {}
            });
            var window = new Window { Content = page.View, Width = 525, Height = 312, Top = -20000, Left = -20000,
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
            try
            {
                window.Show();
                page.Refresh();
                window.UpdateLayout();
                var dock = (DockPanel)page.View;
                var rows = (StackPanel)((ScrollViewer)dock.Children[1]).Content;
                check(rows.Children.Count == 3, "The live clipboard page renders images, text and files");
                var search = ((DockPanel)((StackPanel)dock.Children[0]).Children[0]).Children.OfType<TextBox>().Single();
                search.Text = "notes";
                check(rows.Children.Count == 1 && rows.Children[0] is Border, "Notch search narrows the visible rows");
            }
            finally { window.Close(); }
            foreach (var item in restored.Items.ToArray()) restored.TogglePin(item);
            restored.Clear();
            check(!root.EnumerateFiles().Any() && !restored.Items.Any(), "Unpin and clear remove saved copies");
        }
        finally { root.Delete(true); }
    }
}
