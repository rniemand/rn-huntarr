using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Notify;

namespace RnHuntarr.Cast;

public sealed record WakeUpBody(long PlaylistId, string Device, TimeOnly At, int Days, int Volume, bool Shuffle = false, bool Enabled = true, Guid? AlbumInstanceId = null, int AlbumId = 0); // CAST-19: an album in place of the playlist
/// <summary>Playlist: null: it is gone. Next: when it rings, in the server's time; Skipped: the time before that, which it doesn't (CAST-18).</summary>
public sealed record WakeUpOut(long Id, long PlaylistId, string? Playlist, string Device, string DeviceName, TimeOnly At, int Days, int Volume, bool Shuffle, bool Enabled, DateTime? Next, DateTime? Skipped, Guid? AlbumInstanceId = null, int AlbumId = 0);
public sealed record WakeUpSkip(bool Skip);
public sealed record WakeUpList(DateTime Now, List<WakeUpOut> List); // Now: the server's clock, which they go by

/// <summary>CAST-17: waking up to music: starts a playlist on a speaker at its time, quietly, and turns it up.</summary>
public sealed class WakeUps(IServiceScopeFactory scopes, Caster caster, TimeProvider clock, ILogger<WakeUps> log) : BackgroundService
{
    public const int Most = 20;
    private const long Liked = 0; // in place of a playlist
    /// <summary>How late it may still ring, as when RnHuntarr was just starting.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);
    private const int Steps = 18; // three minutes
    private CancellationToken _stopping;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stopping = stoppingToken;
        using var timer = new PeriodicTimer(Every, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                try { await Look(stoppingToken); }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested) { log.LogError(e, "Looking for music to wake up to failed"); }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>The day it should have rung on by now and hasn't; null: not yet. Around midnight that can be yesterday.
    /// shortcut: a time that is skipped when summer time starts doesn't ring that day; work in UTC if anyone sleeps till then.</summary>
    public static DateOnly? Due(WakeUp w, DateTime local)
    {
        var day = DateOnly.FromDateTime(local);
        if (day.ToDateTime(w.At) > local) day = day.AddDays(-1);
        return w.Enabled && local - day.ToDateTime(w.At) < Late && (w.Days == 0 || (w.Days & 1 << (int)day.DayOfWeek) != 0) && (w.Done is null || w.Done < day) ? day : null;
    }

    public static DateTime? Next(WakeUp w, DateTime local)
    {
        if (!w.Enabled) return null;
        var today = DateOnly.FromDateTime(local);
        return Enumerable.Range(0, 15).Select(today.AddDays).Where(d => (w.Days == 0 || (w.Days & 1 << (int)d.DayOfWeek) != 0) && d.ToDateTime(w.At) > local && !(w.Done >= d)).Select(d => (DateTime?)d.ToDateTime(w.At)).FirstOrDefault();
    }

    /// <summary>CAST-18: it is done already with a time still to come.</summary>
    public static DateTime? Skipped(WakeUp w, DateTime local) => w.Enabled && w.Done?.ToDateTime(w.At) is { } at && at > local ? at : null;

    /// <summary>The last day whose time has passed.</summary>
    private static DateOnly Passed(WakeUp w, DateTime local)
    {
        var today = DateOnly.FromDateTime(local);
        return today.ToDateTime(w.At) <= local ? today : today.AddDays(-1);
    }

    public async Task Look(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var local = clock.GetLocalNow().DateTime;
        foreach (var w in await db.WakeUps.AsNoTracking().Where(w => w.Enabled).ToListAsync(ct))
        {
            if (Due(w, local) is not { } day) continue;
            // first, so it rings once at most
            await db.WakeUps.Where(x => x.Id == w.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.Done, day).SetProperty(x => x.Enabled, w.Days != 0), ct);
            _ = Task.Run(async () => // a speaker that doesn't answer holds up no other
            {
                string? why;
                try { why = await Ring(w, ct); }
                catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Waking up to music on {Device} failed", w.DeviceName); why = "Something went wrong. The log says what."; }
                if (why is null) return;
                log.LogWarning("No music at {At} on {Device}: {Reason}", w.At, w.DeviceName, why);
                using var tell = scopes.CreateScope();
                tell.ServiceProvider.GetRequiredService<WebPush>().Send(PushKinds.WakeUps, w.UserId, $"No music at {w.At:HH\\:mm} on {w.DeviceName}", why, "/media/wake-up");
            }, ct);
        }
    }

    /// <summary>What stood in the way; null: it plays.</summary>
    public async Task<string?> Ring(WakeUp w, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var (services, db) = (scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<HuntarrDb>());
        if (await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == w.UserId, ct) is not { } user) return "The account is gone.";
        if (await Songs(w, user, services, ct) is not { } found) return w.AlbumId > 0 ? "The album is gone." : "The playlist is gone.";
        var songs = found.Tracks.Where(t => t.TrackFileId > 0).Select(t => new CastSong(Guid.NewGuid().ToString("N"), t.InstanceId, t.TrackFileId, t.TrackId, t.Title, t.Artist, t.Album, SearchIndex.Cover(t.InstanceId, t.AlbumImages, "cover"))).ToArray();
        if (songs.Length == 0) return found.Errors.Count > 0 ? string.Join(" ", found.Errors) : w.AlbumId > 0 ? "Nothing of the album is downloaded." : w.PlaylistId == Liked ? "None of your liked songs can be played." : "The playlist has no songs that can be played.";
        if (w.Shuffle) Random.Shared.Shuffle(songs);
        var devices = services.GetRequiredService<CastDevices>();
        var device = (await CastEndpoints.Look(db, devices, false, ct)).Devices.Find(d => d.Id == w.DeviceId) ?? (await CastEndpoints.Look(db, devices, true, ct)).Devices.Find(d => d.Id == w.DeviceId);
        if (device is null) return $"{w.DeviceName} can't be found. Is it on, and on the network?";
        if ((await CastEndpoints.Rules(db, ct)).GetValueOrDefault(device.Id)?.Closed(clock.GetLocalNow().DateTime) is { } until) return $"Nothing can be started on {device.Name} before {until}."; // CAST-14
        var setting = await db.GeneralSettings.Select(g => g.CastUrl).SingleAsync(ct);
        var (target, low) = (w.Volume / 100.0, Math.Min(w.Volume, 5) / 100.0);
        var started = await caster.Start(user, device, null, new(), [.. songs.Take(Caster.MostSongs)], "off", 0, over: false,
            here => Task.FromResult<(string?, string?)>((setting.Length > 0 ? setting : w.Address.Replace("0.0.0.0", here.ToString()), null)), ct, quiet: low);
        if (started.Cast is not { } cast) return started.Busy is { } busy ? $"It plays something already: {busy}." : started.Error;
        _ = Rise(new(user.Id), cast.Id, low, target);
        return null;
    }

    private static async Task<(List<ResolvedTrack> Tracks, List<string> Errors)?> Songs(WakeUp w, User user, IServiceProvider services, CancellationToken ct)
    {
        if (w.AlbumId > 0) // CAST-19
        {
            var (data, arr) = (services.GetRequiredService<HuntarrDb>(), services.GetRequiredService<ArrClientFactory>());
            if (await data.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == w.AlbumInstanceId && i.App == ArrApp.Lidarr && i.DeletedAt == null, ct) is not { } instance) return null;
            try
            {
                var client = arr.Create(instance, await data.GeneralSettings.AsNoTracking().SingleAsync(ct));
                var album = await client.Get<LidarrAlbum>($"album/{w.AlbumId}", ct);
                var by = await client.Get<LidarrAlbumOf>($"album/{w.AlbumId}", ct);
                var tracks = await client.Get<List<LidarrTrack>>($"track?albumId={w.AlbumId}", ct);
                return ([.. tracks.Where(t => t.HasFile).OrderBy(t => t.MediumNumber).ThenBy(t => t.AbsoluteTrackNumber).Select(t =>
                    new ResolvedTrack(instance.Id, t.Id, t.TrackFileId, t.Title ?? "Track", by.Artist?.ArtistName ?? "", album.Title, album.ArtistId, album.Id, album.Images))], []);
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { return ([], [$"{instance.Name}: {ArrErrors.Describe(e, ArrApp.Lidarr)}"]); }
        }
        if (w.PlaylistId != Liked) return await SavedQueueEndpoints.Songs(w.PlaylistId, Auth.For(user, services), ct);
        var (_, found, errors) = await LikeEndpoints.Liked(user.Id, services.GetRequiredService<HuntarrDb>(), services.GetRequiredService<ArrClientFactory>(), ct);
        return ([.. found.OfType<ResolvedTrack>()], errors);
    }

    /// <summary>Turns it up bit by bit, until somebody sets the volume, or it is over.</summary>
    private async Task Rise(CastViewer who, Guid id, double from, double to)
    {
        try
        {
            var set = from;
            for (var i = 1; i <= Steps && to > from; i++)
            {
                await Task.Delay(Every, clock, _stopping);
                if (caster.Of(who).Find(c => c.Id == id && c.Over is null) is not { Volume: { } now } || Math.Abs(now - set) > 0.03) return;
                set = from + (to - from) * i / Steps;
                await caster.Control(who, id, "volume", set);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { log.LogWarning(e, "The music can't be turned up"); }
    }

    public static void MapWakeUpEndpoints(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/wake-ups", async (HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            var names = await SavedQueueEndpoints.Open(ctx, db).Select(q => new { q.Id, q.Name }).ToDictionaryAsync(q => q.Id, q => q.Name, ct);
            var local = clock.GetLocalNow().DateTime;
            return new WakeUpList(local, (await db.WakeUps.AsNoTracking().Where(w => w.UserId == user).ToListAsync(ct)).OrderBy(w => w.At)
                .Select(w => new WakeUpOut(w.Id, w.PlaylistId, w.AlbumId > 0 ? w.AlbumName : w.PlaylistId == Liked ? "Liked songs" : names.GetValueOrDefault(w.PlaylistId), w.DeviceId, w.DeviceName, w.At, w.Days, w.Volume, w.Shuffle, w.Enabled, Next(w, local), Skipped(w, local), w.AlbumInstanceId, w.AlbumId)).ToList());
        });
        app.MapPost("/api/wake-ups", (WakeUpBody body, HttpContext ctx, CancellationToken ct) => Save(null, body, ctx, ct));
        app.MapPut("/api/wake-ups/{wakeUpId:long}", (long wakeUpId, WakeUpBody body, HttpContext ctx, CancellationToken ct) => Save(wakeUpId, body, ctx, ct));
        app.MapDelete("/api/wake-ups/{wakeUpId:long}", async (long wakeUpId, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (await db.WakeUps.AsNoTracking().SingleOrDefaultAsync(w => w.Id == wakeUpId && w.UserId == user, ct) is not { } w) return Gone();
            if (await db.WakeUps.Where(x => x.Id == wakeUpId && x.UserId == user).ExecuteDeleteAsync(ct) == 0) return Gone();
            removed.Keep(wakeUpId, w, user);
            return Results.NoContent();
        });
        // as it was, also while its speaker is off
        app.MapPost("/api/wake-ups/{wakeUpId:long}/restore", async (long wakeUpId, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            if (removed.Take<WakeUp>(wakeUpId, LikeEndpoints.UserId(ctx)) is not { } w) return Gone();
            db.WakeUps.Add(w);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        // CAST-18: not the next time, but those after it; or that time after all
        app.MapPost("/api/wake-ups/{wakeUpId:long}/skip", async (long wakeUpId, WakeUpSkip body, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (await db.WakeUps.SingleOrDefaultAsync(w => w.Id == wakeUpId && w.UserId == user, ct) is not { } w) return Gone();
            var local = clock.GetLocalNow().DateTime;
            if (!body.Skip) w.Done = Passed(w, local);
            else if (Skipped(w, local) is null) // pressed twice: still that one
            {
                if (w.Days == 0 || Next(w, local) is not { } next) return Results.Json(new { error = "Only one that is on and comes back can be skipped." }, statusCode: StatusCodes.Status409Conflict);
                w.Done = DateOnly.FromDateTime(next);
            }
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        app.MapPost("/api/wake-ups/{wakeUpId:long}/try", async (long wakeUpId, HttpContext ctx, HuntarrDb db, WakeUps wake, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (await db.WakeUps.AsNoTracking().SingleOrDefaultAsync(w => w.Id == wakeUpId && w.UserId == user, ct) is not { } w) return Gone();
            return await wake.Ring(w, ct) is { } why ? Results.Json(new { error = why }, statusCode: StatusCodes.Status409Conflict) : Results.NoContent();
        });
    }

    private static async Task<IResult> Save(long? id, WakeUpBody body, HttpContext ctx, CancellationToken ct)
    {
        var services = ctx.RequestServices;
        var (db, clock, user) = (services.GetRequiredService<HuntarrDb>(), services.GetRequiredService<TimeProvider>(), LikeEndpoints.UserId(ctx));
        var w = id is null ? new WakeUp { UserId = user } : await db.WakeUps.SingleOrDefaultAsync(x => x.Id == id && x.UserId == user, ct);
        if (w is null) return Gone();
        if (body.Days is < 0 or > 127) return Bad("days", "Pick days of the week, or none for once.");
        if (body.Volume is < 1 or > 100) return Bad("volume", "From 1 to 100.");
        if (body.AlbumId < 0) return Bad("album_id", "Pick an album.");
        if (body.AlbumId == 0 && body.PlaylistId != Liked && !await SavedQueueEndpoints.Open(ctx, db).AnyAsync(q => q.Id == body.PlaylistId, ct)) return Bad("playlist_id", "Pick a playlist.");
        if (id is null && await db.WakeUps.CountAsync(x => x.UserId == user, ct) >= Most) return Results.Json(new { error = $"You have {Most}, which is the most." }, statusCode: StatusCodes.Status409Conflict);
        if (body.AlbumId == 0) (w.AlbumInstanceId, w.AlbumId, w.AlbumName) = (null, 0, "");
        else if ((body.AlbumInstanceId, body.AlbumId) != (w.AlbumInstanceId, w.AlbumId)) // else it stays, also while Lidarr is off
        {
            if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == body.AlbumInstanceId && i.App == ArrApp.Lidarr && i.DeletedAt == null, ct) is not { } instance) return Bad("album_id", "Pick an album.");
            LidarrAlbumOf album;
            try { album = await services.GetRequiredService<ArrClientFactory>().Create(instance, await db.GeneralSettings.AsNoTracking().SingleAsync(ct)).Get<LidarrAlbumOf>($"album/{body.AlbumId}", ct); }
            catch (Exception e) when (!ct.IsCancellationRequested) { return Bad("album_id", $"{instance.Name}: {ArrErrors.Describe(e, ArrApp.Lidarr)}"); }
            (w.AlbumInstanceId, w.AlbumId, w.AlbumName) = (instance.Id, body.AlbumId, album.Artist is { } by ? $"{album.Title} by {by.ArtistName}" : album.Title);
        }
        if (body.Device != w.DeviceId) // one that is off now stays as it was
        {
            // only one that was found: the address of something else is never the request's to give (CAST-02)
            if ((await CastEndpoints.Look(db, services.GetRequiredService<CastDevices>(), false, ct)).Devices.Find(d => d.Id == body.Device) is not { } device) return Bad("device", "Pick a speaker or TV that is on.");
            (w.DeviceId, w.DeviceName) = (device.Id, device.Name);
        }
        var (url, error) = await CastEndpoints.Reach("", ctx, System.Net.IPAddress.Any);
        if (url is null && w.Address.Length == 0 && await db.GeneralSettings.Select(g => g.CastUrl).SingleAsync(ct) == "") return Bad("device", error!);
        if (url is not null) w.Address = url;
        var local = clock.GetLocalNow().DateTime;
        var skipped = Skipped(w, local);
        (w.PlaylistId, w.At, w.Days, w.Volume, w.Shuffle, w.Enabled) = (body.AlbumId > 0 ? Liked : body.PlaylistId, new TimeOnly(body.At.Hour, body.At.Minute), body.Days, body.Volume, body.Shuffle, body.Enabled);
        w.Done = Passed(w, local);
        if (w.Enabled && skipped is { } day && (w.Days & 1 << (int)day.DayOfWeek) != 0) w.Done = DateOnly.FromDateTime(day); // with another volume it is still skipped
        if (id is null) db.WakeUps.Add(w);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { w.Id });
    }

    private static IResult Bad(string field, string error) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [error] });
    private static IResult Gone() => Results.Json(new { error = "This is gone." }, statusCode: StatusCodes.Status404NotFound);
}
