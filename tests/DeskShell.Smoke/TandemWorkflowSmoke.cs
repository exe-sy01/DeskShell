using System.Diagnostics;
using System.IO;
using System.Text.Json;
using DeskShell.Services;
using Microsoft.Data.Sqlite;

// Opt-in integration test against Tandem's offline harness. A private executable path
// and profile ensure a user's running Tandem cannot receive these window messages.
static class TandemWorkflowSmoke
{
    public static void Run(string harness)
    {
        var temp = Directory.CreateTempSubdirectory("deskshell-workflow-").FullName;
        var exe = Path.Combine(temp, "TandemWorkflowTest.exe");
        const string first = "e0000000-0000-4000-8000-000000000001";
        const string second = "e0000000-0000-4000-8000-000000000002";
        Process? app = null;
        try
        {
            File.Copy(harness, exe);
            Environment.SetEnvironmentVariable("TANDEM_DATA", temp);
            Environment.SetEnvironmentVariable("TANDEM_EXE", exe);
            Environment.SetEnvironmentVariable("TANDEM_OFFLINE", "1");
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
                   { DataSource = TandemWorkflow.Database, Pooling = false }.ToString()))
            {
                db.Open();
                using var seed = db.CreateCommand();
                seed.CommandText = """
                    CREATE TABLE sessions(id TEXT PRIMARY KEY, title TEXT, cwd TEXT, pinned INT, archived INT,
                      created INT, updated INT, claude_id TEXT, codex_id TEXT, seen0 INT, seen1 INT, cfg TEXT, preview TEXT);
                    INSERT INTO sessions VALUES ($a,'First workspace',$folder,0,0,1,2,NULL,NULL,0,0,'{}',''),
                      ($b,'Second workspace',$folder,0,0,1,1,NULL,NULL,0,0,'{}',''),
                      ('e0000000-0000-4000-8000-000000000003','Archived',$folder,0,1,1,3,NULL,NULL,0,0,'{}','');
                    """;
                seed.Parameters.AddWithValue("$a", first);
                seed.Parameters.AddWithValue("$b", second);
                seed.Parameters.AddWithValue("$folder", temp);
                seed.ExecuteNonQuery();
            }
            Check(TandemWorkflow.Recent(TandemWorkflow.Database).Select(s => s.Id).SequenceEqual([first, second]),
                "Notch lists non-archived sessions in recency order");

            void Open(string route) => TandemWorkflow.OpenAsync(route).GetAwaiter().GetResult();
            Open("workflow");
            app = Process.GetProcessesByName("TandemWorkflowTest").Single(p => p.MainModule?.FileName == exe);
            var hwnd = app.MainWindowHandle;
            Check(hwnd != IntPtr.Zero && !TandemWorkflow.Send(hwnd, "unknown route"), "Native window rejects unknown routes");
            void Select(string route, string id)
            {
                Open($"{route} {id}");
                Check(SpinWait.SpinUntil(() => SettingsMatch(temp, id), 5000), $"{route} opens the requested session");
            }
            Select("chat", second);
            Check(!ReadSettings(temp).GetProperty("dock_open").GetBoolean(), "Chat opens the conversation alone");
            Select("changes", first);
            var changed = ReadSettings(temp);
            Check(changed.GetProperty("dock_open").GetBoolean() && changed.GetProperty("dock").GetString() == "changes",
                "Changes opens the native change viewer");
            Select("project", second);
            app.Refresh();
            Check(app.MainWindowHandle == hwnd, "All three routes reuse the same native window");
            Check(app.CloseMainWindow() && app.WaitForExit(10000), "Tandem closes normally");
            var final = ReadSettings(temp);
            Check(final.GetProperty("dock_open").GetBoolean() && final.GetProperty("dock").GetString() == "project",
                "Project opens the native project panel");
            WorkspaceSmoke.VerifyLayouts(temp);
            WorkspaceSmoke.VerifyReview(temp, second);
        }
        finally
        {
            foreach (var child in Process.GetProcessesByName("TandemWorkflowTest"))
                using (child)
                    if (child.MainModule?.FileName == exe && !child.HasExited)
                    {
                        child.CloseMainWindow();
                        if (!child.WaitForExit(5000)) { child.Kill(); child.WaitForExit(); }
                    }
            app?.Dispose();
            Directory.Delete(temp, true);
        }
    }

    static JsonElement ReadSettings(string dir)
    {
        // Tandem publishes settings by renaming a temporary file over the old one.
        using var file = new FileStream(Path.Combine(dir, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<JsonElement>(file);
    }

    static bool SettingsMatch(string dir, string id)
    {
        try { return ReadSettings(dir).GetProperty("last_session").GetString() == id; }
        catch (IOException) { return false; }
    }

    static void Check(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
        Console.WriteLine(description);
    }
}
