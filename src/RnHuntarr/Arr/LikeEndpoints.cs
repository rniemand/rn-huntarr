using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

public sealed record LikeIn(string? Title, string? Artist, string? Album, int ArtistId, int AlbumId);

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
