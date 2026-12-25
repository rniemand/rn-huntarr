using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Watch;

namespace RnHuntarr.Plex;

/// <summary>PLEX-03..08: every few minutes, and when the settings change, copies what each chosen Plex account watched to its RnHuntarr account,
/// and for those that want it the plays made here to Plex.</summary>
public sealed class PlexSync(IServiceScopeFactory scopes, PlexApi api, ArrClientFactory arr, ArrCache cache, PlexArt art, IConfiguration config, TimeProvider clock,
    BackgroundJobs jobs, ILogger<PlexSync> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    /// <summary>Details: PLEX-13, one line per thing that failed in the last sync.</summary>
    public sealed record State(bool Syncing, DateTimeOffset? SyncedAt, string? Error, IReadOnlyList<string> Details);
    private sealed record ArrTitle(int Id, int TmdbId, int TvdbId);

    private readonly SemaphoreSlim _wake = new(0);

    public State Status { get; private set; } = new(false, null, null, []);

    public void Wake() => _wake.Release();

    /// <summary>PLEX-12: Sync now. Says it's syncing at once; a second press while one waits adds nothing.</summary>
    public State SyncNow()
    {
        Status = Status with { Syncing = true };
        if (_wake.CurrentCount == 0) _wake.Release();
        return Status;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // As HEALTH_BACKGROUND: the test host turns this off, so its fake servers see no unasked calls.
        if (!config.GetValue("PLEX_BACKGROUND", true)) return;
        var changed = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await jobs.Run(BackgroundJobs.Plex, async () =>
                {
                    await art.Refresh(changed, ct); // PLEX-09
                    await Sync(ct);
                }, ct);
                changed = await _wake.WaitAsync(Interval, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        }
    }

    public async Task Sync(CancellationToken ct)
    {
        using var logScope = log.BeginAppScope(Logging.Plex);
        var (errors, details) = (new List<string>(), new List<string>());
        var ran = false;
        Status = Status with { Syncing = true };
        try { ran = await Run(errors, details, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogDebug(e, "Plex sync failed");
            errors.Add(PlexApi.Describe(e));
            details.Add(PlexApi.Detail(e));
        }
        finally
        {
            var error = errors.Count > 0 ? string.Join(" ", errors.Distinct()) : null;
            Status = new(false, ran && error is null ? clock.GetUtcNow() : Status.SyncedAt, error, details);
            if (error is not null) jobs.Problem(BackgroundJobs.Plex, error);
            if (error is not null) log.LogWarning("Syncing from Plex failed: {Error}{Details}", error, string.Concat(details.Select(d => $"\n  {d}"))); // each time: PLEX-13
        }
    }

    /// <summary>False when there is nothing to sync.</summary>
    private async Task<bool> Run(List<string> errors, List<string> details, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var plex = await db.PlexSettings.AsNoTracking().SingleAsync(ct);
        var accounts = await db.PlexAccounts.AsNoTracking().ToListAsync(ct);
        if (!plex.Enabled || plex.ApiUrl.Length == 0 || !plex.HasApiKey || accounts.Count == 0) return false;
        var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);

        var tokens = new Dictionary<long, string> { [PlexApi.Owner] = plex.ApiKey };
        if (accounts.Any(a => a.AccountId != PlexApi.Owner))
            try
            {
                foreach (var user in await api.GetShared(plex, await api.GetServer(plex, general, ct), general, ct)) tokens[user.Id] = user.Token;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                errors.Add($"The other accounts couldn't be read: {PlexApi.Describe(e)}"); // the owner's can still sync
                details.Add($"Reading who else uses the server: {PlexApi.Detail(e)}");
                accounts.RemoveAll(a => a.AccountId != PlexApi.Owner);
            }

        MediaEndpoints.Read<List<ArrTitle>>[]? titles = null; // only read when there is something new
        foreach (var account in accounts)
            try
            {
                if (!tokens.TryGetValue(account.AccountId, out var token))
                {
                    errors.Add($"Plex account {account.AccountId} no longer has access to the server.");
                    continue;
                }
                var plays = await api.GetPlays(plex, token, account.SyncedTo, general, ct);
                if (plays.Count > 0)
                {
                    var sent = await db.PlexSent.AsNoTracking().Where(s => s.AccountId == account.AccountId).ToDictionaryAsync(s => s.Key, s => s.At, ct);
                    var own = plays.Where(p => !sent.TryGetValue(p.Key, out var at) || p.At > at).ToList(); // PLEX-08
                    await Save(db, account, own, plays[^1].At, own.Count > 0 ? await Titles() : [], general, errors, ct);
                }
                if (account.SendFrom is { } from) await SendPlays(db, plex, account, token, from, Titles, general, errors, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogDebug(e, "Syncing Plex account {Account} failed", account.AccountId);
                db.ChangeTracker.Clear();
                errors.Add(PlexApi.Describe(e));
                details.Add($"Plex account {account.AccountId}: {PlexApi.Detail(e)}");
            }
        return true;

        async Task<MediaEndpoints.Read<List<ArrTitle>>[]> Titles() => titles ??= await MediaEndpoints.Every<List<ArrTitle>>(db, arr, ct, async (i, _, client) =>
            ([], await client.Get<List<ArrTitle>>(i.App == ArrApp.Radarr ? "movie" : "series", ct)));
    }

    private async Task Save(HuntarrDb db, PlexAccount account, List<PlexPlay> plays, long last, MediaEndpoints.Read<List<ArrTitle>>[] titles, GeneralSettings general,
        List<string> errors, CancellationToken ct)
    {
        var complete = true;
        void Unread(string what, string why)
        {
            complete = false;
            errors.Add($"{what} couldn't be read: {why}");
        }

        var found = new List<(PlexPlay Play, Guid Instance, int Series, int Item)>();
        var matched = new HashSet<PlexPlay>(ReferenceEqualityComparer.Instance);
        foreach (var read in titles)
        {
            if (read.Error is not null) { Unread(read.Instance.Name, read.Error); continue; }
            var movies = read.Instance.App == ArrApp.Radarr;
            var ids = read.Value!.Where(t => (movies ? t.TmdbId : t.TvdbId) > 0).ToLookup(t => movies ? t.TmdbId : t.TvdbId, t => t.Id);
            var here = plays.Where(p => p.Movie == movies && p.Id is not null).SelectMany(p => ids[p.Id!.Value], (p, id) => (Play: p, Id: id));
            if (movies)
                foreach (var (play, id) in here) Add(play, 0, id);
            else
            {
                var client = arr.Create(read.Instance, general);
                foreach (var show in here.GroupBy(x => x.Id, x => x.Play))
                    try
                    {
                        var episodes = await WatchEndpoints.Show(cache, read.Instance, client, show.Key, null, ct);
                        foreach (var play in show)
                            if (episodes.Find(e => e.SeasonNumber == play.Season && e.EpisodeNumber == play.Episode) is { } episode)
                                foreach (var item in WatchEndpoints.Items(episodes, episode).Ids) Add(play, show.Key, item); // as the player: all in its file
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested) { Unread($"{show.First().Title} in {read.Instance.Name}", ArrErrors.Describe(e, ArrApp.Sonarr)); }
            }

            void Add(PlexPlay play, int series, int item)
            {
                matched.Add(play);
                found.Add((play, read.Instance.Id, series, item));
            }
        }

        async Task Write()
        {
            var rows = await db.WatchProgress.Where(p => p.UserId == account.UserId).ToDictionaryAsync(p => (p.InstanceId, p.ItemId), ct);
            var past = (await db.PastViewings.Where(v => v.UserId == account.UserId).Select(v => new { v.InstanceId, v.ItemId, v.At }).ToListAsync(ct)).Select(v => (v.InstanceId, v.ItemId, v.At)).ToHashSet();
            foreach (var (play, instance, series, item) in found.OrderBy(f => f.Play.At))
            {
                var at = DateTimeOffset.FromUnixTimeSeconds(play.At).UtcDateTime;
                if (!rows.TryGetValue((instance, item), out var row))
                    db.WatchProgress.Add(rows[(instance, item)] = row = new() { UserId = account.UserId, InstanceId = instance, ItemId = item, SeriesId = series });
                if (row.UpdatedAt < at && Rewatch.Keep(db, row, at)) past.Add((instance, item, row.UpdatedAt)); // WATCH-56
                row.Watched |= play.Watched;
                if (row.UpdatedAt >= at) // PLEX-04: played here since
                {
                    if (play.Watched && row.UpdatedAt - at > Rewatch.Gap && past.Add((instance, item, at)))
                        db.PastViewings.Add(new() { UserId = account.UserId, InstanceId = instance, ItemId = item, SeriesId = series, Duration = play.Duration, At = at });
                    continue;
                }
                (row.Position, row.Duration, row.UpdatedAt, row.PlexAt, row.Hidden) = (row.Watched && !play.Watched ? Math.Max(play.Position, Rewatch.Begun) : play.Position, play.Duration, at, at, false);
            }
            await db.SaveChangesAsync(ct);
        }
        try { await Write(); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); await Write(); } // the player saved its place in between
        db.ChangeTracker.Clear();

        // Until every instance answered, the same plays are read again. Not if the account was given to someone else meanwhile.
        if (complete)
        {
            await db.PlexAccounts.Where(a => a.AccountId == account.AccountId && a.UserId == account.UserId)
                .ExecuteUpdateAsync(u => u.SetProperty(a => a.SyncedTo, last), ct);
            await db.PlexSent.Where(s => s.AccountId == account.AccountId && s.At <= last).ExecuteDeleteAsync(ct); // never read again
            if (plays.Count == 0) return;
            var missing = plays.Where(p => !matched.Contains(p)).Select(p => p.Title).Distinct().Order().ToList();
            log.LogInformation("Synced {Count} plays from Plex account {Account}; {Missing} titles aren't in Sonarr or Radarr{Titles}", matched.Count, account.AccountId,
                missing.Count, missing.Count == 0 ? "" : $": {string.Join(", ", missing.Take(50))}{(missing.Count > 50 ? ", …" : "")}");
        }
    }

    /// <summary>PLEX-07: what was played or marked as watched here since <paramref name="from"/> and Plex doesn't know yet.</summary>
    private async Task SendPlays(HuntarrDb db, PlexSettings plex, PlexAccount account, string token, DateTime from, Func<Task<MediaEndpoints.Read<List<ArrTitle>>[]>> titles,
        GeneralSettings general, List<string> errors, CancellationToken ct)
    {
        var rows = await db.WatchProgress.AsNoTracking().Where(p => p.UserId == account.UserId && p.UpdatedAt > from && (p.PlexAt == null || p.PlexAt != p.UpdatedAt)
            && db.Instances.Any(i => i.Id == p.InstanceId && i.Enabled && i.DeletedAt == null)).OrderBy(p => p.UpdatedAt).ToListAsync(ct);
        if (rows.Count == 0) return;

        var reads = (await titles()).ToDictionary(r => r.Instance.Id);
        var library = new Dictionary<bool, List<PlexItem>>(); // movies, shows
        var leaves = new Dictionary<long, List<PlexItem>>(); // a Plex show's episodes
        var (sent, unknown) = (0, 0);
        foreach (var row in rows)
        {
            if (!reads.TryGetValue(row.InstanceId, out var read)) continue;
            if (read.Error is not null) { errors.Add($"{read.Instance.Name} couldn't be read: {read.Error}"); continue; } // sent once it answers
            var movie = read.Instance.App == ArrApp.Radarr;
            var title = read.Value!.Find(t => t.Id == (movie ? row.ItemId : row.SeriesId));
            var id = (movie ? title?.TmdbId : title?.TvdbId) ?? 0;
            if (!library.TryGetValue(movie, out var all)) library[movie] = all = await api.GetTitles(plex, token, movie, general, ct);
            var items = id > 0 ? all.Where(t => t.Id == id).ToList() : [];
            if (!movie && items.Count > 0)
            {
                List<SonarrEpisode> episodes;
                try { episodes = await WatchEndpoints.Show(cache, read.Instance, arr.Create(read.Instance, general), row.SeriesId, null, ct); }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    errors.Add($"A show in {read.Instance.Name} couldn't be read: {ArrErrors.Describe(e, ArrApp.Sonarr)}");
                    continue;
                }
                var episode = episodes.Find(e => e.Id == row.ItemId);
                var shows = items;
                items = [];
                foreach (var show in shows)
                {
                    if (!leaves.TryGetValue(show.Key, out var inside)) leaves[show.Key] = inside = await api.GetEpisodes(plex, token, show.Key, general, ct);
                    items.AddRange(inside.Where(e => e.Season == episode?.SeasonNumber && e.Episode == episode.EpisodeNumber));
                }
            }
            if (items.Count == 0) unknown++;

            var finished = row is { Watched: true, Position: 0 };
            var begun = WatchPlan.StartAt(row.Position, row.Duration) > 0;
            foreach (var item in items)
            {
                if (item.At >= new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)).ToUnixTimeSeconds()) continue; // played there since
                if (!begun && !(finished && !item.Watched)) continue; // Plex counts every mark as another play
                var at = await api.SendPlay(plex, token, item.Key, finished ? null : row.Position, general, ct);
                await db.PlexSent.Where(s => s.AccountId == account.AccountId && s.Key == item.Key).ExecuteDeleteAsync(ct);
                db.PlexSent.Add(new() { AccountId = account.AccountId, Key = item.Key, At = at });
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                sent++;
            }
            // a play saved meanwhile has a later UpdatedAt, so it is still sent
            await db.WatchProgress.Where(p => p.Id == row.Id).ExecuteUpdateAsync(u => u.SetProperty(p => p.PlexAt, row.UpdatedAt), ct);
        }
        if (sent + unknown > 0) log.LogInformation("Sent {Sent} plays to Plex account {Account}; {Unknown} aren't in its libraries", sent, account.AccountId, unknown);
    }
}
