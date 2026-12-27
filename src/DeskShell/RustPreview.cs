using System.Diagnostics;
using System.IO;

namespace DeskShell;

// Opt-in for a side-by-side desktop build. A running WPF window keeps its own state.
internal static class RustPreview
{
    internal static bool Enabled(string app) =>
        Environment.GetEnvironmentVariable("DESKSHELL_PREVIEW_ROUTES")?
            .Split(',', StringSplitOptions.TrimEntries).Contains(app, StringComparer.OrdinalIgnoreCase) == true;

    internal static bool Files(Files.FilesHost.Request request)
    {
        if (request.Background || !Enabled("files")) return false;
        var args = new List<string>();
        if (request.NewWindow) args.Add("--new-window");
        if (request.Search != null) args.AddRange(["--search", request.Search]);
        if (request.Select != null) args.AddRange(["--select", request.Select]);
        if (request.Path != null) args.Add(request.Path);
        return Launch("files", args);
    }

    internal static bool Launch(string app, IEnumerable<string> arguments)
    {
        if (!Enabled(app)) return false;
        var exe = Path.Combine(AppContext.BaseDirectory, "DeskShellRust.exe");
        if (!File.Exists(exe)) return false;
        try
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false };
            info.ArgumentList.Add("--" + app);
            foreach (var arg in arguments) info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            return process != null;
        }
        catch (Exception ex) { Debug.WriteLine(ex); return false; }
    }
}
