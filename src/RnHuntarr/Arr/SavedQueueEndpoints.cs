using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary><c>UpdatedAt</c> (QUEUE-16): the version this replaces, as it was read; when it has changed since, the save is refused.</summary>
public sealed record SavedQueueIn(string? Name, List<SavedQueueTrackIn>? Tracks, DateTime? UpdatedAt = null, AutoRules? Rules = null, bool? Shared = null); // Rules: QUEUE-24; Shared: QUEUE-25, null: as it is
public sealed record SavedQueueTrackIn(Guid InstanceId, int TrackId, int ArtistId, int AlbumId, string? Title, string? Artist, string? Album);
public sealed record SavedQueueSummary(long Id, string Name, int TrackCount, DateTime CreatedAt, DateTime UpdatedAt, bool Auto = false, bool Shared = false, string? Owner = null)
{
    public static SavedQueueSummary From(SavedQueue q) => new(q.Id, q.Name, q.TrackCount, q.CreatedAt, q.UpdatedAt, q.RulesJson is not null, q.Shared);
}
public sealed record SavedQueueDetail(long Id, string Name, List<ResolvedTrack> Tracks, List<string> Errors, DateTime UpdatedAt, AutoRules? Rules = null, bool Shared = false, string? Owner = null);

/// <summary>QUEUE-01: named play queues, saved in RnHuntarr (so an account has its own in every browser, USERS-16; another's is a 404, unless it is shared, QUEUE-25): list, create, open (with each song's
/// current track file, as for Liked songs), replace (rename, edit or overwrite the songs) and delete.</summary>
public static class SavedQueueEndpoints
{
    public const int MaxTracks = 2000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapSavedQueueEndpoints(this WebApplication app)
    {
        app.MapGet("/api/saved-queues", async (HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var list = new List<SavedQueueSummary>();
            var user = LikeEndpoints.UserId(ctx);
            var names = await db.Users.Where(u => u.Id != user && db.SavedQueues.Any(q => q.UserId == u.Id && q.Shared)).ToDictionaryAsync(u => u.Id, u => u.Username, ct);
            foreach (var q in (await Open(ctx, db).AsNoTracking().ToListAsync(ct)).OrderBy(q => q.UserId != user).ThenBy(q => q.Name, StringComparer.OrdinalIgnoreCase))
                list.Add(SavedQueueSummary.From(q) with { Owner = names.GetValueOrDefault(q.UserId), TrackCount = q.RulesJson is { } rules ? await AutoPlaylist.Count(db, q.UserId, AutoPlaylist.Read(rules), clock.GetUtcNow().UtcDateTime, ct) : q.TrackCount });
            return list;
        });

        app.MapGet("/api/saved-queues/{id:long}", async (long id, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, TimeProvider clock, CancellationToken ct) =>
        {
            if (await Open(ctx, db).AsNoTracking().SingleOrDefaultAsync(q => q.Id == id, ct) is not { } queue) return Results.NotFound();
            var user = LikeEndpoints.UserId(ctx);
            var owner = queue.UserId == user ? null : await db.Users.Where(u => u.Id == queue.UserId).Select(u => u.Username).SingleOrDefaultAsync(ct);
            var rules = queue.RulesJson is { } json ? AutoPlaylist.Read(json) : null;
            var (tracks, errors) = await TrackLookup.Resolve(rules is null ? Read(queue) : await AutoPlaylist.Songs(db, queue.UserId, rules, clock.GetUtcNow().UtcDateTime, ct), db, arr, ct);
            return Results.Ok(new SavedQueueDetail(queue.Id, queue.Name, tracks.OfType<ResolvedTrack>().ToList(), errors, queue.UpdatedAt, rules, queue.Shared, owner));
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
                body = body with { Name = queue.Name, Shared = null };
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
            db.SaveChanges();
            return Results.Ok(new { added = added.Count, skipped = body.Count - added.Count });
        });

        app.MapDelete("/api/saved-queues/{id:long}", (long id, HttpContext ctx, HuntarrDb db) =>
            Mine(ctx, db).Where(q => q.Id == id).ExecuteDelete() > 0 ? Results.NoContent() : Results.NotFound());
    }

    private static IQueryable<SavedQueue> Mine(HttpContext ctx, HuntarrDb db)
    {
        var user = LikeEndpoints.UserId(ctx);
        return db.SavedQueues.Where(q => q.UserId == user);
    }

    /// <summary>QUEUE-25: this account's, and those others share.</summary>
    private static IQueryable<SavedQueue> Open(HttpContext ctx, HuntarrDb db)
    {
        var user = LikeEndpoints.UserId(ctx);
        return db.SavedQueues.Where(q => q.UserId == user || q.Shared);
    }

    private static List<TrackRef> Read(SavedQueue queue) => JsonSerializer.Deserialize<List<TrackRef>>(queue.TracksJson, Json) ?? [];

    /// <summary>Validates the body and copies it onto the queue; a validation problem when it isn't valid.</summary>
    private static IResult? Apply(SavedQueue queue, SavedQueueIn body, HuntarrDb db, TimeProvider clock)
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
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        queue.Name = name;
        queue.TracksJson = JsonSerializer.Serialize(tracks.Select(t => new TrackRef(t.InstanceId, t.TrackId, t.ArtistId, t.AlbumId, Clip(t.Title),
            Clip(t.Artist), Clip(t.Album))).ToList(), Json);
        queue.TrackCount = tracks.Count;
        queue.Shared = body.Shared ?? queue.Shared;
        if (body.Rules is { } rules) queue.RulesJson = AutoPlaylist.Write(rules);
        // QUEUE-16: a version stamp: whole milliseconds (as every database keeps them), and always later than the last one
        var now = clock.GetUtcNow().UtcDateTime;
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
        queue.UpdatedAt = now > queue.UpdatedAt ? now : queue.UpdatedAt.AddMilliseconds(1);
        return null;
    }

    private static string Clip(string? s) => (s ?? "").Trim() is var t && t.Length > 300 ? t[..300] : t;
}
