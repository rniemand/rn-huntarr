using System.Collections.Concurrent;
using System.ComponentModel;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using RnHuntarr.Health;
using RnHuntarr.Media;
using RnHuntarr.Notify;
using RnHuntarr.Plex;

namespace RnHuntarr;

/// <param name="Setting">The environment variable that turns the job off with <c>false</c>, if there is one.</param>
public sealed record BackgroundJob(string Id, string Name, string Description, TimeSpan Every, string? Setting = null)
{
    /// <summary>ENC-46: not for what runs every minute anyway.</summary>
    public bool CanRunNow => Every > TimeSpan.FromMinutes(1);
}

/// <summary>ENC-28: how a job's runs went since RnHuntarr started. <paramref name="Failed"/>: the last run had a problem; <paramref name="Error"/>
/// stays after a good run, with when it was. <paramref name="Done"/> of <paramref name="Total"/>: how far a run is, for a job that says so.
/// <paramref name="Broke"/>: the last run ended in an error, so it is tried again after <see cref="BackgroundJobs.RetryAfter"/>.</summary>
public sealed record BackgroundRun(bool Running = false, DateTimeOffset? FinishedAt = null, double? Seconds = null,
    bool Failed = false, string? Error = null, DateTimeOffset? ErrorAt = null, int? Done = null, int? Total = null, bool Broke = false);

/// <summary>ENC-28: what RnHuntarr does by itself on a timer, for the Jobs page. In memory.</summary>
public sealed class BackgroundJobs(TimeProvider clock, IConfiguration config)
{
    public const string Schedules = "schedules", History = "history", Notices = "notices", Health = "health", Plex = "plex", Songs = "songs", Lyrics = "lyrics", Library = "library",
        MediaScan = "media_scan", Intros = "intros", Lines = "lines", SeekPictures = "seek_pictures", Prune = "prune", Leaving = "leaving";

    public static readonly BackgroundJob[] All =
    [
        new(Schedules, "Schedules", "Pauses and resumes hunting, changes hourly caps and SABnzbd's speed limit, and saves backups at the times you set.", Scheduler.Interval),
        new(History, "Changes in Sonarr, Radarr and Lidarr", "Reads what they imported, deleted or renamed, to keep the library current and encode new imports.", HistoryWatcher.Interval),
        new(Notices, "New media notifications", "Sends the \"ready to watch\" messages and the weekly summary when they are due.", MediaNotices.Interval),
        new(Health, "App health", "Asks every connected app for its problems and disk space.", HealthMonitor.Interval, "HEALTH_BACKGROUND"),
        new(Plex, "Plex sync", "Copies watch history to and from Plex, and picks up its posters and descriptions.", PlexSync.Interval, "PLEX_BACKGROUND"),
        new(Songs, "Song details", "Records the songs of every Lidarr artist whose files changed.", SongIndexer.Interval, "SONGS_BACKGROUND"),
        new(Lyrics, "Missing lyrics", "Looks up songs without lyrics on LRCLIB, one every 30 seconds.", LyricsFinder.Interval, "LYRICS_BACKGROUND"),
        new(Library, "Library lists", "Loads the Sonarr, Radarr and Lidarr libraries ahead, so their pages open at once.", LibraryWarmer.Interval, "LIBRARY_BACKGROUND"),
        new(MediaScan, "Media scan", "Reads the video, audio and subtitle tracks of every episode and movie file.", MediaScanner.Interval, "MEDIA_SCAN_BACKGROUND"),
        new(Intros, "Intros and credits", "Compares the sound of a season's episodes to find their intro and credits, when that is on in Settings → General → Video player.", Watch.IntroFinder.Interval, "INTROS_BACKGROUND"),
        new(Lines, "Scenes by what is said", "Reads the subtitles of every episode and movie, to find a scene by what is said in it, when that is on in Settings → General → Video player.", Watch.LineIndexer.Interval, "LINES_BACKGROUND"),
        new(SeekPictures, "Pictures on the seek bar", "Makes the video player's seek bar pictures for every episode and movie, when that is on in Settings → General → Video player.", Watch.SeekPictures.Interval, "SEEK_PICTURES_BACKGROUND"),
        new(Leaving, "Leaving soon", "Deletes the movies and shows whose day in Leaving soon has come, unless somebody kept them, and sets that day by the rule of Clean up, if it is on.", LeavingTitles.Interval),
        new(Prune, "Daily clean-up", "Deletes old history and cached data nobody uses any more.", DailyPruner.Interval),
    ];

    private readonly ConcurrentDictionary<string, BackgroundRun> _runs = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _problems = new();

    /// <summary>ENC-46: how soon a run that ended in an error is tried again, for a job that would wait longer.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(15);
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _waiting = new();

    public bool Enabled(BackgroundJob job) => job.Setting is null || config.GetValue(job.Setting, true);
    public BackgroundRun Of(string id) => _runs.GetValueOrDefault(id) ?? new();

    /// <summary>How long the job waits after its last run.</summary>
    public TimeSpan Pause(string id, TimeSpan every) => Of(id).Broke && every > RetryAfter ? RetryAfter : every;

    /// <summary>Waits until the job's next run is due, or <see cref="RunNow"/>.</summary>
    public async Task Wait(string id, TimeSpan every, CancellationToken ct)
    {
        var asked = _waiting[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await Task.WhenAny(asked.Task, Task.Delay(Pause(id, every), clock, stop.Token));
        await stop.CancelAsync();
        _waiting.TryRemove(KeyValuePair.Create(id, asked));
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>ENC-46: ends the job's wait. False when it isn't waiting: it is running.</summary>
    public bool RunNow(string id) => _waiting.TryRemove(id, out var asked) && asked.TrySetResult();

    /// <summary>Runs the job's work once and remembers how it went. What it throws is thrown on: each job logs its own.</summary>
    public async Task Run(string id, Func<Task> work, CancellationToken ct)
    {
        var started = clock.GetUtcNow();
        var problems = _problems[id] = new();
        var before = _runs[id] = Of(id) with { Running = true };
        var broke = false;
        try { await work(); }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            problems.Enqueue(DatabaseOutage.Is(e) ? DatabaseOutage.Message : e.Message);
            broke = e is not Win32Exception; // a program that isn't installed won't be there in a while either
            throw;
        }
        finally
        {
            var now = clock.GetUtcNow();
            var failed = !problems.IsEmpty;
            _runs[id] = before with
            {
                Running = false, Done = null, Total = null, FinishedAt = now, Seconds = (now - started).TotalSeconds, Failed = failed,
                Error = failed ? string.Join(" ", problems.Distinct()) : before.Error, ErrorAt = failed ? now : before.ErrorAt, Broke = broke,
            };
        }
    }

    public void Progress(string id, int done, int total) => _runs[id] = Of(id) with { Done = done, Total = total };

    /// <summary>Part of the run going on didn't work (one instance is down, say) and the job went on with the rest.</summary>
    public void Problem(string id, string message)
    {
        if (_problems.TryGetValue(id, out var problems)) problems.Enqueue(message);
    }
}
