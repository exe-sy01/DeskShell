using System.IO;
using DeskShell;
using DeskShell.Services;

internal static class SpicetifySetupSmoke
{
    internal static void Run(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("deskshell-spicetify-");
        try
        {
            var profile = Path.Combine(root.FullName, "DeskShell");
            var config = Path.Combine(root.FullName, "custom path", "config-xpui.ini");
            var extension = Path.Combine(Path.GetDirectoryName(config)!, "Extensions", "deskshell.js");
            var spotify = Path.Combine(root.FullName, "Spotify");
            var xpui = Path.Combine(spotify, "Apps", "xpui");
            var applied = Path.Combine(xpui, "extensions", "deskshell.js");
            var key = Path.Combine(profile, "spicetify.key");
            var template = Path.Combine(AppContext.BaseDirectory, "spicetify", "deskshell.js");
            var commands = new List<string>();
            bool fail = false;
            string RunCommand(string[] args)
            {
                string command = string.Join(" ", args);
                commands.Add(command);
                switch (command)
                {
                    case "config extensions deskshell.js":
                        File.WriteAllText(config, File.ReadAllText(config).Replace("other.js", "deskshell.js|other.js"));
                        break;
                    case "apply --no-restart":
                        if (fail) throw new IOException("Simulated apply failure");
                        File.Copy(extension, applied, true);
                        File.WriteAllText(Path.Combine(xpui, "index.html"), "<script src='extensions/deskshell.js'></script>");
                        break;
                    default: throw new InvalidOperationException(command);
                }
                return "";
            }
            string Setup() => SpicetifyInstaller.Ensure(config, profile, template, RunCommand, default);
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            File.WriteAllText(config, $"[Setting]\nspotify_path = {spotify}\n[AdditionalOptions]\nextensions = other.js\n");
            check(new Settings().AutoInstallSpicetify && !new Settings { AutoInstallSpicetify = false }.Clone().AutoInstallSpicetify,
                "Spicetify auto-install defaults on and preserves opt-out");
            check(Setup().Contains("Finish setting up") && !File.Exists(key) && commands.Count == 0,
                "An unconfigured Spotify installation is left alone");
            Directory.CreateDirectory(Path.GetDirectoryName(applied)!);
            check(Setup() == SpicetifyInstaller.Installed && commands.SequenceEqual(["config extensions deskshell.js", "apply --no-restart"]),
                "Fresh installation uses the CLI without restarting Spotify");
            string pairing = File.ReadAllText(key);
            check(Convert.FromBase64String(pairing).Length == 32 && File.ReadAllText(applied) ==
                File.ReadAllText(template).Replace("__DESKSHELL_PAIRING_KEY__", pairing) && File.ReadAllText(config).Contains("other.js"),
                "Per-profile pairing with the bundled template and existing extensions preserved");
            commands.Clear();
            check(Setup() == SpicetifyInstaller.Current && commands.Count == 0, "Current extension skips config and apply");
            File.Delete(extension);
            check(Setup() == SpicetifyInstaller.Current && File.Exists(extension) && commands.Count == 0, "Missing source repaired without redundant apply");
            File.AppendAllText(extension, "\n// old build");
            File.Copy(extension, applied, true);
            check(Setup() == SpicetifyInstaller.Installed && File.ReadAllText(key) == pairing && commands.SequenceEqual(["apply --no-restart"]),
                "An upgrade reuses the existing key and avoids duplicate registration");
            File.Delete(applied);
            fail = true;
            try { Setup(); throw new Exception("Apply failure was ignored"); }
            catch (IOException) { fail = false; }
            check(Setup() == SpicetifyInstaller.Installed && File.Exists(applied), "Missing deployment is retried after a failed apply");
            File.WriteAllText(extension, "// Unrelated extension");
            try { Setup(); throw new Exception("Another extension was overwritten"); }
            catch (IOException) { check(File.ReadAllText(extension) == "// Unrelated extension", "Unrelated extension file preserved"); }
        }
        finally { root.Delete(true); }
    }
}
