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
        var eligible = hunt.Select(albums, int.MaxValue, a => ArtistKey(a.ArtistId), Monitored, a => a.ReleaseDate);
        var artists = CandidateSelector.Select(eligible.GroupBy(a => a.ArtistId).ToList(), hunt.Instance.MissingCount, hunt.Random, _ => true);
        var first = true;
        foreach (var artist in artists)
        {
            if (!first) await Task.Delay(ArtistGap, hunt.Clock, ct);
            first = false;
            var list = artist.ToList();
            if (!hunt.CanSendCommand()) return;
            await UseProfile(hunt.Client, hunt.Instance, [list[0].Artist], ct);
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

    /// <summary>UPG-01: the albums <see cref="HuntUpgrade"/> chooses from.</summary>
    public async Task<List<UpgradeItem>> Upgrades(ArrClient client, Instance instance, DateTimeOffset now, CancellationToken ct) =>
        (await Wanted(client, instance, "wanted/cutoff", ct)).Where(a => !instance.MonitoredOnly || Monitored(a))
            .Select(a => new UpgradeItem(a.Id, Name(a), a.ReleaseDate, Link(a.Artist), Library: Library(a))).ToList();

    /// <summary>MISS-01: every missing album (monitored when monitored_only); those <see cref="HuntMissing"/> skips until
    /// released (skip_future) are flagged rather than left out.</summary>
    public async Task<List<UpgradeItem>> Missing(ArrClient client, Instance instance, DateTimeOffset now, CancellationToken ct) =>
        (await Wanted(client, instance, "wanted/missing", ct))
            .Where(a => !instance.MonitoredOnly || Monitored(a))
            .Select(a => new UpgradeItem(a.Id, Name(a), a.ReleaseDate, Link(a.Artist), MissingList.NotReleased(instance, a.ReleaseDate, now), Library(a),
                Tracks: a.Statistics is { TrackCount: > 0 } st ? $"{st.TrackFileCount} / {st.TrackCount}" : null)).ToList();

    /// <summary>UPG-02.</summary>
    public Task Ignore(ArrClient client, int id, CancellationToken ct) =>
        client.Put("album/monitor", new { albumIds = new[] { id }, monitored = false }, ct);

    private static Task<List<Album>> Wanted(HuntContext hunt, string path, CancellationToken ct) => Wanted(hunt.Client, hunt.Instance, path, ct);

    private static Task<List<Album>> Wanted(ArrClient client, Instance instance, string path, CancellationToken ct) =>
        client.GetAllPages<Album>(path + "?includeArtist=true" + (instance.MonitoredOnly ? "&monitored=true" : ""), PageSize, ct);

    private static string Name(Album a) => $"{a.Artist?.ArtistName ?? $"Artist {a.ArtistId}"} - {a.Title}";

    /// <summary>HUNT-LI-2/3: one AlbumSearch for the whole batch; stats and history per album (DEF-04).</summary>
    private static async Task SearchAlbums(HuntContext hunt, HuntOperation op, List<Album> albums, CancellationToken ct)
    {
        if (albums.Count == 0) return;
        if (hunt.CanSendCommand()) await UseProfile(hunt.Client, hunt.Instance, albums.Select(a => a.Artist), ct);
        await hunt.Search(op, new { name = "AlbumSearch", albumIds = albums.Select(a => a.Id).ToArray() }, albums.Count,
            albums.Select(AlbumKey).ToList(),
            albums.Select(a => new HistoryItem(Name(a), AlbumKey(a), Link(a.Artist), Library(a))).ToList(),
            wait: false, ct);
    }

    /// <summary>
    /// LPROF-01: Lidarr judges every release by its artist's quality profile and a search can't name another, so the artists
    /// about to be searched are moved to the instance's chosen profile first. They keep it: the import checks it too.
    /// </summary>
    public static async Task UseProfile(ArrClient client, Instance instance, IEnumerable<Artist?> artists, CancellationToken ct)
    {
        if (instance.QualityProfileId is not { } profile) return;
        var ids = artists.OfType<Artist>().Where(a => a.QualityProfileId != profile).Select(a => a.Id).Distinct().ToArray();
        if (ids.Length == 0) return;
        // Searching anyway would download at the quality the user wanted to avoid, so a deleted profile stops the search.
        if ((await client.Get<List<RadarrProfile>>("qualityprofile", ct)).All(p => p.Id != profile)) throw new MissingQualityProfile();
        await client.Put("artist/editor", new { artistIds = ids, qualityProfileId = profile }, ct);
    }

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

    public sealed record Artist(int Id, string? ArtistName, bool Monitored, string? ForeignArtistId = null, int QualityProfileId = 0);
}

/// <summary>LPROF-01: the chosen quality profile is gone from Lidarr.</summary>
public sealed class MissingQualityProfile() : Exception("The quality profile chosen for searches is no longer in Lidarr. Pick another one on the Lidarr page.");
