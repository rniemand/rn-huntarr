using RnHuntarr.Arr;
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
        var eligible = hunt.Select(albums.Where(a => !hunt.IsSkipped(AlbumKey(a))), int.MaxValue, a => ArtistKey(a.ArtistId), Monitored, a => a.ReleaseDate);
        var artists = CandidateSelector.Select(eligible.GroupBy(a => a.ArtistId).ToList(), hunt.Instance.MissingCount, hunt.Random,
            g => g.Any(a => !hunt.IsRecent(AlbumKey(a))), // STATE-09
            hunt.Instance.NewestFirst ? g => hunt.LatestDue(g, AlbumKey, a => a.ReleaseDate) : null);
        var first = true;
        foreach (var artist in artists)
        {
            if (!first) await Task.Delay(ArtistGap, hunt.Clock, ct);
            first = false;
            var list = artist.ToList();
            // STATE-11: an ArtistSearch would search a skipped album too, so then only the others, those due, are searched.
            if (hunt.HasSkips && (await hunt.Client.Get<List<Album>>($"album?artistId={artist.Key}", ct)).Any(a => hunt.IsSkipped(AlbumKey(a))))
            {
                if (!await SearchAlbums(hunt, HuntOperation.Missing, list.Where(a => !hunt.IsRecent(AlbumKey(a))).ToList(), ct)) return;
                continue;
            }
            await SearchProfile.Apply(hunt, Profiles([list[0].Artist]), ct);
            var name = list[0].Artist?.ArtistName ?? $"Artist {artist.Key}";
            // STAT-01: hunted grows by the albums this search covers.
            if (!await hunt.Search(HuntOperation.Missing, new { name = "ArtistSearch", artistId = artist.Key }, list.Count,
                    [ArtistKey(artist.Key), .. list.Select(AlbumKey)], [new HistoryItem(name, ArtistKey(artist.Key), Link(list[0].Artist))], wait: false, ct))
                return;
        }
    }

    public async Task HuntUpgrade(HuntContext hunt, CancellationToken ct) =>
        await SearchAlbums(hunt, HuntOperation.Upgrade,
            hunt.Select(await Wanted(hunt, "wanted/cutoff", ct), hunt.Instance.UpgradeCount, AlbumKey, Monitored,
                a => a.ReleaseDate, skipFuture: false), ct); // the date only orders them (HUNT-30)

    /// <summary>UPG-01: the albums <see cref="HuntUpgrade"/> chooses from.</summary>
    public async Task<List<UpgradeItem>> Upgrades(ArrClient client, Instance instance, DateTimeOffset now, CancellationToken ct) =>
        (await Wanted(client, instance, "wanted/cutoff", ct)).Where(a => !instance.MonitoredOnly || Monitored(a))
            .Select(a => new UpgradeItem(a.Id, Name(a), a.ReleaseDate, Link(a.Artist), Library: Library(a), OffTag: !instance.AllowsTags(a.Artist?.Tags))).ToList();

    /// <summary>MISS-01: every missing album (monitored when monitored_only); those <see cref="HuntMissing"/> skips until
    /// released (skip_future) are flagged rather than left out.</summary>
    public async Task<List<UpgradeItem>> Missing(ArrClient client, Instance instance, DateTimeOffset now, CancellationToken ct) =>
        (await Wanted(client, instance, "wanted/missing", ct))
            .Where(a => !instance.MonitoredOnly || Monitored(a))
            .Select(a => new UpgradeItem(a.Id, Name(a), a.ReleaseDate, Link(a.Artist), MissingList.NotReleased(instance, a.ReleaseDate, now), Library(a),
                Tracks: a.Statistics is { TrackCount: > 0 } st ? $"{st.TrackFileCount} / {st.TrackCount}" : null,
                OffTag: !instance.AllowsTags(a.Artist?.Tags), Group: instance.MissingMode == "album" ? null : ArtistKey(a.ArtistId))).ToList();

    /// <summary>UPG-02.</summary>
    public Task Ignore(ArrClient client, int id, CancellationToken ct) =>
        client.Put("album/monitor", new { albumIds = new[] { id }, monitored = false }, ct);

    private static async Task<List<Album>> Wanted(HuntContext hunt, string path, CancellationToken ct) =>
        (await Wanted(hunt.Client, hunt.Instance, path, ct)).Where(a => hunt.Instance.AllowsTags(a.Artist?.Tags)).ToList(); // HUNT-29

    private static Task<List<Album>> Wanted(ArrClient client, Instance instance, string path, CancellationToken ct) =>
        client.GetAllPages<Album>(path + "?includeArtist=true" + (instance.MonitoredOnly ? "&monitored=true" : ""), PageSize, ct);

    private static string Name(Album a) => $"{a.Artist?.ArtistName ?? $"Artist {a.ArtistId}"} - {a.Title}";

    /// <summary>HUNT-LI-2/3: one AlbumSearch for the whole batch; stats and history per album (DEF-04). False when the cap is used up.</summary>
    private static async Task<bool> SearchAlbums(HuntContext hunt, HuntOperation op, List<Album> albums, CancellationToken ct)
    {
        if (albums.Count == 0) return true;
        await SearchProfile.Apply(hunt, Profiles(albums.Select(a => a.Artist)), ct);
        return await hunt.Search(op, new { name = "AlbumSearch", albumIds = albums.Select(a => a.Id).ToArray() }, albums.Count,
            albums.Select(AlbumKey).ToList(),
            albums.Select(a => new HistoryItem(Name(a), AlbumKey(a), Link(a.Artist), Library(a))).ToList(),
            wait: false, ct);
    }

    /// <summary>LPROF-01: the artists to move to the chosen profile.</summary>
    public static IEnumerable<(int, int)> Profiles(IEnumerable<Artist?> artists) => artists.OfType<Artist>().Select(a => (a.Id, a.QualityProfileId));

    private static bool Monitored(Album a) => a.Monitored && a.Artist?.Monitored != false; // HUNT-21

    private static string AlbumKey(Album a) => $"album:{a.Id}";

    /// <summary>LIB-23: the album page in the library browser.</summary>
    private static string Library(Album a) => $"/{a.ArtistId}/{a.Id}";

    private static string ArtistKey(int id) => $"artist:{id}";

    /// <summary>HIST-08: artist and album keys (albums link to their artist), via the artist list and batched <c>album?albumIds=</c>.</summary>
    public async Task<Dictionary<string, string>> Links(ArrClient client, IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var artistOf = new Dictionary<string, int>();
        foreach (var key in keys)
            if (key.StartsWith("artist:") && int.TryParse(key[7..], out var a)) artistOf[key] = a;
        var albumIds = keys.Where(k => k.StartsWith("album:")).Select(k => int.TryParse(k[6..], out var id) ? id : 0).Where(id => id > 0).ToList();
        foreach (var batch in albumIds.Chunk(SonarrStrategy.LinkBatch))
            foreach (var album in await client.Get<List<Album>>("album?" + string.Join("&", batch.Select(i => $"albumIds={i}")), ct))
                artistOf[AlbumKey(album)] = album.ArtistId;
        if (artistOf.Count == 0) return [];

        var artists = (await client.Get<List<Artist>>("artist", ct)).ToDictionary(a => a.Id);
        return artistOf.Where(k => artists.ContainsKey(k.Value) && Link(artists[k.Value]) is not null)
            .ToDictionary(k => k.Key, k => Link(artists[k.Value])!);
    }

    /// <summary>HIST-07: the artist page, for albums too.</summary>
    public static string? Link(Artist? a) => a?.ForeignArtistId is { Length: > 0 } id ? $"/artist/{Uri.EscapeDataString(id)}" : null;

    public sealed record Album(int Id, string? Title, int ArtistId, bool Monitored, DateTimeOffset? ReleaseDate, Artist? Artist,
        Arr.LidarrStatistics? Statistics = null);

    public sealed record Artist(int Id, string? ArtistName, bool Monitored, string? ForeignArtistId = null, int QualityProfileId = 0, List<int>? Tags = null);
}
