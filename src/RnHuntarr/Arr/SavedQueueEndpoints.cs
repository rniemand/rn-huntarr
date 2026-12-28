using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Media;

namespace RnHuntarr.Arr;

/// <summary><c>UpdatedAt</c> (QUEUE-16): the version this replaces, as it was read; when it has changed since, the save is refused.</summary>
public sealed record SavedQueueIn(string? Name, List<SavedQueueTrackIn>? Tracks, DateTime? UpdatedAt = null, AutoRules? Rules = null, bool? Shared = null, List<int>? SharedWith = null); // Rules: QUEUE-24; Shared: QUEUE-25, null: as it is; SharedWith: as a ListBody's
public sealed record SavedQueueTrackIn(Guid InstanceId, int TrackId, int ArtistId, int AlbumId, string? Title, string? Artist, string? Album);
public sealed record SavedQueueSummary(long Id, string Name, int TrackCount, DateTime CreatedAt, DateTime UpdatedAt, bool Auto = false, bool Shared = false, string? Owner = null, List<string>? Covers = null, List<int>? SharedWith = null) // Covers: QUEUE-28; SharedWith: for its owner
{
    public static SavedQueueSummary From(SavedQueue q) => new(q.Id, q.Name, q.TrackCount, q.CreatedAt, q.UpdatedAt, q.RulesJson is not null, q.Shared);
}
public sealed record SavedQueueDetail(long Id, string Name, List<ResolvedTrack> Tracks, List<string> Errors, DateTime UpdatedAt, AutoRules? Rules = null, bool Shared = false, string? Owner = null, List<int>? SharedWith = null, CoverIn? Cover = null);
/// <summary>QUEUE-28: an album of the playlist; null for both: made from its songs.</summary>
public sealed record CoverIn(Guid? InstanceId, int? AlbumId);

/// <summary>QUEUE-01: named play queues, saved in RnHuntarr (so an account has its own in every browser, USERS-16; another's is a 404, unless it is shared, QUEUE-25): list, create, open (with each song's
/// current track file, as for Liked songs), replace (rename, edit or overwrite the songs) and delete.</summary>
public static class SavedQueueEndpoints
{
    public const int MaxTracks = 2000;
    private const int MaxM3u = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapSavedQueueEndpoints(this WebApplication app)
    {
        app.MapGet("/api/saved-queues", async (HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var list = new List<SavedQueueSummary>();
            var user = LikeEndpoints.UserId(ctx);
            var names = await db.Users.Where(u => u.Id != user && db.SavedQueues.Any(q => q.UserId == u.Id && q.Shared)).ToDictionaryAsync(u => u.Id, u => u.Username, ct);
            foreach (var q in (await Open(ctx, db).AsNoTracking().ToListAsync(ct)).OrderBy(q => q.UserId != user).ThenBy(q => q.Name, StringComparer.OrdinalIgnoreCase))
            {
                var rules = q.RulesJson is { } json ? AutoPlaylist.Read(json) : null;
                list.Add(SavedQueueSummary.From(q) with
                {
                    Owner = names.GetValueOrDefault(q.UserId),
                    TrackCount = rules is null ? q.TrackCount : await AutoPlaylist.Count(db, q.UserId, rules, clock.GetUtcNow().UtcDateTime, ct),
                    SharedWith = q.UserId == user ? Data.SharedWith.Read(q.SharedWith) : null,
                    Covers = CoverOf(q) is { } own ? [CoverPath(own.Instance, own.Album)]
                        : [.. (rules is null ? Read(q).Select(t => (t.InstanceId, t.AlbumId)) : await AutoPlaylist.Albums(db, q.UserId, rules, clock.GetUtcNow().UtcDateTime, ct)).Distinct().Take(4).Select(a => CoverPath(a.InstanceId, a.AlbumId))],
                });
            }
            return list;
        });

        app.MapGet("/api/saved-queues/{id:long}", async (long id, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, TimeProvider clock, CancellationToken ct) =>
        {
            if (await Open(ctx, db).AsNoTracking().SingleOrDefaultAsync(q => q.Id == id, ct) is not { } queue) return Results.NotFound();
            var user = LikeEndpoints.UserId(ctx);
            var owner = queue.UserId == user ? null : await db.Users.Where(u => u.Id == queue.UserId).Select(u => u.Username).SingleOrDefaultAsync(ct);
            var rules = queue.RulesJson is { } json ? AutoPlaylist.Read(json) : null;
            var (tracks, errors) = await TrackLookup.Resolve(rules is null ? Read(queue) : await AutoPlaylist.Songs(db, queue.UserId, rules, clock.GetUtcNow().UtcDateTime, ct), db, arr, ct);
            return Results.Ok(new SavedQueueDetail(queue.Id, queue.Name, tracks.OfType<ResolvedTrack>().ToList(), errors, queue.UpdatedAt, rules, queue.Shared, owner,
                owner is null ? Data.SharedWith.Read(queue.SharedWith) : null, CoverOf(queue) is { } cover ? new(cover.Instance, cover.Album) : null));
        });

        app.MapPost("/api/saved-queues", (SavedQueueIn body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            var queue = new SavedQueue { UserId = LikeEndpoints.UserId(ctx), CreatedAt = clock.GetUtcNow().UtcDateTime, RulesJson = body.Rules is null ? null : "{}" };
            if (Apply(queue, body, db, clock) is { } problem) return problem;
            db.SavedQueues.Add(queue);
            db.SaveChanges();
            return Results.Created($"/api/saved-queues/{queue.Id}", SavedQueueSummary.From(queue));
        });

        // A whole replacement: the name and the songs, in order (the editor and "update from the current queue" both send all).
        app.MapPut("/api/saved-queues/{id:long}", (long id, SavedQueueIn body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            if (Open(ctx, db).SingleOrDefault(q => q.Id == id) is not { } queue) return Results.NotFound();
            if (queue.UserId != LikeEndpoints.UserId(ctx)) // QUEUE-25: only the songs are everyone's
            {
                if (queue.RulesJson is not null) return Results.Conflict(new { error = "Only whoever made this playlist can change what it fills itself with." });
                body = body with { Name = queue.Name, Shared = null, SharedWith = null };
            }
            if (body.UpdatedAt is { } seen && seen.ToUniversalTime() != queue.UpdatedAt)
                return Results.Conflict(new { error = "This playlist was changed elsewhere, so your last change wasn't saved. It now shows the latest version." });
            if (Apply(queue, body, db, clock) is { } problem) return problem;
            db.SaveChanges();
            return Results.Ok(SavedQueueSummary.From(queue));
        });

        // QUEUE-03: songs added to the end (the Add Song modal, a drop on a playlist, the album page); a song already in it is skipped.
        app.MapPost("/api/saved-queues/{id:long}/tracks", (long id, List<SavedQueueTrackIn> body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            if (Open(ctx, db).SingleOrDefault(q => q.Id == id) is not { } queue) return Results.NotFound();
            if (queue.RulesJson is not null) return Results.Conflict(new { error = $"“{queue.Name}” fills itself, so songs can't be added to it." });
            var tracks = Read(queue).Select(t => new SavedQueueTrackIn(t.InstanceId, t.TrackId, t.ArtistId, t.AlbumId, t.Title, t.Artist, t.Album)).ToList();
            var have = tracks.Select(t => (t.InstanceId, t.TrackId)).ToHashSet();
            var added = body.Where(t => have.Add((t.InstanceId, t.TrackId))).ToList();
            if (added.Count == 0) return Results.Ok(new { added = 0, skipped = body.Count });
            if (Apply(queue, new SavedQueueIn(queue.Name, [.. tracks, .. added]), db, clock) is { } problem) return problem;
            if (queue.Shared) Notify.SharedLists.Added(db, ctx, queue.UserId, true, id, added.Select(t => (t.InstanceId, t.TrackId, Clip(t.Title))), clock);
            db.SaveChanges();
            return Results.Ok(new { added = added.Count, skipped = body.Count - added.Count });
        });

        // QUEUE-27: as an M3U file. The paths are from the music folder on, so the file works from there, and says nothing of the server's disks.
        app.MapGet("/api/saved-queues/{id:long}/m3u", async (long id, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, TimeProvider clock, CancellationToken ct) =>
        {
            if (await Open(ctx, db).AsNoTracking().SingleOrDefaultAsync(q => q.Id == id, ct) is not { } queue) return Results.NotFound();
            var refs = queue.RulesJson is { } json ? await AutoPlaylist.Songs(db, queue.UserId, AutoPlaylist.Read(json), clock.GetUtcNow().UtcDateTime, ct) : Read(queue);
            var (found, errors) = await TrackLookup.Resolve(refs, db, arr, ct);
            var tracks = found.OfType<ResolvedTrack>().Where(t => t.TrackFileId > 0).ToList();
            var ids = tracks.Select(t => t.InstanceId).ToHashSet();
            var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var paths = new Dictionary<(Guid, int), string>();
            foreach (var instance in await db.Instances.AsNoTracking().Where(i => ids.Contains(i.Id)).ToListAsync(ct))
                try
                {
                    var client = arr.Create(instance, settings);
                    var roots = (await client.Get<List<RadarrRootFolder>>("rootfolder", ct)).Select(r => r.Path).ToList();
                    foreach (var batch in tracks.Where(t => t.InstanceId == instance.Id).Select(t => t.TrackFileId).Distinct().Chunk(100))
                        foreach (var f in await client.Get<List<LidarrTrackFile>>("trackfile?" + string.Join('&', batch.Select(f => $"trackFileIds={f}")), ct))
                            if (f.Path is { Length: > 0 }) paths[(instance.Id, f.Id)] = FromMusicFolder(f.Path, roots);
                }
                catch (Exception e) when (!ct.IsCancellationRequested) { errors.Add($"{instance.Name}: {ArrErrors.Describe(e, ArrApp.Lidarr)}"); }
            if (errors.Count > 0) return Results.Json(new { error = string.Join(" ", errors) }, statusCode: StatusCodes.Status502BadGateway); // not a file with songs missing
            var lengths = new Dictionary<(Guid, int), int>();
            foreach (var batch in tracks.Select(t => t.TrackId).Distinct().Chunk(500))
            {
                var some = batch.ToList();
                foreach (var s in await db.Songs.AsNoTracking().Where(s => ids.Contains(s.InstanceId) && some.Contains(s.TrackId)).Select(s => new { s.InstanceId, s.TrackId, s.DurationMs }).ToListAsync(ct))
                    lengths[(s.InstanceId, s.TrackId)] = s.DurationMs / 1000;
            }
            var songs = tracks.Where(t => paths.ContainsKey((t.InstanceId, t.TrackFileId)))
                .Select(t => new M3uEntry(paths[(t.InstanceId, t.TrackFileId)], t.Title, t.Artist, t.Album, lengths.GetValueOrDefault((t.InstanceId, t.TrackId)))).ToList();
            return Results.Ok(new { Songs = songs.Count, Missing = refs.Count - songs.Count, Text = M3u.Write(queue.Name, songs) });
        });

        // QUEUE-27: a new playlist from an M3U file, of the songs the library has; the others are named.
        app.MapPost("/api/saved-queues/m3u", async (string? name, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            using var sent = new MemoryStream();
            var buffer = new byte[64 * 1024];
            for (int n; (n = await ctx.Request.Body.ReadAsync(buffer, ct)) > 0; sent.Write(buffer, 0, n))
                if (sent.Length + n > MaxM3u) return Results.BadRequest(new { error = $"This file is too large for a playlist: at most {MaxM3u / 1024 / 1024} MB." });
            var (called, entries) = M3u.Read(Subtitles.SubtitleFiles.Decode(sent.ToArray(), "en"));
            if (entries.Count == 0 || entries.Any(e => e.Path.Contains('\0'))) return Results.BadRequest(new { error = "There are no songs in this file. It should be an M3U playlist (.m3u or .m3u8)." });
            if (entries.Count > MaxTracks) return Results.BadRequest(new { error = $"This file has {entries.Count} songs. A playlist can hold at most {MaxTracks}." });
            var lidarrs = await db.Instances.Where(i => i.App == ArrApp.Lidarr && i.DeletedAt == null).Select(i => i.Id).ToListAsync(ct);
            var library = await db.Songs.AsNoTracking().Where(s => lidarrs.Contains(s.InstanceId)).ToListAsync(ct);
            if (library.Count == 0) return Results.Conflict(new { error = "RnHuntarr hasn't read your music from Lidarr yet. Try again in a few minutes." });
            var matcher = new SongMatcher(library);
            var (songs, missing) = (new List<Song>(), new List<string>());
            foreach (var e in entries)
                if (matcher.Find(e) is { } song) songs.Add(song);
                else missing.Add(Clip(e.Shown));
            if (songs.Count == 0) return Results.Conflict(new { error = "None of the songs in this file are in your library, so no playlist was made." });
            var tracks = songs.DistinctBy(s => (s.InstanceId, s.TrackId)).Select(s => new SavedQueueTrackIn(s.InstanceId, s.TrackId, s.ArtistId, s.AlbumId, s.Title, s.Artist, s.Album)).ToList();
            var queue = new SavedQueue { UserId = LikeEndpoints.UserId(ctx), CreatedAt = clock.GetUtcNow().UtcDateTime };
            var wanted = new string([.. (string.IsNullOrWhiteSpace(called) ? name ?? "" : called).Where(c => !char.IsControl(c)).Take(90)]).Trim() is { Length: > 0 } w ? w : "Imported playlist";
            if (Apply(queue, new SavedQueueIn(await Free(wanted, ctx, db, ct), tracks), db, clock) is { } problem) return problem;
            db.SavedQueues.Add(queue);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/saved-queues/{queue.Id}", new { queue.Id, queue.Name, queue.TrackCount, Missing = missing });
        });

        // QUEUE-28
        app.MapPut("/api/saved-queues/{id:long}/cover", async (long id, CoverIn body, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            if (await Mine(ctx, db).SingleOrDefaultAsync(q => q.Id == id, ct) is not { } queue) return Results.NotFound();
            if (body.InstanceId is { } instance && body.AlbumId is { } album)
            {
                // one that fills itself has other songs each time: any album here will do
                if (!(queue.RulesJson is null ? Read(queue).Exists(t => t.InstanceId == instance && t.AlbumId == album) : await db.Songs.AnyAsync(s => s.InstanceId == instance && s.AlbumId == album, ct))) return Results.ValidationProblem(new Dictionary<string, string[]> { ["album_id"] = ["Pick an album of this playlist."] });
                queue.Cover = $"{instance}/{album}";
            }
            else queue.Cover = "";
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        app.MapDelete("/api/saved-queues/{id:long}", async (long id, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            if (await Mine(ctx, db).AsNoTracking().SingleOrDefaultAsync(q => q.Id == id, ct) is not { } queue || await Mine(ctx, db).Where(q => q.Id == id).ExecuteDeleteAsync(ct) == 0) return Results.NotFound();
            removed.Keep(id, queue, queue.UserId);
            return Results.NoContent();
        });
        // QUEUE-18: the same one, so what points at it (CAST-17, PLAY-44) has it again
        app.MapPost("/api/saved-queues/{id:long}/restore", async (long id, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            if (removed.Take<SavedQueue>(id, LikeEndpoints.UserId(ctx)) is not { } queue) return Results.Json(new { error = "This playlist can't be brought back any more." }, statusCode: StatusCodes.Status404NotFound);
            queue.Name = await Free(queue.Name, ctx, db, ct);
            db.SavedQueues.Add(queue);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { queue.Name });
        });
    }

    /// <summary>The name, or with a number after it when this account has one called that.</summary>
    private static async Task<string> Free(string wanted, HttpContext ctx, HuntarrDb db, CancellationToken ct)
    {
        var mine = (await Mine(ctx, db).Select(q => q.Name).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = wanted;
        for (var n = 2; mine.Contains(free); n++) free = $"{wanted[..Math.Min(wanted.Length, 90)]} ({n})";
        return free;
    }

    private static IQueryable<SavedQueue> Mine(HttpContext ctx, HuntarrDb db)
    {
        var user = LikeEndpoints.UserId(ctx);
        return db.SavedQueues.Where(q => q.UserId == user);
    }

    /// <summary>QUEUE-25: this account's, and those others share.</summary>
    /// <summary>The songs of a playlist of this account's or shared with it, as they are now; null: there is none.</summary>
    internal static async Task<(List<ResolvedTrack> Tracks, List<string> Errors)?> Songs(long id, HttpContext ctx, CancellationToken ct)
    {
        var (db, arr, clock) = (ctx.RequestServices.GetRequiredService<HuntarrDb>(), ctx.RequestServices.GetRequiredService<ArrClientFactory>(), ctx.RequestServices.GetRequiredService<TimeProvider>());
        if (await Open(ctx, db).AsNoTracking().SingleOrDefaultAsync(q => q.Id == id, ct) is not { } queue) return null;
        var (tracks, errors) = await TrackLookup.Resolve(queue.RulesJson is { } json ? await AutoPlaylist.Songs(db, queue.UserId, AutoPlaylist.Read(json), clock.GetUtcNow().UtcDateTime, ct) : Read(queue), db, arr, ct);
        return ([.. tracks.OfType<ResolvedTrack>()], errors);
    }

    internal static IQueryable<SavedQueue> Open(HttpContext ctx, HuntarrDb db)
    {
        var user = LikeEndpoints.UserId(ctx);
        var mark = Data.SharedWith.Mark(user);
        return db.SavedQueues.Where(q => q.UserId == user || q.Shared && (q.SharedWith == "" || q.SharedWith.Contains(mark)));
    }

    /// <summary>Lidarr's own address of an album's picture; one without any answers 404.</summary>
    internal static string CoverPath(Guid instance, int album) => $"/api/instances/{instance}/cover/Albums/{album}/cover.jpg";
    private static (Guid Instance, int Album)? CoverOf(SavedQueue queue) =>
        queue.Cover.Split('/') is [var instance, var album] ? (Guid.Parse(instance), int.Parse(album)) : null;

    internal static List<TrackRef> Read(SavedQueue queue) => JsonSerializer.Deserialize<List<TrackRef>>(queue.TracksJson, Json) ?? [];

    /// <summary>Validates the body and copies it onto the queue; a validation problem when it isn't valid.</summary>
    internal static IResult? Apply(SavedQueue queue, SavedQueueIn body, HuntarrDb db, TimeProvider clock)
    {
        var errors = new Dictionary<string, string[]>();
        var name = body.Name?.Trim() ?? "";
        var tracks = body.Tracks ?? [];
        if (name.Length is < 1 or > 100 || name.Any(char.IsControl))
            errors["name"] = ["Give the queue a name of 1 to 100 characters."];
        else if (db.SavedQueues.AsNoTracking().Where(q => q.UserId == queue.UserId && q.Id != queue.Id).Select(q => q.Name).AsEnumerable()
                 .Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
            errors["name"] = ["There's already a queue with this name."];
        // QUEUE-24: what a playlist is stays: one that fills itself has rules and no songs
        if (body.Rules is null != queue.RulesJson is null) errors["rules"] = ["A playlist either fills itself or keeps the songs you add."];
        else if (body.Rules is { } given && (AutoPlaylist.Problem(given) ?? (tracks.Count > 0 ? "A playlist that fills itself keeps no songs." : null)) is { } wrong) errors["rules"] = [wrong];
        if (tracks.Count > MaxTracks)
            errors["tracks"] = [$"A queue can hold at most {MaxTracks} songs."];
        else
        {
            var instances = tracks.Select(t => t.InstanceId).Distinct().ToList();
            var lidarrs = db.Instances.AsNoTracking().Where(i => instances.Contains(i.Id) && i.DeletedAt == null && i.App == ArrApp.Lidarr).Select(i => i.Id).ToHashSet();
            if (tracks.Any(t => t.TrackId <= 0 || !lidarrs.Contains(t.InstanceId)))
                errors["tracks"] = ["Every song must be a track of a Lidarr instance."];
        }
        var (with, unknown) = Data.SharedWith.Set(db, queue.UserId, queue.SharedWith, body.SharedWith);
        if (unknown is not null) errors["shared_with"] = [unknown];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        queue.Name = name;
        queue.TracksJson = JsonSerializer.Serialize(tracks.Select(t => new TrackRef(t.InstanceId, t.TrackId, t.ArtistId, t.AlbumId, Clip(t.Title),
            Clip(t.Artist), Clip(t.Album))).ToList(), Json);
        queue.TrackCount = tracks.Count;
        queue.Shared = body.Shared ?? queue.Shared;
        queue.SharedWith = with;
        if (body.Rules is { } rules) queue.RulesJson = AutoPlaylist.Write(rules);
        // QUEUE-16: a version stamp: whole milliseconds (as every database keeps them), and always later than the last one
        var now = clock.GetUtcNow().UtcDateTime;
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
        queue.UpdatedAt = now > queue.UpdatedAt ? now : queue.UpdatedAt.AddMilliseconds(1);
        return null;
    }

    private static string FromMusicFolder(string path, List<string> roots)
    {
        var root = roots.Where(r => path.StartsWith(r.TrimEnd('/', '\\') + (path.Contains('/') ? '/' : '\\'), StringComparison.OrdinalIgnoreCase)).MaxBy(r => r.Length);
        var rest = path.Contains('/') ? path : path.Replace('\\', '/');
        return root is null ? string.Join('/', rest.Split('/').TakeLast(3)) : rest[root.TrimEnd('/', '\\').Length..].TrimStart('/');
    }

    private static string Clip(string? s) => (s ?? "").Trim() is var t && t.Length > 300 ? t[..300] : t;
}
