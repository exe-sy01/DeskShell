using System.IO;
using System.Text;
using Microsoft.Win32;

namespace DeskShell.Terminal;

/// <summary>A shell the terminal can open.</summary>
/// <param name="Id">"pwsh", "powershell", "cmd", "gitbash" or "wsl:Distro".</param>
public sealed record Profile(string Id, string Name, string Glyph, string Executable, string Arguments)
{
    public bool IsWsl => Id.StartsWith("wsl:", StringComparison.Ordinal);
    public bool CanRunAsAdmin => !IsWsl;

    /// <summary>The command line to start it in <paramref name="folder"/> (WSL is told the folder; the others start in it).</summary>
    public string CommandLine(string? folder)
    {
        var line = $"\"{Executable}\"" + (Arguments.Length > 0 ? " " + Arguments : "");
        if (IsWsl) line += folder != null ? $" --cd \"{folder.TrimEnd('\\')}{(folder.EndsWith(":\\") || folder.EndsWith(':') ? "\\" : "")}\"" : " --cd ~";
        return line;
    }

    // ---------- what's on this PC ----------

    static List<Profile>? _all;

    /// <summary>PowerShell 7 (if installed), Windows PowerShell, Command Prompt, Git Bash (if installed), then each WSL distro.</summary>
    public static IReadOnlyList<Profile> All => _all ??= Discover();

    public static Profile Find(string? id) => All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    static List<Profile> Discover()
    {
        var list = new List<Profile>();
        var system = Environment.SystemDirectory;
        var pwsh = ToolsMenu.NewestPowerShell();
        var windowsPowerShell = Path.Combine(system, @"WindowsPowerShell\v1.0\powershell.exe");
        if (!string.Equals(pwsh, windowsPowerShell, StringComparison.OrdinalIgnoreCase))
        {
            list.Add(new Profile("pwsh", "PowerShell", "", pwsh, "-NoLogo"));
            list.Add(new Profile("powershell", "Windows PowerShell", "", windowsPowerShell, "-NoLogo"));
        }
        else
        {
            list.Add(new Profile("powershell", "PowerShell", "", windowsPowerShell, "-NoLogo"));
        }
        list.Add(new Profile("cmd", "Command Prompt", "", Path.Combine(system, "cmd.exe"), ""));

        foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData })
        {
            var bash = Path.Combine(Environment.GetFolderPath(root), root == Environment.SpecialFolder.ProgramFiles ? @"Git\bin\bash.exe" : @"Programs\Git\bin\bash.exe");
            if (!File.Exists(bash)) continue;
            list.Add(new Profile("gitbash", "Git Bash", "", bash, "--login -i"));
            break;
        }

        var wsl = Path.Combine(system, "wsl.exe");
        if (File.Exists(wsl))
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
                foreach (var name in key?.GetSubKeyNames() ?? [])
                {
                    using var distro = key!.OpenSubKey(name);
                    if (distro?.GetValue("DistributionName") is not string distroName || distroName.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new Profile("wsl:" + distroName, distroName, "", wsl, $"-d {distroName}"));
                }
            }
            catch (Exception ex)
            {
                Log.Error("Couldn't list WSL distros", ex);
            }
        }
        return list;
    }
}

/// <summary>One tab's shell: a pseudo console, the terminal it draws into, and the thread that reads its output.</summary>
public sealed class TerminalSession : IDisposable
{
    PseudoConsole? _pty;
    int _disposed;

    public Profile Profile { get; }
    public string? Folder { get; }
    public VtTerminal Term { get; }
    public bool HasExited { get; private set; }
    public int ExitCode { get; private set; }
    public int ProcessId => _pty?.ProcessId ?? 0;

    /// <summary>New output was drawn into <see cref="Term"/> (raised on the reading thread).</summary>
    public event Action? Output;
    /// <summary>The shell ended (raised on the UI's dispatcher by the window, so on a background thread here).</summary>
    public event Action? Exited;

    public TerminalSession(Profile profile, string? folder, int cols, int rows)
    {
        Profile = profile;
        Folder = folder;
        Term = new VtTerminal(cols, rows);
        Term.Respond = Send;
    }

    public void Start()
    {
        try
        {
            _pty = PseudoConsole.Start(Profile.CommandLine(Profile.IsWsl ? Folder : null), Profile.IsWsl ? null : Folder, (short)Term.Cols, (short)Term.Rows);
        }
        catch (Exception ex)
        {
            Log.Error($"Couldn't start {Profile.Name}", ex);
            lock (Term.Gate) Term.Feed($"\x1b[31mCouldn't start {Profile.Name}: {ex.Message}\x1b[0m\r\n");
            HasExited = true;
            ExitCode = -1;
            return;
        }
        var pty = _pty;
        pty.Exited += code =>
        {
            // a moment for the last of its output to arrive
            Thread.Sleep(150);
            ExitCode = code;
            HasExited = true;
            Exited?.Invoke();
        };
        new Thread(() => Read(pty)) { IsBackground = true, Name = "Terminal output " + Profile.Id }.Start();
    }

    void Read(PseudoConsole pty)
    {
        var bytes = new byte[32768];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        var decoder = Encoding.UTF8.GetDecoder();
        try
        {
            while (true)
            {
                var n = pty.Output.Read(bytes, 0, bytes.Length);
                if (n <= 0) break;
                var count = decoder.GetChars(bytes, 0, n, chars, 0);
                lock (Term.Gate) Term.Feed(chars.AsSpan(0, count));
                Output?.Invoke();
            }
        }
        catch (IOException)
        {
            // the pseudo console closed
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            Log.Error("Terminal output failed", ex);
        }
    }

    /// <summary>Sends keys or pasted text (as VT) to the shell.</summary>
    public void Send(string text)
    {
        if (text.Length == 0 || HasExited) return;
        _pty?.Write(Encoding.UTF8.GetBytes(text));
    }

    public void Resize(int cols, int rows)
    {
        lock (Term.Gate)
        {
            if (cols == Term.Cols && rows == Term.Rows) return;
            Term.Resize(cols, rows);
        }
        _pty?.Resize(cols, rows);
    }

    /// <summary>Writes a line from DeskShell (dim), like "[process exited]".</summary>
    public void Note(string text)
    {
        lock (Term.Gate) Term.Feed($"\r\n\x1b[0;90m{text}\x1b[0m");
        Output?.Invoke();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _pty?.Dispose();
    }
}
