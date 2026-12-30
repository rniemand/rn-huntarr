using System.IO.Compression;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>
/// OPS-08, OPS-17: a zip of what an install can't be rebuilt without: its data (<see cref="DatabaseDump"/>) and the data-protection keys.
/// Covers and logs are left out.
/// </summary>
public static partial class Backup
{
    public const int KeepUpdates = 3;

    public static IResult Download(DatabaseConfig database, AppPaths paths, TimeProvider clock, HttpResponse response, ILoggerFactory logs)
    {
        // Written in full before the first byte is sent, so a failure is an error and not half a file; gone once it is closed.
        var file = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
        try
        {
            Write(file, database, paths.ConfigDir);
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

    private static string Folder(AppPaths paths) => Path.Combine(paths.ConfigDir, "backups");

    public sealed record SavedBackup(string Name, long Size, DateTime SavedAt);

    /// <summary>OPS-11: the zips in CONFIG_DIR/backups, newest first: scheduled ones, those saved before a restore, and any put there by hand.</summary>
    public static List<SavedBackup> Saved(AppPaths paths) => !Directory.Exists(Folder(paths)) ? []
        : [.. new DirectoryInfo(Folder(paths)).EnumerateFiles("*.zip").Select(f => new SavedBackup(f.Name, f.Length, f.LastWriteTimeUtc)).OrderByDescending(b => b.SavedAt)];

    /// <summary>The path of a listed backup, or null: only a name from the list is ever opened, so none leads out of the folder.</summary>
    private static string? Find(AppPaths paths, string name) => Saved(paths).Exists(b => b.Name == name) ? Path.Combine(Folder(paths), name) : null;

    private static IResult Gone() => Results.Json(new { error = "This backup is no longer there." }, statusCode: StatusCodes.Status404NotFound);

    public static IResult DownloadSaved(string name, AppPaths paths, HttpResponse response)
    {
        if (Find(paths, name) is not { } path) return Gone();
        response.Headers.CacheControl = "no-store"; // it holds the API keys
        return Results.File(path, "application/zip", name);
    }

    /// <summary>OPS-12: deletes one of <see cref="Saved"/>.</summary>
    public static IResult Delete(string name, AppPaths paths, ILoggerFactory logs)
    {
        if (Find(paths, name) is not { } path) return Gone();
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Results.Json(new { error = $"Couldn't delete the backup: {e.Message}" }, statusCode: StatusCodes.Status500InternalServerError);
        }
        logs.CreateLogger("RnHuntarr.Backup").LogInformation("Backup {File} deleted", name);
        return Results.NoContent();
    }

    private static string Name => $"rn-huntarr-{SystemEndpoints.Version.Split('+')[0]}";

    /// <summary>OPS-09: writes a backup to CONFIG_DIR/backups, then deletes the oldest past <paramref name="keep"/>. Returns a schedule run's status and message.</summary>
    /// <param name="second">OPS-16: a folder it is copied to as well; empty: none.</param>
    public static (string Status, string Message) Save(DatabaseConfig database, AppPaths paths, TimeProvider clock, int keep, string second)
    {
        var folder = Folder(paths);
        string? saved = null;
        try
        {
            var name = $"{Name}-{clock.GetLocalNow():yyyy-MM-dd-HHmm}.zip";
            SaveAs(folder, name, database, paths);
            saved = $"Saved {name} in {folder}";
            Prune(folder, keep);
            if (second.Length == 0) return ("success", $"{saved}.");
            if (FolderProblem(second, paths) is { } problem) return ("error", $"{saved}, but not in {second}: {problem}");
            var temp = Path.Combine(second, Unready);
            try
            {
                File.Copy(Path.Combine(folder, name), temp, overwrite: true);
                File.Move(temp, Path.Combine(second, name), overwrite: true);
            }
            finally { File.Delete(temp); } // half of one, when that disk is full
            Prune(second, keep);
            return ("success", $"{saved} and {second}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Data.Common.DbException or DbUpdateException or InvalidOperationException)
        {
            var why = DatabaseOutage.Is(e) ? DatabaseOutage.Message : Logging.Redact(e.Message);
            return ("error", saved is null ? $"The backup failed: {why}" : $"{saved}, but what comes after that failed: {why}");
        }
    }

    /// <summary>Only files named by <see cref="Save"/>: a downloaded backup put there (no time in its name) stays.</summary>
    private static void Prune(string folder, int keep)
    {
        foreach (var old in Directory.EnumerateFiles(folder).Select(f => (File: f, Match: Scheduled().Match(Path.GetFileName(f))))
            .Where(f => f.Match.Success).OrderByDescending(f => f.Match.Groups[1].Value, StringComparer.Ordinal).Skip(keep).ToList())
            File.Delete(old.File);
    }

    /// <summary>OPS-16: why backups can't be copied to this folder, or null. It isn't made: in a container, one that isn't mounted would be lost with it.</summary>
    public static string? FolderProblem(string folder, AppPaths paths)
    {
        if (!Path.IsPathFullyQualified(folder)) return "Must be a full path, such as /backups.";
        if (!Directory.Exists(folder)) return "This folder isn't there. In Docker, mount it into the container first.";
        if (Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Folder(paths)))) return "Backups are saved in this folder already. Choose another one.";
        try { using (File.Create(Path.Combine(folder, $"rn-huntarr-{Guid.NewGuid():N}.tmp"), 1, FileOptions.DeleteOnClose)) return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"RnHuntarr can't write there: {e.Message}"; }
    }

    /// <summary>
    /// OPS-15: a backup as the version before can read it, made before an update changes the database; the newest <see cref="KeepUpdates"/> are kept.
    /// Returns why there is none, or null: the update goes on either way.
    /// </summary>
    public static string? BeforeUpdate(DatabaseConfig database, AppPaths paths, TimeProvider clock, ILogger log)
    {
        var folder = Folder(paths);
        List<string> Made() => !Directory.Exists(folder) ? [] : [.. Directory.EnumerateFiles(folder, "before-update-*.zip").OrderByDescending(File.GetLastWriteTimeUtc)];
        try
        {
            var name = $"before-update-to-{SystemEndpoints.Version.Split('+')[0]}-";
            // An update that fails is tried at every start, and mustn't push out the good one with what it left.
            if (Made().FirstOrDefault(f => Path.GetFileName(f).StartsWith(name, StringComparison.Ordinal)) is { } last && clock.GetUtcNow().UtcDateTime - File.GetLastWriteTimeUtc(last) < TimeSpan.FromDays(1))
                return null;
            name += $"{clock.GetLocalNow():yyyy-MM-dd-HHmmss}.zip";
            log.LogInformation("This update changes the database: backing it up first");
            SaveAs(folder, name, database, paths);
            log.LogInformation("Saved backups/{File}, for going back to the version before", name);
            foreach (var old in Made().Skip(KeepUpdates)) File.Delete(old);
            return null;
        }
        catch (Exception e)
        {
            log.LogError(e, "The backup before the update failed; updating anyway");
            return $"No backup was made before the update: {Logging.Redact(e.Message)}";
        }
    }

    private const string Unready = "unfinished.tmp";

    private static void SaveAs(string folder, string name, DatabaseConfig database, AppPaths paths)
    {
        var temp = Path.Combine(folder, Unready); // renamed once complete, so a .zip there is always a whole one
        try
        {
            Directory.CreateDirectory(folder);
            using (var file = File.Create(temp)) Write(file, database, paths.ConfigDir);
            File.Move(temp, Path.Combine(folder, name), overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>
    /// OPS-10/11: checks a backup, uploaded or (with <paramref name="name"/>) one of <see cref="Saved"/>, and puts it ready in CONFIG_DIR/restore-pending, saves the current data as a backup, then
    /// stops the app: <see cref="ApplyRestore"/> puts it in place on the next start, when nothing uses the data.
    /// </summary>
    public static async Task<IResult> Restore(string? name, HttpContext ctx, DatabaseConfig database, AppPaths paths, TimeProvider clock,
        IHostApplicationLifetime lifetime, ILoggerFactory logs)
    {
        var saved = name is null ? null : Find(paths, name);
        if (name is not null && saved is null) return Gone();
        var log = logs.CreateLogger("RnHuntarr.Backup");
        // In CONFIG_DIR, so the renames stay on one disk.
        var staged = Path.Combine(paths.ConfigDir, Unfinished + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staged);
            var zip = Path.Combine(staged, Ready);
            if (saved is not null) File.Copy(saved, zip);
            else await using (var file = File.Create(zip)) await ctx.Request.Body.CopyToAsync(file, ctx.RequestAborted);
            if (Problem(zip, database) is { } problem) return Results.Json(new { error = problem }, statusCode: StatusCodes.Status400BadRequest);

            var before = $"before-restore-{SystemEndpoints.Version.Split('+')[0]}-{clock.GetLocalNow():yyyy-MM-dd-HHmmss}.zip";
            SaveAs(Folder(paths), before, database, paths);
            await File.WriteAllTextAsync(Path.Combine(staged, Before), before);
            var pending = Path.Combine(paths.ConfigDir, Pending);
            if (Directory.Exists(pending)) Directory.Delete(pending, recursive: true);
            Directory.Move(staged, pending);
            log.LogWarning("Restoring a backup: RnHuntarr stops now and restores it on its next start. The current data was saved as backups/{File}", before);
            ctx.Response.OnCompleted(() => { lifetime.StopApplication(); return Task.CompletedTask; });
            return Results.Ok(new { saved = before });
        }
        catch (Exception e) when (!ctx.RequestAborted.IsCancellationRequested && !DatabaseOutage.Is(e) // DB-14: that has its own answer
            && e is IOException or UnauthorizedAccessException or System.Data.Common.DbException or DbUpdateException or InvalidOperationException)
        {
            log.LogWarning(e, "Restoring a backup failed");
            return Results.Json(new { error = $"The restore failed, and nothing was changed: {Logging.Redact(e.Message)}" }, statusCode: StatusCodes.Status500InternalServerError);
        }
        finally
        {
            try { if (Directory.Exists(staged)) Directory.Delete(staged, recursive: true); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } // the next start deletes it
        }
    }

    private const string Pending = "restore-pending", Unfinished = "restore-unfinished-";
    /// <summary>In <see cref="Pending"/>: the backup, and the name of the one with the data from before.</summary>
    private const string Ready = "backup.zip", Before = "before.txt";

    /// <summary>Why this file can't be restored, or null.</summary>
    private static string? Problem(string path, DatabaseConfig database)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.GetEntry("rn-huntarr.db") is not null && zip.GetEntry("manifest.json") is null) // OPS-18
                return $"This backup was made by RnHuntarr {DatabaseConfig.LastSqliteVersion} or older, and only those versions can restore it. "
                    + $"Start version {DatabaseConfig.LastSqliteVersion} with an empty MariaDB database, restore the backup there, then start this version again with that database.";
            using var db = database.Open();
            return DatabaseDump.Check(zip, db);
        }
        catch (InvalidDataException e) { return $"This backup can't be read: {e.Message}"; }
    }

    [GeneratedRegex(@"^data-protection/key-[0-9a-fA-F-]+\.xml\z")]
    private static partial Regex KeyFile();

    /// <summary>
    /// OPS-14: replaces the data and keys with what <see cref="Restore"/> put ready, before anything reads them. When that fails, the data from before is
    /// put back and it returns why. A start cut short here, or without the database, leaves it to the next one, which begins again.
    /// </summary>
    public static string? ApplyRestore(DatabaseConfig database, AppPaths paths, ILogger log)
    {
        ClearUnfinished(paths.ConfigDir);
        var pending = Path.Combine(paths.ConfigDir, Pending);
        if (!Directory.Exists(pending)) return null;
        var backup = Path.Combine(pending, Ready);
        string? problem = null;
        try
        {
            if (!File.Exists(backup))
            {
                problem = $"it was put ready by RnHuntarr {DatabaseConfig.LastSqliteVersion} or older, and only those versions can restore it. Nothing was changed.";
                log.LogError("The backup wasn't restored: {Problem}", problem);
            }
            else
                try
                {
                    log.LogWarning("Restoring a backup. A lot of data can take some minutes");
                    Load(backup, database, paths);
                    log.LogWarning("Restored the backup");
                }
                catch (Exception e) when (!DatabaseOutage.Is(e))
                {
                    log.LogError(e, "The backup wasn't restored; putting the data from before back");
                    problem = PutBack(Why(e), backup, database, paths);
                    log.LogWarning("The data from before was put back");
                }
        }
        catch (Exception e) when (DatabaseOutage.Is(e))
        {
            throw new DatabaseConfigException($"MariaDB went away while a backup was being restored: {Why(e)} The next start begins again.");
        }
        Directory.Move(pending, Path.Combine(paths.ConfigDir, Unfinished + Guid.NewGuid().ToString("N"))); // at once: half of it would be taken for an older version's
        ClearUnfinished(paths.ConfigDir);
        return problem;
    }

    private static string Why(Exception e) => $"{Logging.Redact(e.Message).TrimEnd('.')}.";

    private static string PutBack(string why, string backup, DatabaseConfig database, AppPaths paths)
    {
        var before = Folder(paths);
        try
        {
            before = Path.Combine(before, File.ReadAllText(Path.Combine(paths.ConfigDir, Pending, Before)));
            Load(before, database, paths);
            return $"{why} Your data from before was put back.";
        }
        catch (Exception e) when (!DatabaseOutage.Is(e))
        {
            throw new DatabaseConfigException($"The backup {backup} couldn't be restored: {why} Putting back the data from before, {before}, failed too: {Why(e)} "
                + "The database may be incomplete. Both files are kept, and every start tries again.");
        }
    }

    private static void Load(string path, DatabaseConfig database, AppPaths paths)
    {
        using var zip = ZipFile.OpenRead(path);
        using (var db = database.Open()) DatabaseDump.Load(zip, db);
        var keys = Directory.CreateDirectory(Path.Combine(paths.ConfigDir, "data-protection"));
        var theirs = zip.Entries.Where(e => KeyFile().IsMatch(e.FullName)).ToList();
        if (theirs.Count == 0) return;
        foreach (var key in theirs) key.ExtractToFile(Path.Combine(keys.FullName, key.Name), overwrite: true);
        foreach (var old in keys.GetFiles("*.xml").Where(f => !theirs.Exists(k => k.Name == f.Name))) old.Delete(); // last, so there is always a whole set
    }

    private static void ClearUnfinished(string configDir)
    {
        foreach (var left in Directory.EnumerateDirectories(configDir, Unfinished + "*").ToList()) Directory.Delete(left, recursive: true);
    }

    [GeneratedRegex(@"^rn-huntarr-\d+\.\d+\.\d+-(\d{4}-\d\d-\d\d-\d{4})\.zip$")]
    private static partial Regex Scheduled();

    private static void Write(Stream output, DatabaseConfig database, string configDir)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        using (var db = database.Open()) DatabaseDump.Write(db, zip);
        foreach (var key in Directory.EnumerateFiles(Path.Combine(configDir, "data-protection"), "*.xml"))
            zip.CreateEntryFromFile(key, $"data-protection/{Path.GetFileName(key)}");
    }
}
