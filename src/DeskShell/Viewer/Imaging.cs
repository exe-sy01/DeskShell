using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace DeskShell.Viewer;

internal sealed record Frame(BitmapSource Bitmap, int Delay);
internal sealed record Picture(Frame[] Frames, string Camera, string Captured, string? Notice)
{
    internal BitmapSource First => Frames[0].Bitmap;
    internal bool Animated => Frames.Length > 1;
}

internal sealed record Operation(string Kind, Int32Rect Rect = default);
internal sealed record Edits(Operation[] Steps, int Brightness = 0, int Contrast = 0, int Saturation = 0)
{
    internal static readonly Edits Clean = new([]);
    internal Edits Add(Operation step) => this with { Steps = [.. Steps, step] };
}

internal static class Imaging
{
    internal static readonly SemaphoreSlim DecodeGate = new(1, 1);
    const long PixelLimit = 64_000_000;

    static Imaging()
    {
        ResourceLimits.Thread = 3;
        ResourceLimits.Memory = 512 * 1024 * 1024;
        ResourceLimits.Disk = 1024 * 1024 * 1024;
        ResourceLimits.Width = ResourceLimits.Height = 32768;
        ResourceLimits.ListLength = 1000;
    }

    internal static async Task<Picture> LoadAsync(string path, CancellationToken token)
    {
        await DecodeGate.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => Load(path, token), token).ConfigureAwait(false); }
        finally { DecodeGate.Release(); }
    }

    static Picture Load(string path, CancellationToken token)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var format = ext switch
        {
            ".jpg" or ".jpeg" or ".jfif" => MagickFormat.Jpeg, ".png" => MagickFormat.Png,
            ".webp" => MagickFormat.WebP, ".gif" => MagickFormat.Gif, ".avif" => MagickFormat.Avif,
            ".heif" => MagickFormat.Heif, ".heic" => MagickFormat.Heic, ".bmp" => MagickFormat.Bmp,
            ".tif" or ".tiff" => MagickFormat.Tiff, ".ico" => MagickFormat.Ico, ".tga" => MagickFormat.Tga,
            ".dds" => MagickFormat.Dds, ".psd" => MagickFormat.Psd, ".jxl" => MagickFormat.Jxl,
            _ => throw new InvalidDataException("Unsupported image type.")
        };
        var settings = new MagickReadSettings { FrameCount = 1, Format = format };
        using var first = new MagickImage();
        first.Ping(file, settings);
        long area = (long)first.Width * first.Height;
        if (area is 0 or > PixelLimit) throw new InvalidDataException("This image is empty or larger than 64 megapixels.");
        file.Position = 0;
        token.ThrowIfCancellationRequested();
        string? notice = null;
        if (ext is ".gif" or ".webp")
        {
            using var sequence = new MagickImageCollection();
            var animation = new MagickReadSettings { Format = format };
            sequence.Ping(file, animation);
            file.Position = 0;
            if (sequence.Count > 1 && sequence.Count * area <= 36_000_000 && sequence.Count <= 320)
            {
                sequence.Read(file, animation);
                sequence.Coalesce();
                var frames = new List<Frame>();
                foreach (var frame in sequence)
                {
                    token.ThrowIfCancellationRequested();
                    int delay = (int)(frame.AnimationDelay * 1000d / Math.Max(1d, frame.AnimationTicksPerSecond));
                    frames.Add(new(Bitmap(frame), delay <= 10 ? 100 : delay));
                }
                return new(frames.ToArray(), "", "", null);
            }
            if (sequence.Count > 1) notice = "Large animation · showing the first frame";
        }
        first.Read(file, settings);
        token.ThrowIfCancellationRequested();
        var exif = first.GetExifProfile();
        string camera = exif?.GetValue(ExifTag.Model)?.Value ?? "";
        string capture = exif?.GetValue(ExifTag.DateTimeOriginal)?.Value ?? "";
        first.AutoOrient();
        return new([new(Bitmap(first), 0)], camera, capture, notice);
    }

    static BitmapSource Bitmap(IMagickImage<byte> image)
    {
        if (image.ColorSpace != ColorSpace.sRGB) image.ColorSpace = ColorSpace.sRGB;
        using var pixels = image.GetPixels();
        byte[] data = pixels.ToByteArray(PixelMapping.BGRA) ?? throw new InvalidDataException("Image contains no pixels.");
        return Bitmap((int)image.Width, (int)image.Height, data);
    }

    internal static BitmapSource Bitmap(int width, int height, byte[] bgra)
    {
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        result.Freeze();
        return result;
    }

    static byte[] Pixels(BitmapSource bitmap)
    {
        var data = new byte[checked(bitmap.PixelWidth * bitmap.PixelHeight * 4)];
        bitmap.CopyPixels(data, bitmap.PixelWidth * 4, 0);
        return data;
    }

    internal static BitmapSource Render(BitmapSource original, Edits edit, CancellationToken token)
    {
        BitmapSource image = original;
        foreach (var step in edit.Steps)
        {
            token.ThrowIfCancellationRequested();
            image = step.Kind switch
            {
                "crop" => new CroppedBitmap(image, step.Rect),
                "rotate" => new TransformedBitmap(image, new RotateTransform(90)),
                "flip" => new TransformedBitmap(image, new ScaleTransform(-1, 1)),
                "resize" => new TransformedBitmap(image, new ScaleTransform(
                    step.Rect.Width / (double)image.PixelWidth, step.Rect.Height / (double)image.PixelHeight)),
                _ => throw new ArgumentException("Unknown edit")
            };
            image.Freeze();
        }
        if (edit.Brightness == 0 && edit.Contrast == 0 && edit.Saturation == 0) return image;
        var data = Pixels(image);
        int stride = image.PixelWidth * 4;
        double saturation = 1 + edit.Saturation / 100d, contrast = Math.Pow(2, edit.Contrast / 75d);
        double shift = edit.Brightness * 2.55 + 127.5 * (1 - contrast);
        Parallel.For(0, image.PixelHeight, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 4 }, row =>
        {
            for (int i = row * stride, end = i + stride; i < end; i += 4)
            {
                var grey = .0722 * data[i] + .7152 * data[i + 1] + .2126 * data[i + 2];
                for (int c = i; c < i + 3; c++)
                    data[c] = (byte)Math.Clamp((grey + (data[c] - grey) * saturation) * contrast + shift + .5, 0, 255);
            }
        });
        return Bitmap(image.PixelWidth, image.PixelHeight, data);
    }

    internal static string Sample(BitmapSource bitmap, int x, int y)
    {
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return $"#{pixel[2]:X2}{pixel[1]:X2}{pixel[0]:X2}" + (pixel[3] < 255 ? $"{pixel[3]:X2}" : "");
    }

    internal static int[] Histogram(BitmapSource image, CancellationToken token)
    {
        var bins = new int[80];
        var row = new byte[image.PixelWidth * 4];
        int step = Math.Max(1, image.PixelHeight / 400);
        for (int y = 0; y < image.PixelHeight; y += step)
        {
            token.ThrowIfCancellationRequested();
            image.CopyPixels(new Int32Rect(0, y, image.PixelWidth, 1), row, row.Length, 0);
            for (int i = 0; i < row.Length; i += 4 * step)
                if (row[i + 3] != 0) bins[(row[i] * 7 + row[i + 1] * 72 + row[i + 2] * 21) * 80 / 25600]++;
        }
        return bins;
    }

    internal static void Export(BitmapSource image, string path)
    {
        var format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => MagickFormat.Png, ".jpg" or ".jpeg" => MagickFormat.Jpeg, ".webp" => MagickFormat.WebP,
            _ => throw new InvalidDataException("Choose PNG, JPEG or WebP.")
        };
        using var copy = new MagickImage();
        copy.ReadPixels(Pixels(image), new PixelReadSettings((uint)image.PixelWidth, (uint)image.PixelHeight, StorageType.Char, PixelMapping.BGRA));
        copy.Quality = 94;
        if (format == MagickFormat.Jpeg) { copy.BackgroundColor = MagickColors.White; copy.Alpha(AlphaAction.Remove); }
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".deskshell-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) copy.Write(stream, format);
            File.Move(temp, path, overwrite: false);
        }
        finally { File.Delete(temp); }
    }
}
