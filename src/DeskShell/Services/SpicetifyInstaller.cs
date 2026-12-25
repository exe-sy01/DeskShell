using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Threading;

namespace DeskShell.Services;

/// <summary>Runs only in the main shell. A later Spicetify install is picked up without restarting DeskShell.</summary>
internal sealed class SpicetifyInstaller : IDisposable
{
    const string Extension = "deskshell.js";
    const string Placeholder = "__DESKSHELL_PAIRING_KEY__";
    const string Missing = "Spicetify not detected. DeskShell will check again automatically.";
    const string Pending = "Finish setting up Spicetify for Spotify Desktop. DeskShell will check again automatically.";
    internal const string Current = "Spotify extension is up to date.";
    internal const string Installed = "Extension applied. If Spotify is open, restart it to load the change.";
    readonly DispatcherTimer _retry = new() { Interval = TimeSpan.FromMinutes(2) };
    CancellationTokenSource? _enabled;
    bool _busy;

    internal string Status { get; private set; } = "Automatic installation is off.";
    internal event Action? Changed;

    internal SpicetifyInstaller() => _retry.Tick += (_, _) => Check();

    internal void Configure(bool enabled)
    {
        if (enabled == (_enabled != null)) return;
        if (!enabled)
        {
            Dispose();
            Report("Automatic installation is off. Existing extensions are left in place.");
            return;
        }
        _enabled = new();
        Check();
    }

    void Report(string message)
    {
        Status = message;
        Changed?.Invoke();
    }

    internal async void Check()
    {
        if (_busy || _enabled == null) return;
        _retry.Stop();
        _busy = true;
        var token = _enabled.Token;
        Report("Checking for Spicetify…");
        try
        {
            var result = await Task.Run(() =>
            {
                var exe = FindCli();
                if (exe == null) return Missing;
                string Run(params string[] args) => Command(exe, args, token);
                var config = Run("-c").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .LastOrDefault(path => Path.IsPathFullyQualified(path) && File.Exists(path));
                if (config == null) return Pending;
                return Ensure(config, Settings.Folder, Path.Combine(AppContext.BaseDirectory, "spicetify", Extension), Run, token);
            }, token);
            if (token.IsCancellationRequested) return;
            Report(result);
            if (result is Missing or Pending) _retry.Start();
            else Log.Info("Spicetify setup: " + result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            Log.Error("Automatic Spicetify setup failed", ex);
            Report("Couldn't apply the extension. Check your Spicetify setup and try again. See deskshell.log for details.");
        }
        finally
        {
            _busy = false;
            if (token.IsCancellationRequested && _enabled != null) Check();
        }
    }

    public void Dispose()
    {
        _retry.Stop();
        _enabled?.Cancel();
        _enabled?.Dispose();
        _enabled = null;
    }

    static string? FindCli()
    {
        var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "spicetify");
        // The running shell's PATH can predate a new installation.
        var paths = new[] { standard, Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) };
        foreach (var item in paths.SelectMany(p => (p ?? "").Split(';')).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var dir = Environment.ExpandEnvironmentVariables(item.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(dir)) continue;
            var cli = Path.Combine(dir, "spicetify.exe");
            if (File.Exists(cli)) return cli;
        }
        return null;
    }

    static string Command(string exe, string[] args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)!,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Spicetify did not start.");
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        // Let an in-progress apply finish even if DeskShell is closing.
        if (!process.WaitForExit(args[0] == "apply" ? 120000 : 15000))
        {
            process.Kill();
            throw new TimeoutException($"Spicetify {args[0]} timed out.");
        }
        Task.WaitAll(output, error);
        if (process.ExitCode != 0) throw new IOException($"Spicetify {args[0]} exited with code {process.ExitCode}.");
        return output.Result;
    }

    internal static string Ensure(string config, string profile, string template, Func<string[], string> run, CancellationToken token)
    {
        var ini = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string section = "";
        foreach (var line in File.ReadLines(config).Select(s => s.Trim()))
        {
            if (line.StartsWith('[')) section = line;
            else if (line.IndexOf('=') is > 0 and var split)
                ini[section + line[..split].Trim()] = line[(split + 1)..].Trim().Trim('"');
        }
        string spotify = ini.GetValueOrDefault("[Setting]spotify_path", "");
        if (!Path.IsPathFullyQualified(spotify) || !Directory.Exists(Path.Combine(spotify, "Apps"))) return Pending;
        var xpui = Path.Combine(spotify, "Apps", "xpui");
        if (!Directory.Exists(xpui) && string.IsNullOrEmpty(ini.GetValueOrDefault("[Backup]version"))) return Pending;
        var enabled = ini.GetValueOrDefault("[AdditionalOptions]extensions", "")
            .Split('|', StringSplitOptions.TrimEntries).Contains(Extension, StringComparer.OrdinalIgnoreCase);
        string target = Path.Combine(Path.GetDirectoryName(config)!, "Extensions", Extension);
        string source = File.ReadAllText(template);
        if (!source.Contains(Placeholder)) throw new InvalidDataException("Missing unpaired DeskShell extension template.");
        var existing = File.Exists(target) ? File.ReadAllText(target) : null;
        if (existing != null && !existing.StartsWith("// NAME: DeskShell", StringComparison.Ordinal))
            throw new IOException("An unrelated deskshell.js already exists. Check the Spicetify Extensions folder.");

        token.ThrowIfCancellationRequested();
        var keyPath = Path.Combine(profile, "spicetify.key");
        Directory.CreateDirectory(profile);
        if (!File.Exists(keyPath)) Write(keyPath, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), false);
        var key = File.ReadAllText(keyPath);
        if (key.Length != 44 || !Convert.TryFromBase64String(key, new byte[32], out int bytes) || bytes != 32)
            throw new InvalidDataException("Invalid DeskShell pairing key.");
        string paired = source.Replace(Placeholder, key);
        var applied = Path.Combine(xpui, "extensions", Extension);
        var index = Path.Combine(xpui, "index.html");
        bool Applied() => File.Exists(applied) && File.ReadAllText(applied) == paired &&
            File.Exists(index) && File.ReadAllText(index).Contains(Extension, StringComparison.OrdinalIgnoreCase);

        if (existing != paired)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Write(target, paired, existing != null);
        }
        if (enabled && Applied()) return Current;
        token.ThrowIfCancellationRequested();
        if (!enabled) run(["config", "extensions", Extension]);
        token.ThrowIfCancellationRequested();
        run(["apply", "--no-restart"]);
        if (!Applied()) throw new IOException("Spicetify did not apply the DeskShell extension to Spotify.");
        return Installed;
    }

    static void Write(string path, string content, bool overwrite)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, content);
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
    }
}
