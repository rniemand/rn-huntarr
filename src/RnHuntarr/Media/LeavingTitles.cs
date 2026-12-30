using System.Net;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Notify;

namespace RnHuntarr.Media;

public sealed record LeaveBody(int? Days);

/// <summary>CLEAN-08..10: titles with a date on which they are deleted. Until then everyone sees them on Home, and anyone can keep one.</summary>
public sealed class LeavingTitles(IServiceScopeFactory scopes, ArrClientFactory arr, ArrCache cache, WebPush push, TitleAges ages, Health.HealthMonitor health, TimeProvider clock, BackgroundJobs jobs, ILogger<LeavingTitles> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);
    /// <summary>The apps and their first look at the libraries come first after a start.</summary>
    private static readonly TimeSpan After = TimeSpan.FromMinutes(5);
    public const int MaxDays = 90;
    /// <summary>CLEAN-11: how long before the day people hear of it.</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromDays(3);

    /// <summary>Those that will really go: not kept, on anyone's list or a favourite, nor played by anyone since the date was set (CLEAN-09).</summary>
    public static IQueryable<LeavingTitle> Going(HuntarrDb db) => db.LeavingTitles.AsNoTracking().Where(l =>
        !db.CleanupKeeps.Any(k => k.InstanceId == l.InstanceId && k.ItemId == l.ItemId)
        && !db.MediaList.Any(m => m.InstanceId == l.InstanceId && m.ItemId == l.ItemId)
        && !db.NamedListItems.Any(m => m.InstanceId == l.InstanceId && m.ItemId == l.ItemId)
        && !db.FavoriteMovies.Any(f => f.InstanceId == l.InstanceId && f.MovieId == l.ItemId)
        && !db.WatchProgress.Any(p => p.InstanceId == l.InstanceId && (l.App == ArrApp.Radarr ? p.ItemId : p.SeriesId) == l.ItemId && p.UpdatedAt > l.CreatedAt)
        && !db.PastViewings.Any(v => v.InstanceId == l.InstanceId && (l.App == ArrApp.Radarr ? v.ItemId : v.SeriesId) == l.ItemId && v.At > l.CreatedAt)); // WATCH-56: started over since

    public static void MapLeavingEndpoints(IEndpointRouteBuilder app)
    {
        app.MapPut("/api/cleanup/{id:guid}/{itemId:int}/leaving", (Guid id, int itemId, LeaveBody body, HuntarrDb db, ArrClientFactory arr, TimeProvider clock, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, i) =>
            {
                if (i.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                if (body.Days is not (>= 1 and <= MaxDays)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["days"] = [$"From 1 to {MaxDays}."] });
                var title = await Title(client, i.App, itemId, ct);
                var now = clock.GetUtcNow().UtcDateTime;
                await db.LeavingTitles.Where(l => l.InstanceId == id && l.ItemId == itemId).ExecuteDeleteAsync(ct);
                db.LeavingTitles.Add(new() { InstanceId = id, App = i.App, ItemId = itemId, Title = title, CreatedAt = now, LeavesOn = now.AddDays(body.Days.Value) });
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException) when (db.LeavingTitles.AsNoTracking().Any(l => l.InstanceId == id && l.ItemId == itemId)) { return Results.NoContent(); } // pressed twice
                if (await Going(db).AnyAsync(l => l.InstanceId == id && l.ItemId == itemId, ct)) return Results.NoContent();
                await db.LeavingTitles.Where(l => l.InstanceId == id && l.ItemId == itemId).ExecuteDeleteAsync(ct);
                return Results.Json(new { error = $"{title} stays: it is kept, a favourite or on someone's list." }, statusCode: StatusCodes.Status409Conflict);
            }));
        app.MapDelete("/api/cleanup/{id:guid}/{itemId:int}/leaving", async (Guid id, int itemId, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            if (await db.LeavingTitles.AnyAsync(l => l.InstanceId == id && l.ItemId == itemId && l.Auto, ct)) await Keep(db, id, itemId, LikeEndpoints.UserId(ctx), clock, ct); // CLEAN-12: else it is back at the next pass
            else await db.LeavingTitles.Where(l => l.InstanceId == id && l.ItemId == itemId).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        // Open to everyone.
        app.MapGet("/api/media/{id:guid}/leaving/{itemId:int}", async (Guid id, int itemId, HuntarrDb db, CancellationToken ct) =>
            Results.Ok(new { LeavesOn = await Going(db).Where(l => l.InstanceId == id && l.ItemId == itemId).Select(l => (DateTime?)l.LeavesOn).SingleOrDefaultAsync(ct) }));
        app.MapPost("/api/media/{id:guid}/leaving/{itemId:int}/keep", async (Guid id, int itemId, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            if (!await db.LeavingTitles.AnyAsync(l => l.InstanceId == id && l.ItemId == itemId, ct)) // else a user could keep anything for good
                return await db.CleanupKeeps.AnyAsync(k => k.InstanceId == id && k.ItemId == itemId, ct) ? Results.NoContent()
                    : Results.Json(new { error = "This title isn't leaving any more." }, statusCode: StatusCodes.Status404NotFound);
            await Keep(db, id, itemId, LikeEndpoints.UserId(ctx), clock, ct);
            return Results.NoContent();
        });
    }

    /// <summary>CLEAN-05: not suggested, and not deleted on a date, from now on.</summary>
    public static async Task Keep(HuntarrDb db, Guid id, int itemId, int user, TimeProvider clock, CancellationToken ct)
    {
        if (!await db.CleanupKeeps.AnyAsync(k => k.InstanceId == id && k.ItemId == itemId, ct))
        {
            db.CleanupKeeps.Add(new() { InstanceId = id, ItemId = itemId, CreatedAt = clock.GetUtcNow().UtcDateTime, KeptBy = user });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) when (db.CleanupKeeps.AsNoTracking().Any(k => k.InstanceId == id && k.ItemId == itemId)) { } // pressed twice
        }
        await db.LeavingTitles.Where(l => l.InstanceId == id && l.ItemId == itemId).ExecuteDeleteAsync(ct);
    }

    private static async Task<string> Title(ArrClient client, ArrApp app, int id, CancellationToken ct) => app == ArrApp.Radarr
        ? (await client.Get<RadarrMovieIn>($"movie/{id}", ct)).Title : (await client.Get<SonarrSeriesTitle>($"series/{id}", ct)).Title ?? "";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await jobs.Wait(BackgroundJobs.Leaving, After, ct);
            while (true)
            {
                try { await jobs.Run(BackgroundJobs.Leaving, () => Pass(ct), ct); }
                catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Deleting titles whose day has come failed; trying again later"); }
                await jobs.Wait(BackgroundJobs.Leaving, Interval, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>CLEAN-11: a message to who is partway through a title that leaves soon, or follows it: once for each.</summary>
    private async Task Tell(HuntarrDb db, DateTime now, CancellationToken ct)
    {
        var until = now + Ahead;
        var soon = await Going(db).Where(l => !l.Told && l.LeavesOn > now && l.LeavesOn <= until).ToListAsync(ct);
        if (soon.Count == 0) return;
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        foreach (var l in soon)
        {
            if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == l.InstanceId && i.Enabled && i.DeletedAt == null, ct) is not { } instance) continue;
            try
            {
                var (client, movie) = (arr.Create(instance, settings), l.App == ArrApp.Radarr);
                var played = await db.WatchProgress.AsNoTracking().Where(p => p.InstanceId == l.InstanceId && (movie ? p.ItemId : p.SeriesId) == l.ItemId).ToListAsync(ct);
                HashSet<int> who;
                string? rating;
                if (movie)
                {
                    who = [.. played.Where(p => p.Position > 0 && !p.Watched).Select(p => p.UserId)];
                    rating = (await client.Get<RadarrMovieIn>($"movie/{l.ItemId}", ct)).Certification;
                }
                else
                {
                    var here = (await LibraryEndpoints.Episodes(cache, instance, client, l.ItemId, false, ct)).Value.Episodes.Where(e => e.HasFile).Select(e => e.Id).ToHashSet();
                    who = [.. played.GroupBy(p => p.UserId).Where(g => !here.IsSubsetOf(g.Where(p => p.Watched).Select(p => p.ItemId))).Select(g => g.Key),
                        .. await db.FollowedShows.Where(f => f.InstanceId == l.InstanceId && f.SeriesId == l.ItemId).Select(f => f.UserId).ToListAsync(ct)];
                    rating = (await client.Get<SonarrSeries>($"series/{l.ItemId}", ct)).Certification;
                }
                var day = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(l.LeavesOn, DateTimeKind.Utc), clock.LocalTimeZone).ToString("dddd d MMMM", System.Globalization.CultureInfo.InvariantCulture);
                foreach (var u in await db.Users.AsNoTracking().Where(u => who.Contains(u.Id)).Select(u => new { u.Id, Limit = u.Role == UserRole.User ? u.MaxAge : null }).ToListAsync(ct))
                    if (AgeLimit.Allows(u.Limit, rating, ages.Of(l.InstanceId, l.ItemId)))
                        push.Send(PushKinds.Leaving, u.Id, $"{l.Title} leaves on {day}", "Finish it before then, or press Keep on its page.", $"/media/{(movie ? "movie" : "show")}/{l.InstanceId}/{l.ItemId}");
                await db.LeavingTitles.Where(x => x.Id == l.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.Told, true), ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested) // again at the next pass
            {
                log.LogWarning("Couldn't tell anyone that {Title} leaves soon: {Error}", l.Title, ArrErrors.Describe(e, l.App));
            }
        }
    }

    /// <summary>CLEAN-12: gives a day to what the rule picks now, and takes it off what it doesn't pick any more. Returns what it picks.</summary>
    private async Task<HashSet<(Guid, int)>> Rule(HuntarrDb db, GeneralSettings settings, DateTime now, CancellationToken ct)
    {
        var marked = await db.LeavingTitles.AsNoTracking().ToListAsync(ct);
        if (!settings.CleanupAuto)
        {
            if (marked.Exists(l => l.Auto)) await db.LeavingTitles.Where(l => l.Auto).ExecuteDeleteAsync(ct);
            return [];
        }
        var (picked, known, _) = await CleanupEndpoints.Picks(settings, db, arr, cache, health, clock, ct);
        var keys = picked.Select(t => (t.InstanceId, t.Id)).ToHashSet();
        var off = marked.Where(l => l.Auto && known.Contains(l.InstanceId) && !keys.Contains((l.InstanceId, l.ItemId))).Select(l => l.Id).ToList();
        if (off.Count > 0) await db.LeavingTitles.Where(l => off.Contains(l.Id)).ExecuteDeleteAsync(ct);
        var had = marked.Select(l => (l.InstanceId, l.ItemId)).ToHashSet();
        var fresh = picked.Where(t => !had.Contains((t.InstanceId, t.Id))).ToList();
        db.LeavingTitles.AddRange(fresh.Select(t => new LeavingTitle { InstanceId = t.InstanceId, App = t.Kind == "movie" ? ArrApp.Radarr : ArrApp.Sonarr, ItemId = t.Id, Title = t.Title,
            CreatedAt = now, LeavesOn = now.AddDays(settings.CleanupAutoNotice), Auto = true }));
        await db.SaveChangesAsync(ct);
        if (fresh.Count + off.Count > 0) log.LogInformation("Clean up by itself: {New} more leaving soon, {Off} not any more", fresh.Count, off.Count);
        return keys;
    }

    /// <summary>Deletes what is due. One that can't be asked about or deleted now is tried again; returns how many went.</summary>
    public async Task<int> Pass(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var now = clock.GetUtcNow().UtcDateTime;
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        var picked = await Rule(db, settings, now, ct);
        await Tell(db, now, ct);
        var due = await db.LeavingTitles.AsNoTracking().Where(l => l.LeavesOn <= now).ToListAsync(ct);
        if (due.Count == 0) return 0;
        var gone = 0;
        foreach (var l in due)
        {
            Task Forget() => db.LeavingTitles.Where(x => x.Id == l.Id).ExecuteDeleteAsync(ct);
            if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == l.InstanceId && i.DeletedAt == null, ct) is not { } instance) { await Forget(); continue; }
            if (!instance.Enabled || l.Auto && !picked.Contains((l.InstanceId, l.ItemId))) continue; // CLEAN-12: its app or disk can't be asked now
            // asked for each, right before: somebody may have pressed Keep meanwhile
            if (!await Going(db).AnyAsync(x => x.Id == l.Id, ct))
            {
                log.LogInformation("{Title} stays: somebody kept or played it, or it is on a My List or a favourite", l.Title);
                await Forget();
                continue;
            }
            try
            {
                var client = arr.Create(instance, settings);
                var title = await Title(client, l.App, l.ItemId, ct);
                if (title != l.Title) // the address may lead to another library now, whose ids mean other titles
                {
                    log.LogWarning("{Title} wasn't deleted on its day: {Instance} now has {Other} under its id", l.Title, instance.Name, title);
                    await Forget();
                    continue;
                }
                await LibraryEndpoints.DeleteTitle(client, cache, db, instance, l.ItemId, ct);
                log.LogInformation("Deleted {Title} from {Instance} with its files: its day in Leaving soon came", l.Title, instance.Name);
                gone++;
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { await Forget(); } // gone already
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                jobs.Problem(BackgroundJobs.Leaving, $"{l.Title}: {ArrErrors.Describe(e, l.App)}");
                log.LogWarning("Couldn't delete {Title}, whose day has come: {Error} Trying again later.", l.Title, ArrErrors.Describe(e, l.App));
            }
        }
        return gone;
    }
}
