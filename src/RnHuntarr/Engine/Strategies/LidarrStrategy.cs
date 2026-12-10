using RnHuntarr.Data;

namespace RnHuntarr.Engine.Strategies;

/// <summary>
/// Lidarr (§6.3, <c>/api/v1</c>): HUNT-LI-1 missing per artist (<c>ArtistSearch</c>), HUNT-LI-2 missing per album and
/// HUNT-LI-3 upgrade (one <c>AlbumSearch</c> for the batch). Reads all of <c>wanted/missing</c> / <c>wanted/cutoff</c>.
/// </summary>
public sealed class LidarrStrategy : IHuntStrategy
{
    private const int PageSize = 1000;
    private static readonly TimeSpan ArtistGap = TimeSpan.FromMilliseconds(100);

    public ArrApp App => ArrApp.Lidarr;

    public async Task HuntMissing(HuntContext hunt, CancellationToken ct)
    {
        var albums = await Wanted(hunt, "wanted/missing", ct);
        if (hunt.Instance.MissingMode == "album")
        {
            await SearchAlbums(hunt, HuntOperation.Missing,
                hunt.Select(albums, hunt.Instance.MissingCount, AlbumKey, Monitored, a => a.ReleaseDate), ct);
            return;
        }

        // Artist mode: the filters run per album with the artist key, so a recently searched artist drops out whole;
        // then artists are sampled (HUNT-28).
        var eligible = hunt.Select(albums, int.MaxValue, a => ArtistKey(a.ArtistId), Monitored, a => a.ReleaseDate);
        var artists = CandidateSelector.Select(eligible.GroupBy(a => a.ArtistId).ToList(), hunt.Instance.MissingCount, hunt.Random, _ => true);
        var first = true;
        foreach (var artist in artists)
        {
            if (!first) await Task.Delay(ArtistGap, hunt.Clock, ct);
            first = false;
            var list = artist.ToList();
            var name = list[0].Artist?.ArtistName ?? $"Artist {artist.Key}";
            // STAT-01: hunted grows by the albums this search covers.
            if (!await hunt.Search(HuntOperation.Missing, new { name = "ArtistSearch", artistId = artist.Key }, list.Count,
                    [ArtistKey(artist.Key), .. list.Select(AlbumKey)], [new HistoryItem(name, ArtistKey(artist.Key), Link(list[0].Artist))], wait: false, ct))
                return;
        }
    }

    public async Task HuntUpgrade(HuntContext hunt, CancellationToken ct) =>
        await SearchAlbums(hunt, HuntOperation.Upgrade,
            hunt.Select(await Wanted(hunt, "wanted/cutoff", ct), hunt.Instance.UpgradeCount, AlbumKey, Monitored), ct);

    private static Task<List<Album>> Wanted(HuntContext hunt, string path, CancellationToken ct) =>
        hunt.Client.GetAllPages<Album>(path + "?includeArtist=true" + (hunt.Instance.MonitoredOnly ? "&monitored=true" : ""), PageSize, ct);

    /// <summary>HUNT-LI-2/3: one AlbumSearch for the whole batch; stats and history per album (DEF-04).</summary>
    private static async Task SearchAlbums(HuntContext hunt, HuntOperation op, List<Album> albums, CancellationToken ct)
    {
        if (albums.Count == 0) return;
        await hunt.Search(op, new { name = "AlbumSearch", albumIds = albums.Select(a => a.Id).ToArray() }, albums.Count,
            albums.Select(AlbumKey).ToList(),
            albums.Select(a => new HistoryItem($"{a.Artist?.ArtistName ?? $"Artist {a.ArtistId}"} - {a.Title}", AlbumKey(a), Link(a.Artist))).ToList(),
            wait: false, ct);
    }

    private static bool Monitored(Album a) => a.Monitored && a.Artist?.Monitored != false; // HUNT-21

    private static string AlbumKey(Album a) => $"album:{a.Id}";

    private static string ArtistKey(int id) => $"artist:{id}";

    /// <summary>HIST-07: the artist page, for albums too.</summary>
    public static string? Link(Artist? a) => a?.ForeignArtistId is { Length: > 0 } id ? $"/artist/{Uri.EscapeDataString(id)}" : null;

    public sealed record Album(int Id, string? Title, int ArtistId, bool Monitored, DateTimeOffset? ReleaseDate, Artist? Artist);

    public sealed record Artist(int Id, string? ArtistName, bool Monitored, string? ForeignArtistId = null);
}
