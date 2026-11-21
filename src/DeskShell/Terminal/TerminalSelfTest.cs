#if DEBUG || SELFTEST
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskShell.Terminal;

/// <summary>
/// Development aid (Debug builds only): "DeskShell.exe --terminal-selftest outdir" checks the VT
/// emulator, then drives real shells in an off-screen terminal window through their pseudo consoles
/// (no keyboard or mouse input is sent to Windows) and saves screenshots and text dumps.
/// </summary>
static class TerminalSelfTest
{
    static readonly StringBuilder Report = new();
    static int _failures;

    static void Check(bool ok, string what)
    {
        Report.AppendLine((ok ? "ok    " : "FAIL  ") + what);
        if (!ok) _failures++;
    }

    static string Row(VtTerminal t, int y) => t.LineAt(t.ScrollbackCount + y).Text().TrimEnd();

    public static void Run(string outDir)
    {
        Directory.CreateDirectory(outDir);
        Emulator();
        var app = new TerminalApp();
        app.Startup += async (_, _) =>
        {
            try
            {
                await Ui(app, outDir);
            }
            catch (Exception ex)
            {
                Check(false, "UI test threw: " + ex);
            }
            File.WriteAllText(Path.Combine(outDir, "report.txt"), Report + $"\n{_failures} failure(s)\n");
            app.Shutdown();
        };
        app.Run();
    }

    /// <summary>The README's screenshot: PowerShell without your profile, in C:\Windows, so nothing personal shows.</summary>
    public static void Screenshot(string file)
    {
        var app = new TerminalApp();
        app.Startup += async (_, _) =>
        {
            try
            {
                ThemeManager.Source = () => Settings.ReadOnly()?.Theme ?? new ThemeSettings();
                ThemeManager.Start();
                ThemeManager.Use(app.Resources);
                var window = new TerminalWindow { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 100, Width = 1000, Height = 600 };
                var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                window.NewTab(Profile.Find("cmd"), windows);
                var pwsh = Profile.Find("pwsh");
                window.NewTab(pwsh with { Arguments = "-NoLogo -NoProfile" }, windows);
                window.Show();
                var session = window.ActiveView!.Session!;
                await WaitFor(session, () => Screen(session).Contains("PS "), 15000);
                session.Send("Get-ChildItem *.exe | Select-Object -First 6 Name, Length, LastWriteTime\r");
                await Task.Delay(1500);
                session.Send("-join (0..71 | ForEach-Object { \"`e[48;2;$([int](255*$_/71));90;$(255-[int](255*$_/71))m \" }) + \"`e[0m\"\r");
                await Task.Delay(800);
                session.Send("Write-Host ' ok ' -BackgroundColor DarkGreen -NoNewline; Write-Host ' colours, prompts and PSReadLine, as in Windows Terminal' -ForegroundColor Cyan\r");
                await Task.Delay(800);
                session.Send("Get-Ch");
                await Task.Delay(1200);
                Save(window, Path.GetDirectoryName(Path.GetFullPath(file))!, Path.GetFileName(file));
                window.Close();
            }
            catch (Exception ex)
            {
                Log.Error("Terminal screenshot failed", ex);
            }
            app.Shutdown();
        };
        app.Run();
    }

    static void Emulator()
    {
        var t = new VtTerminal(20, 5);
        t.Feed("hello\r\nworld");
        Check(Row(t, 0) == "hello" && Row(t, 1) == "world" && t.CursorX == 5 && t.CursorY == 1, "plain text and CRLF");

        t.Feed("\x1b[2J\x1b[H\x1b[31mred\x1b[0m \x1b[38;2;1;2;3mrgb\x1b[38;5;200mx\x1b[1;4mB");
        var line = t.LineAt(t.ScrollbackCount);
        Check(line[0].Fg == (CellColor.Indexed | 1) && line[3].Fg == 0, "SGR 31 and reset");
        Check(line[4].Fg == (CellColor.Rgb | 0x010203), "true colour");
        Check(line[7].Fg == (CellColor.Indexed | 200), "256 colours");
        Check((line[8].Flags & (CellFlags.Bold | CellFlags.Underline)) == (CellFlags.Bold | CellFlags.Underline), "bold and underline");

        t.Feed("\x1b[0m\x1b[2J\x1b[H" + new string('a', 25));
        Check(Row(t, 0) == new string('a', 20) && Row(t, 1) == "aaaaa" && t.LineAt(t.ScrollbackCount).Wrapped, "auto-wrap marks the line wrapped");

        t.Resize(10, 5);
        Check(Row(t, 0) == new string('a', 10) && Row(t, 1) == new string('a', 10) && Row(t, 2) == "aaaaa", "narrower re-flows the wrapped line");
        Check(t.CursorY == 2 && t.CursorX == 5, $"cursor follows the re-flow (at {t.CursorX},{t.CursorY})");
        t.Resize(30, 5);
        Check(Row(t, 0) == new string('a', 25) && t.CursorY == 0 && t.CursorX == 25, "wider joins it again");

        t = new VtTerminal(10, 3);
        for (var i = 0; i < 6; i++) t.Feed($"line{i}\r\n");
        Check(t.ScrollbackCount == 4 && t.LineAt(0).Text().TrimEnd() == "line0", "scrolling fills the scrollback");
        t.Feed("\x1b[?1049h\x1b[2J\x1b[Halt");
        Check(t.AltScreen && t.ScrollbackCount == 0 && Row(t, 0) == "alt", "alternate screen");
        t.Feed("\x1b[?1049l");
        Check(!t.AltScreen && t.ScrollbackCount == 4, "back to the main screen with its scrollback");

        t = new VtTerminal(10, 5);
        t.Feed("1\r\n2\r\n3\r\n4\r\n5\x1b[2;4r\x1b[4;1H\n");
        Check(Row(t, 0) == "1" && Row(t, 1) == "3" && Row(t, 2) == "4" && Row(t, 3) == "" && Row(t, 4) == "5", "scroll margins");

        t = new VtTerminal(10, 3);
        t.Feed("中文x");
        var cells = t.LineAt(t.ScrollbackCount);
        Check((cells[0].Flags & CellFlags.Wide) != 0 && (cells[1].Flags & CellFlags.WideTail) != 0 && cells[4].Rune == 'x' && t.CursorX == 5, "wide characters take two cells");

        string? answer = null;
        t.Respond = s => answer = s;
        t.Feed("\x1b[2;3H\x1b[6n");
        Check(answer == "\x1b[2;3R", "cursor position report");

        t.Feed("\x1b]0;My title\x07");
        Check(t.Title == "My title", "OSC title");
        t.Feed("\x1b(0lqk\x1b(B");
        Check(t.LineAt(t.ScrollbackCount + 1).Text(2, 5) == "┌─┐", "DEC line drawing");

        // throughput: 200,000 coloured lines
        var big = new StringBuilder();
        for (var i = 0; i < 200_000; i++) big.Append("\x1b[32mline\x1b[0m ").Append(i).Append(" some ordinary text to fill the row out a bit\r\n");
        t = new VtTerminal(120, 40);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        t.Feed(big.ToString());
        watch.Stop();
        Report.AppendLine($"info  parser: {big.Length / 1048576.0:0.0} MB in {watch.ElapsedMilliseconds} ms ({big.Length / 1048576.0 / watch.Elapsed.TotalSeconds:0} MB/s), scrollback {t.ScrollbackCount}");
        watch.Restart();
        t.Resize(80, 40);
        Report.AppendLine($"info  re-flow of a full scrollback to 80 columns: {watch.ElapsedMilliseconds} ms");
        Check(t.ScrollbackCount == t.ScrollbackLimit, "scrollback stays at its limit");
    }

    static async Task Ui(TerminalApp app, string outDir)
    {
        ThemeManager.Source = () => Settings.ReadOnly()?.Theme ?? new ThemeSettings();
        ThemeManager.Start();
        ThemeManager.Use(app.Resources);
        TerminalPrefs.Load();

        var window = new TerminalWindow { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 100, Width = 900, Height = 520 };
        window.WindowState = WindowState.Normal;
        window.NewTab(Profile.Find("pwsh"), Path.GetTempPath());
        window.Show();
        var view = window.ActiveView!;
        var session = view.Session!;

        // PowerShell: the prompt, colour and a command
        Check(await WaitFor(session, () => Screen(session).Trim().Length > 0, 15000), "PowerShell starts and draws");
        session.Send("Write-Host -ForegroundColor Green 'green text'; Get-ChildItem $env:windir -Filter *.exe | Select-Object -First 3 Name\r");
        Check(await WaitFor(session, () => Screen(session).Contains("green text") && Screen(session).Contains("explorer.exe", StringComparison.OrdinalIgnoreCase), 10000), "a command runs");
        Check(HasColor(session, "green text", CellColor.Indexed | 10) || HasColor(session, "green text", CellColor.Indexed | 2), "Write-Host colours come through");
        await Task.Delay(300);
        Save(window, outDir, "1-pwsh.png");
        Dump(session, outDir, "1-pwsh.txt");

        // PSReadLine: typing and arrow keys reach it
        session.Send("echo abc");
        session.Send("\x1b[D\x1b[DX\r");
        Check(await WaitFor(session, () => Screen(session).Contains("aXbc"), 5000), "arrow keys move the cursor in PSReadLine");

        // resizing re-flows
        session.Send("'" + new string('#', 150) + "'\r");
        await WaitFor(session, () => Screen(session).Contains("####"), 5000);
        await Task.Delay(400);
        int colsBefore;
        lock (session.Term.Gate) colsBefore = session.Term.Cols;
        window.Width = 560;
        await Task.Delay(1200);
        int colsAfter;
        lock (session.Term.Gate) colsAfter = session.Term.Cols;
        Check(colsAfter < colsBefore, $"narrower window, fewer columns ({colsBefore} → {colsAfter})");
        Save(window, outDir, "2-narrow.png");
        Dump(session, outDir, "2-narrow.txt");
        window.Width = 1000;
        await Task.Delay(1200);
        Save(window, outDir, "3-wide.png");
        Dump(session, outDir, "3-wide.txt");
        session.Send("cls\r");
        await Task.Delay(500);

        // selection → text (not the clipboard)
        session.Send("Write-Output 'select me please'\r");
        await WaitFor(session, () => Screen(session).Contains("select me please"), 5000);
        await Task.Delay(300);
        var (row, col) = Find(session, "select me please", skip: 1);
        view.SelectForTest(row, col, row, col + "select me".Length - 1);
        Check(view.SelectedTextForTest() == "select me", $"selected text is copied as typed ('{view.SelectedTextForTest()}')");
        view.ClearSelection();

        // paste turns newlines into Enter
        view.PasteForTest("Write-Output pasted1\r\nWrite-Output pasted2\r\n");
        Check(await WaitFor(session, () => Count(Screen(session), "pasted2") >= 2, 5000), "a two-line paste runs both lines");

        // find
        var matches = view.SetFind("pasted");
        Check(matches >= 4, $"find counts matches ({matches})");
        Check(view.FindNext(false) && view.HasSelection, "find selects a match");
        view.SetFind("");
        view.ClearSelection();

        // a second tab with Command Prompt
        window.NewTab(Profile.Find("cmd"), Path.GetTempPath());
        var cmd = window.ActiveView!.Session!;
        Check(await WaitFor(cmd, () => Screen(cmd).Contains(">"), 10000), "Command Prompt starts in a second tab");
        cmd.Send("echo hello from cmd & ver\r");
        Check(await WaitFor(cmd, () => Screen(cmd).Contains("hello from cmd") && Screen(cmd).Contains("Microsoft Windows"), 5000), "cmd runs commands");
        cmd.Send("dir /s /b %windir%\\System32\\drivers\\etc\r");
        await Task.Delay(800);
        Save(window, outDir, "4-cmd.png");
        Dump(cmd, outDir, "4-cmd.txt");
        Check(window.TabCount == 2, "two tabs");

        // a flood of output: the window keeps answering
        var idleWorst = 0L;
        for (var i = 0; i < 20; i++)
        {
            var asked = Environment.TickCount64;
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);
            idleWorst = Math.Max(idleWorst, Environment.TickCount64 - asked);
            await Task.Delay(50);
        }
        Report.AppendLine($"info  idle input response: worst {idleWorst} ms");
        TerminalView.MaxDrawMs = TerminalView.MaxLockWaitMs = 0;
        TerminalView.Draws = 0;
        cmd.Send("cls & for /L %i in (1,1,6000) do @echo flood line %i with some text after it\r");
        var worst = 0L;
        var floodEnd = Environment.TickCount64 + 20000;
        while (Environment.TickCount64 < floodEnd && !Screen(cmd).Contains("flood line 6000 "))
        {
            var asked = Environment.TickCount64;
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);
            var took = Environment.TickCount64 - asked;
            if (took > 100) Report.AppendLine($"info  stall {took} ms at {asked % 100000}");
            worst = Math.Max(worst, took);
            var t0 = Environment.TickCount64;
            await Task.Delay(50);
            var t1 = Environment.TickCount64;
            if (t1 - t0 > 150) Report.AppendLine($"info  delay took {t1 - t0} ms");
        }
        Check(Screen(cmd).Contains("flood line 6000 "), "6000 lines of cmd output arrive");
        Report.AppendLine($"info  slowest input response during the flood: {worst} ms; slowest frame {TerminalView.MaxDrawMs:0} ms, longest lock wait {TerminalView.MaxLockWaitMs:0} ms, {TerminalView.Draws} frames");
        Check(worst < 250, "the window stays responsive during the flood");
        Report.AppendLine($"info  terminal process memory: private {System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 / 1048576} MB, managed {GC.GetTotalMemory(true) / 1048576} MB");

        // exit closes the tab
        cmd.Send("exit\r");
        await Task.Delay(1500);
        Check(window.TabCount == 1, "exit closes the tab");

        // a full-screen TUI in the alternate screen, with box drawing
        session.Send("$h=$Host.UI.RawUI; Write-Host \"`e[?1049h`e[2J`e[H`e[44m ╭──────╮ `e[0m`n `e[1m│ box  │`e[0m`n ╰──────╯\"; Start-Sleep -Milliseconds 1500; Write-Host \"`e[?1049l\" -NoNewline\r");
        await Task.Delay(900);
        Save(window, outDir, "5-alt.png");
        Check(session.Term.AltScreen, "alternate screen is on during the TUI");
        await Task.Delay(1500);
        Check(!session.Term.AltScreen, "and off again after");

        // zoom
        var size = view.FontSize;
        view.FontSize = size + 4;
        await Task.Delay(600);
        Save(window, outDir, "6-zoom.png");
        view.FontSize = size;

        window.Close();
        await Task.Delay(500);
    }

    static string Screen(TerminalSession s)
    {
        lock (s.Term.Gate)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < s.Term.LineCount; i++) sb.AppendLine(s.Term.LineAt(i).Text().TrimEnd());
            return sb.ToString();
        }
    }

    static int Count(string text, string what)
    {
        var n = 0;
        for (var at = text.IndexOf(what, StringComparison.Ordinal); at >= 0; at = text.IndexOf(what, at + 1, StringComparison.Ordinal)) n++;
        return n;
    }

    static (int Row, int Col) Find(TerminalSession s, string text, int skip = 0)
    {
        lock (s.Term.Gate)
        {
            for (var i = 0; i < s.Term.LineCount; i++)
            {
                var at = s.Term.LineAt(i).Text().IndexOf(text, StringComparison.Ordinal);
                if (at >= 0 && skip-- <= 0) return (i, at);
            }
        }
        return (-1, -1);
    }

    static bool HasColor(TerminalSession s, string text, int color)
    {
        var (row, col) = Find(s, text, skip: 1);
        if (row < 0) (row, col) = Find(s, text);
        if (row < 0) return false;
        lock (s.Term.Gate) return s.Term.LineAt(row)[col].Fg == color;
    }

    static async Task<bool> WaitFor(TerminalSession s, Func<bool> condition, int ms)
    {
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    static void Dump(TerminalSession s, string dir, string name) => File.WriteAllText(Path.Combine(dir, name), Screen(s));

    static void Save(Window window, string dir, string name)
    {
        var root = (FrameworkElement)window.Content;
        var dpi = VisualTreeHelper.GetDpi(root);
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        bitmap.Render(background);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(dir, name));
        encoder.Save(file);
    }
}
#endif
