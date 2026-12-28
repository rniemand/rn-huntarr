using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Watch;

namespace RnHuntarr.Notify;

/// <summary>A Sonarr, Radarr or Lidarr history record with its title (<c>includeSeries</c>, <c>includeEpisode</c>, <c>includeMovie</c>, <c>includeArtist</c>, <c>includeAlbum</c>).</summary>
public sealed record MediaEvent(string? EventType = null, DateTimeOffset Date = default, int SeriesId = 0, int EpisodeId = 0, int MovieId = 0,
    MediaEventTitle? Series = null, MediaEventEpisode? Episode = null, MediaEventTitle? Movie = null, Dictionary<string, string?>? Data = null,
    int ArtistId = 0, int AlbumId = 0, int TrackId = 0, MediaEventArtist? Artist = null, MediaEventTitle? Album = null);
public sealed record MediaEventArtist(string? ArtistName);
public sealed record MediaEventTitle(string? Title, int Year = 0);
public sealed record MediaEventEpisode(int SeasonNumber, int EpisodeNumber, string? Title);

/// <summary>NOTIFY-12: an episode or movie that wasn't there before. Id: the episode's or movie's; GroupId: the show's or movie's.</summary>
public sealed record Arrival(int Id, int GroupId, string Title, int Season = 0, int Episode = 0, string? EpisodeTitle = null)
{
    public string Code => WatchEndpoints.Code(Season, Episode);
}

/// <summary>NOTIFY-19: an album with songs that weren't there before.</summary>
public sealed record AlbumArrival(int Id, int ArtistId, string Artist, string Title, int Songs);

/// <summary>
/// NOTIFY-12: "ready to watch", sent once a Sonarr or Radarr instance's imports have paused. NOTIFY-13: "new this week", at the
/// chosen day and hour. The imports are noted by <see cref="HistoryWatcher"/>; what they were is asked when a message is due.
/// </summary>
public sealed class MediaNotices(IServiceScopeFactory scopes, ArrClientFactory arr, NotifyRules rules, WebPush push, TitleAges ages, TimeProvider clock, BackgroundJobs jobs, ILogger<MediaNotices> log)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    /// <summary>A season arrives over several minutes: the message waits for a pause this long, but no longer than <see cref="Longest"/>.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(5), Longest = TimeSpan.FromMinutes(30);
    /// <summary>How long an app that can't be asked is tried again.</summary>
    public static readonly TimeSpan GiveUp = TimeSpan.FromHours(1);
    /// <summary>An upgrade deletes the old file, then imports the new one; copying a large file takes a while.</summary>
    public static readonly TimeSpan UpgradeTakes = TimeSpan.FromHours(1);
    /// <summary>How late the weekly message may still go out, when RnHuntarr was down at its hour.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromHours(24);
    private const int Listed = 10, WeeklyListed = 30, FailedListed = 5;

    private sealed class Pending(DateTimeOffset at)
    {
        public readonly DateTimeOffset First = at;
        public DateTimeOffset Last = at, From = DateTimeOffset.MaxValue;
        public readonly HashSet<int> Ids = [];
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, DateTimeOffset> _started = []; // imports from before the first look aren't news
    private readonly Dictionary<Guid, Pending> _pending = [];
    private readonly Dictionary<(Guid, int, DateTimeOffset), DateTimeOffset> _seen = []; // a look can be repeated → when it was noted
    private (int Day, int Hour)? _schedule;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await jobs.Run(BackgroundJobs.Notices, () => Check(ct), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogError(e, "Preparing the new-media notifications failed"); }
            try { await Task.Delay(Interval, clock, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Notes what an instance imported. Only remembers, so it can't hold up or fail the history look.</summary>
    public void Handle(Instance instance, List<HistoryEvent> events, DateTimeOffset now)
    {
        if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr or ArrApp.Lidarr) || !instance.Enabled) return;
        var music = instance.App == ArrApp.Lidarr;
        lock (_gate)
        {
            if (_started.TryAdd(instance.Id, now)) return;
            foreach (var old in _seen.Where(s => now - s.Value > HistoryWatcher.CatchUp).Select(s => s.Key).ToList()) _seen.Remove(old);
            foreach (var e in events.Where(e => e.EventType == (music ? "trackFileImported" : "downloadFolderImported") && e.Date >= _started[instance.Id]))
            {
                var id = music ? e.AlbumId : instance.App == ArrApp.Sonarr ? e.EpisodeId : e.MovieId;
                if (id <= 0 || !_seen.TryAdd((instance.Id, id, e.Date), now)) continue;
                if (!_pending.TryGetValue(instance.Id, out var p)) _pending[instance.Id] = p = new(now);
                p.Last = now;
                p.Ids.Add(id);
                if (e.Date < p.From) p.From = e.Date;
            }
        }
    }

    public async Task Check(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        await push.SendHeld(ct); // NOTIFY-22
        await SendReady(db, ct);
        await CloseReplaced(db, ct);
        await TellWaiting(scope.ServiceProvider, db, ct);
        await SharedLists.Tell(db, push, clock, ct); // NOTIFY-26
        await scope.ServiceProvider.GetRequiredService<Media.MovieNights>().SendReminders(db, push, ct); // MEDIA-99
        await SendWeekly(db, ct);
    }

    // ---- PROB-05

    /// <summary>How often the *arr is asked whether a file it looks for is there. Asked rather than read from its history, so an import while RnHuntarr was down counts too.</summary>
    public static readonly TimeSpan LookEvery = TimeSpan.FromMinutes(5);
    private DateTimeOffset _look;

    private async Task CloseReplaced(HuntarrDb db, CancellationToken ct)
    {
        if (clock.GetUtcNow() < _look) return;
        _look = clock.GetUtcNow() + LookEvery;
        var waiting = await db.ProblemReports.Where(p => p.SolvedAt == null && p.ReplacingSince != null).ToListAsync(ct);
        if (waiting.Count == 0) return;
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        foreach (var app in waiting.GroupBy(p => p.InstanceId))
        {
            if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == app.Key && i.Enabled && i.DeletedAt == null, ct) is not { } instance) continue;
            foreach (var item in app.GroupBy(p => p.ItemId))
                try
                {
                    var client = arr.Create(instance, settings);
                    if (instance.App == ArrApp.Radarr ? (await client.Get<RadarrMovieIn>($"movie/{item.Key}", ct)).HasFile : (await client.Get<SonarrEpisode>($"episode/{item.Key}", ct)).HasFile)
                        await Media.ProblemEndpoints.Solve(db, push, clock, [.. item], "It was replaced with another release.", null, ct);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    log.LogDebug("Couldn't ask whether {Title} has a file again: {Error}", item.First().Title, ArrErrors.Describe(e, instance.App));
                }
        }
    }

    // ---- REQ-30

    /// <summary>How long a request that was approved may take before whoever asked hears of it, and how often is looked.</summary>
    public static readonly TimeSpan WaitsLong = TimeSpan.FromDays(7), WaitingEvery = TimeSpan.FromHours(1);
    private DateTimeOffset _waiting;

    private async Task TellWaiting(IServiceProvider services, HuntarrDb db, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (now < _waiting) return;
        _waiting = now + WaitingEvery;
        var since = (now - WaitsLong).UtcDateTime;
        var due = await db.MediaRequests.Where(r => r.Approved == true && !r.Told && !r.Removed && r.WaitsSince < since).ToListAsync(ct);
        foreach (var mine in due.GroupBy(r => r.UserId))
        {
            if (await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == mine.Key, ct) is not { } user) continue;
            var (all, read) = await RequestEndpoints.All(true, Auth.For(user, services), db, arr, services.GetRequiredService<ArrCache>(), clock, ct);
            foreach (var r in mine.Where(r => read.Contains(r.InstanceId)))
            {
                if (all.Find(o => o.Id == r.Id) is not { } it) continue;
                if (!it.Ready && (it.Progress is not null || it.Release is not null)) { r.WaitsSince = now.UtcDateTime; continue; } // it is on its way, or not out yet: a week from now
                r.WaitsSince = null; // once
                if (!it.Ready) push.Send(PushKinds.Requests, r.UserId, $"{r.Title} isn't here yet", it.Wanted ? "It is still being looked for, and comes by itself once it is found." : "Nothing looks for it any more. Ask an admin if you still want it.", "/media/requests");
            }
        }
        await db.SaveChangesAsync(ct);
    }

    // ---- NOTIFY-12

    private async Task SendReady(HuntarrDb db, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        List<(Guid Id, Pending Batch)> due;
        lock (_gate)
        {
            due = [.. _pending.Where(p => now - p.Value.Last >= Pause || now - p.Value.First >= Longest).Select(p => (p.Key, p.Value))];
            foreach (var (id, _) in due) _pending.Remove(id); // what arrives from here on is the next message
        }
        if (due.Count == 0) return;
        var wanted = await Wanted(db, NotifyEvents.MediaReady, ct);
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        foreach (var (id, batch) in due)
        {
            if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.Enabled && i.DeletedAt == null, ct) is not { } instance) continue;
            var asked = await db.MediaRequests.Where(r => r.InstanceId == id && !r.Told && !r.Removed && r.Approved != false).ToListAsync(ct); // REQ-11
            var followed = await db.FollowedShows.AsNoTracking().Where(f => f.InstanceId == id).ToListAsync(ct); // NOTIFY-17
            var music = instance.App == ArrApp.Lidarr; // of which only those who follow or asked are told
            if ((!wanted || music) && asked.Count == 0 && followed.Count == 0) continue;
            List<Arrival> arrived = [];
            List<AlbumArrival> albums = [];
            try
            {
                if (music) albums = [.. (await Albums(instance, settings, batch.From, ct)).Where(a => batch.Ids.Contains(a.Id))];
                else arrived = [.. (await Arrived(instance, settings, batch.From, DateTimeOffset.MaxValue, ct)).Where(a => batch.Ids.Contains(a.Id))];
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                jobs.Problem(BackgroundJobs.Notices, $"{instance.Name}: {ArrErrors.Describe(e, instance.App)}");
                if (now - batch.First >= GiveUp)
                    log.LogWarning("Couldn't ask {Instance} what it imported, so no notification: {Error}", instance.Name, ArrErrors.Describe(e, instance.App));
                else lock (_gate) // again at the next check, with whatever arrived meanwhile
                {
                    if (_pending.TryGetValue(id, out var more))
                    {
                        batch.Ids.UnionWith(more.Ids);
                        batch.Last = more.Last;
                    }
                    _pending[id] = batch;
                }
                continue;
            }
            if (music)
            {
                await TellMusic(db, instance, settings, asked, followed.ToLookup(f => f.SeriesId, f => f.UserId), albums, ct);
                continue;
            }
            var told = await TellAskers(db, instance, settings, asked, arrived, ct);
            await TellFollowers(db, instance, settings, followed.Where(f => !told.Contains((f.UserId, f.SeriesId))).ToLookup(f => f.SeriesId, f => f.UserId), arrived, ct);
            if (wanted && Ready(instance, arrived) is { } m)
                await rules.Raise(NotifyEvents.MediaReady, NotifyLevel.Info, m.Title, m.Body, m.Page, new(instance.Id, instance.App.ToString().ToLowerInvariant(), instance.Name));
        }
    }

    /// <summary>REQ-11: tells whoever asked for something of this that it is ready: once, with the first of it.</summary>
    /// <returns>Who was told about which show or movie.</returns>
    private async Task<HashSet<(int User, int Id)>> TellAskers(HuntarrDb db, Instance instance, GeneralSettings settings, List<MediaRequest> asked, List<Arrival> arrived, CancellationToken ct)
    {
        var told = new HashSet<(int, int)>();
        if (asked.Count == 0) return told;
        var movies = instance.App == ArrApp.Radarr;
        foreach (var group in arrived.GroupBy(a => a.GroupId))
            try
            {
                var ids = await arr.Create(instance, settings).Get<Subtitles.MediaIds>($"{(movies ? "movie" : "series")}/{group.Key}", ct);
                foreach (var r in asked.Where(r => r.Key == (movies ? ids.TmdbId : ids.TvdbId) && (RequestEndpoints.Numbers(r.Seasons) is not { } seasons || group.Any(a => seasons.Contains(a.Season)))))
                {
                    r.Told = true;
                    told.Add((r.UserId, group.Key));
                    push.Send(PushKinds.Requests, r.UserId, $"{r.Title} is ready to watch", movies ? "You asked for it." : $"You asked for it. {Count(group.Count(), "episode")} so far.", $"/media/{(movies ? "movie" : "show")}/{instance.Id}/{group.Key}");
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogWarning("Couldn't tell who asked for {Title} that it is ready: {Error}", group.First().Title, ArrErrors.Describe(e, instance.App));
            }
        await db.SaveChangesAsync(ct);
        if (movies) // NOTIFY-20: they know now
            foreach (var (user, id) in told) await db.FollowedShows.Where(f => f.UserId == user && f.InstanceId == instance.Id && f.SeriesId == id).ExecuteDeleteAsync(ct);
        return told;
    }

    private sealed record AlbumIds(string? ForeignAlbumId, ArtistIds? Artist);
    private sealed record ArtistIds(string? ForeignArtistId);

    /// <summary>REQ-23, NOTIFY-19: tells whoever asked for the album or artist, once, and whoever follows the artist, of each new album.</summary>
    private async Task TellMusic(HuntarrDb db, Instance instance, GeneralSettings settings, List<MediaRequest> asked, ILookup<int, int> followers, List<AlbumArrival> albums, CancellationToken ct)
    {
        var there = (await db.Users.AsNoTracking().Select(u => u.Id).ToListAsync(ct)).ToHashSet();
        foreach (var album in albums)
        {
            var told = new HashSet<int>();
            var (title, songs, page) = ($"{album.Artist}: {album.Title} is ready to play", Count(album.Songs, "new song"), $"/media/music/{instance.Id}/{album.ArtistId}/{album.Id}");
            if (asked.Exists(r => !r.Told))
                try
                {
                    var ids = await arr.Create(instance, settings).Get<AlbumIds>($"album/{album.Id}", ct);
                    foreach (var r in asked.Where(r => !r.Told && (r.Mbid.Equals(ids.ForeignAlbumId, StringComparison.OrdinalIgnoreCase) || r.Mbid.Equals(ids.Artist?.ForeignArtistId, StringComparison.OrdinalIgnoreCase))))
                    {
                        r.Told = true;
                        if (told.Add(r.UserId)) push.Send(PushKinds.Requests, r.UserId, title, $"You asked for it. {songs}.", page);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    log.LogWarning("Couldn't tell who asked for {Title} that it is ready: {Error}", album.Title, ArrErrors.Describe(e, instance.App));
                }
            foreach (var user in followers[album.ArtistId].Where(u => there.Contains(u) && told.Add(u))) push.Send(PushKinds.Follows, user, title, $"{songs}.", page);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>NOTIFY-17, 20: tells whoever follows a show, or waits for a movie, what of it is ready now; a movie is ready once. An account with an age limit may have got it since.</summary>
    private async Task TellFollowers(HuntarrDb db, Instance instance, GeneralSettings settings, ILookup<int, int> followers, List<Arrival> arrived, CancellationToken ct)
    {
        foreach (var show in arrived.Where(a => followers.Contains(a.GroupId)).GroupBy(a => a.GroupId))
            try
            {
                var ids = followers[show.Key].ToList();
                var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, Limit = u.Role == UserRole.User ? u.MaxAge : null }).ToListAsync(ct);
                var client = arr.Create(instance, settings);
                var rating = !users.Exists(u => u.Limit is not null) ? null : instance.App == ArrApp.Radarr ? (await client.Get<RadarrMovieIn>($"movie/{show.Key}", ct)).Certification
                    : (await client.Get<SonarrSeries>($"series/{show.Key}", ct)).Certification;
                var age = users.Exists(u => u.Limit is not null) ? ages.Of(instance.Id, show.Key) : null;
                if (Ready(instance, [.. show]) is { } m)
                    foreach (var u in users.Where(u => AgeLimit.Allows(u.Limit, rating, age))) push.Send(PushKinds.Follows, u.Id, m.Title, m.Body, m.Page);
                if (instance.App == ArrApp.Radarr) await db.FollowedShows.Where(f => f.InstanceId == instance.Id && f.SeriesId == show.Key && ids.Contains(f.UserId)).ExecuteDeleteAsync(ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogWarning("Couldn't tell who follows {Title} about its new episodes: {Error}", show.First().Title, ArrErrors.Describe(e, instance.App));
            }
    }

    /// <summary>The message for what one instance imported; null when it was only upgrades.</summary>
    public static (string Title, string Body, string Page)? Ready(Instance instance, List<Arrival> arrived)
    {
        var movies = instance.App == ArrApp.Radarr;
        var groups = arrived.GroupBy(a => a.GroupId).Select(g => g.OrderBy(a => a.Season).ThenBy(a => a.Episode).ToList()).ToList();
        if (groups.Count == 0) return null;
        var by = $"Downloaded by {instance.Name}.";
        if (groups is not [var only])
            return (movies ? $"{groups.Count} movies are ready to watch" : $"{arrived.Count} episodes are ready to watch",
                Lines(groups.Select(g => g is [var one] && !movies ? $"{one.Title} {Named(one)}" : Line(g)), Listed), "/media");
        var page = $"/media/{(movies ? "movie" : "show")}/{instance.Id}/{only[0].GroupId}";
        if (movies) return ($"{only[0].Title} is ready to watch", by, page);
        return only is [var e]
            ? ($"{e.Title} {e.Code} is ready to watch", string.IsNullOrWhiteSpace(e.EpisodeTitle) ? by : e.EpisodeTitle, page)
            : ($"{only[0].Title}: {only.Count} episodes are ready to watch", Lines(only.Select(Named), Listed), page);
    }

    private static string Named(Arrival a) => string.IsNullOrWhiteSpace(a.EpisodeTitle) ? a.Code : $"{a.Code}: {a.EpisodeTitle}";
    private static string Line(List<Arrival> group) => group[0].Episode == 0 && group[0].Season == 0 ? group[0].Title : $"{group[0].Title}: {Count(group.Count, "episode")}";
    private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
    private static string Lines(IEnumerable<string> all, int most)
    {
        var lines = all.ToList();
        return string.Join("\n", lines.Count <= most ? lines : [.. lines.Take(most), $"and {lines.Count - most} more"]);
    }

    // ---- NOTIFY-13

    private async Task SendWeekly(HuntarrDb db, CancellationToken ct)
    {
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        var now = clock.GetUtcNow();
        var due = LastDue(now, settings.WeeklySummaryDay, settings.WeeklySummaryHour, clock.LocalTimeZone);
        var moved = _schedule is { } was && was != (settings.WeeklySummaryDay, settings.WeeklySummaryHour);
        _schedule = (settings.WeeklySummaryDay, settings.WeeklySummaryHour);
        if (now - due >= Late || settings.WeeklySummaryAt is { } sent && DateTime.SpecifyKind(sent, DateTimeKind.Utc) >= due.UtcDateTime) return;
        // Moved to an hour that has just passed: the first one is next week's.
        if (moved || !await Wanted(db, NotifyEvents.WeeklySummary, ct)) { await Done(); return; }

        List<string> movies = [], silent = [];
        List<(string Show, int Count)> shows = [];
        foreach (var i in await db.Instances.AsNoTracking().Where(i => (i.App == ArrApp.Sonarr || i.App == ArrApp.Radarr) && i.Enabled
                     && i.DeletedAt == null && i.ApiUrl != "" && i.ApiKey != "").OrderBy(i => i.Name).ToListAsync(ct))
            try
            {
                var arrived = await Arrived(i, settings, due.AddDays(-7), due, ct);
                if (i.App == ArrApp.Radarr) movies.AddRange(arrived.Select(a => a.Title));
                else shows.AddRange(arrived.GroupBy(a => a.GroupId).Select(g => (g.First().Title, g.Count())));
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                if (now - due < GiveUp) return; // again at the next check
                log.LogWarning("The weekly summary leaves out {Instance}: {Error}", i.Name, ArrErrors.Describe(e, i.App));
                silent.Add(i.Name);
            }
        await Done(); // first, so a failure below can't send it every minute
        movies = [.. movies.Distinct().Order(StringComparer.CurrentCultureIgnoreCase)];
        var episodes = shows.Sum(s => s.Count);
        var hunting = await Hunted(db, due.AddDays(-7).UtcDateTime, due.UtcDateTime, ct);
        if (movies.Count + episodes == 0 && hunting is null) return;
        string[] counts = [.. episodes > 0 ? [Count(episodes, "episode")] : Array.Empty<string>(), .. movies.Count > 0 ? [Count(movies.Count, "movie")] : Array.Empty<string>()];
        var body = Lines([.. movies, .. shows.OrderBy(s => s.Show, StringComparer.CurrentCultureIgnoreCase).Select(s => $"{s.Show}: {Count(s.Count, "episode")}")], WeeklyListed);
        if (silent.Count > 0) body += $"\nWithout {string.Join(", ", silent)}, which couldn't be reached.";
        if (hunting is not null) body += $"\n\n{hunting}";
        await rules.Raise(NotifyEvents.WeeklySummary, NotifyLevel.Info,
            counts.Length == 0 ? "Nothing new this week" : $"New this week: {string.Join(", ", counts)}", body.Trim(), counts.Length == 0 ? "/history" : "/media");

        Task Done() => db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.WeeklySummaryAt, now.UtcDateTime), ct);
    }

    /// <summary>NOTIFY-14: what the hunts of every app searched for in this time and what came of it (HIST-10/11); null when they didn't search.</summary>
    private static async Task<string?> Hunted(HuntarrDb db, DateTime from, DateTime to, CancellationToken ct)
    {
        var rows = await db.History.AsNoTracking().Where(h => h.Timestamp >= from && h.Timestamp < to && (h.Operation == "missing" || h.Operation == "upgrade"))
            .OrderByDescending(h => h.Timestamp).Select(h => new { h.Operation, h.DisplayName, Imported = h.ImportedAt != null, Failed = h.FailedAt != null }).ToListAsync(ct);
        if (rows.Count == 0) return null;
        var text = "Hunting: " + string.Join(", ", new[] { (Op: "missing", For: "missing items"), (Op: "upgrade", For: "upgrades") }
            .Select(o => (o.For, Rows: rows.Where(r => r.Operation == o.Op).ToList())).Where(o => o.Rows.Count > 0)
            .Select(o => $"{o.Rows.Count} {(o.Rows.Count == 1 ? "search" : "searches")} for {o.For} ({o.Rows.Count(r => r.Imported)} imported)")) + ".";
        var failed = rows.Where(r => r.Failed && !r.Imported).Select(r => r.DisplayName).Distinct().ToList();
        if (failed.Count > 0)
            text += $"\nFailed downloads: {string.Join(", ", failed.Take(FailedListed))}{(failed.Count > FailedListed ? $" and {failed.Count - FailedListed} more" : "")}.";
        return text;
    }

    /// <summary>The latest time, up to now, that it was this day and hour here.</summary>
    public static DateTimeOffset LastDue(DateTimeOffset now, int day, int hour, TimeZoneInfo zone)
    {
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var date = today.AddDays(-(((int)today.DayOfWeek - day + 7) % 7));
        var due = At(date);
        return due <= now ? due : At(date.AddDays(-7));

        DateTimeOffset At(DateTime d)
        {
            var local = d.AddHours(hour);
            return new(local, zone.GetUtcOffset(local));
        }
    }

    // ---- what arrived

    private static async Task<bool> Wanted(HuntarrDb db, string ev, CancellationToken ct) =>
        (await db.NotificationTargets.AsNoTracking().Where(t => t.Enabled).ToListAsync(ct)).Any(t => t.Events.Contains(ev));

    private async Task<List<Arrival>> Arrived(Instance instance, GeneralSettings settings, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var include = instance.App == ArrApp.Sonarr ? "includeSeries=true&includeEpisode=true" : "includeMovie=true";
        var since = Uri.EscapeDataString((from - UpgradeTakes).UtcDateTime.ToString("o"));
        return New(await arr.Create(instance, settings).Get<List<MediaEvent>>($"history/since?date={since}&{include}", ct), from, to);
    }

    private async Task<List<AlbumArrival>> Albums(Instance instance, GeneralSettings settings, DateTimeOffset from, CancellationToken ct) =>
        NewAlbums(await arr.Create(instance, settings).Get<List<MediaEvent>>($"history/since?date={Uri.EscapeDataString((from - UpgradeTakes).UtcDateTime.ToString("o"))}&includeArtist=true&includeAlbum=true", ct), from);

    /// <summary>NOTIFY-19: the albums with songs imported since then, by the same rules.</summary>
    public static List<AlbumArrival> NewAlbums(List<MediaEvent> events, DateTimeOffset from) =>
        [.. events.Where(e => e.TrackId > 0 && e.AlbumId > 0).GroupBy(e => e.TrackId).Select(g => Fresh([.. g], "trackFileImported", from, DateTimeOffset.MaxValue)).OfType<MediaEvent>()
            .GroupBy(e => e.AlbumId).Select(g => new AlbumArrival(g.Key, g.First().ArtistId, g.First().Artist?.ArtistName ?? "An artist", g.First().Album?.Title ?? "an album", g.Count()))];

    /// <summary>The episodes or movies imported from <paramref name="from"/> until <paramref name="to"/>, each once, without those that
    /// only replaced a file (an upgrade) or whose file was deleted again.</summary>
    public static List<Arrival> New(List<MediaEvent> events, DateTimeOffset from, DateTimeOffset to)
    {
        var arrived = new List<Arrival>();
        foreach (var item in events.GroupBy(e => e.EpisodeId > 0 ? e.EpisodeId : e.MovieId).Where(g => g.Key > 0))
        {
            if (Fresh([.. item], "downloadFolderImported", from, to) is not { } e) continue;
            arrived.Add(e.EpisodeId > 0
                ? new(item.Key, e.SeriesId, e.Series?.Title ?? "A show", e.Episode?.SeasonNumber ?? 0, e.Episode?.EpisodeNumber ?? 0, e.Episode?.Title)
                : new(item.Key, e.MovieId, e.Movie is { Title: { } t } m ? m.Year > 0 ? $"{t} ({m.Year})" : t : "A movie"));
        }
        return arrived;
    }

    /// <summary>One item's last import in that time, unless it replaced a file, or its file was deleted again.</summary>
    private static MediaEvent? Fresh(List<MediaEvent> item, string import, DateTimeOffset from, DateTimeOffset to)
    {
        var deleted = item.Where(e => e.EventType is "episodeFileDeleted" or "movieFileDeleted" or "trackFileDeleted").ToList();
        var upgraded = deleted.Where(IsUpgrade).ToList();
        var imports = item.Where(e => e.EventType == import).ToList();
        var fresh = imports.Where(i => i.Date >= from && i.Date < to && !upgraded.Any(d => d.Date <= i.Date && i.Date - d.Date <= UpgradeTakes)).ToList();
        return fresh.Count == 0 || deleted.Except(upgraded).Any(d => d.Date > imports.Max(i => i.Date)) ? null : fresh.MaxBy(i => i.Date);

        static bool IsUpgrade(MediaEvent e) => e.Data?.Any(d => d.Key.Equals("reason", StringComparison.OrdinalIgnoreCase)
            && "upgrade".Equals(d.Value, StringComparison.OrdinalIgnoreCase)) == true;
    }
}
