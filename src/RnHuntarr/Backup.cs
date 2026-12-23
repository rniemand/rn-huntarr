using System.IO.Compression;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>
/// OPS-08: a zip of what CONFIG_DIR can't be rebuilt without: the SQLite database and the data-protection keys. Unzipped into an
/// empty CONFIG_DIR it is the same install. Covers and logs are left out.
/// </summary>
public static partial class Backup
{
    /// <summary>OPS-09: how many scheduled backups are kept.</summary>
    public const int Keep = 7;
    private const string OnMariaDb = "RnHuntarr's data is in MariaDB: back that database up instead, e.g. with mariadb-dump.";

    public static IResult Download(DatabaseConfig database, AppPaths paths, TimeProvider clock, HttpResponse response, ILoggerFactory logs)
    {
        if (database.Engine != DatabaseConfig.Sqlite)
            return Results.Json(new { error = OnMariaDb }, statusCode: StatusCodes.Status409Conflict);

        // Written in full before the first byte is sent, so a failure is an error and not half a file; gone once it is closed.
        var file = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
        try
        {
            Write(file, database.SqlitePath, paths.ConfigDir);
            file.Position = 0;
        }
        catch
        {
            file.Dispose();
            throw;
        }
        logs.CreateLogger("RnHuntarr.Backup").LogInformation("Backup downloaded ({Bytes} bytes)", file.Length);
        response.Headers.CacheControl = "no-store"; // it holds the API keys
        return Results.File(file, "application/zip", $"{Name}-{clock.GetLocalNow():yyyy-MM-dd}.zip");
    }

    private static string Name => $"rn-huntarr-{SystemEndpoints.Version.Split('+')[0]}";

    /// <summary>OPS-09: writes a backup to CONFIG_DIR/backups, then deletes the oldest past <see cref="Keep"/>. Returns a schedule run's status and message.</summary>
    public static (string Status, string Message) Save(DatabaseConfig database, AppPaths paths, TimeProvider clock)
    {
        if (database.Engine != DatabaseConfig.Sqlite) return ("error", OnMariaDb);
        var folder = Path.Combine(paths.ConfigDir, "backups");
        var temp = Path.Combine(folder, "unfinished.tmp"); // renamed once complete, so a .zip there is always a whole one
        try
        {
            Directory.CreateDirectory(folder);
            using (var file = File.Create(temp)) Write(file, database.SqlitePath, paths.ConfigDir);
            var name = $"{Name}-{clock.GetLocalNow():yyyy-MM-dd-HHmm}.zip";
            File.Move(temp, Path.Combine(folder, name), overwrite: true);
            // Only files named by this method: a downloaded backup put here (no time in its name) stays.
            foreach (var old in Directory.EnumerateFiles(folder).Select(f => (File: f, Match: Scheduled().Match(Path.GetFileName(f))))
                .Where(f => f.Match.Success).OrderByDescending(f => f.Match.Groups[1].Value, StringComparer.Ordinal).Skip(Keep).ToList())
                File.Delete(old.File);
            return ("success", $"Saved {name} in {folder}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            try { File.Delete(temp); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return ("error", $"The backup failed: {e.Message}");
        }
    }

    [GeneratedRegex(@"^rn-huntarr-\d+\.\d+\.\d+-(\d{4}-\d\d-\d\d-\d{4})\.zip$")]
    private static partial Regex Scheduled();

    private static void Write(Stream output, string sqlitePath, string configDir)
    {
        var temp = Directory.CreateTempSubdirectory("rn-huntarr-backup-");
        try
        {
            var copy = Path.Combine(temp.FullName, "rn-huntarr.db");
            Run(sqlitePath, "VACUUM INTO $copy", copy); // one consistent moment, while the app goes on writing
            Run(copy, "PRAGMA journal_mode = wal"); // the copy isn't, and EF only sets it on a database it creates
            using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            zip.CreateEntryFromFile(copy, "rn-huntarr.db");
            foreach (var key in Directory.EnumerateFiles(Path.Combine(configDir, "data-protection"), "*.xml"))
                zip.CreateEntryFromFile(key, $"data-protection/{Path.GetFileName(key)}");
        }
        finally { temp.Delete(recursive: true); }
    }

    private static void Run(string path, string sql, string? copy = null)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (copy is not null) command.Parameters.AddWithValue("$copy", copy);
        command.ExecuteNonQuery();
    }
}
