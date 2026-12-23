using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeskShell.Services;

public sealed record UpdateInfo(Version Version, string Tag, Uri DownloadUrl, string Repository, string Sha256);

/// <summary>
/// Checks a GitHub repository's latest release (Settings.UpdateRepo, "owner/name") once a day. A
/// release whose tag is a newer version (v1.2.0) and that has a .zip of the published folder
/// attached is offered in the shell; installing it downloads the zip, quits DeskShell and lets the
/// new copy install itself over the old one. Nothing is checked while UpdateRepo is empty.
/// </summary>
public static class UpdateService
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    static System.Windows.Threading.DispatcherTimer? _timer;
    static UpdateInfo? _available;
    static long _checkSequence;

    public static UpdateInfo? Available =>
        _available is { } update && SameRepo(update.Repository, App.Settings.UpdateRepo) ? update : null;

    static UpdateService() => Http.DefaultRequestHeaders.UserAgent.ParseAdd($"DeskShell/{Installer.VersionText}");

    public static void Start()
    {
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(24) };
        _timer.Tick += async (_, _) => await CheckAsync();
        _timer.Start();
        // Not right at startup: there's enough going on then.
        _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => CheckAsync(), TaskScheduler.FromCurrentSynchronizationContext());
    }

    public static void Stop() => _timer?.Stop();

    /// <summary>Returns a message for the settings window ("Up to date", "1.2.0 is available"…).</summary>
    public static async Task<string> CheckAsync(string? source = null)
    {
        var repo = NormalizeRepo(source ?? App.Settings.UpdateRepo);
        if (repo.Length == 0) return "No update source set";
        if (!ValidRepo(repo)) return "Use a GitHub repository in owner/name format";
        if (GameMode.Active) return "Not checking during a game";
        var publish = SameRepo(repo, App.Settings.UpdateRepo);
        var sequence = publish ? ++_checkSequence : 0;
        if (publish) _available = null;
        try
        {
            using var response = await Http.GetAsync($"https://api.github.com/repos/{repo}/releases/latest");
            if (!response.IsSuccessStatusCode) return $"GitHub said {(int)response.StatusCode} for {repo}";
            if (response.RequestMessage?.RequestUri is not { Scheme: "https", Host: "api.github.com" })
                return "GitHub redirected the release check to an unexpected host";
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var (update, message) = ReadRelease(json.RootElement, repo, Installer.Version);
            if (update == null) return message;
            if (publish && sequence == _checkSequence && SameRepo(repo, App.Settings.UpdateRepo))
            {
                _available = update;
                Log.Info($"Verified release metadata for update {update.Tag}");
            }
            return publish ? message : $"{message}. Save this update source to enable installation";
        }
        catch (Exception ex)
        {
            Log.Error("Update check failed", ex);
            return "Couldn't reach GitHub";
        }
    }

    static string NormalizeRepo(string repo) => repo.Trim().Trim('/');
    static bool SameRepo(string first, string second) =>
        string.Equals(NormalizeRepo(first), NormalizeRepo(second), StringComparison.OrdinalIgnoreCase);

    static bool ValidRepo(string repo) =>
        Regex.IsMatch(repo, @"\A[A-Za-z0-9-]+/[A-Za-z0-9_.-]+\z") && repo.Split('/')[1] is not ("." or "..");

    static string? Value(JsonElement value, string name) =>
        value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;

    internal static (UpdateInfo? Update, string Message) ReadRelease(JsonElement release, string repo, Version installed)
    {
        var tag = Value(release, "tag_name") ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return (null, "Latest release has an invalid version tag");
        if (version <= installed) return (null, $"Up to date ({installed})");

        var zips = release.GetProperty("assets").EnumerateArray()
            .Where(asset => Value(asset, "name")?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) == true).ToArray();
        var expectedName = $"DeskShell-{tag.TrimStart('v', 'V')}.zip";
        var named = zips.Where(asset => string.Equals(Value(asset, "name"), expectedName, StringComparison.OrdinalIgnoreCase)).ToArray();
        var asset = named.Length == 1 ? named[0] : zips.Length == 1 ? zips[0] : default;
        if (asset.ValueKind == JsonValueKind.Undefined) return (null, $"{tag} needs a single DeskShell update ZIP");

        if (!Uri.TryCreate(Value(asset, "browser_download_url"), UriKind.Absolute, out var url) ||
            url.Scheme != Uri.UriSchemeHttps || url.Host != "github.com" || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
            !url.AbsolutePath.StartsWith($"/{repo}/releases/download/", StringComparison.OrdinalIgnoreCase))
            return (null, $"{tag} has an unexpected download URL");

        var digest = Value(asset, "digest");
        if (digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ||
            !digest.Skip(7).All(Uri.IsHexDigit))
            return (null, $"{tag} is missing a valid GitHub SHA-256 digest");

        return (new UpdateInfo(version, tag, url, repo, digest[7..]), $"{tag} is available");
    }

    internal static async Task<bool> VerifyArchiveAsync(Stream archive, string expectedSha256, CancellationToken cancellationToken)
    {
        var actual = await SHA256.HashDataAsync(archive, cancellationToken);
        return string.Equals(Convert.ToHexString(actual), expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Downloads the update and hands over to it. Returns an error message, or null once DeskShell is quitting.</summary>
    public static async Task<string?> InstallAsync()
    {
        var update = Available;
        if (update == null) return "No update available";
        string? folder = null;
        var handedOff = false;
        try
        {
            folder = Directory.CreateTempSubdirectory("DeskShell-update-").FullName;
            var zipPath = Path.Combine(folder, "update.zip");
            var extracted = Path.Combine(folder, "files");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await using (var file = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true))
            {
                await using (var download = await Http.GetStreamAsync(update.DownloadUrl, timeout.Token))
                    await download.CopyToAsync(file, timeout.Token);
                file.Position = 0;
                if (!await VerifyArchiveAsync(file, update.Sha256, timeout.Token))
                    return "Update integrity check failed. The download differs from GitHub’s SHA-256 digest.";
                file.Position = 0;
                using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
                archive.ExtractToDirectory(extracted);
            }
            // The zip may hold the files directly or inside one folder.
            var exe = Directory.GetFiles(extracted, "DeskShell.exe", SearchOption.AllDirectories)
                .OrderBy(p => p.Length).FirstOrDefault();
            if (exe == null) return "The update didn't contain DeskShell.exe";
            if (!SameRepo(update.Repository, App.Settings.UpdateRepo)) return "The update source changed during download";

            Log.Info($"Installing update {update.Tag} from {exe}");
            // The new copy waits for this one to quit (it asks us to), copies itself over and starts.
            using var process = Process.Start(new ProcessStartInfo(exe, "--update") { UseShellExecute = false, WorkingDirectory = folder });
            if (process == null) return "Couldn't start the verified update";
            handedOff = true;
            return null;
        }
        catch (Exception ex)
        {
            Log.Error("Update failed", ex);
            return $"Update failed: {ex.Message}";
        }
        finally
        {
            if (!handedOff && folder != null)
            {
                try { Directory.Delete(folder, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Could not remove update staging files", ex); }
            }
        }
    }
}
