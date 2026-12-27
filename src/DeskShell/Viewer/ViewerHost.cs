using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace DeskShell.Viewer;

internal static class ViewerHost
{
    internal static readonly string[] Pictures =
        [".jpg", ".jpeg", ".jfif", ".png", ".webp", ".gif", ".avif", ".heic", ".heif", ".bmp", ".tif", ".tiff", ".ico", ".tga", ".psd", ".jxl", ".dds"];
    internal static readonly string[] Movies = [".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".mpg", ".mpeg"];
    internal static bool Video(string path) => Movies.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    internal static bool Supports(string path) => Video(path) || Pictures.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    internal static string Filter(IEnumerable<string> types) => string.Join(';', types.Select(x => "*" + x));

    internal static bool CanOpenByDefault(IReadOnlyList<string> paths, bool enabled) =>
        enabled && paths.Count > 0 && paths.All(p => Supports(p) && File.Exists(p));

    internal static bool TryOpenDefault(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || !Supports(paths[0])) return false;
        // Files and Search run in the separate Files process. Read the saved switch
        // on open so a change takes effect even before the settings watcher fires.
        var settings = Application.Current is App ? App.Settings : Settings.ReadOnly();
        if (!CanOpenByDefault(paths, settings?.UseDeskShellViewer == true)) return false;
        // A launch error is already shown to the user. Don't then open every
        // item separately or retry with a different app.
        Launch(paths);
        return true;
    }

    internal static void Launch(IEnumerable<string> paths)
    {
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, ArgumentList = { "--viewer" } };
            foreach (var path in paths) start.ArgumentList.Add(path);
            if (start.ArgumentList.Sum(p => p.Length + 3) > 31000)
            {
                MessageBox.Show("This selection is too long to open together. Open its folder in DeskShell Viewer instead.", "DeskShell Viewer");
                return;
            }
            if (RustPreview.Launch("viewer", start.ArgumentList.Skip(1))) return;
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Viewer did not start.");
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Could not start DeskShell Viewer"); }
    }

    internal static void Run(string[] paths)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/DeskShell;component/Theme.xaml") });
        ThemeManager.Source = () => Settings.ReadOnly()?.Theme ?? new ThemeSettings();
        ThemeManager.Start();
        FileSystemWatcher? watcher = null;
        var window = new ViewerWindow(paths, layout: Settings.ReadOnly()?.ViewerStyle);
        try
        {
            watcher = Settings.Watch(app.Dispatcher, () =>
            {
                ThemeManager.Refresh();
                if (Settings.ReadOnly()?.ViewerStyle is { } layout) window.ApplyLayout(layout);
            });
        }
        catch (IOException) { }
        try { app.Run(window); }
        finally { watcher?.Dispose(); }
    }

    internal static Entry[] Collect(string[] paths, CancellationToken token, bool favourites = false)
    {
        if (favourites || paths.Length != 1)
            return paths.Where(p => Supports(p) && File.Exists(p)).Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(Comparer<string>.Create(Natural))
                .Select(p => new Entry(p, File.GetLastWriteTimeUtc(p))).ToArray();
        var selected = Path.GetFullPath(paths[0]);
        bool directory = Directory.Exists(selected);
        if (!directory && (!Supports(selected) || !File.Exists(selected))) return [];
        var root = directory ? selected : Path.GetDirectoryName(selected)!;
#if WPF_RUST
        try
        {
            var items = WpfRust.List(root, true, true, token)
                .Select(file => new Entry(Path.Combine(root,file.Name),file.Modified.ToUniversalTime())).ToArray();
            Array.Sort(items, (a,b) => Natural(a.Name,b.Name));
            return items;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("Rust gallery fallback",ex);
        }
#endif
        try
        {
            var result = new List<Entry>();
            foreach (var file in new DirectoryInfo(root).EnumerateFiles())
            {
                token.ThrowIfCancellationRequested();
                if (Supports(file.Name)) result.Add(new(file.FullName, file.LastWriteTimeUtc));
            }
            result.Sort((a, b) => Natural(a.Name, b.Name));
            return result.ToArray();
        }
        catch (Exception e) when (!directory && (e is IOException or UnauthorizedAccessException) && File.Exists(selected))
        { return [new(selected, File.GetLastWriteTimeUtc(selected))]; }
    }

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    static extern int StrCmpLogicalW(string a, string b);
    internal static int Natural(string a, string b) => StrCmpLogicalW(Path.GetFileName(a), Path.GetFileName(b));
}

internal sealed record Entry(string Path, DateTime Modified)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public bool Video => ViewerHost.Video(Path);
    public string Type => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
}

internal sealed class Favourites(string file)
{
    internal HashSet<string> Read() => new(File.Exists(file)
        ? JsonSerializer.Deserialize<string[]>(File.ReadAllText(file)) ?? [] : [], StringComparer.OrdinalIgnoreCase);

    internal HashSet<string> Toggle(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var guard = new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        var saved = Read();
        if (!saved.Remove(path)) saved.Add(path);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(saved));
        File.Move(temp, file, true);
        return saved;
    }
}

// Both the filmstrip and the virtualized gallery load only realized thumbnails.
// Keep the cache independent of the entries so a large directory stays cheap.
internal sealed class Thumbnail : Image
{
    static readonly Dictionary<Entry, ImageSource> Images = new();
    static readonly Queue<Entry> Order = new();
    CancellationTokenSource? _request;

    public Thumbnail()
    {
        Stretch = Stretch.UniformToFill;
        Loaded += (_, _) => Refresh();
        DataContextChanged += (_, _) => Refresh();
        Unloaded += (_, _) => Clear();
    }

    void Clear()
    {
        _request?.Cancel();
        _request?.Dispose();
        _request = null;
        Source = null;
    }

    async void Refresh()
    {
        Clear();
        if (!IsLoaded || DataContext is not Entry entry) return;
        if (Images.TryGetValue(entry, out var image)) { Source = image; return; }
        var token = (_request = new()).Token;
        try
        {
            image = await Files.PreviewBuilder.ShellImageAsync(entry.Path, 256, token);
            if (!entry.Video && (image == null || image.Width <= 64))
                image = await Task.Run(() => Files.PreviewBuilder.DecodeImage(entry.Path, 256, 256), token) ?? image;
            if (token.IsCancellationRequested || image == null) return;
            Source = image;
            if (!Images.TryAdd(entry, image)) return;
            Order.Enqueue(entry);
            while (Order.Count > 144) Images.Remove(Order.Dequeue());
        }
        catch (Exception) { /* The viewer reports decode errors when a file is opened. */ }
    }
}
