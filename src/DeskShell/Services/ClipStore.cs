using System.Collections.Specialized;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;

namespace DeskShell.Services;

internal enum ClipKind { Text, Files, Image }

internal sealed record Clip(string Text, string[]? Files = null, BitmapSource? Picture = null)
{
    internal ClipKind Kind => Picture != null ? ClipKind.Image : Files != null ? ClipKind.Files : ClipKind.Text;
    internal string? PinPath { get; set; }
    internal bool Pinned => PinPath != null;
    internal long Bytes => Picture == null ? Text.Length * 2L : Cost(Picture);
    internal static long Cost(BitmapSource image) =>
        (long)image.PixelWidth * image.PixelHeight * Math.Max(4, (image.Format.BitsPerPixel + 7) / 8);
    internal string Label => Files != null ? (Path.GetFileName(Path.TrimEndingDirectorySeparator(Files[0])) is { Length: > 0 } name ? name : Files[0]) +
        (Files.Length > 1 ? $"   +{Files.Length - 1}" : "") : Text[..Math.Min(140, Text.Length)].ReplaceLineEndings(" ").Trim();

    internal static Clip FromFiles(string[] files) => new(string.Join('\n', files), files);
    internal static Clip FromPicture(BitmapSource image) => new($"Image   {image.PixelWidth} × {image.PixelHeight}", Picture: image);

    internal DataObject Data()
    {
        var data = new DataObject();
        if (Picture != null) data.SetImage(Picture);
        else if (Files != null)
        {
            var paths = new StringCollection();
            paths.AddRange(Files);
            data.SetFileDropList(paths);
        }
        else data.SetText(Text);
        return data;
    }

    internal void WritePicture(string path)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(Picture!));
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        png.Save(output);
    }
}

/// <summary>History stays in memory. Only an explicit pin writes a copy to local app data.</summary>
internal sealed class ClipStore(string directory)
{
    const int MaxPins = 12, MaxBytes = 64 * 1024 * 1024;
    readonly List<Clip> _items = [];
    internal IReadOnlyList<Clip> Items => _items;
    internal event Action? Changed;

    internal IEnumerable<Clip> Search(string query, ClipKind? kind) =>
        _items.Where(c => (kind == null || kind == c.Kind) && c.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.Pinned);

    internal static bool Excluded(IDataObject data)
    {
        if (data.GetDataPresent("DeskShell.StashDrag", false) ||
            data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing", false) ||
            data.GetDataPresent("Clipboard Viewer Ignore", false)) return true;
        const string marker = "CanIncludeInClipboardHistory";
        if (!data.GetDataPresent(marker, false)) return false;
        return data.GetData(marker, false) switch
        {
            MemoryStream value => value.Length < 4 || BitConverter.ToInt32(value.ToArray()) == 0,
            int n => n == 0, uint n => n == 0, _ => true
        };
    }

    internal static Clip? Read(IDataObject data, bool media, bool snip = false)
    {
        if (Excluded(data)) return null;
        if (!snip && data.GetDataPresent(DataFormats.FileDrop))
            return media && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 and <= 256 } paths
                ? Clip.FromFiles(paths) : null;
        if ((media || snip) && data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource picture)
        {
            // A two-monitor capture can exceed the history budget. Preview only.
            if (Clip.Cost(picture) > (snip ? MaxBytes * 2 : MaxBytes)) return null;
            var copy = new WriteableBitmap(picture);
            copy.Freeze();
            return Clip.FromPicture(copy);
        }
        return data.GetData(DataFormats.UnicodeText) is string { Length: > 0 and <= 1048576 } text &&
            !string.IsNullOrWhiteSpace(text) ? new Clip(text) : null;
    }

    internal bool Add(Clip clip)
    {
        if (clip.Bytes > MaxBytes || clip.Text.Length > 1048576 || string.IsNullOrWhiteSpace(clip.Text)) return false;
        var existing = _items.FirstOrDefault(c => c == clip || c.Kind == clip.Kind && c.Picture == null && c.Text == clip.Text);
        if (existing != null)
        {
            _items.Remove(existing);
            clip = existing;
        }
        _items.Insert(0, clip);
        while (_items.Count(c => !c.Pinned) > 30 || _items.Sum(c => c.Bytes) > MaxBytes)
        {
            var oldest = _items.LastOrDefault(c => !c.Pinned);
            if (oldest == null) break;
            _items.Remove(oldest);
        }
        Changed?.Invoke();
        return _items.Contains(clip);
    }

    internal void LoadPins()
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.EnumerateFiles(directory, "clip-*").Take(MaxPins))
        {
            try
            {
                if (new FileInfo(file).Length > MaxBytes) continue;
                Clip clip;
                switch (Path.GetExtension(file))
                {
                    case ".txt": clip = new(File.ReadAllText(file)); break;
                    case ".json":
                        if (JsonSerializer.Deserialize<string[]>(File.ReadAllText(file)) is not { Length: > 0 and <= 256 } paths ||
                            paths.Any(p => !Path.IsPathFullyQualified(p))) continue;
                        clip = Clip.FromFiles(paths);
                        break;
                    case ".png":
                        using (var stream = File.OpenRead(file))
                        {
                            var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnDemand).Frames[0];
                            if (Clip.Cost(frame) + _items.Sum(c => c.Bytes) > MaxBytes) continue;
                            var image = new WriteableBitmap(frame);
                            image.Freeze();
                            clip = Clip.FromPicture(image);
                        }
                        break;
                    default: continue;
                }
                if (clip.Bytes + _items.Sum(c => c.Bytes) > MaxBytes) continue;
                clip.PinPath = file;
                Add(clip);
            }
            catch (Exception ex) { Log.Error("A clipboard pin could not be read", ex); }
        }
    }

    internal void TogglePin(Clip clip)
    {
        if (!_items.Contains(clip)) return;
        if (clip.PinPath is { } saved)
        {
            File.Delete(saved);
            clip.PinPath = null;
            Add(clip);
            return;
        }
        if (_items.Count(c => c.Pinned) >= MaxPins) throw new IOException("Unpin an item first. You can keep 12 pins.");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "clip-" + Guid.NewGuid().ToString("N") +
            (clip.Picture != null ? ".png" : clip.Files != null ? ".json" : ".txt"));
        try
        {
            if (clip.Picture != null) clip.WritePicture(path + ".tmp");
            else File.WriteAllText(path + ".tmp", clip.Files != null ? JsonSerializer.Serialize(clip.Files) : clip.Text);
            File.Move(path + ".tmp", path);
        }
        finally { File.Delete(path + ".tmp"); }
        clip.PinPath = path;
        Changed?.Invoke();
    }

    internal void Remove(Clip clip)
    {
        if (clip.PinPath is { } path) File.Delete(path);
        _items.Remove(clip);
        Changed?.Invoke();
    }

    internal void Clear(bool mediaOnly = false)
    {
        _items.RemoveAll(c => !c.Pinned && (!mediaOnly || c.Kind != ClipKind.Text));
        Changed?.Invoke();
    }
}
