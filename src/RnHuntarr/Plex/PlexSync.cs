using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Watch;

namespace RnHuntarr.Plex;

/// <summary>PLEX-03..06: every few minutes, and when the settings change, copies what each chosen Plex account watched to its RnHuntarr account.</summary>
public sealed class PlexSync(IServiceScopeFactory scopes, PlexApi api, ArrClientFactory arr, ArrCache cache, IConfiguration config, TimeProvider clock,
    ILogger<PlexSync> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    public sealed record State(bool Syncing, DateTimeOffset? SyncedAt, string? Error);
    private sealed record ArrTitle(int Id, int TmdbId, int TvdbId);

    private readonly SemaphoreSlim _wake = new(0);
    private string? _logged;

    public State Status { get; private set; } = new(false, null, null);

    public void Wake() => _wake.Release();

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // As HEALTH_BACKGROUND: the test host turns this off, so its fake servers see no unasked calls.
        if (!config.GetValue("PLEX_BACKGROUND", true)) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Sync(ct);
                await _wake.WaitAsync(Interval, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        }
    }

    public async Task Sync(CancellationToken ct)
    {
        var errors = new List<string>();
        var ran = false;
        Status = Status with { Syncing = true };
        try { ran = await Run(errors, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogDebug(e, "Plex sync failed");
            errors.Add(PlexApi.Describe(e));
        }
        finally
        {
            var error = errors.Count > 0 ? string.Join(" ", errors.Distinct()) : null;
            Status = new(false, ran && error is null ? clock.GetUtcNow() : Status.SyncedAt, error);
            if (error is not null && error != _logged) log.LogWarning("Syncing from Plex: {Error}", error); // once per problem, not every time
            _logged = error;
        }
    }

    /// <summary>False when there is nothing to sync.</summary>
    private async Task<bool> Run(List<string> errors, CancellationToken ct)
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
                if (plays.Count == 0) continue;
                titles ??= await MediaEndpoints.Every<List<ArrTitle>>(db, arr, ct, async (i, _, client) =>
                    ([], await client.Get<List<ArrTitle>>(i.App == ArrApp.Radarr ? "movie" : "series", ct)));
                await Save(db, account, plays, titles, general, errors, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogDebug(e, "Syncing Plex account {Account} failed", account.AccountId);
                db.ChangeTracker.Clear();
                errors.Add(PlexApi.Describe(e));
            }
        return true;
    }

    private async Task Save(HuntarrDb db, PlexAccount account, List<PlexPlay> plays, MediaEndpoints.Read<List<ArrTitle>>[] titles, GeneralSettings general,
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
            foreach (var (play, instance, series, item) in found.OrderBy(f => f.Play.At))
            {
                var at = DateTimeOffset.FromUnixTimeSeconds(play.At).UtcDateTime;
                if (!rows.TryGetValue((instance, item), out var row))
                    db.WatchProgress.Add(rows[(instance, item)] = row = new() { UserId = account.UserId, InstanceId = instance, ItemId = item, SeriesId = series });
                row.Watched |= play.Watched;
                if (row.UpdatedAt >= at) continue; // PLEX-04: played here since
                (row.Position, row.Duration, row.UpdatedAt, row.Hidden) = (play.Position, play.Duration, at, false);
            }
            await db.SaveChangesAsync(ct);
        }
        try { await Write(); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); await Write(); } // the player saved its place in between
        db.ChangeTracker.Clear();

        // Until every instance answered, the same plays are read again. Not if the account was given to someone else meanwhile.
        if (complete)
        {
            var last = plays[^1].At;
            await db.PlexAccounts.Where(a => a.AccountId == account.AccountId && a.UserId == account.UserId)
                .ExecuteUpdateAsync(u => u.SetProperty(a => a.SyncedTo, last), ct);
            var missing = plays.Where(p => !matched.Contains(p)).Select(p => p.Title).Distinct().Order().ToList();
            log.LogInformation("Synced {Count} plays from Plex account {Account}; {Missing} titles aren't in Sonarr or Radarr{Titles}", matched.Count, account.AccountId,
                missing.Count, missing.Count == 0 ? "" : $": {string.Join(", ", missing.Take(50))}{(missing.Count > 50 ? ", …" : "")}");
        }
    }
}
