using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>A saved reference to a Lidarr track (a like, a saved queue's song): its ids and a snapshot of its names.</summary>
public sealed record TrackRef(Guid InstanceId, int TrackId, int ArtistId, int AlbumId, string Title, string Artist, string Album);
/// <summary>A saved track with what playing it needs now; TrackFileId is 0 when it has no file (or Lidarr didn't answer).</summary>
public sealed record ResolvedTrack(Guid InstanceId, int TrackId, int TrackFileId, string Title, string Artist, string Album, int ArtistId, int AlbumId,
    List<ArrImage>? AlbumImages);

/// <summary>LIKE-02 / QUEUE-01: looks saved tracks up in Lidarr, for their current track file, title, album and cover.</summary>
public static class TrackLookup
{
    /// <summary>One result per ref, in order: null where its instance is gone or isn't Lidarr. One track and one album call per
    /// instance (in batches of 100); an instance that can't answer gives its tracks as saved, unplayable, and an error.</summary>
    public static async Task<(List<ResolvedTrack?> Tracks, List<string> Errors)> Resolve(IReadOnlyList<TrackRef> refs, HuntarrDb db,
        ArrClientFactory arr, CancellationToken ct)
    {
        var ids = refs.Select(r => r.InstanceId).ToHashSet();
        var instances = await db.Instances.AsNoTracking().Where(i => ids.Contains(i.Id) && i.DeletedAt == null && i.App == ArrApp.Lidarr).ToListAsync(ct);
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        var tracks = new Dictionary<(Guid, int), LidarrTrack>();
        var albums = new Dictionary<(Guid, int), LidarrAlbum>();
        var errors = new List<string>();
        foreach (var instance in instances)
        {
            var mine = refs.Where(r => r.InstanceId == instance.Id).ToList();
            try
            {
                if (instance.ApiUrl.Length == 0 || !instance.HasApiKey) throw new InvalidOperationException("This instance has no URL or API key set.");
                var client = arr.Create(instance, settings);
                foreach (var batch in mine.Select(r => r.TrackId).Distinct().Chunk(100))
                    foreach (var t in await client.Get<List<LidarrTrack>>("track?" + string.Join('&', batch.Select(id => $"trackIds={id}")), ct))
                        tracks[(instance.Id, t.Id)] = t;
                foreach (var batch in mine.Select(r => r.AlbumId).Where(id => id > 0).Distinct().Chunk(100))
                    foreach (var a in await client.Get<List<LidarrAlbum>>("album?" + string.Join('&', batch.Select(id => $"albumIds={id}")), ct))
                        albums[(instance.Id, a.Id)] = a;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                errors.Add($"{instance.Name}: {(e is InvalidOperationException ? e.Message : ArrErrors.Describe(e, ArrApp.Lidarr))}");
            }
        }
        var live = instances.Select(i => i.Id).ToHashSet();
        return (refs.Select(r =>
        {
            if (!live.Contains(r.InstanceId)) return null;
            var t = tracks.GetValueOrDefault((r.InstanceId, r.TrackId));
            var a = albums.GetValueOrDefault((r.InstanceId, t?.AlbumId ?? r.AlbumId));
            return new ResolvedTrack(r.InstanceId, r.TrackId, t is { HasFile: true } ? t.TrackFileId : 0, t?.Title ?? r.Title, r.Artist,
                a?.Title ?? r.Album, r.ArtistId, t?.AlbumId ?? r.AlbumId, a?.Images);
        }).ToList(), errors);
    }
}
