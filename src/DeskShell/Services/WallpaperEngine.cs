using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace DeskShell.Services;

internal static class WallpaperEngine
{
    internal sealed record Project(string File, string Title, Lazy<BitmapSource?>? Preview = null)
    {
        // The picker requests this asynchronously. A project is shared by every monitor and both modes.
        public BitmapSource? Thumbnail => Preview?.Value;
        public override string ToString() => Title;
    }

    internal static List<Project> Library()
    {
        var projects = new List<Project>();
        foreach (var library in GameLibrary.SteamLibraries())
        {
            var steam = Path.Combine(library, "steamapps");
            var local = Path.Combine(steam, "common", "wallpaper_engine", "projects");
            foreach (var root in new[] { Path.Combine(steam, "workshop", "content", "431960"),
                         Path.Combine(local, "myprojects"), Path.Combine(local, "defaultprojects") })
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (var folder in Directory.EnumerateDirectories(root))
                        if (ReadProject(Path.Combine(folder, "project.json")) is { } project) projects.Add(project);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Error("Cannot read Wallpaper Engine library", ex);
                }
            }
        }
        return projects.GroupBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase)
            .SelectMany(group => group.Count() == 1 ? group.AsEnumerable() :
                group.Select(p => p with { Title = $"{p.Title} · {Path.GetFileName(Path.GetDirectoryName(p.File))}" }))
            .OrderBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    internal static Project? ReadProject(string file)
    {
        try
        {
            if (!Path.IsPathFullyQualified(file) || !Path.GetFileName(file).Equals("project.json", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(file)) return null;
            using var stream = File.OpenRead(file);
            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) ||
                type.ToString().ToLowerInvariant() is not ("scene" or "video" or "web")) return null;
            var title = root.TryGetProperty("title", out var name) ? name.ToString().Trim() : "";
            var folder = Path.GetDirectoryName(file)!;
            var preview = root.TryGetProperty("preview", out var image) && image.ValueKind == JsonValueKind.String
                ? image.GetString() : null;
            return new Project(file, title.Length > 0 ? title : Path.GetFileName(folder),
                new Lazy<BitmapSource?>(() => LoadPreview(folder, preview)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null; // A partially downloaded project should not hide the rest of the library.
        }
    }

    static BitmapSource? LoadPreview(string folder, string? preview)
    {
        // Workshop metadata is untrusted. Only look for local filenames next to project.json.
        foreach (var name in new[] { preview, "preview.jpg", "preview.png", "preview.gif", "preview.jpeg" }
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains(':') || Path.GetFileName(name) != name ||
                Path.GetExtension(name).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp")) continue;
            try
            {
                var path = Path.Combine(folder, name);
                if (!File.Exists(path)) continue;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 160;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                NotSupportedException or FormatException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // A missing codec or an incomplete preview must not prevent selecting the wallpaper.
            }
        }
        return null;
    }

    static string? RunningExecutable()
    {
        foreach (var library in GameLibrary.SteamLibraries())
        {
            var folder = Path.Combine(library, "steamapps", "common", "wallpaper_engine");
            if (!Directory.Exists(folder)) continue;
            foreach (var name in new[] { "wallpaper64", "wallpaper32" })
            {
                var expected = Path.Combine(folder, name + ".exe");
                var processes = Process.GetProcessesByName(name);
                try
                {
                    foreach (var process in processes)
                        if (string.Equals(process.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase))
                            return expected;
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
        }
        return null;
    }

    internal sealed record Target(string Value, int? Monitor = null);

    internal static IEnumerable<Target> Targets(WallpaperSync sync, bool dark, IReadOnlyList<WallpaperDisplay> displays)
    {
        if (!sync.Enabled) yield break;
        if (sync.UseProfiles)
        {
            yield return new Target(dark ? sync.DarkProfile : sync.LightProfile);
            yield break;
        }
        for (int index = 0; index < displays.Count; index++)
        {
            if (!sync.Displays.TryGetValue(displays[index].Id, out var pair)) continue;
            var file = dark ? pair.DarkFile : pair.LightFile;
            if (!string.IsNullOrWhiteSpace(file)) yield return new Target(file, index);
        }
    }

    internal static ProcessStartInfo? Command(Target target, string executable)
    {
        var profile = target.Monitor == null;
        if (string.IsNullOrWhiteSpace(target.Value) || (!profile && ReadProject(target.Value) == null)) return null;
        var command = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)!,
            ArgumentList = { "-control", profile ? "openProfile" : "openWallpaper",
                profile ? "-profile" : "-file", target.Value }
        };
        if (target.Monitor is int index)
        {
            command.ArgumentList.Add("-monitor");
            command.ArgumentList.Add(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        return command;
    }

    // Collapse rapid clicks and serialize commands so the final selection wins.
    static int _request;
    static readonly SemaphoreSlim Gate = new(1, 1);

    internal static async Task<string?> SwitchAsync(WallpaperSync sync, bool dark)
    {
        var request = Interlocked.Increment(ref _request);
        if (!sync.Enabled) return null;
        await Task.Delay(200).ConfigureAwait(false);
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool Stale() => request != Volatile.Read(ref _request) || App.Settings.Wallpaper != sync;
            if (Stale()) return null;
            var displays = sync.UseProfiles ? [] : WallpaperDisplay.Connected();
            var targets = Targets(sync, dark, displays).ToArray();
            if (targets.Length == 0) return null;
            var executable = RunningExecutable();
            if (executable == null) return "Start Wallpaper Engine to sync wallpapers.";
            string? warning = null;
            foreach (var target in targets)
            {
                if (Stale()) return null;
                var command = Command(target, executable);
                if (command == null)
                {
                    warning = "A wallpaper is missing. Check Dock settings.";
                    continue;
                }
                // Never reuse a monitor index after the desktop has changed mid-switch.
                if (target.Monitor != null && !displays.SequenceEqual(WallpaperDisplay.Connected()))
                    return "Displays changed. Switch modes again to sync.";
                using var child = Process.Start(command);
                if (child == null || !child.WaitForExit(4000) || child.ExitCode != 0)
                    warning = "Wallpaper Engine didn’t confirm the switch.";
            }
            return Stale() ? null : warning;
        }
        catch (Exception ex)
        {
            Log.Error("Wallpaper Engine sync failed", ex);
            return "Couldn’t send the switch to Wallpaper Engine.";
        }
        finally { Gate.Release(); }
    }
}
