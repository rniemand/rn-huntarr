using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

public sealed record LikeIn(string? Title, string? Artist, string? Album, int ArtistId, int AlbumId);
/// <summary>LIKE-02: a like with what playing it needs now; TrackFileId is 0 when the track has no file (or Lidarr didn't answer).</summary>
public sealed record LikedSong(Guid InstanceId, int TrackId, int TrackFileId, string Title, string Artist, string Album, int ArtistId, int AlbumId,
    List<ArrImage>? AlbumImages, DateTime LikedAt);
public sealed record LikedSongs(List<LikedSong> Tracks, List<string> Errors);

/// <summary>LIKE-01: liked Lidarr tracks, saved in RnHuntarr (not Lidarr), so every browser sees the same likes.</summary>
public static class LikeEndpoints
{
    public static void MapLikeEndpoints(this WebApplication app)
    {
        // Every like on a Lidarr instance that still exists, newest first.
        app.MapGet("/api/likes", (HuntarrDb db) =>
            db.LikedTracks.AsNoTracking()
                .Where(l => db.Instances.Any(i => i.Id == l.InstanceId && i.DeletedAt == null))
                .OrderByDescending(l => l.LikedAt).ThenByDescending(l => l.Id).ToList());

        // LIKE-02: the Liked songs playlist: every like, newest first, with its current track file and album cover from Lidarr
        // (one track and one album call per instance, in batches). An instance Lidarr can't answer for lists its likes as unplayable.
        app.MapGet("/api/likes/tracks", async (HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
        {
            var likes = await db.LikedTracks.AsNoTracking().OrderByDescending(l => l.LikedAt).ThenByDescending(l => l.Id).ToListAsync(ct);
            var ids = likes.Select(l => l.InstanceId).ToHashSet();
            var instances = await db.Instances.AsNoTracking().Where(i => ids.Contains(i.Id) && i.DeletedAt == null && i.App == ArrApp.Lidarr).ToListAsync(ct);
            var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var tracks = new Dictionary<(Guid, int), LidarrTrack>();
            var albums = new Dictionary<(Guid, int), LidarrAlbum>();
            var errors = new List<string>();
            foreach (var instance in instances)
            {
                var mine = likes.Where(l => l.InstanceId == instance.Id).ToList();
                try
                {
                    if (instance.ApiUrl.Length == 0 || !instance.HasApiKey) throw new InvalidOperationException("This instance has no URL or API key set.");
                    var client = arr.Create(instance, settings);
                    foreach (var batch in mine.Select(l => l.TrackId).Distinct().Chunk(100))
                        foreach (var t in await client.Get<List<LidarrTrack>>("track?" + string.Join('&', batch.Select(id => $"trackIds={id}")), ct))
                            tracks[(instance.Id, t.Id)] = t;
                    foreach (var batch in mine.Select(l => l.AlbumId).Where(id => id > 0).Distinct().Chunk(100))
                        foreach (var a in await client.Get<List<LidarrAlbum>>("album?" + string.Join('&', batch.Select(id => $"albumIds={id}")), ct))
                            albums[(instance.Id, a.Id)] = a;
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    errors.Add($"{instance.Name}: {(e is InvalidOperationException ? e.Message : ArrErrors.Describe(e, ArrApp.Lidarr))}");
                }
            }
            var live = instances.Select(i => i.Id).ToHashSet();
            return Results.Ok(new LikedSongs(likes.Where(l => live.Contains(l.InstanceId)).Select(l =>
            {
                var t = tracks.GetValueOrDefault((l.InstanceId, l.TrackId));
                var a = albums.GetValueOrDefault((l.InstanceId, t?.AlbumId ?? l.AlbumId));
                return new LikedSong(l.InstanceId, l.TrackId, t is { HasFile: true } ? t.TrackFileId : 0, t?.Title ?? l.Title, l.Artist,
                    a?.Title ?? l.Album, l.ArtistId, t?.AlbumId ?? l.AlbumId, a?.Images, l.LikedAt);
            }).ToList(), errors));
        });

        // Idempotent: liking a liked track refreshes its names and keeps its date.
        app.MapPut("/api/instances/{id:guid}/likes/{trackId:int}", (Guid id, int trackId, LikeIn body, HuntarrDb db, TimeProvider clock) =>
        {
            if (!db.Instances.Any(i => i.Id == id && i.DeletedAt == null && i.App == ArrApp.Lidarr)) return Results.NotFound();
            var like = db.LikedTracks.SingleOrDefault(l => l.InstanceId == id && l.TrackId == trackId);
            if (like is null) db.LikedTracks.Add(like = new LikedTrack { InstanceId = id, TrackId = trackId, LikedAt = clock.GetUtcNow().UtcDateTime });
            (like.Title, like.Artist, like.Album) = (Clip(body.Title), Clip(body.Artist), Clip(body.Album));
            (like.ArtistId, like.AlbumId) = (body.ArtistId, body.AlbumId);
            db.SaveChanges();
            return Results.Ok(like);
        });

        app.MapDelete("/api/instances/{id:guid}/likes/{trackId:int}", (Guid id, int trackId, HuntarrDb db) =>
        {
            db.LikedTracks.Where(l => l.InstanceId == id && l.TrackId == trackId).ExecuteDelete();
            return Results.NoContent();
        });
    }

    private static string Clip(string? s) => (s ?? "").Trim() is var t && t.Length > 300 ? t[..300] : t;
}
