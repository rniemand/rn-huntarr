using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace RnHuntarr.Watch;

/// <summary>MEDIA-78: what is said in every file, to search. In a file of its own, whatever database RnHuntarr uses: it is big, and can be made again.</summary>
public sealed partial class SpokenLines(AppPaths paths, ILogger<SpokenLines> log)
{
    /// <summary>A line of a subtitle: when it begins, in seconds.</summary>
    public sealed record Cue(double At, string Text);
    /// <summary>A place where the words are said; Text: with what is said around it.</summary>
    public sealed record Found(Guid InstanceId, int MediaId, int FileId, string? Language, double At, string Text);
    private sealed record Row(long Id, string Text, string Starts, string Instance, int Media, int File, string? Language);

    private const int MostCues = 20_000;
    private readonly Lock _making = new();
    private bool _made;
    private string Path => System.IO.Path.Combine(paths.ConfigDir, "lines.db");

    private SqliteConnection Open()
    {
        lock (_making)
        {
            if (_made) return Connect();
            try { return Make(); }
            catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26) // damaged, or no database at all
            {
                log.LogWarning("lines.db can't be read, so the subtitles are read again: {Reason}", e.Message);
                File.Delete(Path);
                return Make();
            }
        }

        SqliteConnection Connect()
        {
            var db = new SqliteConnection($"Data Source={Path};Pooling=False");
            db.Open();
            return db;
        }
        SqliteConnection Make()
        {
            var db = Connect();
            try
            {
                Run(db, """
                    PRAGMA journal_mode = WAL;
                    CREATE TABLE IF NOT EXISTS files (id INTEGER PRIMARY KEY, instance TEXT NOT NULL, media INTEGER NOT NULL, file INTEGER NOT NULL, sign TEXT NOT NULL, UNIQUE (instance, file));
                    CREATE TABLE IF NOT EXISTS tracks (id INTEGER PRIMARY KEY, owner INTEGER NOT NULL, language TEXT, first INTEGER NOT NULL, last INTEGER NOT NULL);
                    CREATE INDEX IF NOT EXISTS tracks_owner ON tracks (owner);
                    CREATE VIRTUAL TABLE IF NOT EXISTS lines USING fts5 (text, starts UNINDEXED, track UNINDEXED, tokenize = 'unicode61 remove_diacritics 2');
                    """);
                _made = true;
                return db;
            }
            catch { db.Dispose(); throw; }
        }
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, params (string Name, object? Value)[] with)
    {
        var c = db.CreateCommand();
        c.CommandText = sql;
        foreach (var (name, value) in with) c.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return c;
    }
    private static void Run(SqliteConnection db, string sql, params (string Name, object? Value)[] with) { using var c = Command(db, sql, with); c.ExecuteNonQuery(); }

    /// <summary>What was read already: of each file, how it was then.</summary>
    public Dictionary<(Guid Instance, int File), string> Known()
    {
        using var db = Open();
        using var c = Command(db, "SELECT instance, file, sign FROM files");
        using var r = c.ExecuteReader();
        var all = new Dictionary<(Guid, int), string>();
        while (r.Read()) all[(Guid.Parse(r.GetString(0)), r.GetInt32(1))] = r.GetString(2);
        return all;
    }

    public void Forget(Guid instance, int file)
    {
        using var db = Open();
        using var t = db.BeginTransaction();
        Forget(db, instance, file);
        t.Commit();
    }

    private static void Forget(SqliteConnection db, Guid instance, int file)
    {
        (string, object?)[] which = [("$i", instance.ToString()), ("$f", file)];
        // a file's lines were added in one go, so they follow each other
        using (var c = Command(db, "SELECT MIN(first), MAX(last) FROM tracks WHERE owner IN (SELECT id FROM files WHERE instance = $i AND file = $f)", which))
        using (var r = c.ExecuteReader())
            if (r.Read() && !r.IsDBNull(0)) Run(db, "DELETE FROM lines WHERE rowid BETWEEN $a AND $b", ("$a", r.GetInt64(0)), ("$b", r.GetInt64(1)));
        Run(db, "DELETE FROM tracks WHERE owner IN (SELECT id FROM files WHERE instance = $i AND file = $f)", which);
        Run(db, "DELETE FROM files WHERE instance = $i AND file = $f", which);
    }

    /// <summary>Everything that is said in a file, by language, in place of what was known of it.</summary>
    public void Put(Guid instance, int media, int file, string sign, IEnumerable<(string? Language, List<Cue> Cues)> tracks)
    {
        using var db = Open();
        using var t = db.BeginTransaction();
        Forget(db, instance, file);
        using var add = Command(db, "INSERT INTO files (instance, media, file, sign) VALUES ($i, $m, $f, $s) RETURNING id", ("$i", instance.ToString()), ("$m", media), ("$f", file), ("$s", sign));
        var owner = (long)add.ExecuteScalar()!;
        foreach (var (language, cues) in tracks.Where(t => t.Cues.Count > 0))
        {
            using var track = Command(db, "INSERT INTO tracks (owner, language, first, last) VALUES ($o, $l, 0, 0) RETURNING id", ("$o", owner), ("$l", language));
            var id = (long)track.ExecuteScalar()!;
            using var end = Command(db, "SELECT rowid FROM lines ORDER BY rowid DESC LIMIT 1");
            var first = (end.ExecuteScalar() as long? ?? 0) + 1; // numbered here: a full-text table doesn't say what number it gave
            var last = first - 1;
            using var line = Command(db, "INSERT INTO lines (rowid, text, starts, track) VALUES ($n, $t, $a, $r)", ("$n", 0L), ("$t", ""), ("$a", ""), ("$r", id));
            // three lines at a time, each time the last one again: a sentence is often cut in two, and every two that follow each other are together somewhere
            for (var i = 0; i < cues.Count && (i == 0 || i + 1 < cues.Count); i += 2)
            {
                var some = cues.Skip(i).Take(3).ToList();
                line.Parameters["$t"].Value = string.Join('\n', some.Select(c => c.Text));
                line.Parameters["$a"].Value = string.Join(' ', some.Select(c => FormattableString.Invariant($"{c.At:0.##}")));
                line.Parameters["$n"].Value = ++last;
                line.ExecuteNonQuery();
            }
            Run(db, "UPDATE tracks SET first = $a, last = $b WHERE id = $id", ("$a", first), ("$b", last), ("$id", id));
        }
        t.Commit();
    }

    /// <summary>The words of what was typed; the search needs two at least, as one alone is said everywhere.</summary>
    public static List<string> Words(string? text) => [.. Word().Matches(text ?? "").Select(m => m.Value).Take(20)];

    /// <summary>Where these words are said: first where they follow each other, then where all of them are close together.</summary>
    public List<Found> Search(IReadOnlyList<string> words, int most)
    {
        if (words.Count < 2) return [];
        using var db = Open();
        var phrase = $"\"{string.Join(' ', words)}\"*"; // the last one may be half typed
        var near = string.Join(" AND ", words.Select((w, i) => $"\"{w}\"{(i == words.Count - 1 ? "*" : "")}"));
        var found = new List<Found>();
        var seen = new HashSet<(int File, string Instance, string At)>();
        foreach (var query in new[] { phrase, near })
        {
            using var c = Command(db, "SELECT lines.rowid, text, starts, instance, media, file, language FROM lines JOIN tracks ON tracks.id = lines.track JOIN files ON files.id = owner WHERE lines MATCH $q LIMIT $n", ("$q", query), ("$n", most));
            using var r = c.ExecuteReader();
            while (r.Read() && found.Count < most)
            {
                var row = new Row(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5), r.IsDBNull(6) ? null : r.GetString(6));
                var (lines, starts) = (row.Text.Split('\n'), row.Starts.Split(' '));
                // the line that has the most of them; it is in two rows when it is the last of one
                var best = Enumerable.Range(0, lines.Length).MaxBy(i => words.Count(w => lines[i].Contains(w, StringComparison.OrdinalIgnoreCase)));
                if (seen.Add((row.File, row.Instance, starts[best]))) found.Add(new(Guid.Parse(row.Instance), row.Media, row.File, row.Language, double.Parse(starts[best], System.Globalization.CultureInfo.InvariantCulture), string.Join(' ', lines)));
            }
        }
        return found;
    }

    /// <summary>The lines of a WebVTT file, without what isn't said: tags and styles, and the same line again.</summary>
    public static List<Cue> Read(string vtt)
    {
        var cues = new List<Cue>();
        foreach (var block in vtt.ReplaceLineEndings("\n").Split("\n\n"))
        {
            if (Time().Match(block) is not { Success: true } m) continue;
            var text = WebUtility.HtmlDecode(Tag().Replace(block[(block.IndexOf('\n', m.Index) is var end and >= 0 ? end : block.Length)..], ""));
            text = Space().Replace(text, " ").Trim();
            if (text.Length == 0 || cues.Count > 0 && cues[^1].Text == text) continue;
            double Of(int group) => m.Groups[group].Success ? double.Parse(m.Groups[group].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            cues.Add(new(Of(1) * 3600 + Of(2) * 60 + Of(3), text));
            if (cues.Count == MostCues) break; // a karaoke, not a film
        }
        return cues;
    }

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+(['’][\p{L}\p{N}]+)*")]
    private static partial Regex Word();
    [GeneratedRegex(@"(?:(\d+):)?(\d\d):(\d\d\.\d+)[ \t]+-->")]
    private static partial Regex Time();
    [GeneratedRegex(@"<[^>\n]*>|\{\\[^}\n]*\}")]
    private static partial Regex Tag();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
}
