using System.Diagnostics;
using System.IO;
using System.Text.Json;
using DeskShell.Services;
using DeskShell.WindowManagement;
using Microsoft.Data.Sqlite;
using static DeskShell.WindowManagement.WmNative;

internal static class WorkspaceSmoke
{
    internal static void VerifyLayouts(string temp)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, $"DeskShellFixture-{Guid.NewGuid():N}.exe");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "DeskShell.Smoke.exe"), exe);
        try
        {
            using var editorProcess = Process.Start(new ProcessStartInfo(exe) { CreateNoWindow = true, UseShellExecute = false })!;
            DesktopWindow Editor() => NamedWorkspaces.Windows().Single(w => w.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));
            Check(SpinWait.SpinUntil(() => NamedWorkspaces.Windows().Any(w => w.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)), 10000),
                "Disposable editor is available");
            var editor = Editor();
            var screens = ZoneManager.ScreensLeftToRight();
            var left = screens[0];
            var right = screens[^1];
            var session = TandemWorkflow.Recent(TandemWorkflow.Database).First();
            var tandem = TandemWorkflow.OpenAsync("workflow").GetAwaiter().GetResult();
            Thread.Sleep(900);
            new WorkspacePosition(left.DeviceName, 0, .09, .14, .68, .63, false).Apply(tandem, screens);
            new WorkspacePosition(right.DeviceName, screens.Count - 1, .1, .1, .72, .75, true).Apply(editor.Hwnd, screens);
            var saved = NamedWorkspaces.Capture("Build", session, editor);
            var file = Path.Combine(temp, "workspaces.json");
            NamedWorkspaces.Write(file, [saved]);
            saved = NamedWorkspaces.Load(file).Single();
            void Verify(string label)
            {
                var current = TandemWorkflow.FindWindow(TandemWorkflow.Executable);
                Check(ZoneManager.ScreenOf(current).DeviceName == left.DeviceName && ZoneManager.ScreenOf(Editor().Hwnd).DeviceName == right.DeviceName &&
                    IsZoomed(Editor().Hwnd) && !IsIconic(current) && !IsZoomed(current), label);
                var actual = WorkspacePosition.Capture(current);
                Check(Math.Abs(actual.X - saved.TandemPosition.X) < .02 && Math.Abs(actual.Width - saved.TandemPosition.Width) < .02 &&
                    Math.Abs(actual.Y - saved.TandemPosition.Y) < .02 && Math.Abs(actual.Height - saved.TandemPosition.Height) < .02, "Restored normal bounds match capture");
            }
            new WorkspacePosition(right.DeviceName, screens.Count - 1, 0, 0, .5, .5, false).Apply(tandem, screens);
            new WorkspacePosition(left.DeviceName, 0, 0, 0, .5, .5, false).Apply(editor.Hwnd, screens);
            ShowWindow(editor.Hwnd, SW_SHOWMINIMIZED);
            NamedWorkspaces.Restore(saved).GetAwaiter().GetResult();
            Verify($"Warm restore repositions both fixture windows across {screens.Count} display(s)");
            Check(editorProcess.CloseMainWindow() && editorProcess.WaitForExit(5000), "Editor closed for cold restore");
            GetWindowThreadProcessId(tandem, out var tandemPid);
            using var tandemProcess = Process.GetProcessById((int)tandemPid);
            Check(tandemProcess.CloseMainWindow() && tandemProcess.WaitForExit(5000), "Tandem closed for cold restore");
            NamedWorkspaces.Restore(saved).GetAwaiter().GetResult();
            Thread.Sleep(1100); // Include DeskShell's delayed placement of newly opened windows.
            Verify("Cold restore relaunched both apps with the saved layout");
            using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(temp, "settings.json")));
            Check(settings.RootElement.GetProperty("last_session").GetString() == session.Id, "Cold restore selected the saved Tandem session");
        }
        finally
        {
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
                using (p) { if (!p.CloseMainWindow() || !p.WaitForExit(5000)) { p.Kill(); p.WaitForExit(); } }
            File.Delete(exe);
        }
    }

    internal static void VerifyReview(string temp, string session)
    {
        var database = TandemWorkflow.Database;
        const string filename = "docs/two words.md";
        const string snapshot = "test-snapshot";
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        db.Open();
        void Seed(string sql, object row)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$id", session);
            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(row));
            cmd.ExecuteNonQuery();
        }
        Seed("INSERT INTO items(id,session,ord,json) VALUES ('tool',$id,0,$json)", new { author = "Codex",
            body = new { Tool = new { diffs = new[] { new { path = filename, diff = "-old\n+new" } } } } });
        var history = TandemReview.Load(database, session);
        Check(history.Snapshot == null && TandemReview.Preview(database, history, history.Entries.Single()).Contains("+new"), "Session file opens its recorded diff");
        Seed("INSERT INTO items(id,session,ord,json) VALUES ('snapshot',$id,1,$json)", new { review = new { kind = "snapshot",
            handoff = new { id = snapshot, files = new[] { "a.cs", filename } } } });
        object Run(string id, string artifact, bool? passed) => new { id, artifact, revision = "abcdef123456", check = new { name = id },
            result = passed.HasValue ? new { passed = passed.Value, output = "fixture output" } : null };
        Seed("INSERT OR REPLACE INTO work_state(session,json) VALUES($id,$json)", new { checks = new[] {
            Run("Build", snapshot, true), Run("Lint", snapshot, false), Run("Test", snapshot, null), Run("Unrelated", "old", false) } });
        var dir = Directory.CreateDirectory(Path.Combine(temp, "reviews"));
        File.WriteAllText(Path.Combine(dir.FullName, snapshot + ".patch"),
            $"diff --git a/a.cs b/a.cs\n+other\ndiff --git a/{filename} b/{filename}\n+selected");
        var review = TandemReview.Load(database, session);
        var checks = review.Entries.Where(i => !i.IsFile).ToList();
        Check(checks.Count == 3 && new[] { "Passed", "Failed", "Pending" }.All(s => checks.Any(c => c.Detail.StartsWith(s))), "Only the snapshot's checks and their recorded states are shown");
        Check(TandemReview.Preview(database, review, checks.Single(c => c.Title == "Build")).Contains("fixture output"), "Check selection opens its saved output");
        var patch = TandemReview.Preview(database, review, review.Entries.Single(i => i.Title == filename));
        Check(patch.Contains("+selected") && !patch.Contains("+other"), "Selecting a snapshot file isolates its patch, including paths with spaces");
        using var seen = new AutoResetEvent(false);
        using var stop = new CancellationTokenSource();
        var watcher = Task.Run(() => TandemReview.Watch(database, () => seen.Set(), stop.Token));
        try
        {
            Check(seen.WaitOne(5000), "Review watcher attached to the fixture profile");
            Seed("UPDATE work_state SET json=$json WHERE session=$id", new { checks = Array.Empty<object>() });
            Check(seen.WaitOne(5000), "An external WAL commit triggers a review refresh");
        }
        finally
        {
            stop.Cancel();
            try { watcher.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        }
    }

    static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Console.WriteLine(label);
    }
}
