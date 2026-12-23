using System.Net;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine.Strategies;

/// <summary>
/// Radarr (§6.3): HUNT-RA-1 missing and HUNT-RA-2 upgrade, one MoviesSearch per movie, no wait. Uses
/// <c>wanted/missing</c> and <c>wanted/cutoff</c> (OPS-05, D-14); on a Radarr without them (404) falls back to
/// <c>movie</c>, plus <c>qualityprofile</c> ranks for upgrades.
/// </summary>
public sealed class RadarrStrategy(ILogger<RadarrStrategy> log) : IHuntStrategy
{
    private const int PageSize = 1000;

    public ArrApp App => ArrApp.Radarr;

    public async Task HuntMissing(HuntContext hunt, CancellationToken ct)
    {
        var movies = await Wanted(hunt.Client, hunt.Instance, "wanted/missing", ct)
            ?? (await hunt.Client.Get<List<Movie>>("movie", ct)).Where(m => !m.HasFile).ToList();
        var releaseType = hunt.Instance.ReleaseType;
        var picked = hunt.Select(movies.Where(m => hunt.Instance.AllowsTags(m.Tags)), hunt.Instance.MissingCount, Key, m => m.Monitored, m => ReleaseDate(m, releaseType));
        await Search(hunt, HuntOperation.Missing, picked, ct);
    }

    public async Task HuntUpgrade(HuntContext hunt, CancellationToken ct)
    {
        var picked = hunt.Select((await CutoffUnmet(hunt.Client, hunt.Instance, ct)).Where(m => hunt.Instance.AllowsTags(m.Tags)), hunt.Instance.UpgradeCount, Key, m => m.Monitored,
            m => ReleaseDate(m, hunt.Instance.ReleaseType), skipFuture: false); // the date only orders them (HUNT-30)
        await Search(hunt, HuntOperation.Upgrade, picked, ct);
    }

    private async Task<List<Movie>> CutoffUnmet(ArrClient client, Instance instance, CancellationToken ct) =>
        await Wanted(client, instance, "wanted/cutoff", ct) ?? await CutoffUnmetFromLibrary(client, ct);

    /// <summary>UPG-01: the movies <see cref="HuntUpgrade"/> chooses from.</summary>
    public async Task<List<UpgradeItem>> Upgrades(ArrClient client, Instance instance, DateTimeOffset now, CancellationToken ct) =>
        (await CutoffUnmet(client, instance, ct)).Where(m => !instance.MonitoredOnly || m.Monitored)
            .Select(m => new UpgradeItem(m.Id, Name(m), ReleaseDate(m, instance.ReleaseType), Link(m), Library: $"/{m.Id}",
                Quality: m.MovieFile?.Quality?.Quality?.Name, OffTag: !instance.AllowsTags(m.Tags))).ToList();

    /// <summary>MISS-01: every missing movie (monitored when monitored_only), as Radarr counts them; those
    /// <see cref="HuntMissing"/> skips until released (skip_future) are flagged rather than left out.</summary>
    public async Task<List<UpgradeItem>> Missing(ArrClient client, Instance instance, DateTimeOffset now, CancellationToken ct) =>
        ((await Wanted(client, instance, "wanted/missing", ct)) ?? (await client.Get<List<Movie>>("movie", ct)).Where(m => !m.HasFile).ToList())
            .Where(m => !instance.MonitoredOnly || m.Monitored)
            .Select(m => (Movie: m, Date: ReleaseDate(m, instance.ReleaseType)))
            .Select(m => new UpgradeItem(m.Movie.Id, Name(m.Movie), m.Date, Link(m.Movie), MissingList.NotReleased(instance, m.Date, now), $"/{m.Movie.Id}",
                OffTag: !instance.AllowsTags(m.Movie.Tags))).ToList();

    /// <summary>UPG-02.</summary>
    public Task Ignore(ArrClient client, int id, CancellationToken ct) =>
        client.Put("movie/editor", new { movieIds = new[] { id }, monitored = false }, ct);

    /// <summary>All records of a wanted list, or null when this Radarr doesn't have the endpoint.</summary>
    private async Task<List<Movie>?> Wanted(ArrClient client, Instance instance, string path, CancellationToken ct)
    {
        var monitored = instance.MonitoredOnly ? "?monitored=true" : "";
        try
        {
            var movies = await client.GetAllPages<Movie>(path + monitored, PageSize, ct);
            log.LogDebug("Using {Path}: {Count} movies", path, movies.Count);
            return movies;
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            log.LogDebug("{Path} not available; using the movie list", path);
            return null;
        }
    }

    /// <summary>HUNT-RA-2 fallback: a movie with a file whose quality ranks below its profile's cutoff.</summary>
    private static async Task<List<Movie>> CutoffUnmetFromLibrary(ArrClient client, CancellationToken ct)
    {
        var profiles = (await client.Get<List<QualityProfile>>("qualityprofile", ct)).ToDictionary(p => p.Id, p => (Ranks: Ranks(p), p.Cutoff));
        return (await client.Get<List<Movie>>("movie", ct))
            .Where(m => m.HasFile && m.MovieFile?.Quality?.Quality?.Id is { } quality
                && profiles.TryGetValue(m.QualityProfileId, out var profile)
                && profile.Ranks.TryGetValue(quality, out var have)
                && profile.Ranks.TryGetValue(profile.Cutoff, out var want)
                && have < want)
            .ToList();
    }

    /// <summary>
    /// Rank of each quality in a profile, lowest first (the API lists items lowest to highest). Qualities in a group
    /// share the group's rank, and the group's own id is ranked too, because the cutoff can be a group (DEF-07).
    /// Radarr numbers groups from 1000, so they don't clash with quality ids.
    /// </summary>
    public static Dictionary<int, int> Ranks(QualityProfile profile)
    {
        var ranks = new Dictionary<int, int>();
        for (var rank = 0; rank < profile.Items.Count; rank++)
        {
            var item = profile.Items[rank];
            if (item.Quality is { } q) ranks[q.Id] = rank;
            if (item.Items is { Count: > 0 } children)
            {
                if (item.Id is { } groupId) ranks[groupId] = rank;
                foreach (var child in children)
                    if (child.Quality is { } cq) ranks[cq.Id] = rank;
            }
        }
        return ranks;
    }

    /// <summary>HUNT-22: the date <c>release_type</c> points at.</summary>
    public static DateTimeOffset? ReleaseDate(Movie movie, string? releaseType) => releaseType switch
    {
        "digital" => movie.DigitalRelease,
        "cinema" => movie.InCinemas,
        _ => movie.PhysicalRelease,
    };

    private static string Key(Movie m) => $"movie:{m.Id}";

    /// <summary>HIST-08: movie keys, via the movie list.</summary>
    public async Task<Dictionary<string, string>> Links(ArrClient client, IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        if (!keys.Any(k => k.StartsWith("movie:"))) return [];
        var wanted = keys.ToHashSet();
        return (await client.Get<List<Movie>>("movie", ct))
            .Where(m => wanted.Contains(Key(m)) && Link(m) is not null)
            .ToDictionary(Key, m => Link(m)!);
    }

    /// <summary>HIST-07: the movie page (Radarr's slug is the TMDb id from v4 on).</summary>
    public static string? Link(Movie m) => m.TitleSlug is { Length: > 0 } slug ? $"/movie/{Uri.EscapeDataString(slug)}" : null;

    private static string Name(Movie m) => m.Year > 0 ? $"{m.Title} ({m.Year})" : m.Title ?? $"Movie {m.Id}";

    private static async Task Search(HuntContext hunt, HuntOperation op, List<Movie> movies, CancellationToken ct)
    {
        foreach (var m in movies)
        {
            await SearchProfile.Apply(hunt, [(m.Id, m.QualityProfileId)], ct);
            if (!await hunt.Search(op, new { name = "MoviesSearch", movieIds = new[] { m.Id } }, 1, [Key(m)],
                    [new HistoryItem(Name(m), Key(m), Link(m))], wait: false, ct))
                return;
        }
    }

    public sealed record Movie(
        int Id, string? Title, int Year, bool Monitored, bool HasFile, int QualityProfileId,
        DateTimeOffset? InCinemas, DateTimeOffset? PhysicalRelease, DateTimeOffset? DigitalRelease, MovieFile? MovieFile,
        string? TitleSlug = null, List<int>? Tags = null);

    public sealed record MovieFile(FileQuality? Quality);

    public sealed record FileQuality(QualityRef? Quality);

    public sealed record QualityRef(int Id, string? Name);

    public sealed record QualityProfile(int Id, string? Name, int Cutoff, List<ProfileItem> Items);

    public sealed record ProfileItem(int? Id, string? Name, QualityRef? Quality, List<ProfileItem>? Items, bool Allowed);
}
