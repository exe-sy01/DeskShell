using System.Diagnostics;
using System.IO;
using System.Text.Json;
using DeskShell.Desktop;
using DeskShell.Services;

namespace DeskShell;

// The per-window recovery journals always run first. A group only borrows
// windows again once every member can be identified unambiguously.
internal sealed record TabGroup(DesktopWindow[] Tabs, int Selected, WorkspacePosition Position, bool Minimized,
    string Label = "", bool Closed = false)
{
    // Discord updates can change both the version directory and the updater prefix.
    // Keep the channel, executable and installation root identical.
    internal static bool SameApp(string path, string saved)
    {
        if (string.Equals(path, saved, StringComparison.OrdinalIgnoreCase)) return true;
        var exe = Path.GetFileName(saved);
        if (exe is not ("Discord.exe" or "DiscordPTB.exe" or "DiscordCanary.exe") ||
            !string.Equals(exe, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)) return false;
        static string? Root(string file)
        {
            var folder = Path.GetDirectoryName(file);
            var name = Path.GetFileName(folder);
            if (name == null || !(name.StartsWith("app-") || name.StartsWith("phoenix-")) ||
                !Version.TryParse(name[(name.IndexOf('-') + 1)..], out _)) return null;
            return Path.GetDirectoryName(folder);
        }
        return Root(path) is { Length: > 0 } root && string.Equals(root, Root(saved), StringComparison.OrdinalIgnoreCase);
    }

    internal static string Launcher(string exe)
    {
        // Prefer the stable per-channel launcher used by Discord's Start menu.
        var name = Path.GetFileName(exe);
        if (name is "Discord.exe" or "DiscordPTB.exe" or "DiscordCanary.exe")
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Path.GetFileNameWithoutExtension(name));
            var launcher = Path.Combine(root, name);
            if (SameApp(exe, Path.Combine(root, "app-1.0", name)) && File.Exists(launcher))
                return launcher;
        }
        if (!Path.IsPathFullyQualified(exe) || !Path.GetExtension(exe).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(exe))
            throw new FileNotFoundException($"Could not find {name}. Open it manually and update the group.");
        return exe;
    }

    internal DesktopWindow[]? Match(IEnumerable<DesktopWindow> windows, bool manual)
    {
        var available = windows.ToList();
        var result = new List<DesktopWindow>();
        foreach (var saved in Tabs)
        {
            var candidates = available.Where(w => SameApp(w.Exe, saved.Exe)).ToList();
            var window = candidates.FirstOrDefault(w => w.Handle == saved.Handle && w.Pid == saved.Pid && w.Started == saved.Started);
            if (window == null)
            {
                var titled = candidates.Where(w => w.Title == saved.Title).ToList();
                if (titled.Count == 1) window = titled[0];
                else if (manual && candidates.Count == 1) window = candidates[0];
                else return null;
            }
            result.Add(window);
            available.Remove(window);
        }
        return result.ToArray();
    }
}

internal sealed class TabGroups(string directory)
{
    internal readonly Dictionary<Guid, TabGroup> Pending = [];
    internal readonly Dictionary<Guid, TabGroup> Saved = [];
    readonly Dictionary<Guid, TabFrame> _open = [];
    readonly HashSet<Guid> _launching = [];
    bool _stopping;
    internal bool Launching(Guid id) => _launching.Contains(id);
    internal void Stop() => _stopping = true;
    internal event Action? ShortcutsChanged;
    string FileFor(Guid id) => Path.Combine(directory, $"group-{id:N}.json");

    internal void Save(Guid id, TabGroup group)
    {
        Directory.CreateDirectory(directory);
        var path = FileFor(id);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(group));
        File.Move(path + ".tmp", path, true);
        var previous = Saved.GetValueOrDefault(id)?.Label ?? "";
        Saved[id] = group;
        if (Pending.ContainsKey(id)) Pending[id] = group;
        if (previous != group.Label) ShortcutsChanged?.Invoke();
    }

    internal void Forget(Guid id)
    {
        if (_open.ContainsKey(id)) throw new InvalidOperationException("Close the group before forgetting it.");
        File.Delete(FileFor(id));
        Pending.Remove(id);
        if (Saved.Remove(id)) ShortcutsChanged?.Invoke();
    }

    internal void Rename(Guid id, string label)
    {
        label = label.Trim();
        var group = Saved[id];
        if (label.Length == 0 && group.Closed) Forget(id);
        else Save(id, group with { Label = label });
    }

    internal void Released(Guid id, bool restarting)
    {
        if (!_open.Remove(id) || restarting) return;
        var group = Saved[id];
        if (string.IsNullOrEmpty(group.Label)) { Forget(id); return; }
        Pending[id] = group with { Closed = true };
        Save(id, Pending[id]);
    }

    // Only an explicit bar shortcut can start programs. Startup and the control
    // centre continue to match existing windows without launching anything.
    internal async Task ToggleShortcutAsync(Guid id)
    {
        if (_stopping || Launching(id)) return;
        if (_open.TryGetValue(id, out var frame))
        {
            frame.ToggleFromBar();
            return;
        }
        if (!Pending.TryGetValue(id, out var group) || string.IsNullOrWhiteSpace(group.Label)) return;
        var windows = NamedWorkspaces.Windows();
        if (group.Match(Available(windows), true) != null)
        {
            Restore(id, windows, true).BringBack();
            return;
        }

        // Account for each existing window once, including parked or hosted
        // windows that should never be stolen or duplicated by another group.
        var existing = windows.Concat(EmbeddedWindow.Windows).DistinctBy(w => w.Handle).ToList();
        var missing = new List<string>();
        foreach (var tab in group.Tabs)
        {
            int index = existing.FindIndex(w => TabGroup.SameApp(w.Exe, tab.Exe));
            if (index >= 0) existing.RemoveAt(index);
            else missing.Add(TabGroup.Launcher(tab.Exe));
        }
        if (missing.Count == 0)
            throw new InvalidOperationException("Check for duplicate, parked or already grouped windows.");

        _launching.Add(id);
        try
        {
            ShortcutsChanged?.Invoke();
            foreach (var exe in missing)
            {
                using var process = Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)!
                }) ?? throw new IOException($"Could not start {Path.GetFileName(exe)}.");
            }

            // Launchers can hand off to a different process. Wait for a stable
            // set of windows so transient startup screens aren't immediately hosted.
            var timer = Stopwatch.StartNew();
            long[]? previous = null;
            int stable = 0;
            while (timer.Elapsed < TimeSpan.FromSeconds(45))
            {
                await Task.Delay(350);
                if (_stopping || !Pending.TryGetValue(id, out var current) || string.IsNullOrWhiteSpace(current.Label)) return;
                windows = NamedWorkspaces.Windows();
                var handles = current.Match(Available(windows), true)?.Select(w => w.Handle).ToArray();
                stable = handles != null && previous != null && handles.SequenceEqual(previous) ? stable + 1 : 0;
                previous = handles;
                if (stable < 3) continue;
                Restore(id, windows, true).BringBack();
                return;
            }
            throw new TimeoutException($"Could not group {group.Label}. Check that each app has a window open and try again.");
        }
        finally
        {
            _launching.Remove(id);
            if (!_stopping) ShortcutsChanged?.Invoke();
        }
    }

    static IEnumerable<DesktopWindow> Available(IEnumerable<DesktopWindow> windows) =>
        windows.Where(w => !EmbeddedWindow.IsHosted(w.Hwnd) && !App.Instance.IsParked(w.Hwnd));

    internal TabFrame Recall(Guid id)
    {
        if (!_open.TryGetValue(id, out var frame))
            frame = Restore(id, NamedWorkspaces.Windows(), true);
        frame.BringBack();
        return frame;
    }

    internal TabFrame Open(DesktopWindow[] apps, string label = "")
    {
        var id = Guid.NewGuid();
        return _open[id] = TabFrame.Open(this, directory, id, apps, null, label.Trim());
    }

    internal TabFrame Restore(Guid id, IEnumerable<DesktopWindow> windows, bool manual)
    {
        var group = Pending[id];
        var matched = group.Match(Available(windows), manual);
        if (matched == null) throw new InvalidOperationException("Open each app and check for duplicate windows, then try again.");
        var frame = TabFrame.Open(this, directory, id, matched, group);
        Pending.Remove(id);
        return _open[id] = frame;
    }

    internal void Start()
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.GetFiles(directory, "widget-*.restore"))
            if (Guid.TryParse(Path.GetFileNameWithoutExtension(file)[7..], out var id))
                try { new EmbeddedWindow(directory, id).Recover(); }
                catch (Exception e) { Log.Error("Tab recovery failed", e); }

        var files = Directory.GetFiles(directory, "group-*.json");
        if (files.Length == 0) return;
        var windows = NamedWorkspaces.Windows();
        foreach (var file in files)
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file)[6..], "N", out var id)) continue;
            try
            {
                var group = JsonSerializer.Deserialize<TabGroup>(File.ReadAllText(file));
                if (group?.Tabs is not { Length: > 0 } || group.Position == null ||
                    group.Tabs.Any(t => t == null || string.IsNullOrEmpty(t.Exe))) throw new InvalidDataException("Invalid tab group.");
                Pending.Add(id, group);
                Saved[id] = group;
                if (!string.IsNullOrEmpty(group.Label)) ShortcutsChanged?.Invoke();
                if (!group.Closed) Restore(id, windows, false);
            }
            catch (InvalidOperationException e) { Log.Info($"Tab group waiting for windows. {e.Message}"); }
            catch (Exception e) { Log.Error("Could not restore a tab group", e); }
        }
    }
}
