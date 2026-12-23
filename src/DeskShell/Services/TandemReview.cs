using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DeskShell.Services;

internal sealed record ReviewEntry(string Title, string Detail, bool IsFile, string? CheckId = null)
{
    public override string ToString() => $"{Title}  ·  {Detail}";
}
internal sealed record SessionReview(string Session, string? Snapshot, List<ReviewEntry> Entries);

internal static class TandemReview
{
    const int PreviewLimit = 96000;
    const string Diffs = """
        FROM items i, json_each(i.json, '$.body.Tool.diffs') d
        WHERE i.session = $id AND json_valid(i.json) AND json_extract(i.json,'$.author') NOT IN ('User','System')
        """;
    static SqliteConnection Connect(string database)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly,
            Pooling = false, DefaultTimeout = 1 }.ToString());
        db.Open();
        return db;
    }

    // data_version changes on commits by other connections, including commits that reuse WAL pages.
    internal static async Task Watch(string database, Action changed, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (!File.Exists(database))
            if (!await timer.WaitForNextTickAsync(token)) return;
        using var db = Connect(database);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA data_version";
        var previous = Convert.ToInt64(cmd.ExecuteScalar());
        changed();
        while (await timer.WaitForNextTickAsync(token))
        {
            var version = Convert.ToInt64(cmd.ExecuteScalar());
            if (version == previous) continue;
            previous = version;
            changed();
        }
    }

    internal static SessionReview Load(string database, string session)
    {
        using var db = Connect(database);
        using var tx = db.BeginTransaction(deferred: true);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$id", session);
        cmd.CommandText = """
            SELECT json_extract(json,'$.review.handoff') FROM items WHERE session=$id AND json_valid(json)
              AND json_extract(json,'$.review.kind')='snapshot' AND json_type(json,'$.review.handoff.files')='array'
            ORDER BY ord DESC LIMIT 1
            """;
        var entries = new List<ReviewEntry>();
        string? snapshot = null;
        if (cmd.ExecuteScalar() is string handoff)
        {
            using var doc = JsonDocument.Parse(handoff);
            var root = doc.RootElement;
            snapshot = root.GetProperty("id").GetString();
            foreach (var p in root.GetProperty("files").EnumerateArray())
                if (p.GetString() is { } path) entries.Add(new(path, "File", true));
        }
        if (snapshot == null)
        {
            cmd.CommandText = "SELECT DISTINCT json_extract(d.value,'$.path') " + Diffs + " ORDER BY 1";
            using var files = cmd.ExecuteReader();
            while (files.Read()) if (!files.IsDBNull(0)) entries.Add(new(files.GetString(0), "File", true));
        }
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='work_state'";
        if (Convert.ToInt64(cmd.ExecuteScalar()) == 0) return new(session, snapshot, entries);
        cmd.Parameters.AddWithValue("$snapshot", (object?)snapshot ?? DBNull.Value);
        cmd.CommandText = """
            SELECT json_extract(c.value,'$.id'),json_extract(c.value,'$.check.name'),json_extract(c.value,'$.result.passed'),
                json_extract(c.value,'$.revision')
            FROM work_state w,json_each(w.json,'$.checks') c WHERE w.session=$id
            AND ($snapshot IS NULL OR json_extract(c.value,'$.artifact')=$snapshot) ORDER BY c.key DESC
            """;
        using var checks = cmd.ExecuteReader();
        while (checks.Read())
        {
            if (checks.IsDBNull(0)) continue;
            var status = checks.IsDBNull(2) ? "Pending" : checks.GetInt64(2) == 1 ? "Passed" : "Failed";
            var revision = checks.IsDBNull(3) ? "" : checks.GetString(3);
            entries.Add(new(checks.IsDBNull(1) ? "Check" : checks.GetString(1),
                revision.Length == 0 ? status : $"{status}  ·  {revision[..Math.Min(8, revision.Length)]}", false, checks.GetString(0)));
        }
        return new(session, snapshot, entries);
    }

    internal static string Preview(string database, SessionReview review, ReviewEntry entry)
    {
        if (entry.IsFile && review.Snapshot is { } snapshot)
        {
            // Tandem stores immutable patches under reviews/<id>.patch.
            if (snapshot.Length == 0 || snapshot.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
                throw new InvalidDataException("Invalid review snapshot identifier.");
            var path = Path.Combine(Path.GetDirectoryName(database)!, "reviews", snapshot + ".patch");
            if (!File.Exists(path)) return "The saved patch is unavailable.";
            using var reader = File.OpenText(path);
            var patch = new StringBuilder();
            var a = "a/" + entry.Title;
            var b = "b/" + entry.Title;
            var headers = new HashSet<string>();
            foreach (var left in new[] { a, GitQuote(a) })
                foreach (var right in new[] { b, GitQuote(b) }) headers.Add($"diff --git {left} {right}");
            bool found = false;
            while (reader.ReadLine() is { } line)
            {
                if (line.StartsWith("diff --git ", StringComparison.Ordinal))
                {
                    if (found) break;
                    found = headers.Contains(line);
                }
                if (found) patch.AppendLine(line);
                if (patch.Length >= PreviewLimit) break;
            }
            return Limited(patch.ToString(), "No patch hunk was recorded for this file.");
        }
        using var db = Connect(database);
        using var cmd = db.CreateCommand();
        cmd.Parameters.AddWithValue("$id", review.Session);
        cmd.Parameters.AddWithValue("$key", entry.IsFile ? entry.Title : entry.CheckId);
        cmd.Parameters.AddWithValue("$limit", PreviewLimit + 1);
        cmd.CommandText = entry.IsFile
            ? "SELECT substr(json_extract(d.value,'$.diff'),1,$limit) " + Diffs + " AND json_extract(d.value,'$.path')=$key ORDER BY i.ord,d.key"
            : """
              SELECT substr(json_extract(c.value,'$.result.output'),1,$limit)
              FROM work_state w,json_each(w.json,'$.checks') c WHERE w.session=$id AND json_extract(c.value,'$.id')=$key
              """;
        using var rows = cmd.ExecuteReader();
        var text = new StringBuilder();
        while (text.Length < PreviewLimit && rows.Read())
            if (!rows.IsDBNull(0)) text.AppendLine(rows.GetString(0));
        return Limited(text.ToString(), entry.IsFile ? "No text diff was recorded." : "No check output was recorded.");
    }

    static string Limited(string text, string empty) => string.IsNullOrWhiteSpace(text) ? empty :
        text.Length >= PreviewLimit ? text[..PreviewLimit] + "\n… Preview truncated." : text;

    static string GitQuote(string value)
    {
        var result = new StringBuilder("\"");
        foreach (var b in Encoding.UTF8.GetBytes(value))
            result.Append(b switch { 9 => "\\t", 10 => "\\n", 13 => "\\r", 34 => "\\\"", 92 => "\\\\",
                >= 32 and < 127 => ((char)b).ToString(), _ => "\\" + Convert.ToString(b, 8).PadLeft(3, '0') });
        return result.Append('"').ToString();
    }
}
