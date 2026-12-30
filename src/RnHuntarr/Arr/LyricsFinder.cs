using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>
/// LYR-05: looks up the lyrics of the known Lidarr songs (SONG-01) that have none, one song every <see cref="Pause"/>, so LRCLIB, a free
/// service, hardly notices. Stops when LRCLIB says to slow down or doesn't answer, and goes on from there at the next run.
/// </summary>
public sealed class LyricsFinder(IServiceScopeFactory scopes, LrcLib lrclib, TimeProvider clock, IConfiguration config, BackgroundJobs jobs, ILogger<LyricsFinder> log)
    : BackgroundService
{
    private static readonly TimeSpan After = TimeSpan.FromMinutes(5); // SongIndexer first
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    /// <summary>LRCLIB keeps growing, but asking again for a whole library is a lot: rarer than when a song is played.</summary>
    public static readonly TimeSpan Retry = TimeSpan.FromDays(30);
    private const int GiveUp = 3;

    public TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(30);

    private long _after; // the last song asked for: a run that stopped goes on behind it, so songs that keep failing don't hold up the rest
    private bool _failing;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // As SONGS_BACKGROUND: the test host turns this off.
        if (!config.GetValue("LYRICS_BACKGROUND", true)) return;
        try
        {
            for (var wait = After; ; wait = Interval)
            {
                await jobs.Wait(BackgroundJobs.Lyrics, wait, ct);
                try { await jobs.Run(BackgroundJobs.Lyrics, () => Pass(ct), ct); }
                catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Looking up missing lyrics failed"); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Goes through the songs without lyrics until there are no more, or LRCLIB can't be asked.</summary>
    public async Task Pass(CancellationToken ct)
    {
        var (asked, found, inARow) = (0, 0, 0);
        while (true)
        {
            using (var scope = scopes.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
                var missing = Missing(db).Where(s => s.Id > _after);
                if (await missing.OrderBy(s => s.Id).FirstOrDefaultAsync(ct) is not { } song) break;
                jobs.Progress(BackgroundJobs.Lyrics, asked, asked + await missing.CountAsync(ct));
                try
                {
                    if (await Find(db, song, ct)) found++;
                    inARow = 0;
                    if (_failing) log.LogInformation("Looking up lyrics on LRCLIB works again");
                    _failing = false;
                }
                catch (Exception e) when (e is HttpRequestException or TimeoutException or JsonException && !ct.IsCancellationRequested)
                {
                    var slowDown = e is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable };
                    if (slowDown || ++inARow == GiveUp)
                    {
                        jobs.Problem(BackgroundJobs.Lyrics, LrcLib.Describe(e));
                        if (!_failing) log.LogWarning("Couldn't look up missing lyrics, trying again hourly: {Error}", LrcLib.Describe(e)); // once per outage
                        _failing = true;
                        return; // slowed down: this song is the next run's first
                    }
                }
                _after = song.Id;
                asked++;
            }
            await Task.Delay(Pause, clock, ct);
        }
        _after = 0; // the next run starts over: new songs, those that failed, and those not asked for in a long time
        if (asked > 0) log.LogInformation("Looked up the lyrics of {Asked} songs, {Found} found", asked, found);
    }

    private IQueryable<Song> Missing(HuntarrDb db)
    {
        var old = clock.GetUtcNow().UtcDateTime - Retry;
        return db.Songs.AsNoTracking().Where(s => s.Title != "" && s.Artist != "" && db.Instances.Any(i => i.Id == s.InstanceId && i.DeletedAt == null)
            && !db.TrackLyrics.Any(l => l.InstanceId == s.InstanceId && l.TrackId == s.TrackId && (l.Text != "" || l.Removed || l.UpdatedAt > old)));
    }

    /// <summary>Asks LRCLIB and stores the answer, found (true) or not.</summary>
    private async Task<bool> Find(HuntarrDb db, Song song, CancellationToken ct)
    {
        await lrclib.Turn.WaitAsync(ct);
        try
        {
            if (!await Missing(db).AnyAsync(s => s.Id == song.Id, ct)) return false; // played while this waited
            var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var text = (await lrclib.Find(song.Title, song.Artist, song.Album, (int)Math.Round(song.DurationMs / 1000.0), false, general, ct))
                .FirstOrDefault(t => t.Length <= LyricsEndpoints.MaxLength) ?? "";
            if (!await Missing(db).AnyAsync(s => s.Id == song.Id, ct)) return false; // typed in or removed by hand meanwhile
            LyricsEndpoints.Save(db, song.InstanceId, song.TrackId, text, false, clock);
            return text.Length > 0;
        }
        finally { lrclib.Turn.Release(); }
    }
}
