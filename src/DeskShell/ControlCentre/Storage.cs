using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace DeskShell;

internal sealed record StorageEntry(string Path, bool Folder, long Bytes);
internal sealed record StorageScan(List<StorageEntry> Items, long Files, long Skipped)
{
    internal static StorageScan Read(string root, CancellationToken token, Action<long>? progress = null)
    {
        var result = new List<StorageEntry>();
        long files = 0, skipped = 0;
        var pending = new Stack<DirectoryInfo>();
        bool Unavailable(Exception ex) => ex is UnauthorizedAccessException or IOException or System.Security.SecurityException;
        // Stream siblings instead of retaining a complete tree of the volume.
        long Size(FileSystemInfo info)
        {
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; return 0; }
            if (info is DirectoryInfo d) { pending.Push(d); return 0; }
            if (++files % 4096 == 0) progress?.Invoke(files);
            return ((FileInfo)info).Length;
        }

        token.ThrowIfCancellationRequested();
        foreach (var child in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint)) { skipped++; continue; }
                long bytes = Size(child);
                while (pending.TryPop(out var directory))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        foreach (var entry in directory.EnumerateFileSystemInfos())
                        {
                            token.ThrowIfCancellationRequested();
                            try { bytes += Size(entry); }
                            catch (Exception ex) when (Unavailable(ex)) { skipped++; }
                        }
                    }
                    catch (Exception ex) when (Unavailable(ex)) { skipped++; }
                }
                result.Add(new(child.FullName, child is DirectoryInfo, bytes));
            }
            catch (Exception ex) when (Unavailable(ex)) { skipped++; }
        }
        return new(result.OrderByDescending(i => i.Bytes).ToList(), files, skipped);
    }

    internal static IEnumerable<(StorageEntry Item, Rect Area)> Map(StorageEntry[] entries, Rect area)
    {
        if (entries.Length == 0) yield break;
        if (entries.Length == 1) { yield return (entries[0], area); yield break; }
        double total = entries.Sum(i => (double)i.Bytes), amount = 0;
        int split = 0;
        do amount += entries[split++].Bytes;
        while (split < entries.Length - 1 && amount < total / 2);
        var first = area;
        var last = area;
        if (area.Width >= area.Height)
        {
            first.Width *= amount / total;
            last.X = first.Right;
            last.Width = Math.Max(0, area.Width - first.Width);
        }
        else
        {
            first.Height *= amount / total;
            last.Y = first.Bottom;
            last.Height = Math.Max(0, area.Height - first.Height);
        }
        foreach (var tile in Map(entries[..split], first)) yield return tile;
        foreach (var tile in Map(entries[split..], last)) yield return tile;
    }
}

internal sealed partial class ControlCentre
{
    static string Bytes(long size)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
        double value = size;
        int i = 0;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        return $"{value:0.##} {units[i]}";
    }

    void Storage()
    {
        var path = Field(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var map = new Canvas { Height = 290, ClipToBounds = true };
        var list = new StackPanel();
        var summary = Label("Choose a drive or folder to measure its contents.");
        StorageEntry[] tiles = [];
        CancellationTokenSource? scan = null;
        _leave += () => scan?.Cancel();

        void Draw()
        {
            map.Children.Clear();
            int k = 0;
            foreach (var (entry, r) in StorageScan.Map(tiles, new Rect(0, 0, map.ActualWidth, map.Height)))
            {
                var accent = ThemeManager.Current.Accent;
                var colour = ThemePalette.Mix(accent, k % 2 == 0 ? Colors.MediumPurple : Colors.Teal, .22 + k++ % 6 * .12);
                string title = Path.GetFileName(entry.Path) + "\n" + Bytes(entry.Bytes);
                var cell = new Border
                {
                    Background = new SolidColorBrush(colour), CornerRadius = new CornerRadius(5),
                    Width = Math.Max(0, r.Width - 3), Height = Math.Max(0, r.Height - 3),
                    ToolTip = title, ClipToBounds = true, Cursor = entry.Folder ? System.Windows.Input.Cursors.Hand : null
                };
                if (cell.Width > 55 && cell.Height > 35)
                    cell.Child = new TextBlock { Text = title, Margin = new Thickness(6), TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = ThemePalette.Luma(colour) > .53 ? Brushes.Black : Brushes.White, FontWeight = FontWeights.SemiBold };
                if (entry.Folder) cell.MouseLeftButtonUp += (_, _) => Start(entry.Path);
                Canvas.SetLeft(cell, r.Left); Canvas.SetTop(cell, r.Top);
                map.Children.Add(cell);
            }
        }

        async void Start(string folder)
        {
            scan?.Cancel();
            using var current = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            scan = current;
            var token = current.Token;
            list.Children.Clear(); map.Children.Clear(); tiles = [];
            summary.Text = "Scanning…";
            try
            {
                var full = Path.GetFullPath(folder);
                path.Text = full;
                var result = await Task.Run(() => StorageScan.Read(full, token, count =>
                    Dispatcher.BeginInvoke(() => { if (scan == current) summary.Text = $"Scanning   ·   {count:N0} files"; })), token);
                token.ThrowIfCancellationRequested();
                var items = result.Items;
                summary.Text = $"{Bytes(items.Sum(e => e.Bytes))}   ·   {result.Files:N0} files   ·   {result.Skipped:N0} links or inaccessible items skipped";
                var visible = items.Where(e => e.Bytes > 0).Take(80).ToList();
                if (items.Count > visible.Count && items.Skip(visible.Count).Sum(e => e.Bytes) is > 0 and var rest)
                    visible.Add(new("Other items", false, rest));
                tiles = visible.ToArray();
                Draw();
                foreach (var entry in items.Take(100))
                {
                    string text = $"{Bytes(entry.Bytes)}      {Path.GetFileName(entry.Path)}";
                    list.Children.Add(entry.Folder ? Btn("›   " + text, () => Start(entry.Path)) : Label(text));
                }
                if (items.Count > 100) list.Children.Add(Label($"Showing the 100 largest of {items.Count:N0} items."));
            }
            catch (OperationCanceledException) { if (scan == current) summary.Text = "Scan cancelled."; }
            catch (Exception e) { if (scan == current) summary.Text = e.Message; }
            finally { if (scan == current) scan = null; }
        }

        map.SizeChanged += (_, _) => Draw();
        Add(Label("Click a folder to drill down. Sizes are logical file lengths, including each hard link."), path,
            Row(Btn("Scan", () => Start(path.Text), true), Btn("Choose folder", () =>
            {
                var dialog = new OpenFolderDialog();
                if (dialog.ShowDialog(this) == true) Start(dialog.FolderName);
            }), Btn("Up", () =>
            {
                try { if (Directory.GetParent(path.Text) is { } parent) Start(parent.FullName); }
                catch (Exception e) { Status(e.Message); }
            }), Btn("Cancel", () => scan?.Cancel())),
            Row(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).Select(d => Btn(d.Name, () => Start(d.Name))).ToArray()),
            summary, map, list);
    }
}
