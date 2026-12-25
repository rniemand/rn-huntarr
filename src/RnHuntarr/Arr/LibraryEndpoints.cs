using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Engine.Strategies;
using RnHuntarr.Transcode;

namespace RnHuntarr.Arr;

/// <summary>An *arr image; <c>url</c> is the instance's own <c>/MediaCover/…</c> path, fetched through the cover endpoint (LIB-07).</summary>
public sealed record ArrImage(string? CoverType, string? Url);

/// <summary>MEDIA-09: a score out of 10. Sonarr gives one; Radarr one per site.</summary>
public sealed record ArrRating(double Value);
public sealed record RadarrRatings(ArrRating? Imdb = null, ArrRating? Tmdb = null);

public sealed record SonarrStatistics(int EpisodeFileCount, int EpisodeCount, int TotalEpisodeCount, long SizeOnDisk,
    DateTimeOffset? NextAiring = null, DateTimeOffset? PreviousAiring = null); // REQ-20: a season's
public sealed record SonarrSeason(int SeasonNumber, bool Monitored, SonarrStatistics? Statistics, List<ArrImage>? Images);
public sealed record SonarrSeries(int Id, string Title, int Year, string? Status, string? Network, bool Monitored,
    string? TitleSlug, string? Overview, List<SonarrSeason>? Seasons, SonarrStatistics? Statistics, List<ArrImage>? Images,
    string? Link = null, string? Path = null, int QualityProfileId = 0, // LIB-61
    List<string>? Genres = null, DateTimeOffset? Added = null, ArrRating? Ratings = null, // MEDIA-09
    string? Certification = null, int Runtime = 0, // MEDIA-12
    DateTimeOffset? PreviousAiring = null, // CLEAN-03
    int TvdbId = 0, // PLEX-09
    bool Favorite = false, // LIB-103
    int TmdbId = 0, // MEDIA-32
    ArrLanguage? OriginalLanguage = null, // SUBS-18
    DateTimeOffset? FirstAired = null); // REQ-20
/// <summary>SUBS-18: a language as Sonarr and Radarr name it: "Japanese".</summary>
public sealed record ArrLanguage(string? Name);
public sealed record SonarrEpisode(int Id, int SeasonNumber, int EpisodeNumber, string? Title, DateTimeOffset? AirDateUtc,
    bool HasFile, bool Monitored, int EpisodeFileId = 0, string? Quality = null, long? Size = null, int SeriesId = 0,
    bool Encoded = false, EncodeStatus? Encoding = null, // VENC-05: has an encoded copy; queued, running or held to encode
    string? Overview = null, int Runtime = 0, // MEDIA-12
    string? Codec = null, string? Uhd = null, // MEDIA-19, 20
    List<string>? Audio = null, List<string>? Subtitles = null); // MEDIA-63
/// <summary>LIB-22: an episode in Sonarr's calendar, with its show's title (Sonarr's <c>includeSeries</c>).</summary>
public sealed record SonarrCalendarIn(int Id, int SeriesId, int SeasonNumber, int EpisodeNumber, string? Title, DateTimeOffset? AirDateUtc,
    bool HasFile, bool Monitored, SonarrSeriesTitle? Series);
public sealed record SonarrSeriesTitle(string? Title);
public sealed record SonarrCalendarEpisode(int Id, int SeriesId, string? SeriesTitle, int SeasonNumber, int EpisodeNumber, string? Title,
    DateTimeOffset? AirDateUtc, bool HasFile, bool Monitored)
{
    public static SonarrCalendarEpisode From(SonarrCalendarIn e) =>
        new(e.Id, e.SeriesId, e.Series?.Title, e.SeasonNumber, e.EpisodeNumber, e.Title, e.AirDateUtc, e.HasFile, e.Monitored);
}
/// <summary>LIB-23: a movie in Radarr's calendar, with the release dates that put it there.</summary>
public sealed record RadarrCalendarMovie(int Id, string Title, int Year, DateTimeOffset? InCinemas, DateTimeOffset? DigitalRelease,
    DateTimeOffset? PhysicalRelease, bool HasFile, bool Monitored, bool IsAvailable);
/// <summary>LIB-24: an album in Lidarr's calendar, with its artist's name (Lidarr's <c>includeArtist</c>).</summary>
public sealed record LidarrCalendarIn(int Id, int ArtistId, string Title, string? AlbumType, DateTimeOffset? ReleaseDate, bool Monitored,
    LidarrStatistics? Statistics, LidarrArtistName? Artist);
public sealed record LidarrArtistName(string? ArtistName);
public sealed record LidarrCalendarAlbum(int Id, int ArtistId, string? ArtistName, string Title, string? AlbumType, DateTimeOffset? ReleaseDate,
    bool Monitored, LidarrStatistics? Statistics)
{
    public static LidarrCalendarAlbum From(LidarrCalendarIn a) =>
        new(a.Id, a.ArtistId, a.Artist?.ArtistName, a.Title, a.AlbumType, a.ReleaseDate, a.Monitored, a.Statistics);
}
public sealed record SonarrEpisodeFile(int Id, long Size, RadarrQuality? Quality, int SeriesId = 0, int SeasonNumber = 0,
    string? Path = null, string? SceneName = null, string? ReleaseGroup = null, RadarrMediaInfo? MediaInfo = null); // same quality shape as Radarr's
/// <summary>CACHE-01: a show's episodes and episode files, cached together as <c>episodes/{seriesId}</c>.</summary>
public sealed record SonarrEpisodesIn(List<SonarrEpisode> Episodes, List<SonarrEpisodeFile> Files);
/// <summary>MEDIA-07: Sonarr's newest imports (its history, with <c>includeEpisode</c>), cached as <c>imports</c>.</summary>
public sealed record SonarrImportsIn(List<SonarrImport> Records);
public sealed record SonarrImport(string? EventType, DateTimeOffset Date, int SeriesId, int EpisodeId, SonarrImportEpisode? Episode = null);
public sealed record SonarrImportEpisode(int SeasonNumber, int EpisodeNumber, string? Title, bool HasFile);
/// <summary>LIB-56: the Encoded tab's tree: a show, its seasons and their episodes with an encoded copy (its file name and size).</summary>
public sealed record EncodedShow(int Id, string Title, List<EncodedSeason> Seasons);
public sealed record EncodedSeason(int SeasonNumber, List<EncodedEpisode> Episodes);
public sealed record EncodedEpisode(int Id, int EpisodeNumber, string? Title, int EpisodeFileId, string Name, long Size);

public sealed record RadarrQualityName(string? Name);
public sealed record RadarrQuality(RadarrQualityName? Quality);
public sealed record RadarrMovieFile(int Id, RadarrQuality? Quality, int MovieId = 0, string? Path = null,
    long Size = 0, string? RelativePath = null, RadarrMediaInfo? MediaInfo = null, string? SceneName = null, string? ReleaseGroup = null,
    DateTimeOffset? DateAdded = null);
public sealed record RadarrMediaInfo(string? Resolution = null, string? VideoCodec = null, string? AudioCodec = null,
    string? AudioLanguages = null, string? Subtitles = null, // SUBS-01: "eng/fre"; Sonarr's has the same shape
    string? VideoDynamicRange = null); // MEDIA-20: "HDR" or empty
/// <summary>LIB-35: a row of the movie page's files table: Radarr's file, or an encoded copy (kind <c>encoded</c>). VENC-18: Version names a copy
/// made with Encode as (null for the plain one); Preset is what it was encoded with, when known.</summary>
public sealed record MovieFileRow(string Kind, string Name, long Size, string? Quality = null, string? Resolution = null, string? VideoCodec = null,
    string? AudioCodec = null, string? Version = null, string? Preset = null);
/// <summary>VENC-18: an encode of the movie's file that's waiting or running; Version: made with Encode as.</summary>
public sealed record MovieEncode(string Preset, bool Version, EncodeStatus Status);
public sealed record RadarrMovieIn(int Id, string Title, int Year, string? Status, string? Studio, bool Monitored, bool HasFile,
    bool IsAvailable, long SizeOnDisk, string? Overview, int Runtime, RadarrMovieFile? MovieFile, List<ArrImage>? Images,
    string? TitleSlug = null, string? Certification = null,
    List<string>? Genres = null, DateTimeOffset? Added = null, RadarrRatings? Ratings = null, // MEDIA-09
    int QualityProfileId = 0, // LIB-66
    int TmdbId = 0, // LIB-69
    string? YouTubeTrailerId = null, RadarrMovieCollection? Collection = null, // MEDIA-32
    ArrLanguage? OriginalLanguage = null, // SUBS-18
    DateTimeOffset? InCinemas = null, DateTimeOffset? DigitalRelease = null, DateTimeOffset? PhysicalRelease = null); // REQ-20
public sealed record RadarrMovieCollection(string? Title, int TmdbId);
/// <summary>MEDIA-32: someone in a movie's cast or crew (<c>credit?movieId=</c>).</summary>
public sealed record RadarrCredit(string? PersonName, string? Character, int Order, string? Type, List<RemoteImage>? Images, int PersonTmdbId = 0, string? Job = null);
public sealed record RadarrMovie(int Id, string Title, int Year, string? Status, string? Studio, bool Monitored, bool HasFile,
    bool IsAvailable, long SizeOnDisk, string? Overview, int Runtime, string? Quality, List<ArrImage>? Images, string? Link = null,
    int MovieFileId = 0, bool Encoded = false, EncodeStatus? Encoding = null, // VENC-05
    string? Certification = null, // LIB-31: the age rating (PG-13, R…), for filtering
    bool Favorite = false, // LIB-34
    List<MovieFileRow>? Files = null, // LIB-35: on the movie page; in the list only the encoded copies (VENC-18)
    List<MovieEncode>? Queue = null, // VENC-18: on the movie page only
    List<string>? Genres = null, double? Rating = null, // MEDIA-11
    string? Codec = null, string? Uhd = null, // MEDIA-19, 20
    int QualityProfileId = 0, // LIB-66
    List<string>? Audio = null, List<string>? Subtitles = null) // MEDIA-63: on the movie page only
{
    public static RadarrMovie From(RadarrMovieIn m) => new(m.Id, m.Title, m.Year, m.Status,
        m.Studio, m.Monitored, m.HasFile, m.IsAvailable, m.SizeOnDisk, m.Overview, m.Runtime, m.MovieFile?.Quality?.Quality?.Name, m.Images,
        MovieFileId: m.MovieFile?.Id ?? 0, QualityProfileId: m.QualityProfileId,
        Certification: string.IsNullOrWhiteSpace(m.Certification) ? null : m.Certification.Trim(),
        Genres: m.Genres, Rating: Media.MediaEndpoints.Score(m.Ratings),
        Codec: Media.MediaPlan.Codec(m.MovieFile?.Path, m.MovieFile?.MediaInfo), Uhd: Media.MediaPlan.Uhd(m.MovieFile?.MediaInfo));
}

/// <summary>DISC-01: a movie on Radarr's Discover list (<c>importlist/movie</c>).</summary>
public sealed record RadarrDiscoverIn(int TmdbId, string Title, int Year, string? Overview, List<string>? Genres, bool IsExcluded,
    bool IsExisting, bool IsRecommendation, bool IsTrending, bool IsPopular, List<RemoteImage>? Images = null,
    string? Certification = null);
public sealed record RemoteImage(string? CoverType, string? RemoteUrl);
public sealed partial record DiscoverMovie(int TmdbId, string Title, int Year, string? Overview, List<string>? Genres, bool Recommended,
    bool Trending, bool Popular, string Link, string? Poster, string? Certification = null) // DISC-05
{
    public static DiscoverMovie From(RadarrDiscoverIn m) => new(m.TmdbId, m.Title, m.Year, m.Overview, m.Genres, m.IsRecommendation,
        m.IsTrending, m.IsPopular, $"https://www.themoviedb.org/movie/{m.TmdbId}", PosterOf(m.Images),
        string.IsNullOrWhiteSpace(m.Certification) ? null : m.Certification.Trim());

    // DISC-04: the TMDB poster ("…/t/p/original/x.jpg") at thumbnail size; only TMDB, the one outside image host the CSP allows.
    public static string? PosterOf(List<RemoteImage>? images) =>
        images?.FirstOrDefault(i => i.CoverType == "poster")?.RemoteUrl is { } url
            && TmdbImage().Match(url) is { Success: true } m ? $"https://image.tmdb.org/t/p/w92/{m.Groups[1].Value}" : null;

    [GeneratedRegex(@"^https://image\.tmdb\.org/t/p/\w+/([\w-]+\.(?:jpg|jpeg|png))$")]
    private static partial Regex TmdbImage();
}
public sealed record RadarrProfile(int Id, string Name);

public sealed record ArrTag(int Id, string Label);
public sealed record RadarrRootFolder(string Path);
public sealed record Discover(List<DiscoverMovie> Movies, List<RadarrProfile> Profiles, List<string> RootFolders);
/// <summary>LIB-69: a Radarr collection as Radarr lists it, with every movie in it whether it's in the library or not.</summary>
public sealed record RadarrCollectionIn(int Id, string Title, string? Overview, bool Monitored, string? RootFolderPath, int QualityProfileId,
    bool SearchOnAdd, List<RadarrCollectionMovieIn>? Movies);
public sealed record RadarrCollectionMovieIn(int TmdbId, string Title, int Year, string? Status, List<RemoteImage>? Images);
public sealed record RadarrExclusionIn(int TmdbId);
public sealed record RadarrCollectionsIn(List<RadarrCollectionIn> Collections, List<int> Excluded, List<RadarrProfile> Profiles, List<string> RootFolders);
/// <summary>LIB-69: MovieId: in the library. Out: in cinemas or released.</summary>
public sealed record CollectionMovie(int TmdbId, string Title, int Year, bool Out, bool Ignored, string Link, string? Poster, int? MovieId, bool HasFile, bool Monitored);
public sealed record MovieCollection(int Id, string Title, string? Overview, bool Monitored, string? RootFolder, int QualityProfileId, bool SearchOnAdd,
    List<CollectionMovie> Movies);
public sealed record MovieCollections(List<MovieCollection> Collections, List<RadarrProfile> Profiles, List<string> RootFolders);
/// <summary>Monitor (SDISC-04): which of a show's episodes to download; all when it isn't given. Shows only.</summary>
public sealed record DiscoverAdd(int? QualityProfileId, string? RootFolder, string? Monitor = null);

/// <summary>LDISC-01: a Lidarr artist as a ListenBrainz seed, an import list exclusion, and a root folder with its default metadata profile.</summary>
public sealed record LidarrSeed(string ArtistName, string? ForeignArtistId, DateTimeOffset? Added);
public sealed record LidarrExclusionIn(string? ForeignId);
public sealed record LidarrRootFolder(string Path, int DefaultMetadataProfileId);
/// <summary>
/// LDISC-01: an artist ListenBrainz finds similar to <paramref name="SimilarTo"/>; <paramref name="Comment"/> is MusicBrainz's
/// disambiguation ("US grunge band"), <paramref name="Score"/> sums its scaled scores.
/// </summary>
public sealed record DiscoverArtist(string Mbid, string Name, string? Comment, double Score, List<string> SimilarTo, string Link);
/// <summary>SDISC-01: a Sonarr show as a TMDB seed, an import list exclusion, and a show TMDB recommends.</summary>
public sealed record SonarrSeed(string Title, int TmdbId, DateTimeOffset? Added);
public sealed record SonarrExclusionIn(string? Title);
/// <summary>DISC-06: an import list exclusion, by the id its *arr goes by.</summary>
public sealed record ArrExclusionIn(int Id, int TmdbId, int TvdbId, string? ForeignId);
public sealed record DiscoverShow(int TmdbId, string Title, int Year, string? Overview, List<string> Genres, List<string> SimilarTo,
    string Link, string? Poster);
public sealed record SeriesDiscover(bool Configured, List<DiscoverShow> Shows, List<RadarrProfile> Profiles, List<string> RootFolders);
public sealed record ArtistDiscover(List<DiscoverArtist> Artists, List<RadarrProfile> Profiles, List<string> RootFolders);

/// <summary>FIND-01: a hit of Sonarr's, Radarr's or Lidarr's lookup; <paramref name="Id"/> is set when it is in the library already.</summary>
public sealed record LookupIn(int Id, string? Title, string? ArtistName, int Year, string? Disambiguation, string? Overview, List<string>? Genres,
    int TvdbId, int TmdbId, string? ForeignArtistId, List<RemoteImage>? Images, string? Certification = null, List<LookupSeason>? Seasons = null,
    string? Status = null, DateTimeOffset? InCinemas = null, DateTimeOffset? DigitalRelease = null, DateTimeOffset? PhysicalRelease = null, DateTimeOffset? FirstAired = null); // REQ-20
public sealed record LookupSeason(int SeasonNumber);
/// <summary><paramref name="Key"/> names it when adding: the TVDB, TMDB or MusicBrainz id. <paramref name="Path"/> is its library page, if it has one.</summary>
public sealed record LookupResult(string Key, string Title, int? Year, string? Comment, string? Overview, List<string> Genres, string Link,
    string? Poster, string? Path)
{
    /// <summary>Null without an id to add it by.</summary>
    public static LookupResult? From(LookupIn r, Instance i)
    {
        var (key, link, poster) = i.App switch
        {
            ArrApp.Sonarr => (r.TvdbId > 0 ? $"{r.TvdbId}" : null, $"https://thetvdb.com/dereferrer/series/{r.TvdbId}", $"/api/instances/{i.Id}/series-lookup/{r.TvdbId}/image"),
            ArrApp.Radarr => (r.TmdbId > 0 ? $"{r.TmdbId}" : null, $"https://www.themoviedb.org/movie/{r.TmdbId}", DiscoverMovie.PosterOf(r.Images)),
            _ => (Guid.TryParse(r.ForeignArtistId, out var mbid) ? $"{mbid}" : null, $"https://musicbrainz.org/artist/{mbid}", $"/api/instances/{i.Id}/artist-discover/{mbid}/image"),
        };
        return key is null ? null : new(key, r.Title ?? r.ArtistName ?? "", r.Year > 0 ? r.Year : null, r.Disambiguation is { Length: > 0 } c ? c : null,
            r.Overview, r.Genres ?? [], link, poster, r.Id > 0 ? $"/{i.App.ToString().ToLowerInvariant()}/{i.Id}/{r.Id}" : null);
    }
}
public sealed record Lookup(List<LookupResult> Results, List<RadarrProfile> Profiles, List<string> RootFolders);

public sealed record LidarrStatistics(int AlbumCount, int TrackFileCount, int TrackCount, int TotalTrackCount, long SizeOnDisk);
public sealed record LidarrArtist(int Id, string ArtistName, string? Status, bool Monitored, string? Overview,
    LidarrStatistics? Statistics, List<ArrImage>? Images, string? ForeignArtistId = null, string? Link = null,
    int QualityProfileId = 0, // LIB-55
    bool Favorite = false, // LIB-103
    List<string>? Genres = null); // MEDIA-59
/// <summary>PLAY-40</summary>
public sealed record SongLoudnessOut(double? Lufs);
public sealed record LidarrAlbum(int Id, string Title, string? AlbumType, DateTimeOffset? ReleaseDate, bool Monitored,
    LidarrStatistics? Statistics, List<ArrImage>? Images, string? ForeignAlbumId = null, string? Link = null, List<string>? Qualities = null,
    bool? InFormat = null, // ENC-14: every track file is in the encoding format; null without files
    bool Encodable = false, // ENC-11: while encoding is on, it has files Encode would queue
    int ArtistId = 0, string? ArtistName = null, // LIB-37: the whole library's albums name their artist
    DateTimeOffset? Added = null, // LIB-47: when Lidarr added it, for the Recently added tab
    int? ArtistQualityProfileId = null); // LIB-62: likewise its artist's, for the Monitored tab
/// <summary>DL-02: an album with its artist, as Lidarr's album/{id} gives it, to name the album's zip.</summary>
public sealed record LidarrAlbumOf(string Title, LidarrArtist? Artist);
public sealed record LidarrTrackFile(int Id, string? Path = null, long Size = 0, int AlbumId = 0, int ArtistId = 0, RadarrQuality? Quality = null,
    LidarrMediaInfo? MediaInfo = null);
/// <summary>LIB-29: Lidarr's audio details for a track file; the bitrate is a string ("320 kbps"), taken as kbps if a number.</summary>
public sealed record LidarrMediaInfo(JsonElement? AudioBitrate = null)
{
    public string? Bitrate => AudioBitrate switch
    {
        { ValueKind: JsonValueKind.String } s when s.GetString() is { Length: > 0 } v && v != "0 kbps" => v,
        { ValueKind: JsonValueKind.Number } n when n.TryGetInt32(out var k) && k > 0 => $"{k} kbps",
        _ => null,
    };
}
/// <summary>CACHE-01: an album's tracks and track files, cached together as <c>tracks/{albumId}</c>.</summary>
public sealed record LidarrTracksIn(List<LidarrTrack> Tracks, List<LidarrTrackFile> Files);
public sealed record LidarrTrack(int Id, string? TrackNumber, int AbsoluteTrackNumber, int MediumNumber, string? Title, int Duration,
    bool HasFile, int TrackFileId = 0, int AlbumId = 0, long? Size = null, string? Bitrate = null, string? Quality = null, TrackBackup? Backup = null);
/// <summary>ENC-17: the original of an encoded track file, kept in the backup folder: its encode job, file name and size.</summary>
public sealed record TrackBackup(long JobId, string Name, long? Size);
public sealed record ShuffleTrack(int TrackId, int TrackFileId, string? Title, int ArtistId, string ArtistName, int AlbumId, string? AlbumTitle,
    List<ArrImage>? AlbumImages);

/// <summary>LIB-17/19/21: one release from a Sonarr, Radarr or Lidarr interactive search, as the *arr ranks it (all three use this shape).</summary>
public sealed record ArrReleaseIn(string Guid, int IndexerId, string? Indexer, string? Title, long Size, double AgeHours,
    RadarrQuality? Quality, string? Protocol, int? Seeders, int? Leechers, bool Approved, List<string>? Rejections,
    int CustomFormatScore, int QualityWeight = 0);
public sealed record ArrRelease(string Guid, int IndexerId, string? Indexer, string? Title, long Size, double AgeHours,
    string? Quality, string? Protocol, int? Seeders, int? Leechers, bool Approved, List<string> Rejections, int CustomFormatScore,
    int QualityWeight) // the *arr's own quality ranking, for sorting by quality (LIB-20)
{
    public static ArrRelease From(ArrReleaseIn r) => new(r.Guid, r.IndexerId, r.Indexer, r.Title, r.Size, r.AgeHours,
        r.Quality?.Quality?.Name, r.Protocol, r.Seeders, r.Leechers, r.Approved, r.Rejections ?? [], r.CustomFormatScore, r.QualityWeight);
}

/// <summary>LIB-17: the release to grab, as the release list gave it.</summary>
public sealed record GrabBody(string? Guid, int? IndexerId);

/// <summary>LIB-08: the body of a monitored toggle.</summary>
public sealed record MonitoredBody(bool? Monitored);
/// <summary>LIB-55, LIB-61</summary>
public sealed record QualityProfileBody(int? QualityProfileId);
/// <summary>LIB-68: shows, movies or artists to change together, and what to set on them.</summary>
public sealed record EditBody(List<int>? Ids, bool? Monitored, int? QualityProfileId);

/// <summary>LIB-01..24: library pages: a Sonarr instance's shows, seasons and episodes; a Radarr instance's movies;
/// a Lidarr instance's artists, albums and tracks; and their cover art.</summary>
public static partial class LibraryEndpoints
{
    /// <summary>ENC-14: the file extension of the configured encoding format (".mp3").</summary>
    private static async Task<string> FormatExtension(HuntarrDb db, CancellationToken ct) =>
        Transcode.EncodeFormats.All.GetValueOrDefault((await db.GeneralSettings.AsNoTracking().SingleAsync(ct)).EncodingFormat)?.Extension ?? "";

    private static bool InFormat(string path, string ext) =>
        ext.Length > 0 && System.IO.Path.GetExtension(path).Equals(ext, StringComparison.OrdinalIgnoreCase);

    // What follows "MediaCover/" in an *arr image URL: Sonarr/Radarr/Lidarr "{id}/poster.jpg", Lidarr albums "Albums/{id}/cover.jpg".
    [GeneratedRegex(@"^(?:(Albums|Artists)/)?(\d+)/([a-z]+\.(?:jpg|jpeg|png))$")]
    private static partial Regex CoverPath();
    /// <summary>PLEX-11: a movie's or show's number, then Plex's item, which picture and its version.</summary>
    [GeneratedRegex("^([0-9]+)/plex-([0-9]+)-(thumb|art)-([0-9]+)\\.jpg$")]
    private static partial Regex PlexCoverPath();

    /// <summary>LIB-34, LIB-103: the ids of an instance's favourites.</summary>
    private static async Task<HashSet<int>> Favorites(HuntarrDb db, Guid id, CancellationToken ct) =>
        [.. await db.FavoriteMovies.Where(f => f.InstanceId == id).Select(f => f.MovieId).ToListAsync(ct)];

    public static void MapLibraryEndpoints(this IEndpointRouteBuilder app)
    {
        // shortcut: whole lists in one response, filtered in the browser; page them here if huge libraries make it slow.
        // CACHE-01: the shows, a show and its episodes from the cache; ?refresh=true asks Sonarr (CACHE-02).
        app.MapGet("/api/instances/{id:guid}/series", (Guid id, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, instance) =>
            {
                var cached = await AllSeries(cache, instance, client, refresh == true, ct);
                cached.Describe(response);
                var favorites = await Favorites(db, id, ct);
                return Results.Ok(cached.Value.Select(s => s with { Favorite = favorites.Contains(s.Id) }).OrderByTitle(s => s.Title).ToList());
            }));

        app.MapGet("/api/instances/{id:guid}/series/{seriesId:int}", (Guid id, int seriesId, bool? refresh, HttpContext ctx, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, instance) =>
            {
                var cached = await OneSeries(cache, instance, client, seriesId, refresh == true, ct);
                cached.Describe(ctx.Response);
                var series = cached.Value;
                if (!Auth.IsAdmin(ctx)) return Results.Ok(series with { Path = null }); // USERS-11
                return Results.Ok(series with { Link = Link(instance, "series", series.TitleSlug), Favorite = (await Favorites(db, id, ct)).Contains(seriesId) });
            }, item: "show"));

        app.MapGet("/api/instances/{id:guid}/series/{seriesId:int}/episodes", (Guid id, int seriesId, bool? refresh, HttpResponse response,
                HuntarrDb db, ArrClientFactory arr, ArrCache cache, Transcode.EncodePaths paths, CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, instance) =>
            {
                // LIB-14: each episode's file quality and size, from the series' episode files. VENC-05: and whether it's encoded.
                var cached = await Episodes(cache, instance, client, seriesId, refresh == true, ct);
                cached.Describe(response);
                var files = cached.Value.Files.ToDictionary(f => f.Id);
                var jobs = await EncodeJobs(db, id, ct);
                var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                var plex = await PlexEpisodes(cache, instance, client, seriesId, ct);
                var spoken = await Media.TrackLanguages.Scanned(db, id, seriesId, ct);
                Media.TrackLanguages Languages(SonarrEpisodeFile f) => spoken.GetValueOrDefault(f.Id) ?? Media.TrackLanguages.Of(f.MediaInfo);
                return Results.Ok(Over(cached.Value.Episodes, plex)
                    .Select(e => e.HasFile && files.TryGetValue(e.EpisodeFileId, out var f) ? e with
                    {
                        Quality = f.Quality?.Quality?.Name, Size = f.Size, Codec = Media.MediaPlan.Codec(f.Path, f.MediaInfo), Uhd = Media.MediaPlan.Uhd(f.MediaInfo),
                        Audio = Languages(f).Audio, Subtitles = Languages(f).Subtitles,
                        Encoded = paths.EncodedFor(ArrApp.Sonarr, s.LocalPath(ArrApp.Sonarr, f.Path)) is not null, Encoding = jobs.GetValueOrDefault(f.Id),
                    } : e)
                    .OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber).ToList());
            }));

        // LIB-56: every episode with an encoded copy, by show and season. Sonarr lists episodes per show only, so only the shows
        // with something in their encoded folder are read, a few at a time.
        app.MapGet("/api/instances/{id:guid}/encoded-episodes", (Guid id, bool? refresh, bool? changed, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, Transcode.EncodePaths paths, CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, instance) =>
            {
                var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                var copies = paths.EncodedCopies(ArrApp.Sonarr);
                string? Base(string? path) => paths.VideoBase(ArrApp.Sonarr, s.LocalPath(ArrApp.Sonarr, path));
                // A made-up file's folder: VideoBase drops what looks like an extension, and a show's folder can have a dot ("Mr. Robot").
                var folders = new HashSet<string>(copies.Comparer); // every folder with a copy somewhere below it
                foreach (var copy in copies)
                    for (var d = Path.GetDirectoryName(copy); d is not null && folders.Add(d); d = Path.GetDirectoryName(d)) { }
                bool HasCopies(SonarrSeries show) => !string.IsNullOrEmpty(show.Path) && Path.GetDirectoryName(Base(show.Path.TrimEnd('/', '\\') + "/x")) is { } dir
                    && folders.Contains(dir);
                // CACHE-14: with changed, only the shows whose files changed since their episodes were read, or that were read over a day ago.
                const string prefix = "episodes/", statsKey = "episodes/stats";
                var list = await AllSeries(cache, instance, client, refresh == true, ct);
                var stored = refresh == true && changed == true ? await cache.States(instance.Id, prefix, ct) : [];
                var known = (await cache.Values<Dictionary<int, FileStats>>(instance.Id, [statsKey], ct)).GetValueOrDefault(statsKey) ?? [];
                var stats = new System.Collections.Concurrent.ConcurrentDictionary<int, FileStats>(known);
                // Only where each came from: the results themselves would keep every show's episodes in memory.
                var reads = new System.Collections.Concurrent.ConcurrentBag<ICacheResult> { new CacheInfo(list.State, list.Age, list.Error) };
                var shows = new System.Collections.Concurrent.ConcurrentBag<EncodedShow>();
                await Parallel.ForEachAsync(list.Value.Where(HasCopies), new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (show, token) =>
                {
                    var now = new FileStats(show.Statistics?.EpisodeFileCount ?? 0, show.Statistics?.SizeOnDisk ?? 0);
                    var current = stored.GetValueOrDefault(prefix + show.Id) is { } state && state.Age < FilesReadAgain && known.GetValueOrDefault(show.Id) == now;
                    var read = await Episodes(cache, instance, client, show.Id, refresh == true && !current, token);
                    if (!current || read.State is CacheState.Live or CacheState.Offline) reads.Add(new CacheInfo(read.State, read.Age, read.Error));
                    if (read.State == CacheState.Live) stats[show.Id] = now;
                    var files = read.Value.Files.Where(f => Base(f.Path) is { } b && copies.Contains(b))
                        .Select(f => (f.Id, Copy: paths.EncodedFor(ArrApp.Sonarr, s.LocalPath(ArrApp.Sonarr, f.Path))))
                        .Where(f => f.Copy is not null).ToDictionary(f => f.Id, f => new FileInfo(f.Copy!));
                    var seasons = read.Value.Episodes.Where(e => e.HasFile && files.ContainsKey(e.EpisodeFileId))
                        .GroupBy(e => e.SeasonNumber).OrderBy(g => g.Key)
                        .Select(g => new EncodedSeason(g.Key, [.. g.OrderBy(e => e.EpisodeNumber)
                            .Select(e => new EncodedEpisode(e.Id, e.EpisodeNumber, e.Title, e.EpisodeFileId, files[e.EpisodeFileId].Name, files[e.EpisodeFileId].Length))]))
                        .ToList();
                    if (seasons.Count > 0) shows.Add(new(show.Id, show.Title, seasons));
                });
                if (stats.Count != known.Count || stats.Any(x => known.GetValueOrDefault(x.Key) != x.Value)) await cache.Put(instance.Id, statsKey, stats.ToDictionary());
                ArrCache.Describe(response, [.. reads]);
                return Results.Ok(shows.OrderByTitle(x => x.Title).ToList());
            }));

        // LIB-22/23/24: the episodes airing (Sonarr), movies (Radarr) or albums (Lidarr) released between two instants (the browser sends its local
        // month grid), unmonitored included.
        // CACHE-09: Settings → General → Clear library cache: every instance's entries; the next visits ask the *arrs.
        app.MapDelete("/api/library-cache", async (ArrCache cache) =>
        {
            await cache.Drop(null);
            return Results.NoContent();
        });

        // CACHE-01: each month grid's range is its own entry; any monitored flip or file change invalidates calendar/*.
        // CAL-03: a user gets the monitored releases, of titles for their age (USERS-36).
        app.MapGet("/api/instances/{id:guid}/calendar", (Guid id, DateTimeOffset? start, DateTimeOffset? end, bool? refresh, HttpContext ctx, HttpResponse response,
                HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            if (start is not { } from || end is not { } to || to <= from || to - from > TimeSpan.FromDays(62))
                return Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]>
                    { ["end"] = ["start and end are required; end must be after start and at most 62 days later."] }));
            var range = $"calendar?start={from.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}&end={to.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}&unmonitored=true";
            var key = $"calendar/{from.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}/{to.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}";
            async Task<List<T>> Cached<T>(Instance instance, ArrClient client, string path)
            {
                var cached = await cache.Get(instance, key, refresh == true, t => client.Get<List<T>>(path, t), ct);
                cached.Describe(response);
                return cached.Value;
            }
            var (all, limited) = (Auth.IsAdmin(ctx), AgeLimit.Of(ctx) is not null);
            async Task<Func<int, bool>> Seen(Instance instance, ArrClient client)
            {
                if (!limited) return _ => true;
                var ids = instance.App == ArrApp.Radarr ? (await Media.MediaEndpoints.Films(ctx, cache, instance, client, false, ct)).Value.Select(m => m.Id).ToHashSet()
                    : (await Media.MediaEndpoints.Series(ctx, cache, instance, client, false, ct)).Value.Select(s => s.Id).ToHashSet();
                return ids.Contains;
            }
            return With(null, id, db, arr, ct, async (client, instance) => instance.App switch
            {
                _ when !all && !instance.Enabled => Results.NotFound(),
                ArrApp.Sonarr when await Seen(instance, client) is var seen => Results.Ok((await Cached<SonarrCalendarIn>(instance, client, $"{range}&includeSeries=true"))
                    .Where(e => (all || e.Monitored) && seen(e.SeriesId))
                    .Select(SonarrCalendarEpisode.From)
                    .OrderBy(e => e.AirDateUtc).ThenBy(e => e.SeriesTitle, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.EpisodeNumber).ToList()),
                ArrApp.Radarr when await Seen(instance, client) is var seen => Results.Ok((await Cached<RadarrCalendarMovie>(instance, client, range))
                    .Where(m => (all || m.Monitored) && seen(m.Id))
                    .OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList()),
                ArrApp.Lidarr => Results.Ok((await Cached<LidarrCalendarIn>(instance, client, $"{range}&includeArtist=true"))
                    .Where(a => all || a.Monitored)
                    .Select(LidarrCalendarAlbum.From)
                    .OrderBy(a => a.ReleaseDate).ThenBy(a => a.ArtistName, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Title, StringComparer.OrdinalIgnoreCase).ToList()),
                _ => Results.NotFound(), // Readarr (dropped)
            });
        });

        // CACHE-01: the movie list and a movie from the cache; ?refresh=true asks Radarr (CACHE-02).
        app.MapGet("/api/instances/{id:guid}/movies", (Guid id, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, Transcode.EncodePaths paths, CancellationToken ct) =>
            With(ArrApp.Radarr, id, db, arr, ct, async (client, instance) =>
            {
                var cached = await AllMovies(cache, instance, client, refresh == true, ct);
                cached.Describe(response);
                var movies = cached.Value;
                var copies = paths.EncodedCopies(ArrApp.Radarr); // one pass of the folder, not a lookup per movie
                var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                var favorites = await Favorites(db, id, ct);
                var jobs = await EncodeJobs(db, id, ct);
                var presets = await EncodedWith(db, id, ct);
                return Results.Ok(movies.Select(m =>
                {
                    var local = s.LocalPath(ArrApp.Radarr, m.MovieFile?.Path);
                    // only the movies with copies found are looked up, for which are current
                    var files = paths.VideoBase(ArrApp.Radarr, local) is { } b && copies.Contains(b) ? CopyRows(paths, local, presets) : [];
                    return RadarrMovie.From(m) with
                    {
                        Favorite = favorites.Contains(m.Id), Encoding = m.MovieFile is { } f ? jobs.GetValueOrDefault(f.Id) : null,
                        Encoded = files.Count > 0, Files = files,
                    };
                })
                    .OrderByTitle(m => m.Title).ToList());
            }));

        app.MapGet("/api/instances/{id:guid}/movies/{movieId:int}", (Guid id, int movieId, bool? refresh, HttpContext ctx, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, Transcode.EncodePaths paths, Transcode.Ffmpeg ffmpeg, CancellationToken ct) =>
            With(ArrApp.Radarr, id, db, arr, ct, async (client, instance) =>
            {
                var cached = await cache.Get(instance, $"movie/{movieId}", refresh == true, t => client.Get<RadarrMovieIn>($"movie/{movieId}", t), ct);
                cached.Describe(ctx.Response);
                var movie = cache.Plex?.Over(cached.Value) ?? cached.Value; // PLEX-09
                var spoken = movie.MovieFile is not { } own ? null : (await Media.TrackLanguages.Scanned(db, id, movieId, ct)).GetValueOrDefault(own.Id) ?? Media.TrackLanguages.Of(own.MediaInfo);
                var shown = RadarrMovie.From(movie) with { Audio = spoken?.Audio, Subtitles = spoken?.Subtitles };
                if (!Auth.IsAdmin(ctx)) return Results.Ok(shown); // USERS-11: without the link, files, favourite and encoding
                var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                var files = new List<MovieFileRow>();
                List<MovieEncode> queue = [];
                if (movie.MovieFile is { } mf)
                {
                    files.Add(new("original", mf.RelativePath ?? Path.GetFileName(mf.Path ?? ""), mf.Size > 0 ? mf.Size : movie.SizeOnDisk,
                        mf.Quality?.Quality?.Name, mf.MediaInfo?.Resolution, mf.MediaInfo?.VideoCodec, mf.MediaInfo?.AudioCodec));
                    var local = s.LocalPath(ArrApp.Radarr, mf.Path);
                    var dir = Path.GetDirectoryName(paths.VideoBase(ArrApp.Radarr, local));
                    foreach (var copy in CopyRows(paths, local, await EncodedWith(db, id, ct)))
                    {
                        var (resolution, video, audio) = await ffmpeg.VideoInfo(Path.Combine(dir!, copy.Name), ct);
                        files.Add(copy with { Resolution = resolution, VideoCodec = video, AudioCodec = audio });
                    }
                    var plain = paths.VideoBase(ArrApp.Radarr, local);
                    queue = [.. (await db.EncodeJobs.AsNoTracking().Where(j => j.InstanceId == id && j.TrackFileId == mf.Id && !EncodeJob.Removals.Contains(j.Format)
                            && (j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running || j.Status == EncodeStatus.Held))
                        .OrderByDescending(j => j.Status == EncodeStatus.Running).ThenBy(j => j.Position ?? j.Id).ThenBy(j => j.Id).ToListAsync(ct))
                        .Select(j => new MovieEncode(j.Quality, Path.ChangeExtension(j.OutputPath, null) != plain, j.Status))];
                }
                return Results.Ok(shown with
                {
                    Link = Link(instance, "movie", movie.TitleSlug),
                    Favorite = await db.FavoriteMovies.AnyAsync(f => f.InstanceId == id && f.MovieId == movieId, ct),
                    Encoding = queue.FirstOrDefault()?.Status,
                    Encoded = files.Count > 1,
                    Files = files,
                    Queue = queue,
                });
            }, item: "movie"));

        // CACHE-01: the artists, an artist, its albums and track files, and an album's tracks from the cache; ?refresh=true asks Lidarr.
        app.MapGet("/api/instances/{id:guid}/artists", (Guid id, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                var cached = await Artists(cache, instance, client, refresh == true, ct);
                cached.Describe(response);
                var favorites = await Favorites(db, id, ct);
                return Results.Ok(cached.Value.Select(a => a with { Favorite = favorites.Contains(a.Id) }).OrderByTitle(a => a.ArtistName).ToList());
            }));

        // LIB-37: every album in the library, with its artist's name, for the library's Monitored tab.
        app.MapGet("/api/instances/{id:guid}/albums", (Guid id, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                var albums = AllAlbums(cache, instance, client, refresh == true, ct);
                var artists = Artists(cache, instance, client, refresh == true, ct);
                await Task.WhenAll(albums, artists);
                ArrCache.Describe(response, albums.Result, artists.Result);
                var byId = artists.Result.Value.ToDictionary(a => a.Id);
                return Results.Ok(albums.Result.Value.Select(a => a with { Images = null, ForeignAlbumId = null }) // not shown in the tables, and half the size
                    .Select(a => byId.GetValueOrDefault(a.ArtistId) is { } artist ? a with { ArtistName = artist.ArtistName, ArtistQualityProfileId = artist.QualityProfileId } : a)
                    .OrderByTitle(a => a.ArtistName).ThenBy(a => a.ReleaseDate ?? DateTimeOffset.MaxValue).ToList());
            }));

        // ENC-14: for each artist with files, whether every track file is in the encoding format. Lidarr lists files per artist
        // (or album) only, so this is one call per artist, a few at a time; the gallery asks for it after it has shown.
        app.MapGet("/api/instances/{id:guid}/artists/formats", (Guid id, bool? refresh, bool? changed, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                var ext = await FormatExtension(db, ct);
                var result = new SortedDictionary<int, bool>();
                var (_, reads) = await AllFiles(cache, instance, client, refresh == true, changed == true,
                    (artist, files) => result[artist] = files.Where(f => f.Path is not null).All(f => InFormat(f.Path!, ext)), ct);
                ArrCache.Describe(response, reads);
                return Results.Ok(result.ToDictionary(r => r.Key.ToString(), r => r.Value));
            }));

        app.MapGet("/api/instances/{id:guid}/artists/{artistId:int}", (Guid id, int artistId, bool? refresh, HttpResponse response, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                var cached = await Artist(cache, instance, client, artistId, refresh == true, ct);
                cached.Describe(response);
                var artist = cached.Value;
                return Results.Ok(artist with { Link = Link(instance, "artist", artist.ForeignArtistId), Favorite = (await Favorites(db, id, ct)).Contains(artistId) });
            }, item: "artist"));

        app.MapGet("/api/instances/{id:guid}/artists/{artistId:int}/albums", (Guid id, int artistId, bool? refresh, HttpResponse response,
                HuntarrDb db, ArrClientFactory arr, ArrCache cache, Transcode.Encoder encoder, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                var albums = ArtistAlbums(cache, instance, client, artistId, refresh == true, ct);
                var files = ArtistFiles(cache, instance, client, artistId, refresh == true, ct);
                await Task.WhenAll(albums, files);
                ArrCache.Describe(response, albums.Result, files.Result);
                // ENC-08: each album's track file qualities ("FLAC", "MP3-320"), so the artist page can show what to re-encode.
                var qualities = files.Result.Value.Where(f => f.Quality?.Quality?.Name is not null).GroupBy(f => f.AlbumId)
                    .ToDictionary(g => g.Key, g => g.Select(f => f.Quality!.Quality!.Name!).Distinct().Order().ToList());
                var ext = await FormatExtension(db, ct);
                var inFormat = files.Result.Value.Where(f => f.Path is not null).GroupBy(f => f.AlbumId)
                    .ToDictionary(g => g.Key, g => g.All(f => InFormat(f.Path!, ext)));
                var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                var encodable = settings.EncodingEnabled
                    ? (await encoder.ToEncode(db, id, files.Result.Value, settings, ct)).Select(c => c.File.AlbumId).ToHashSet() : [];
                return Results.Ok(albums.Result.Value
                    .Select(a => a with { Link = Link(instance, "album", a.ForeignAlbumId), Qualities = qualities.GetValueOrDefault(a.Id),
                        InFormat = inFormat.TryGetValue(a.Id, out var all) ? all : null, Encodable = encodable.Contains(a.Id) })
                    .OrderBy(a => a.ReleaseDate ?? DateTimeOffset.MaxValue).ThenBy(a => a.Title, StringComparer.OrdinalIgnoreCase).ToList());
            }));

        app.MapGet("/api/instances/{id:guid}/albums/{albumId:int}/tracks", (Guid id, int albumId, bool? refresh, HttpResponse response,
                HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                // Each track's file size, quality and bitrate (LIB-29), from the album's track files.
                var cached = await AlbumTracks(cache, instance, client, albumId, refresh == true, ct);
                cached.Describe(response);
                var files = cached.Value.Files.ToDictionary(f => f.Id);
                // ENC-17: an encoded file whose original is in the backup folder, by the path the encoder wrote (the newest encode).
                var backups = (await db.EncodeJobs.AsNoTracking()
                        .Where(j => j.InstanceId == id && j.AlbumId == albumId && j.Status == EncodeStatus.Done && j.BackupPath != null && j.OutputPath != null)
                        .Select(j => new { j.Id, j.OutputPath, j.BackupPath }).ToListAsync(ct))
                    .GroupBy(j => j.OutputPath!).ToDictionary(g => g.Key, g => g.MaxBy(j => j.Id)!);
                return Results.Ok(cached.Value.Tracks
                    .Select(t => t.HasFile && files.TryGetValue(t.TrackFileId, out var f) ? t with { Size = f.Size, Bitrate = f.MediaInfo?.Bitrate, Quality = f.Quality?.Quality?.Name,
                        Backup = f.Path is not null && backups.TryGetValue(f.Path, out var b) ? new TrackBackup(b.Id, System.IO.Path.GetFileName(b.BackupPath!),
                            new FileInfo(b.BackupPath!) is { Exists: true } file ? file.Length : null) : null } : t)
                    .OrderBy(t => t.MediumNumber).ThenBy(t => t.AbsoluteTrackNumber).ToList());
            }));

        // PLAY-01: a Lidarr track file, streamed to the browser's audio player (with ranges, for seeking). The path comes from
        // Lidarr, never the request, and only audio files are served. RnHuntarr must see the music folder at the path Lidarr does.
        // DL-01: ?download=true sends the same file as an attachment under its own name, to save it.
        app.MapGet("/api/instances/{id:guid}/trackfiles/{fileId:int}/stream", (Guid id, int fileId, bool? download, bool? light, HttpContext ctx, HuntarrDb db, ArrClientFactory arr,
                LightSongs songs, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                var path = (await client.Get<LidarrTrackFile>($"trackfile/{fileId}", ct)).Path;
                if (path is null || !AudioTypes.TryGetValue(System.IO.Path.GetExtension(path), out var type))
                    return Results.Json(new { error = "Not an audio file RnHuntarr can play." }, statusCode: StatusCodes.Status415UnsupportedMediaType);
                path = System.IO.Path.GetFullPath(path);
                if (!File.Exists(path))
                    return Results.Json(new { error = UserAccess.Message(ctx, $"RnHuntarr can't find {path}. Mount your music folder in RnHuntarr at the same path Lidarr uses.", UserAccess.FileGone) },
                        statusCode: StatusCodes.Status404NotFound);
                if (light == true && download != true && await songs.Of(path, ct) is { } copy) return TypedResults.PhysicalFile(copy, "audio/mp4", enableRangeProcessing: true); // PLAY-43
                return TypedResults.PhysicalFile(path, type, download == true ? System.IO.Path.GetFileName(path) : null, enableRangeProcessing: true);
            }));

        // PLAY-45: an address a TV or speaker can fetch the song at. What only some of them play is sent as the smaller copy: a Chromecast has no
        // ALAC, APE or WMA, and an .m4a can be either.
        app.MapPost("/api/instances/{id:guid}/trackfiles/{fileId:int}/speaker", (Guid id, int fileId, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, LightSongs songs, SpeakerSongs speaker,
                Ffmpeg ffmpeg, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                var path = (await client.Get<LidarrTrackFile>($"trackfile/{fileId}", ct)).Path;
                if (path is null || !AudioTypes.TryGetValue(System.IO.Path.GetExtension(path), out var type))
                    return Results.Json(new { error = "Not an audio file RnHuntarr can play." }, statusCode: StatusCodes.Status415UnsupportedMediaType);
                path = System.IO.Path.GetFullPath(path);
                if (!File.Exists(path))
                    return Results.Json(new { error = UserAccess.Message(ctx, $"RnHuntarr can't find {path}. Mount your music folder in RnHuntarr at the same path Lidarr uses.", UserAccess.FileGone) },
                        statusCode: StatusCodes.Status404NotFound);
                if (!await Everywhere(path) && await songs.Of(path, ct) is { } copy) (path, type) = (copy, "audio/mp4");
                return Results.Ok(new { url = $"/api/tv/{speaker.Add(path, type)}/song" });

                async Task<bool> Everywhere(string file)
                {
                    var kind = System.IO.Path.GetExtension(file).ToLowerInvariant();
                    if (kind is not (".m4a" or ".mp4" or ".m4b")) return kind is ".mp3" or ".flac" or ".ogg" or ".opus" or ".wav" or ".aac";
                    try { return (await ffmpeg.Probe(file, ct)).DefaultAudio?.Codec == "aac"; }
                    catch (Exception e) when (e is EncodeException or System.ComponentModel.Win32Exception) { return true; } // then there is no copy either
                }
            }));

        // PLAY-40: null when it can't be told; the player then plays it as it is.
        app.MapGet("/api/instances/{id:guid}/trackfiles/{fileId:int}/loudness", (Guid id, int fileId, HuntarrDb db, ArrClientFactory arr, Loudness loudness, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) => Results.Ok(new SongLoudnessOut(await loudness.Of(id, fileId, async () => (await client.Get<LidarrTrackFile>($"trackfile/{fileId}", ct)).Path, ct)))));

        // DL-02: an album's downloaded track files as one zip, streamed as it is built. Stored, not compressed (audio already is);
        // entries keep their folders below the album's (CD1/, CD2/), and the zip is named "Artist - Album.zip".
        app.MapGet("/api/instances/{id:guid}/albums/{albumId:int}/download", (Guid id, int albumId, HttpContext http, HuntarrDb db,
                ArrClientFactory arr, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                var album = await client.Get<LidarrAlbumOf>($"album/{albumId}", ct);
                var paths = (await client.Get<List<LidarrTrackFile>>($"trackfile?albumId={albumId}", ct))
                    .Select(f => f.Path).OfType<string>().Where(p => AudioTypes.ContainsKey(System.IO.Path.GetExtension(p)))
                    .Select(System.IO.Path.GetFullPath).ToList();
                if (paths.Count == 0)
                    return Results.Json(new { error = "This album has no downloaded tracks." }, statusCode: StatusCodes.Status404NotFound);
                if (paths.FirstOrDefault(p => !File.Exists(p)) is { } gone)
                    return Results.Json(new { error = UserAccess.Message(http, $"RnHuntarr can't find {gone}. Mount your music folder in RnHuntarr at the same path Lidarr uses.", UserAccess.FileGone) },
                        statusCode: StatusCodes.Status404NotFound);
                return Zip(http, paths, $"{album.Artist?.ArtistName} - {album.Title}".Trim(' ', '-'), "album", ct);
            }));

        // PLAY-03: an artist's downloaded tracks, for Play all on the artist page (which orders them by its album list).
        app.MapGet("/api/instances/{id:guid}/artists/{artistId:int}/tracks", (Guid id, int artistId, bool? refresh, HttpResponse response,
                HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                var cached = await cache.Get(instance, $"tracks/artist/{artistId}", refresh == true,
                    t => client.Get<List<LidarrTrack>>($"track?artistId={artistId}", t), ct);
                cached.Describe(response);
                return Results.Ok(cached.Value
                    .Where(t => t.HasFile && t.TrackFileId > 0)
                    .OrderBy(t => t.AlbumId).ThenBy(t => t.MediumNumber).ThenBy(t => t.AbsoluteTrackNumber).ToList());
            }));

        // PLAY-04: random downloaded tracks from random artists, for Shuffle on the library page (never a disliked one, LIKE-03). Artists are drawn in a shuffled
        // cycle (each once before any twice), then distinct random tracks from each; a small library can give fewer than asked.
        // PLAY-30: with a genre, artist or length, random songs that match, from the songs table.
        app.MapGet("/api/instances/{id:guid}/shuffle", (Guid id, int? count, string? genre, [FromQuery(Name = "artist_id")] int? artistId,
                [FromQuery(Name = "max_seconds")] int? maxSeconds, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                var (n, user) = (Math.Clamp(count ?? 25, 1, MaxShuffle), LikeEndpoints.UserId(ctx));
                if (!string.IsNullOrEmpty(genre) || artistId is not null || maxSeconds is not null)
                    return await SongEndpoints.Random(db, arr, id, user, n, genre, artistId, maxSeconds, ct);
                var disliked = db.DislikedTracks.Where(d => d.UserId == user && d.InstanceId == id).Select(d => d.TrackId).ToHashSet(); // LIKE-03
                var skipped = db.SkippedArtists.Where(a => a.UserId == user && a.InstanceId == id).Select(a => a.ArtistId).ToHashSet(); // SKIP-01
                var skippedAlbums = db.SkippedAlbums.Where(a => a.UserId == user && a.InstanceId == id).Select(a => a.AlbumId).ToHashSet(); // SKIP-02
                var artists = (await client.Get<List<LidarrArtist>>("artist", ct)).Where(a => a.Statistics?.TrackFileCount > 0 && !skipped.Contains(a.Id)).ToArray();
                Random.Shared.Shuffle(artists);
                var picks = Enumerable.Range(0, Math.Min(n, artists.Length))
                    .Select(i => (Artist: artists[i], Want: n / artists.Length + (i < n % artists.Length ? 1 : 0)));
                // Artists not drawn stand in for one whose songs are all disliked or on skipped albums, so continuous play (count=1) always gets a song.
                var spares = new System.Collections.Concurrent.ConcurrentQueue<LidarrArtist>(artists.Skip(n));
                var tracks = new System.Collections.Concurrent.ConcurrentBag<ShuffleTrack>();
                // Two Lidarr calls per artist, a few artists at a time.
                await Parallel.ForEachAsync(picks, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (p, ct) =>
                {
                    for (LidarrArtist? artist = p.Artist; artist is not null; artist = spares.TryDequeue(out var spare) ? spare : null)
                    {
                        var files = (await client.Get<List<LidarrTrack>>($"track?artistId={artist.Id}", ct))
                            .Where(t => t.HasFile && t.TrackFileId > 0 && !disliked.Contains(t.Id) && !skippedAlbums.Contains(t.AlbumId)).ToArray();
                        if (files.Length == 0) continue;
                        var albums = (await client.Get<List<LidarrAlbum>>($"album?artistId={artist.Id}", ct)).ToDictionary(a => a.Id);
                        Random.Shared.Shuffle(files);
                        foreach (var t in files.Take(p.Want))
                            tracks.Add(new ShuffleTrack(t.Id, t.TrackFileId, t.Title, artist.Id, artist.ArtistName, t.AlbumId,
                                albums.GetValueOrDefault(t.AlbumId)?.Title, albums.GetValueOrDefault(t.AlbumId)?.Images));
                        return;
                    }
                });
                var result = tracks.ToArray();
                Random.Shared.Shuffle(result);
                return Results.Ok(result);
            }));

        // LIB-08: monitored toggles. Each reads the item from the *arr and puts it back with the flag changed, so every other
        // field is sent back as the *arr gave it.
        app.MapPut("/api/instances/{id:guid}/series/{seriesId:int}/monitored", (Guid id, int seriesId, MonitoredBody body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) => SetMonitored(ArrApp.Sonarr, id, $"series/{seriesId}", body, db, arr, ct,
                changed: _ => SeriesChanged(cache, id, seriesId)));

        // Sonarr sets the season's episodes to match, so they are invalidated too.
        app.MapPut("/api/instances/{id:guid}/series/{seriesId:int}/seasons/{season:int}/monitored", (Guid id, int seriesId, int season,
                MonitoredBody body, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
            SetMonitored(ArrApp.Sonarr, id, $"series/{seriesId}", body, db, arr, ct,
                series => series["seasons"]?.AsArray().FirstOrDefault(s => (int?)s?["seasonNumber"] == season) as JsonObject,
                changed: _ => SeriesChanged(cache, id, seriesId, episodes: true)));

        app.MapPut("/api/instances/{id:guid}/movies/{movieId:int}/monitored", (Guid id, int movieId, MonitoredBody body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) => SetMonitored(ArrApp.Radarr, id, $"movie/{movieId}", body, db, arr, ct,
                changed: _ => MovieChanged(cache, id, movieId)));

        app.MapPut("/api/instances/{id:guid}/artists/{artistId:int}/monitored", (Guid id, int artistId, MonitoredBody body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) => SetMonitored(ArrApp.Lidarr, id, $"artist/{artistId}", body, db, arr, ct,
                changed: _ => ArtistChanged(cache, id, artistId)));

        // LIB-55 / LIB-61 / LIB-66: an artist's, show's or movie's quality profile, put back like the monitored toggles. The *arr refuses a profile it doesn't have.
        app.MapPut("/api/instances/{id:guid}/artists/{artistId:int}/quality-profile", (Guid id, int artistId, QualityProfileBody body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) => SetQualityProfile(ArrApp.Lidarr, id, $"artist/{artistId}", body, db, arr, ct,
                () => ArtistChanged(cache, id, artistId)));

        app.MapPut("/api/instances/{id:guid}/series/{seriesId:int}/quality-profile", (Guid id, int seriesId, QualityProfileBody body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) => SetQualityProfile(ArrApp.Sonarr, id, $"series/{seriesId}", body, db, arr, ct,
                () => SeriesChanged(cache, id, seriesId)));

        app.MapPut("/api/instances/{id:guid}/movies/{movieId:int}/quality-profile", (Guid id, int movieId, QualityProfileBody body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) => SetQualityProfile(ArrApp.Radarr, id, $"movie/{movieId}", body, db, arr, ct,
                () => MovieChanged(cache, id, movieId)));

        // LIB-68: several at once, with the *arr's own editor, which sets only the fields it's sent. The caches are those of the single changes above.
        app.MapPut("/api/instances/{id:guid}/series/edit", (Guid id, EditBody body, HuntarrDb db, ArrClientFactory arr, ArrCache cache,
                CancellationToken ct) => EditSeveral(ArrApp.Sonarr, id, "series/editor", "seriesIds", body, db, arr, ct,
                ids => cache.Invalidate(id, ids, ["series"], [.. ids.Select(s => $"series/{s}")])));

        app.MapPut("/api/instances/{id:guid}/movies/edit", (Guid id, EditBody body, HuntarrDb db, ArrClientFactory arr, ArrCache cache,
                CancellationToken ct) => EditSeveral(ArrApp.Radarr, id, "movie/editor", "movieIds", body, db, arr, ct, async ids =>
                {
                    await cache.Invalidate(id, ids, ["movies"], [.. ids.Select(m => $"movie/{m}")]);
                    await cache.InvalidatePrefix(id, "calendar/");
                }));

        app.MapPut("/api/instances/{id:guid}/artists/edit", (Guid id, EditBody body, HuntarrDb db, ArrClientFactory arr, ArrCache cache,
                CancellationToken ct) => EditSeveral(ArrApp.Lidarr, id, "artist/editor", "artistIds", body, db, arr, ct, async ids =>
                {
                    await cache.Invalidate(id, ids, ["artists", "albums"], [.. ids.SelectMany(a => new[] { $"artist/{a}", $"albums/{a}" })]);
                    await cache.InvalidatePrefix(id, "calendar/");
                }));

        app.MapPut("/api/instances/{id:guid}/albums/{albumId:int}/monitored", (Guid id, int albumId, MonitoredBody body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) => SetMonitored(ArrApp.Lidarr, id, $"album/{albumId}", body, db, arr, ct,
                changed: album => ArtistChanged(cache, id, (int?)album["artistId"] ?? 0)));

        // LIB-11: per-episode actions on the season page.
        app.MapPut("/api/instances/{id:guid}/episodes/{episodeId:int}/monitored", (Guid id, int episodeId, MonitoredBody body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) => body.Monitored is not { } monitored
            ? Task.FromResult(MonitoredRequired())
            : With(ArrApp.Sonarr, id, db, arr, ct, async (client, _) =>
            {
                try { await client.Put("episode/monitor", new { episodeIds = new[] { episodeId }, monitored }, ct); }
                finally { await EpisodeChanged(cache, client, id, episodeId); }
                return Results.NoContent();
            }));

        // Deletes the episode's file from disk (Sonarr keeps the episode itself). The file id is read from Sonarr, not taken
        // from the browser, so only the file of this episode can go.
        app.MapDelete("/api/instances/{id:guid}/episodes/{episodeId:int}/file", (Guid id, int episodeId, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, _) =>
            {
                var episode = await client.Get<SonarrEpisode>($"episode/{episodeId}", ct);
                if (!episode.HasFile || episode.EpisodeFileId <= 0) return Results.NotFound();
                try { await client.Delete($"episodefile/{episode.EpisodeFileId}", ct); }
                finally { await SeriesChanged(cache, id, episode.SeriesId, episodes: true); }
                return Results.NoContent();
            }));

        // LIB-27: removes the show from Sonarr and deletes its folder and files from disk. No import list exclusion, so a list
        // can add it again. The UI asks first.
        app.MapDelete("/api/instances/{id:guid}/series/{seriesId:int}", (Guid id, int seriesId, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, instance) =>
            {
                await DeleteTitle(client, cache, db, instance, seriesId, ct);
                return Results.NoContent();
            }));

        // A manual search: not counted against the hourly cap and not written to History, like a search started in Sonarr.
        app.MapPost("/api/instances/{id:guid}/episodes/{episodeId:int}/search", (Guid id, int episodeId, HuntarrDb db, ArrClientFactory arr,
                CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.QualityProfileId is not null)
                {
                    var episode = await client.Get<SonarrStrategy.Episode>($"episode/{episodeId}", ct);
                    await SearchProfile.Apply(client, instance, SonarrStrategy.Profile(await client.Get<SonarrStrategy.Series>($"series/{episode.SeriesId}", ct)), ct);
                }
                return await Search(client, instance, new { name = "EpisodeSearch", episodeIds = new[] { episodeId } }, e => e.EpisodeId == episodeId, ct);
            }));

        // LIB-49: the same for a whole season; Sonarr searches its monitored episodes and may take a season pack.
        app.MapPost("/api/instances/{id:guid}/series/{seriesId:int}/seasons/{season:int}/search", (Guid id, int seriesId, int season, HuntarrDb db,
                ArrClientFactory arr, CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.QualityProfileId is not null)
                    await SearchProfile.Apply(client, instance, SonarrStrategy.Profile(await client.Get<SonarrStrategy.Series>($"series/{seriesId}", ct)), ct);
                return await Search(client, instance, new { name = "SeasonSearch", seriesId, seasonNumber = season },
                    e => e.SeriesId == seriesId && e.Episode?.SeasonNumber == season, ct);
            }));

        // LIB-76: the same for what a show is missing: its monitored, aired episodes without a file, a season at a time.
        app.MapPost("/api/instances/{id:guid}/series/{seriesId:int}/search-missing", (Guid id, int seriesId, HuntarrDb db, ArrClientFactory arr,
                CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.QualityProfileId is not null)
                    await SearchProfile.Apply(client, instance, SonarrStrategy.Profile(await client.Get<SonarrStrategy.Series>($"series/{seriesId}", ct)), ct);
                return await Search(client, instance, new { name = "MissingEpisodeSearch", seriesId, monitored = true }, e => e.SeriesId == seriesId, ct);
            }));

        // LIB-17: an interactive search. Sonarr asks its indexers now (it can take a while) and keeps the results for 30 minutes;
        // a grab names one of them by guid and indexer. Like LIB-11's search, neither touches the hourly cap or History.
        app.MapGet("/api/instances/{id:guid}/episodes/{episodeId:int}/releases", (Guid id, int episodeId, HuntarrDb db, ArrClientFactory arr,
                CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, _) =>
                Results.Ok((await client.Get<List<ArrReleaseIn>>($"release?episodeId={episodeId}", ct)).Select(ArrRelease.From))));

        // LIB-53: the same for a whole season: its packs and single episodes.
        app.MapGet("/api/instances/{id:guid}/series/{seriesId:int}/seasons/{season:int}/releases", (Guid id, int seriesId, int season, HuntarrDb db,
                ArrClientFactory arr, CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, _) =>
                Results.Ok((await client.Get<List<ArrReleaseIn>>($"release?seriesId={seriesId}&seasonNumber={season}", ct)).Select(ArrRelease.From))));

        // LIB-19/21: the same for a Radarr movie and a Lidarr album; the grab below serves all three.
        app.MapGet("/api/instances/{id:guid}/movies/{movieId:int}/releases", (Guid id, int movieId, HuntarrDb db, ArrClientFactory arr,
                CancellationToken ct) =>
            With(ArrApp.Radarr, id, db, arr, ct, async (client, _) =>
                Results.Ok((await client.Get<List<ArrReleaseIn>>($"release?movieId={movieId}", ct)).Select(ArrRelease.From))));

        app.MapGet("/api/instances/{id:guid}/albums/{albumId:int}/releases", (Guid id, int albumId, HuntarrDb db, ArrClientFactory arr,
                CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
                Results.Ok((await client.Get<List<ArrReleaseIn>>($"release?albumId={albumId}", ct)).Select(ArrRelease.From))));

        app.MapPost("/api/instances/{id:guid}/releases", (Guid id, GrabBody body, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Guid) || body.IndexerId is not > 0)
                return Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["release"] = ["guid and indexer_id are required."] }));
            return With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr or ArrApp.Lidarr)) return Results.NotFound(); // not Readarr (dropped)
                try
                {
                    await client.Post("release", new { guid = body.Guid, indexerId = body.IndexerId }, ct);
                }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
                {
                    return Results.Json(new { error = $"{instance.App} no longer has this release; search again." }, statusCode: StatusCodes.Status409Conflict);
                }
                return Results.NoContent();
            });
        });

        // LIB-12: the same search and file delete for a Radarr movie (its monitored toggle is LIB-08).
        app.MapDelete("/api/instances/{id:guid}/movies/{movieId:int}/file", (Guid id, int movieId, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Radarr, id, db, arr, ct, async (client, _) =>
            {
                var movie = await client.Get<RadarrMovieIn>($"movie/{movieId}", ct);
                if (!movie.HasFile || movie.MovieFile is not { Id: > 0 } file) return Results.NotFound();
                try { await client.Delete($"moviefile/{file.Id}", ct); }
                finally { await MovieChanged(cache, id, movieId); }
                return Results.NoContent();
            }));

        // LIB-28: removes the movie from Radarr and deletes its folder and files from disk, like LIB-27 for a Sonarr show.
        app.MapDelete("/api/instances/{id:guid}/movies/{movieId:int}", (Guid id, int movieId, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Radarr, id, db, arr, ct, async (client, instance) =>
            {
                await DeleteTitle(client, cache, db, instance, movieId, ct);
                return Results.NoContent();
            }));

        // LIB-69: Radarr's collections (film series). What's in the library comes from the movie list, so an added or deleted movie shows at once.
        app.MapGet("/api/instances/{id:guid}/collections", (Guid id, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Radarr, id, db, arr, ct, async (client, instance) =>
            {
                var library = AllMovies(cache, instance, client, refresh == true, ct);
                var found = FilmSeries(cache, instance, client, refresh == true, ct);
                await Task.WhenAll(library, found);
                ArrCache.Describe(response, library.Result, found.Result);
                var (all, owned) = (found.Result.Value, library.Result.Value.Where(m => m.TmdbId > 0).DistinctBy(m => m.TmdbId).ToDictionary(m => m.TmdbId));
                var ignored = all.Excluded.ToHashSet();
                return Results.Ok(new MovieCollections(all.Collections.Where(c => c.Movies is { Count: > 0 })
                    .OrderByTitle(c => c.Title)
                    .Select(c => new MovieCollection(c.Id, c.Title, c.Overview, c.Monitored, c.RootFolderPath, c.QualityProfileId, c.SearchOnAdd,
                        c.Movies!.Where(m => m.TmdbId > 0).OrderBy(m => m.Year == 0 ? int.MaxValue : m.Year).Select(m =>
                        {
                            var mine = owned.GetValueOrDefault(m.TmdbId);
                            return new CollectionMovie(m.TmdbId, m.Title, m.Year, m.Status is "inCinemas" or "released",
                                mine is null && ignored.Contains(m.TmdbId), $"https://www.themoviedb.org/movie/{m.TmdbId}",
                                DiscoverMovie.PosterOf(m.Images), mine?.Id, mine?.HasFile ?? false, mine?.Monitored ?? false);
                        }).ToList())).ToList(), all.Profiles, all.RootFolders));
            }));

        // LIB-69: a monitored collection: Radarr adds its missing movies, and new ones when they come out, within a day.
        app.MapPut("/api/instances/{id:guid}/collections/{collectionId:int}/monitored", (Guid id, int collectionId, MonitoredBody body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) => SetMonitored(ArrApp.Radarr, id, $"collection/{collectionId}", body, db, arr, ct,
                changed: _ => cache.Invalidate(id, "collections")));

        // DISC-01: Radarr's Discover list (its import lists plus TMDB recommendations, trending and popular), without the
        // movies already in Radarr or excluded, plus the quality profiles and root folders to add one with.
        // CACHE-01: the Discover lists are cached for an hour (DiscoverFor), since they lean on outside services.
        app.MapGet("/api/instances/{id:guid}/discover", (Guid id, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Radarr, id, db, arr, ct, async (client, instance) =>
            {
                var cached = await MovieDiscover(cache, instance, client, refresh == true, ct);
                cached.Describe(response);
                return Results.Ok(cached.Value);
            }));

        // DISC-02: adds a discovered movie to Radarr with the chosen quality profile (and root folder, else Radarr's first),
        // monitored, and searches for it. Radarr's own lookup fills in the movie, as its Discover page does.
        app.MapPost("/api/instances/{id:guid}/discover/{tmdbId:int}/add", (Guid id, int tmdbId, DiscoverAdd body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            if (body.QualityProfileId is not > 0)
                return Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["quality_profile_id"] = ["Required."] }));
            return With(ArrApp.Radarr, id, db, arr, ct, (client, _) => AddMovie(client, id, body, cache, tmdbId, ct));
        });

        // DISC-03: ignores a discovered movie: a Radarr import list exclusion, so Discover and the import lists skip it.
        app.MapPost("/api/instances/{id:guid}/discover/{tmdbId:int}/ignore", (Guid id, int tmdbId, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Radarr, id, db, arr, ct, async (client, _) =>
            {
                var movie = await client.Get<RadarrDiscoverIn>($"movie/lookup/tmdb?tmdbId={tmdbId}", ct);
                try { await client.Post("exclusions", new { tmdbId, movieTitle = movie.Title, movieYear = movie.Year }, ct); }
                finally { await cache.Invalidate(id, "discover", "collections"); } // CACHE-04
                return Results.NoContent();
            }));

        // DISC-06: takes that back.
        app.MapDelete("/api/instances/{id:guid}/discover/{tmdbId:int}/ignore", (Guid id, int tmdbId, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Radarr, id, db, arr, ct, async (client, _) =>
            {
                try { await StopIgnoring(client, "exclusions", e => e.TmdbId == tmdbId, ct); }
                finally { await cache.Invalidate(id, "discover", "collections"); } // CACHE-04
                return Results.NoContent();
            }));

        // LDISC-01: Lidarr's Discover list: ListenBrainz's artists similar to the most recently added ones, without those
        // already in Lidarr or excluded. ListenBrainz works by MusicBrainz id, as Lidarr does, and needs no key.
        app.MapGet("/api/instances/{id:guid}/artist-discover", (Guid id, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                try
                {
                    var cached = await cache.Get(instance, "discover", refresh == true, t => ArtistDiscover(client, http, general, clock, t), ct, DiscoverFor);
                    cached.Describe(response);
                    return Results.Ok(cached.Value);
                }
                catch (DiscoverUnavailable e)
                {
                    return Results.Json(new { error = e.Message }, statusCode: StatusCodes.Status502BadGateway);
                }
            }));


        // LDISC-04: a discovered artist's picture. ListenBrainz has none, so it is the poster Lidarr's lookup names, fetched here
        // (the CSP allows same-origin images only, and its host varies) and kept by the cover cache.
        app.MapGet("/api/instances/{id:guid}/artist-discover/{mbid:guid}/image", (Guid id, Guid mbid, HuntarrDb db, ArrClientFactory arr,
                CoverCache covers, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                return await RemotePoster(covers, id, $"discover/{mbid}.jpg", () => LookUpArtist(client, mbid, ct), http, general, clock, ct);
            }, cache: true));

        // REQ-23: an album's cover, likewise.
        app.MapGet("/api/instances/{id:guid}/album-lookup/{mbid:guid}/image", (Guid id, Guid mbid, HuntarrDb db, ArrClientFactory arr,
                CoverCache covers, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                return await RemotePoster(covers, id, $"lookup/{mbid}.jpg", () => LookUpAlbum(client, mbid, ct), http, general, clock, ct, "cover");
            }, cache: true));

        // LDISC-02: adds a discovered artist to Lidarr with the chosen quality profile, the root folder's default metadata
        // profile, all albums monitored, and searches for the missing ones. Lidarr's own lookup fills in the artist.
        app.MapPost("/api/instances/{id:guid}/artist-discover/{mbid:guid}/add", (Guid id, Guid mbid, DiscoverAdd body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            if (body.QualityProfileId is not > 0)
                return Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["quality_profile_id"] = ["Required."] }));
            return With(ArrApp.Lidarr, id, db, arr, ct, (client, _) => AddArtist(client, id, mbid, body, cache, ct));
        });

        // LDISC-03: ignores a discovered artist: a Lidarr import list exclusion, so Discover and the import lists skip it.
        app.MapPost("/api/instances/{id:guid}/artist-discover/{mbid:guid}/ignore", (Guid id, Guid mbid, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                if (await LookUpArtist(client, mbid, ct) is not { } artist) return Results.NotFound();
                try { await client.Post("importlistexclusion", new { foreignId = mbid.ToString(), artistName = artist["artistName"]?.ToString() }, ct); }
                finally { await cache.Invalidate(id, "discover"); } // CACHE-04
                return Results.NoContent();
            }));

        // DISC-06: takes that back.
        app.MapDelete("/api/instances/{id:guid}/artist-discover/{mbid:guid}/ignore", (Guid id, Guid mbid, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                try { await StopIgnoring(client, "importlistexclusion", e => Guid.TryParse(e.ForeignId, out var artist) && artist == mbid, ct); }
                finally { await cache.Invalidate(id, "discover"); } // CACHE-04
                return Results.NoContent();
            }));

        // SDISC-01: Sonarr's Discover list: TMDB's recommendations for the shows most recently added to Sonarr, without those
        // already in Sonarr or excluded; configured = false (and no TMDB call) until a TMDB API key is saved.
        app.MapGet("/api/instances/{id:guid}/series-discover", (Guid id, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, instance) =>
            {
                var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                // Without a TMDB key nothing is cached, so saving one shows the list at once.
                if (!general.HasTmdbApiKey) return Results.Ok(await SeriesDiscover(client, http, general, clock, ct));
                try
                {
                    var cached = await cache.Get(instance, "discover", refresh == true, t => SeriesDiscover(client, http, general, clock, t), ct, DiscoverFor);
                    cached.Describe(response);
                    return Results.Ok(cached.Value);
                }
                catch (DiscoverUnavailable e)
                {
                    return Results.Json(new { error = e.Message }, statusCode: StatusCodes.Status502BadGateway);
                }
            }));

        // SDISC-02: adds a discovered show to Sonarr with the chosen quality profile, root folder and episodes (SDISC-04),
        // and searches for those. TMDB gives its TVDB id; Sonarr's own lookup fills in the show.
        app.MapPost("/api/instances/{id:guid}/series-discover/{tmdbId:int}/add", (Guid id, int tmdbId, DiscoverAdd body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            if (body.QualityProfileId is not > 0)
                return Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["quality_profile_id"] = ["Required."] }));
            return With(ArrApp.Sonarr, id, db, arr, ct, async (client, _) =>
            {
                return await AddShow(client, id, body, cache, () => LookUpShow(client, db, http, clock, tmdbId, ct), ct);
            });
        });

        // FIND-01: the *arr's own search for a new artist, show or movie by name, with what adding one needs. Its lookup fills in
        // the id of what it already has.
        app.MapGet("/api/instances/{id:guid}/lookup", (Guid id, string? term, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
        {
            term = term?.Trim();
            if (term is not { Length: > 0 and <= 200 })
                return Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["term"] = ["Enter a name of up to 200 characters."] }));
            var link = Media.TitleLink.Of(term); // REQ-28
            return With(null, id, db, arr, ct, async (client, instance) =>
            {
                var kind = instance.App switch { ArrApp.Sonarr => "series", ArrApp.Radarr => "movie", _ => "artist" };
                if (link is not null && (kind == "artist" || link.Kind == (kind == "movie" ? "show" : "movie")))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["term"] = [$"This link is to a {link.Kind ?? "movie or show"}, which {instance.App} doesn't have."] });
                var found = client.Get<List<LookupIn>>($"{kind}/lookup?term={Uri.EscapeDataString(link is null ? term : link.Imdb is { } imdb ? $"imdb:{imdb}" : $"tmdb:{link.Tmdb}")}", ct);
                var profiles = client.Get<List<RadarrProfile>>("qualityprofile", ct);
                var folders = client.Get<List<RadarrRootFolder>>("rootfolder", ct);
                await Task.WhenAll(found, profiles, folders);
                return Results.Ok(new Lookup(found.Result.Select(r => LookupResult.From(r, instance)).OfType<LookupResult>().DistinctBy(r => r.Key).ToList(),
                    profiles.Result, folders.Result.Select(f => f.Path).ToList()));
            });
        });

        // FIND-02: as SDISC-02 and LDISC-04, for a show known by its TVDB id, so no TMDB key is needed. Artists and movies use
        // the Discover routes, which take the ids a lookup gives.
        app.MapPost("/api/instances/{id:guid}/series-lookup/{tvdbId:int}/add", (Guid id, int tvdbId, DiscoverAdd body, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
            body.QualityProfileId is not > 0
                ? Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["quality_profile_id"] = ["Required."] }))
                : With(ArrApp.Sonarr, id, db, arr, ct, (client, _) => AddShow(client, id, body, cache, () => LookUpTvdbShow(client, tvdbId, ct), ct)));

        app.MapGet("/api/instances/{id:guid}/series-lookup/{tvdbId:int}/image", (Guid id, int tvdbId, HuntarrDb db, ArrClientFactory arr,
                CoverCache covers, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, _) =>
            {
                var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                return await RemotePoster(covers, id, $"lookup/{tvdbId}.jpg", async () => (await LookUpTvdbShow(client, tvdbId, ct)).Show, http, general, clock, ct);
            }, cache: true));

        // SDISC-03: ignores a discovered show: a Sonarr import list exclusion, so Discover and the import lists skip it.
        app.MapPost("/api/instances/{id:guid}/series-discover/{tmdbId:int}/ignore", (Guid id, int tmdbId, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, _) =>
            {
                var (show, tvdbId, error) = await LookUpShow(client, db, http, clock, tmdbId, ct);
                if (error is not null) return error;
                try { await client.Post("importlistexclusion", new { tvdbId, title = show!["title"]?.ToString() }, ct); }
                finally { await cache.Invalidate(id, "discover"); } // CACHE-04
                return Results.NoContent();
            }));

        // DISC-06: takes that back.
        app.MapDelete("/api/instances/{id:guid}/series-discover/{tmdbId:int}/ignore", (Guid id, int tmdbId, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
            With(ArrApp.Sonarr, id, db, arr, ct, async (client, _) =>
            {
                var (_, tvdbId, error) = await LookUpShow(client, db, http, clock, tmdbId, ct);
                if (error is not null) return error;
                try { await StopIgnoring(client, "importlistexclusion", e => e.TvdbId == tvdbId, ct); }
                finally { await cache.Invalidate(id, "discover"); } // CACHE-04
                return Results.NoContent();
            }));

        app.MapPost("/api/instances/{id:guid}/movies/{movieId:int}/search", (Guid id, int movieId, HuntarrDb db, ArrClientFactory arr,
                CancellationToken ct) =>
            With(ArrApp.Radarr, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.QualityProfileId is not null)
                    await SearchProfile.Apply(client, instance, [(movieId, (await client.Get<RadarrStrategy.Movie>($"movie/{movieId}", ct)).QualityProfileId)], ct);
                return await Search(client, instance, new { name = "MoviesSearch", movieIds = new[] { movieId } }, e => e.MovieId == movieId, ct);
            }));

        // LPROF-01: the profiles the app's page offers.
        app.MapGet("/api/instances/{id:guid}/quality-profiles", (Guid id, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            With(null, id, db, arr, ct, async (client, _) => Results.Ok(await client.Get<List<RadarrProfile>>("qualityprofile", ct))));

        // HUNT-29: the tags the app's page offers.
        app.MapGet("/api/instances/{id:guid}/tags", (Guid id, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            With(null, id, db, arr, ct, async (client, _) =>
                Results.Ok((await client.Get<List<ArrTag>>("tag", ct)).OrderBy(t => t.Label, StringComparer.OrdinalIgnoreCase).ToList())));

        // LIB-13: the same for a Lidarr album: delete all its track files (the album stays), and search for it.
        app.MapDelete("/api/instances/{id:guid}/albums/{albumId:int}/files", (Guid id, int albumId, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                var files = await client.Get<List<LidarrTrackFile>>($"trackfile?albumId={albumId}", ct);
                if (files.Count == 0) return Results.NotFound();
                try { foreach (var file in files) await client.Delete($"trackfile/{file.Id}", ct); }
                finally { await ArtistChanged(cache, id, files[0].ArtistId, albumId, files: true); }
                return Results.NoContent();
            }));

        app.MapPost("/api/instances/{id:guid}/albums/{albumId:int}/search", (Guid id, int albumId, HuntarrDb db, ArrClientFactory arr,
                CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.QualityProfileId is not null)
                    await SearchProfile.Apply(client, instance, LidarrStrategy.Profiles([(await client.Get<LidarrStrategy.Album>($"album/{albumId}", ct)).Artist]), ct);
                return await Search(client, instance, new { name = "AlbumSearch", albumIds = new[] { albumId } }, e => e.AlbumId == albumId, ct);
            }));

        // LIB-78: everything the artist is missing: monitored, released albums without all their tracks, one after another.
        app.MapPost("/api/instances/{id:guid}/artists/{artistId:int}/search-missing", (Guid id, int artistId, HuntarrDb db, ArrClientFactory arr,
                CancellationToken ct) =>
            With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.QualityProfileId is not null)
                    await SearchProfile.Apply(client, instance, LidarrStrategy.Profiles([await client.Get<LidarrStrategy.Artist>($"artist/{artistId}", ct)]), ct);
                return await Search(client, instance, new { name = "MissingAlbumSearch", artistId }, e => e.ArtistId == artistId, ct);
            }));

        // LIB-07: cover art, proxied (the CSP allows same-origin images only, and the *arr wants its API key). Read through the
        // API's mediacover route: the /MediaCover web path sits behind the *arr's login page, so with auth on it redirects.
        // The 500 px copy the *arr keeps first, then the original. MEDIA-06: size=360, fanart's own small copy.
        app.MapGet("/api/instances/{id:guid}/cover/{**path}", (Guid id, string path, int? size, HuntarrDb db, ArrClientFactory arr, CoverCache covers,
                ArrCache cache, HttpResponse response, CancellationToken ct) =>
        {
            if (size is null or 360 && cache.Plex is { } plex && PlexCoverPath().Match(path) is { Success: true } p)
                return With(null, id, db, arr, ct, async (_, _) =>
                {
                    var art = p.Groups[3].Value == "art";
                    var (width, height) = (art, size) switch { (true, null) => (1920, 1080), (true, _) => (640, 360), (_, null) => (500, 750), _ => (240, 360) };
                    var own = await plex.Picture(covers, id, $"/library/metadata/{p.Groups[2]}/{p.Groups[3]}/{p.Groups[4]}", width, height, ct);
                    response.Headers.CacheControl = own is null ? "no-store" : "private, max-age=31536000, immutable"; // another version is another address
                    return own is { } o ? Results.File(o.Bytes, o.ContentType) : Results.LocalRedirect($"/api/instances/{id}/cover/{p.Groups[1]}/{(art ? "fanart" : "poster")}.jpg{(size is null ? "" : $"?size={size}")}");
                });
            if (size is not (null or 360) || CoverPath().Match(path) is not { Success: true } m) return Task.FromResult(Results.NotFound());
            return With(null, id, db, arr, ct, async (client, instance) =>
            {
                // Sonarr/Radarr: mediacover/{id}/{file}; Lidarr: mediacover/artist|album/{id}/{file}.
                var folder = (instance.App, m.Groups[1].Value) switch
                {
                    (ArrApp.Lidarr, "Albums") => "album/",
                    (ArrApp.Lidarr, _) => "artist/",
                    (_, "") => "",
                    _ => null,
                };
                if (folder is null) return Results.NotFound();
                var (number, name) = (m.Groups[2].Value, m.Groups[3].Value);
                var dot = name.LastIndexOf('.');
                // LIB-45: from the disk cache when it has it.
                var file = await covers.Get(id, size is null ? path : $"{size}/{path}", async () =>
                {
                    try { return await client.GetFile($"mediacover/{folder}{number}/{name[..dot]}-{size ?? 500}{name[dot..]}", ct); }
                    catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
                    {
                        return await client.GetFile($"mediacover/{folder}{number}/{name}", ct);
                    }
                }, ct);
                return file is { } f ? Results.File(f.Bytes, f.ContentType, lastModified: null, entityTag: null) : Results.NotFound();
            }, cache: true);
        });
    }

    /// <summary>Every show in the library.</summary>
    internal static async Task<CacheResult<List<SonarrSeries>>> AllSeries(ArrCache cache, Instance instance, ArrClient client, bool refresh, CancellationToken ct)
    {
        var read = await cache.GetList(instance, "series", refresh, t => client.Get<List<SonarrSeries>>("series", t), async (list, changed) =>
            [.. list.Where(s => !changed.Contains(s.Id)), .. await Again(changed, id => cache.Get(instance, $"series/{id}", false,
                t => client.Get<SonarrSeries>($"series/{id}", t), CancellationToken.None))], ct);
        return cache.Plex is { } plex ? read with { Value = read.Value.ConvertAll(plex.Over) } : read; // PLEX-09
    }

    internal static async Task<CacheResult<SonarrSeries>> OneSeries(ArrCache cache, Instance instance, ArrClient client, int seriesId, bool refresh, CancellationToken ct)
    {
        var read = await cache.Get(instance, $"series/{seriesId}", refresh, t => client.Get<SonarrSeries>($"series/{seriesId}", t), ct);
        return cache.Plex is { } plex ? read with { Value = plex.Over(read.Value) } : read;
    }

    /// <summary>PLEX-10: the show's episodes in Plex, if any.</summary>
    internal static async Task<List<Plex.PlexEpisode>> PlexEpisodes(ArrCache cache, Instance instance, ArrClient client, int seriesId, CancellationToken ct)
    {
        if (cache.Plex is not { HasShows: true } plex) return [];
        try { return await plex.Episodes(cache, instance, (await OneSeries(cache, instance, client, seriesId, false, ct)).Value.TvdbId, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { return []; } // Sonarr's own do
    }

    /// <summary>PLEX-10: with Plex's descriptions where it has one.</summary>
    internal static List<SonarrEpisode> Over(List<SonarrEpisode> episodes, List<Plex.PlexEpisode> plex)
    {
        var texts = plex.Where(p => !string.IsNullOrWhiteSpace(p.Summary)).ToLookup(p => (p.Season, p.Episode), p => p.Summary);
        return episodes.ConvertAll(e => texts[(e.SeasonNumber, e.EpisodeNumber)].FirstOrDefault() is { } text ? e with { Overview = text } : e);
    }

    /// <summary>Every movie in the library.</summary>
    internal static async Task<CacheResult<List<RadarrMovieIn>>> AllMovies(ArrCache cache, Instance instance, ArrClient client, bool refresh, CancellationToken ct)
    {
        var read = await cache.GetList(instance, "movies", refresh, t => client.Get<List<RadarrMovieIn>>("movie", t), async (list, changed) =>
            [.. list.Where(m => !changed.Contains(m.Id)), .. await Again(changed, id => cache.Get(instance, $"movie/{id}", false,
                t => client.Get<RadarrMovieIn>($"movie/{id}", t), CancellationToken.None))], ct);
        return cache.Plex is { } plex ? read with { Value = read.Value.ConvertAll(plex.Over) } : read; // PLEX-09
    }

    /// <summary>CACHE-13: the changed items as the *arr has them now, without those it no longer has.</summary>
    private static async Task<List<T>> Again<T>(IEnumerable<int> changed, Func<int, Task<CacheResult<T>>> read)
    {
        var again = new List<T>();
        foreach (var id in changed)
            try { again.Add(Live(await read(id))); }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { } // deleted
        return again;
    }

    internal static Task<CacheResult<List<LidarrArtist>>> Artists(ArrCache cache, Instance instance, ArrClient client, bool refresh,
        CancellationToken ct) => cache.GetList(instance, "artists", refresh, t => client.Get<List<LidarrArtist>>("artist", t), async (list, changed) =>
            [.. list.Where(a => !changed.Contains(a.Id)), .. await Again(changed, id => Artist(cache, instance, client, id, false, CancellationToken.None))], ct);

    /// <summary>LIB-37: every album in the library.</summary>
    internal static Task<CacheResult<List<LidarrAlbum>>> AllAlbums(ArrCache cache, Instance instance, ArrClient client, bool refresh, CancellationToken ct) =>
        cache.GetList(instance, "albums", refresh, t => client.Get<List<LidarrAlbum>>("album", t), async (list, changed) =>
        {
            var again = new List<LidarrAlbum>();
            foreach (var id in changed)
                try { again.AddRange(Live(await ArtistAlbums(cache, instance, client, id, false, CancellationToken.None)).Select(a => a with { ArtistId = id })); }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { } // deleted
            return [.. list.Where(a => !changed.Contains(a.ArtistId)), .. again];
        }, ct);

    /// <summary>CACHE-13: a list is only patched with what the *arr says now, not with what it said before the change.</summary>
    private static T Live<T>(CacheResult<T> read) => read.State != CacheState.Offline ? read.Value : throw new TimeoutException(read.Error);

    /// <summary>CACHE-14: an artist's or a show's file count and size when its files were last read.</summary>
    private sealed record FileStats(int Count, long Size);
    private static readonly TimeSpan FilesReadAgain = TimeSpan.FromDays(1);

    /// <summary>
    /// CACHE-14: goes through the track files of every artist that has any, handing them to <paramref name="use"/> one artist at a time. They
    /// are never all in memory: a big library's don't fit in a small container. Lidarr lists files per artist only, so with <paramref name="changedOnly"/>
    /// just the artist list is asked for again, and the files of the artists whose file count or size changed or that were read over a day ago.
    /// Returns the artists and what the answer was made from.
    /// </summary>
    internal static async Task<(List<LidarrArtist> Artists, ICacheResult[] Reads)> AllFiles(ArrCache cache, Instance instance, ArrClient client,
        bool refresh, bool changedOnly, Action<int, List<LidarrTrackFile>>? use, CancellationToken ct, int parallel = 6)
    {
        const string prefix = "trackfiles/artist/", statsKey = "trackfiles/stats";
        const int batch = 25;
        var artists = await Artists(cache, instance, client, refresh, ct);
        var stored = refresh && !changedOnly ? [] : await cache.States(instance.Id, prefix, ct);
        var known = (await cache.Values<Dictionary<int, FileStats>>(instance.Id, [statsKey], ct)).GetValueOrDefault(statsKey) ?? [];
        var now = artists.Value.Where(a => a.Statistics?.TrackFileCount > 0)
            .ToDictionary(a => a.Id, a => new FileStats(a.Statistics!.TrackFileCount, a.Statistics.SizeOnDisk));
        var stats = new System.Collections.Concurrent.ConcurrentDictionary<int, FileStats>(known.Where(k => now.ContainsKey(k.Key)));
        // Only where each came from: the results themselves would keep every artist's files.
        var reads = new System.Collections.Concurrent.ConcurrentBag<ICacheResult> { new CacheInfo(artists.State, artists.Age, artists.Error) };
        var ask = new List<int>();
        var keep = new List<int>();
        foreach (var (id, s) in now)
        {
            var state = stored.GetValueOrDefault(prefix + id);
            var current = state is not null && state.Age < FilesReadAgain && known.GetValueOrDefault(id) == s;
            if (state is null || (refresh && !current)) { ask.Add(id); continue; }
            keep.Add(id);
            if (!current) reads.Add(state);
        }
        if (use is not null)
            foreach (var ids in keep.Chunk(batch))
            {
                var files = await cache.Values<List<LidarrTrackFile>>(instance.Id, [.. ids.Select(id => prefix + id)], ct);
                foreach (var id in ids)
                    if (files.TryGetValue(prefix + id, out var list)) use(id, list);
                    else ask.Add(id); // changed just now, or unreadable
            }
        var one = new Lock();
        await Parallel.ForEachAsync(ask, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct }, async (id, token) =>
        {
            var read = await ArtistFiles(cache, instance, client, id, refresh, token);
            reads.Add(new CacheInfo(read.State, read.Age, read.Error));
            if (read.State == CacheState.Live) stats[id] = now[id];
            if (use is not null) lock (one) use(id, read.Value);
        });
        if (stats.Count != known.Count || stats.Any(s => known.GetValueOrDefault(s.Key) != s.Value)) await cache.Put(instance.Id, statsKey, stats.ToDictionary());
        return (artists.Value, [.. reads]);
    }

    internal static Task<CacheResult<LidarrTracksIn>> AlbumTracks(ArrCache cache, Instance instance, ArrClient client, int albumId, bool refresh,
        CancellationToken ct) => cache.Get(instance, $"tracks/{albumId}", refresh, async t =>
        {
            var tracks = client.Get<List<LidarrTrack>>($"track?albumId={albumId}", t);
            var files = client.Get<List<LidarrTrackFile>>($"trackfile?albumId={albumId}", t);
            return new LidarrTracksIn(await tracks, await files);
        }, ct);

    internal static Task<CacheResult<LidarrArtist>> Artist(ArrCache cache, Instance instance, ArrClient client, int artistId, bool refresh, CancellationToken ct) =>
        cache.Get(instance, $"artist/{artistId}", refresh, t => client.Get<LidarrArtist>($"artist/{artistId}", t), ct);

    internal static Task<CacheResult<List<LidarrAlbum>>> ArtistAlbums(ArrCache cache, Instance instance, ArrClient client, int artistId, bool refresh, CancellationToken ct) =>
        cache.Get(instance, $"albums/{artistId}", refresh, t => client.Get<List<LidarrAlbum>>($"album?artistId={artistId}", t), ct);

    internal static Task<CacheResult<List<LidarrTrackFile>>> ArtistFiles(ArrCache cache, Instance instance, ArrClient client, int artistId,
        bool refresh, CancellationToken ct) =>
        cache.Get(instance, $"trackfiles/artist/{artistId}", refresh, t => client.Get<List<LidarrTrackFile>>($"trackfile?artistId={artistId}", t), ct);

    /// <summary>The Discover lists' fresh window (CACHE-01): they lean on TMDB and ListenBrainz, so an hour, not a minute.</summary>
    public static readonly TimeSpan DiscoverFor = TimeSpan.FromHours(1);

    /// <summary>TMDB or ListenBrainz couldn't answer for any seed: a 502, and nothing is cached.</summary>
    private sealed class DiscoverUnavailable(string message) : Exception(message);

    /// <summary>SDISC-01: TMDB's recommendations for the shows most recently added to Sonarr.</summary>
    internal static async Task<SeriesDiscover> SeriesDiscover(ArrClient client, IHttpClientFactory http, GeneralSettings general, TimeProvider clock,
        CancellationToken ct)
    {
        var series = client.Get<List<SonarrSeed>>("series", ct);
        var exclusions = client.Get<List<SonarrExclusionIn>>("importlistexclusion", ct);
        var profiles = client.Get<List<RadarrProfile>>("qualityprofile", ct);
        var folders = client.Get<List<RadarrRootFolder>>("rootfolder", ct);
        await Task.WhenAll(series, exclusions, profiles, folders);
        var paths = folders.Result.Select(f => f.Path).ToList();
        if (!general.HasTmdbApiKey) return new SeriesDiscover(false, [], profiles.Result, paths);

        var seeds = series.Result.Where(s => s.TmdbId > 0).OrderByDescending(s => s.Added).Take(DiscoverSeeds).ToList();
        var genres = Tmdb.GetGenres(http, general.TmdbApiKey, general, clock, ct);
        var answers = await Task.WhenAll(seeds.Select(async seed =>
        {
            try { return (Seed: seed.Title, Shows: await Tmdb.GetRecommendations(http, general.TmdbApiKey, seed.TmdbId, general, clock, ct), Error: (Exception?)null); }
            catch (Exception e) when (!ct.IsCancellationRequested) { return (Seed: seed.Title, Shows: new List<Tmdb.Show>(), Error: e); }
        }));
        if (answers.Length > 0 && answers.All(a => a.Error is not null)) throw new DiscoverUnavailable(Tmdb.Describe(answers[0].Error!));
        Dictionary<int, string> names;
        try { names = await genres; } catch (Exception) when (!ct.IsCancellationRequested) { names = []; } // genres are a nicety

        // shortcut: Sonarr's exclusions carry TVDB ids, TMDB's answers TMDB ids, so exclusions are matched by title.
        var excluded = exclusions.Result.Select(e => e.Title).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var owned = series.Result.Select(s => s.TmdbId).ToHashSet();
        // Shows more seeds recommend first, then by how high TMDB ranked them.
        var found = answers.SelectMany(a => a.Shows.Select((s, rank) => (a.Seed, s, rank)))
            .Where(x => !owned.Contains(x.s.Id) && !excluded.Contains(x.s.Name))
            .GroupBy(x => x.s.Id)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Min(x => x.rank))
            .Select(g =>
            {
                var s = g.First().s;
                return new DiscoverShow(s.Id, s.Name, s.Year, s.Overview,
                    s.GenreIds.Select(names.GetValueOrDefault).OfType<string>().ToList(), g.Select(x => x.Seed).Distinct().ToList(),
                    $"https://www.themoviedb.org/tv/{s.Id}",
                    TmdbPosterPath().IsMatch(s.PosterPath) ? $"https://image.tmdb.org/t/p/w92{s.PosterPath}" : null);
            })
            .ToList();
        return new SeriesDiscover(true, found, profiles.Result, paths);
    }

    /// <summary>LDISC-04, FIND-02: the poster a lookup names, through the cover cache.</summary>
    private static async Task<IResult> RemotePoster(CoverCache covers, Guid id, string key, Func<Task<JsonObject?>> lookUp, IHttpClientFactory http,
        GeneralSettings general, TimeProvider clock, CancellationToken ct, string type = "poster")
    {
        var file = await covers.Get(id, key, async () =>
        {
            var url = (await lookUp())?["images"].Deserialize<List<RemoteImage>>(JsonSerializerOptions.Web)
                ?.FirstOrDefault(i => i.CoverType == type)?.RemoteUrl;
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                ? await GetRemoteImage(http, uri, general, clock, ct) : ([], null);
        }, ct);
        return file is { } f ? Results.File(f.Bytes, f.ContentType) : Results.NotFound();
    }

    /// <summary>LDISC-04: an image from the web, without the *arr's API key; at most 10 MB.</summary>
    private static async Task<(byte[] Bytes, string? ContentType)> GetRemoteImage(IHttpClientFactory factory, Uri url, GeneralSettings general,
        TimeProvider clock, CancellationToken ct)
    {
        var http = factory.CreateClient(general.SslVerify ? ArrClientFactory.Verified : ArrClientFactory.Unverified);
        http.MaxResponseContentBufferSize = 10 * 1024 * 1024;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(general.ApiTimeout), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            using var response = await http.GetAsync(url, linked.Token);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadAsByteArrayAsync(linked.Token), response.Content.Headers.ContentType?.MediaType);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {general.ApiTimeout} s.");
        }
    }

    /// <summary>LDISC-01: ListenBrainz's artists similar to the ones most recently added to Lidarr.</summary>
    internal static async Task<ArtistDiscover> ArtistDiscover(ArrClient client, IHttpClientFactory http, GeneralSettings general, TimeProvider clock,
        CancellationToken ct)
    {
        var artists = client.Get<List<LidarrSeed>>("artist", ct);
        var exclusions = client.Get<List<LidarrExclusionIn>>("importlistexclusion", ct);
        var profiles = client.Get<List<RadarrProfile>>("qualityprofile", ct);
        var folders = client.Get<List<LidarrRootFolder>>("rootfolder", ct);
        await Task.WhenAll(artists, exclusions, profiles, folders);

        var seeds = artists.Result.Where(a => Guid.TryParse(a.ForeignArtistId, out Guid _))
            .OrderByDescending(a => a.Added).Take(DiscoverSeeds).ToList();
        var answers = await Task.WhenAll(seeds.Select(async seed =>
        {
            try { return (Seed: seed.ArtistName, Similar: await ListenBrainz.GetSimilar(http, Guid.Parse(seed.ForeignArtistId!), 20, general, clock, ct), Error: (Exception?)null); }
            catch (Exception e) when (!ct.IsCancellationRequested) { return (Seed: seed.ArtistName, Similar: new List<ListenBrainz.Similar>(), Error: e); }
        }));
        // One seed failing still leaves a list; all failing means ListenBrainz is down or has changed.
        if (answers.Length > 0 && answers.All(a => a.Error is not null)) throw new DiscoverUnavailable(ListenBrainz.Describe(answers[0].Error!));

        var known = artists.Result.Select(a => a.ForeignArtistId).Concat(exclusions.Result.Select(e => e.ForeignId))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = answers.SelectMany(a => a.Similar.Select(s => (a.Seed, s)))
            .Where(x => !known.Contains(x.s.Mbid))
            .GroupBy(x => x.s.Mbid)
            .Select(g => new DiscoverArtist(g.Key, g.First().s.Name, g.First().s.Comment is { Length: > 0 } c ? c : null,
                Math.Round(g.Sum(x => x.s.Score), 3), g.Select(x => x.Seed).Distinct().ToList(), $"https://musicbrainz.org/artist/{g.Key}"))
            .OrderByDescending(a => a.Score).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new ArtistDiscover(found, profiles.Result, folders.Result.Select(f => f.Path).ToList());
    }

    private const int DiscoverSeeds = 10;
    private const int MaxShuffle = 200;

    /// <summary>PLAY-01: the audio files the player serves, by extension; anything else Lidarr lists is refused.</summary>
    private static readonly Dictionary<string, string> AudioTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp3"] = "audio/mpeg", [".flac"] = "audio/flac", [".m4a"] = "audio/mp4", [".aac"] = "audio/aac",
        [".ogg"] = "audio/ogg", [".oga"] = "audio/ogg", [".opus"] = "audio/ogg", [".wav"] = "audio/wav",
    };

    // SDISC-01: a TMDB poster path ("/x.jpg"), so only TMDB's image host ends up in an <img>.
    [GeneratedRegex(@"^/[\w-]+\.(?:jpg|jpeg|png)$")]
    private static partial Regex TmdbPosterPath();

    /// <summary>SDISC-02/03: Sonarr's metadata for a TMDB show, by the TVDB id TMDB gives; or the error to answer with.</summary>
    private static async Task StopIgnoring(ArrClient client, string path, Func<ArrExclusionIn, bool> match, CancellationToken ct)
    {
        foreach (var exclusion in (await client.Get<List<ArrExclusionIn>>(path, ct)).Where(match)) await client.Delete($"{path}/{exclusion.Id}", ct);
    }

    private static async Task<(JsonObject? Show, int TvdbId, IResult? Error)> LookUpShow(ArrClient client, HuntarrDb db, IHttpClientFactory http,
        TimeProvider clock, int tmdbId, CancellationToken ct)
    {
        var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        if (!general.HasTmdbApiKey)
            return (null, 0, Results.Json(new { error = "Add a TMDB API key in Settings first." }, statusCode: StatusCodes.Status409Conflict));
        int? tvdbId;
        try
        {
            tvdbId = await Tmdb.GetTvdbId(http, general.TmdbApiKey, tmdbId, general, clock, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return (null, 0, Results.Json(new { error = Tmdb.Describe(e) }, statusCode: StatusCodes.Status502BadGateway));
        }
        if (tvdbId is not { } tvdb)
            return (null, 0, Results.Json(new { error = "TMDB has no TVDB id for this show, so Sonarr can't add it." }, statusCode: StatusCodes.Status404NotFound));
        return await LookUpTvdbShow(client, tvdb, ct);
    }

    internal static async Task<(JsonObject? Show, int TvdbId, IResult? Error)> LookUpTvdbShow(ArrClient client, int tvdb, CancellationToken ct)
    {
        var show = (await client.Get<List<JsonObject>>($"series/lookup?term=tvdb:{tvdb}", ct))
            .FirstOrDefault(s => s["tvdbId"]?.GetValue<int>() == tvdb);
        return show is null
            ? (null, 0, Results.Json(new { error = "Sonarr doesn't know this show." }, statusCode: StatusCodes.Status404NotFound))
            : (show, tvdb, null);
    }

    /// <summary>DISC-02, REQ-04</summary>
    internal static async Task<IResult> AddMovie(ArrClient client, Guid id, DiscoverAdd body, ArrCache cache, int tmdbId, CancellationToken ct)
    {
        var folders = await client.Get<List<RadarrRootFolder>>("rootfolder", ct);
        var folder = body.RootFolder is { Length: > 0 } r ? folders.FirstOrDefault(f => f.Path == r)?.Path : folders.FirstOrDefault()?.Path;
        if (folder is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["root_folder"] = ["Not one of Radarr's root folders."] });
        var movie = await client.Get<JsonObject>($"movie/lookup/tmdb?tmdbId={tmdbId}", ct);
        movie["qualityProfileId"] = body.QualityProfileId;
        movie["rootFolderPath"] = folder;
        movie["monitored"] = true;
        movie["minimumAvailability"] = "released";
        movie["addOptions"] = new JsonObject { ["searchForMovie"] = true, ["monitor"] = "movieOnly" };
        try { await client.Post("movie", movie, ct); }
        finally
        {
            await cache.Invalidate(id, "movies", "discover", "collections"); // CACHE-04
            await cache.InvalidatePrefix(id, "calendar/");
        }
        return Results.NoContent();
    }

    /// <summary>LIB-27/28, CLEAN-09: deletes a show or movie with its files, and what was noted about it here.</summary>
    internal static async Task DeleteTitle(ArrClient client, ArrCache cache, HuntarrDb db, Instance i, int item, CancellationToken ct)
    {
        var movie = i.App == ArrApp.Radarr;
        try { await client.Delete(movie ? $"movie/{item}?deleteFiles=true&addImportExclusion=false" : $"series/{item}?deleteFiles=true&addImportListExclusion=false", ct); }
        finally { await (movie ? MovieChanged(cache, i.Id, item, gone: true) : SeriesChanged(cache, i.Id, item, gone: true)); }
        await db.FavoriteMovies.Where(f => f.InstanceId == i.Id && f.MovieId == item).ExecuteDeleteAsync(ct); // LIB-34, LIB-103
        await db.CleanupKeeps.Where(k => k.InstanceId == i.Id && k.ItemId == item).ExecuteDeleteAsync(ct); // CLEAN-05
        await db.LeavingTitles.Where(l => l.InstanceId == i.Id && l.ItemId == item).ExecuteDeleteAsync(ct);
    }

    /// <summary>DL-02, MEDIA-42: files as one zip, streamed as it is built, with their folders below the one they share.</summary>
    internal static IResult Zip(HttpContext http, List<string> paths, string name, string unnamed, CancellationToken ct, CompressionLevel level = CompressionLevel.NoCompression)
    {
        var root = System.IO.Path.GetDirectoryName(paths[0]);
        while (root is not null && !paths.All(p => p.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            root = System.IO.Path.GetDirectoryName(root);
        name = string.Concat(name
            .Select(c => "\\/:*?\"<>|".Contains(c) || char.IsControl(c) ? '_' : c));
        return Results.Stream(async body =>
        {
            // The zip writer still writes each entry's small data descriptor synchronously, even from its async API.
            http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>()!.AllowSynchronousIO = true;
            await using var zip = await ZipArchive.CreateAsync(body, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
            foreach (var path in paths)
            {
                var entry = zip.CreateEntry(root is null ? System.IO.Path.GetFileName(path)
                    : System.IO.Path.GetRelativePath(root, path).Replace('\\', '/'), level);
                await using var to = await entry.OpenAsync(ct);
                await using var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); // a log is being written
                await from.CopyToAsync(to, ct);
            }
        }, "application/zip", $"{(name.Length == 0 ? unnamed : name)}.zip");
    }

    /// <summary>SDISC-02, FIND-02: adds the looked-up show with the chosen profile and folder, and searches for the chosen episodes (SDISC-04).</summary>
    internal static async Task<IResult> AddShow(ArrClient client, Guid id, DiscoverAdd body, ArrCache cache,
        Func<Task<(JsonObject? Show, int TvdbId, IResult? Error)>> lookUp, CancellationToken ct, List<int>? seasons = null)
    {
        var monitor = body.Monitor ?? "all";
        if (monitor is not ("all" or "firstSeason" or "pilot" or "lastSeason" or "future" or "none"))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["monitor"] = ["Use all, firstSeason, pilot, lastSeason, future or none."] });
        var folders = await client.Get<List<RadarrRootFolder>>("rootfolder", ct);
        var folder = body.RootFolder is { Length: > 0 } r ? folders.FirstOrDefault(f => f.Path == r)?.Path : folders.FirstOrDefault()?.Path;
        if (folder is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["root_folder"] = ["Not one of Sonarr's root folders."] });
        var (show, _, error) = await lookUp();
        if (error is not null) return error;
        show!["qualityProfileId"] = body.QualityProfileId;
        show["rootFolderPath"] = folder;
        show["monitored"] = true;
        show["seasonFolder"] = true;
        // Sonarr would otherwise monitor, and so download, a season announced later.
        show["monitorNewItems"] = monitor is "firstSeason" or "pilot" or "none" ? "none" : "all";
        show["addOptions"] = new JsonObject { ["monitor"] = monitor, ["searchForMissingEpisodes"] = monitor is not ("future" or "none") };
        if (seasons is not null) // REQ-10: without a word on what to monitor, Sonarr goes by the seasons' own switches
        {
            Pick(show, seasons, only: true);
            show["monitorNewItems"] = "none";
            show["addOptions"] = new JsonObject { ["searchForMissingEpisodes"] = true };
        }
        try { await client.Post("series", show, ct); }
        finally
        {
            await cache.Invalidate(id, "series", "discover"); // CACHE-04
            await cache.InvalidatePrefix(id, "calendar/");
        }
        return Results.NoContent();
    }

    private static void Pick(JsonObject show, List<int> seasons, bool only)
    {
        foreach (var season in show["seasons"]?.AsArray().OfType<JsonObject>() ?? [])
            if (seasons.Contains((int?)season["seasonNumber"] ?? -1)) season["monitored"] = true;
            else if (only) season["monitored"] = false;
    }

    /// <summary>REQ-10: more seasons of a show that is here: monitored, and searched for.</summary>
    /// <param name="rest">REQ-22: seasons that are partly here. Sonarr only passes a season's switch on to its episodes when it changes, so those missing are switched on one by one.</param>
    internal static async Task AddSeasons(ArrClient client, Guid id, int seriesId, List<int> seasons, ArrCache cache, CancellationToken ct, bool rest = false)
    {
        using (await Turn(id, $"series/{seriesId}", ct))
            try
            {
                var show = await client.Get<JsonObject>($"series/{seriesId}", ct);
                Pick(show, seasons, only: false);
                show["monitored"] = true;
                await client.Put($"series/{seriesId}", show, ct);
                if (rest && (await client.Get<List<SonarrEpisode>>($"episode?seriesId={seriesId}", ct)).Where(e => seasons.Contains(e.SeasonNumber) && !e.HasFile && !e.Monitored).Select(e => e.Id).ToArray() is { Length: > 0 } episodeIds)
                    await client.Put("episode/monitor", new { episodeIds, monitored = true }, ct);
            }
            finally { await SeriesChanged(cache, id, seriesId, episodes: true); }
        foreach (var season in seasons) await client.PostCommand(new { name = "SeasonSearch", seriesId, seasonNumber = season }, ct);
    }

    /// <summary>LDISC-02/03: Lidarr's metadata for a MusicBrainz artist id, or null when it has none.</summary>
    internal static async Task<JsonObject?> LookUpArtist(ArrClient client, Guid mbid, CancellationToken ct) =>
        (await client.Get<List<JsonObject>>($"artist/lookup?term=lidarr:{mbid}", ct))
            .FirstOrDefault(a => string.Equals(a["foreignArtistId"]?.ToString(), mbid.ToString(), StringComparison.OrdinalIgnoreCase));

    /// <summary>REQ-23: likewise an album, by its release group's id.</summary>
    private static async Task<JsonObject?> LookUpAlbum(ArrClient client, Guid mbid, CancellationToken ct) =>
        (await client.Get<List<JsonObject>>($"album/lookup?term=lidarr:{mbid}", ct))
            .FirstOrDefault(a => string.Equals(a["foreignAlbumId"]?.ToString(), mbid.ToString(), StringComparison.OrdinalIgnoreCase));

    /// <summary>LDISC-02: with the chosen quality profile and folder, all albums monitored and searched for.</summary>
    internal static async Task<IResult> AddArtist(ArrClient client, Guid id, Guid mbid, DiscoverAdd body, ArrCache cache, CancellationToken ct)
    {
        var (folder, metadata) = await LidarrFolder(client, body, ct);
        if (folder is null) return NoLidarrFolder();
        if (await LookUpArtist(client, mbid, ct) is not { } artist) return Results.NotFound();
        Place(artist, body, folder, metadata, "all");
        return await AddMusic(client, id, "artist", artist, cache, ct);
    }

    /// <summary>REQ-23: one album, and its artist without the others.</summary>
    internal static async Task<IResult> AddAlbum(ArrClient client, Guid id, Guid mbid, DiscoverAdd body, ArrCache cache, CancellationToken ct)
    {
        var (folder, metadata) = await LidarrFolder(client, body, ct);
        if (folder is null) return NoLidarrFolder();
        if (await LookUpAlbum(client, mbid, ct) is not { } album || album["artist"] is not JsonObject artist) return Results.NotFound();
        Place(artist, body, folder, metadata, "none");
        album["monitored"] = true;
        album["addOptions"] = new JsonObject { ["addType"] = "manual", ["searchForNewAlbum"] = true };
        return await AddMusic(client, id, "album", album, cache, ct);
    }

    private static async Task<(string? Folder, int Metadata)> LidarrFolder(ArrClient client, DiscoverAdd body, CancellationToken ct)
    {
        var folders = await client.Get<List<LidarrRootFolder>>("rootfolder", ct);
        if ((body.RootFolder is { Length: > 0 } r ? folders.FirstOrDefault(f => f.Path == r) : folders.FirstOrDefault()) is not { } folder) return (null, 0);
        return (folder.Path, folder.DefaultMetadataProfileId > 0 ? folder.DefaultMetadataProfileId
            : (await client.Get<List<RadarrProfile>>("metadataprofile", ct)).FirstOrDefault()?.Id ?? 1);
    }

    private static IResult NoLidarrFolder() => Results.ValidationProblem(new Dictionary<string, string[]> { ["root_folder"] = ["Not one of Lidarr's root folders."] });

    private static void Place(JsonObject artist, DiscoverAdd body, string folder, int metadata, string monitor)
    {
        artist["qualityProfileId"] = body.QualityProfileId;
        artist["metadataProfileId"] = metadata;
        artist["rootFolderPath"] = folder;
        artist["monitored"] = true;
        artist["addOptions"] = new JsonObject { ["monitor"] = monitor, ["searchForMissingAlbums"] = monitor != "none" };
    }

    private static async Task<IResult> AddMusic(ArrClient client, Guid id, string path, JsonObject what, ArrCache cache, CancellationToken ct)
    {
        try { await client.Post(path, what, ct); }
        finally
        {
            await cache.Invalidate(id, "artists", "albums", "discover"); // CACHE-04
            await cache.InvalidatePrefix(id, "calendar/");
        }
        return Results.NoContent();
    }

    /// <summary>DISC-01: Radarr's list, kept for an hour.</summary>
    internal static Task<CacheResult<Discover>> MovieDiscover(ArrCache cache, Instance instance, ArrClient client, bool refresh, CancellationToken ct) =>
        cache.Get(instance, "discover", refresh, async t =>
        {
            var movies = client.Get<List<RadarrDiscoverIn>>("importlist/movie?includeRecommendations=true&includeTrending=true&includePopular=true", t);
            var profiles = client.Get<List<RadarrProfile>>("qualityprofile", t);
            var folders = client.Get<List<RadarrRootFolder>>("rootfolder", t);
            await Task.WhenAll(movies, profiles, folders);
            return new Discover(
                movies.Result.Where(m => !m.IsExisting && !m.IsExcluded && m.TmdbId > 0).Select(DiscoverMovie.From).ToList(),
                profiles.Result, folders.Result.Select(f => f.Path).ToList());
        }, ct, DiscoverFor);

    /// <summary>LIB-09: the item's page in the *arr's own UI (the same paths History links to, HIST-07).</summary>
    private static string? Link(Instance instance, string page, string? key) =>
        key is { Length: > 0 } ? $"{instance.ApiUrl.TrimEnd('/')}/{page}/{Uri.EscapeDataString(key)}" : null;

    private static IResult MonitoredRequired() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["monitored"] = ["Required."] });

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, string), SemaphoreSlim> Turns = [];

    /// <summary>LIB-65: an item is read, changed and put back whole, so two changes at once (two seasons of a show) would undo one
    /// another: each waits for the one before it.</summary>
    private static async Task<IDisposable> Turn(Guid id, string path, CancellationToken ct)
    {
        var gate = Turns.GetOrAdd((id, path), _ => new(1, 1));
        await gate.WaitAsync(ct);
        return new TurnEnd(gate);
    }

    private sealed class TurnEnd(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    private static Task<IResult> SetMonitored(ArrApp kind, Guid id, string path, MonitoredBody body, HuntarrDb db, ArrClientFactory arr,
        CancellationToken ct, Func<JsonObject, JsonObject?>? part = null, Func<JsonObject, Task>? changed = null)
    {
        if (body.Monitored is not { } monitored) return Task.FromResult(MonitoredRequired());
        return With(kind, id, db, arr, ct, async (client, _) =>
        {
            using var turn = await Turn(id, path, ct);
            var item = await client.Get<JsonObject>(path, ct);
            if ((part is null ? item : part(item)) is not { } target) return Results.NotFound();
            target["monitored"] = monitored;
            try { await client.Put(path, item, ct); }
            finally { if (changed is not null) await changed(item); } // CACHE-04, even if the answer was lost on the way back
            return Results.NoContent();
        });
    }

    /// <summary>CACHE-04: a Lidarr artist changed (monitored, an album's monitored flag). <paramref name="files"/>: its track
    /// files too (deleted, encoded, restored), and with <paramref name="albumId"/> that album's tracks. The calendar shows
    /// monitored flags and file counts, so it goes too.</summary>
    internal static async Task ArtistChanged(ArrCache cache, Guid id, int artistId, int? albumId = null, bool files = false)
    {
        if (artistId <= 0)
        {
            // Lidarr didn't say which artist: every artist's.
            foreach (var prefix in new[] { "artist", "albums", "tracks/", "trackfiles/", "calendar/" }) await cache.InvalidatePrefix(id, prefix);
            return;
        }
        List<string> keys = [$"artist/{artistId}", $"albums/{artistId}"];
        if (files) keys.AddRange([$"trackfiles/artist/{artistId}", $"tracks/artist/{artistId}"]);
        if (albumId is { } album) keys.Add($"tracks/{album}");
        await cache.Invalidate(id, [artistId], ["artists", "albums"], [.. keys]);
        await cache.InvalidatePrefix(id, "calendar/");
    }

    private sealed record LidarrAlbumRef(int ArtistId);

    /// <summary>CACHE-04: an album changed, by id only (ignored on Upgrades/Missing; encoded or restored): its artist is read from Lidarr.</summary>
    internal static async Task AlbumChanged(ArrCache cache, ArrClient client, Guid id, int albumId, bool files = false)
    {
        var artistId = 0;
        try { artistId = (await client.Get<LidarrAlbumRef>($"album/{albumId}", CancellationToken.None)).ArtistId; }
        catch (Exception e) when (e is HttpRequestException or TimeoutException or JsonException) { } // then every artist's
        await ArtistChanged(cache, id, artistId, albumId, files);
    }

    /// <summary>CACHE-01: a show's episodes and episode files.</summary>
    internal static Task<CacheResult<SonarrEpisodesIn>> Episodes(ArrCache cache, Instance instance, ArrClient client, int seriesId, bool refresh, CancellationToken ct) =>
        cache.Get(instance, $"episodes/{seriesId}", refresh, async t =>
        {
            var episodes = client.Get<List<SonarrEpisode>>($"episode?seriesId={seriesId}", t);
            var files = client.Get<List<SonarrEpisodeFile>>($"episodefile?seriesId={seriesId}", t);
            return new SonarrEpisodesIn(await episodes, await files);
        }, ct);

    /// <summary>CACHE-04: a Sonarr show changed (monitored). <paramref name="episodes"/>: its episodes too (a season's or an
    /// episode's monitored flag, a file deleted), which the calendar shows; <paramref name="gone"/>: it left the library.</summary>
    /// <summary>LIB-69, MEDIA-46: Radarr's collections with what is excluded, and what adding a film needs.</summary>
    internal static Task<CacheResult<RadarrCollectionsIn>> FilmSeries(ArrCache cache, Instance instance, ArrClient client, bool refresh, CancellationToken ct) => cache.Get(instance, "collections", refresh, async t =>
    {
        var collections = client.Get<List<RadarrCollectionIn>>("collection", t);
        var excluded = client.Get<List<RadarrExclusionIn>>("exclusions", t);
        var profiles = client.Get<List<RadarrProfile>>("qualityprofile", t);
        var folders = client.Get<List<RadarrRootFolder>>("rootfolder", t);
        await Task.WhenAll(collections, excluded, profiles, folders);
        return new RadarrCollectionsIn(collections.Result, excluded.Result.Select(e => e.TmdbId).ToList(), profiles.Result,
            folders.Result.Select(f => f.Path).ToList());
    }, ct);

    public static async Task SeriesChanged(ArrCache cache, Guid id, int seriesId, bool episodes = false, bool gone = false)
    {
        if (seriesId <= 0)
        {
            // Sonarr didn't say which show: every show's.
            await cache.InvalidatePrefix(id, "series");
            await cache.InvalidatePrefix(id, "episodes/");
            await cache.Invalidate(id, "imports");
            await cache.InvalidatePrefix(id, "calendar/");
            return;
        }
        List<string> keys = [$"series/{seriesId}"];
        if (episodes || gone) keys.AddRange([$"episodes/{seriesId}", "imports"]);
        if (gone) keys.Add("discover");
        await cache.Invalidate(id, [seriesId], ["series"], [.. keys]);
        if (!episodes && !gone) return;
        await cache.InvalidatePrefix(id, "calendar/");
        cache.FileChanged(id, seriesId); // SCAN-03
    }

    /// <summary>CACHE-04: an episode changed (monitored, ignored), by id only: its show is read from Sonarr.</summary>
    internal static async Task EpisodeChanged(ArrCache cache, ArrClient client, Guid id, int episodeId)
    {
        var seriesId = 0;
        try { seriesId = (await client.Get<SonarrEpisode>($"episode/{episodeId}", CancellationToken.None)).SeriesId; }
        catch (Exception e) when (e is HttpRequestException or TimeoutException or JsonException) { } // then every show's
        await SeriesChanged(cache, id, seriesId, episodes: true);
    }

    /// <summary>CACHE-04: a Radarr movie changed (monitored, file deleted): its page and the list; with <paramref name="gone"/>, the movie
    /// left the library, so Discover may offer it again.</summary>
    public static async Task MovieChanged(ArrCache cache, Guid id, int movieId, bool gone = false)
    {
        if (movieId <= 0) await cache.Invalidate(id, "movies"); // Radarr didn't say which
        else await cache.Invalidate(id, [movieId], ["movies"], gone ? [$"movie/{movieId}", "discover", "collections"] : [$"movie/{movieId}"]);
        await cache.InvalidatePrefix(id, "calendar/");
        if (movieId > 0) cache.FileChanged(id, movieId); // SCAN-03
    }

    private static Task<IResult> SetQualityProfile(ArrApp app, Guid id, string path, QualityProfileBody body, HuntarrDb db, ArrClientFactory arr,
            CancellationToken ct, Func<Task> changed) => body.QualityProfileId is not > 0
        ? Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["quality_profile_id"] = ["Required."] }))
        : With(app, id, db, arr, ct, async (client, _) =>
        {
            using var turn = await Turn(id, path, ct);
            var item = await client.Get<JsonObject>(path, ct);
            item["qualityProfileId"] = body.QualityProfileId;
            try { await client.Put(path, item, ct); }
            finally { await changed(); }
            return Results.NoContent();
        });

    /// <summary>LIB-68: 100 at a time, so a large selection doesn't outlast the API timeout.</summary>
    private static Task<IResult> EditSeveral(ArrApp app, Guid id, string path, string idsName, EditBody body, HuntarrDb db, ArrClientFactory arr,
        CancellationToken ct, Func<int[], Task> changed)
    {
        var errors = new Dictionary<string, string[]>();
        if (body.Ids is not { Count: > 0 } || body.Ids.Any(i => i <= 0)) errors["ids"] = ["Required."];
        if (body.QualityProfileId is <= 0) errors["quality_profile_id"] = ["Not a quality profile."];
        if (body.Monitored is null && body.QualityProfileId is null) errors["monitored"] = ["Give monitored, quality_profile_id or both."];
        if (errors.Count > 0) return Task.FromResult(Results.ValidationProblem(errors));
        return With(app, id, db, arr, ct, async (client, _) =>
        {
            foreach (var ids in body.Ids!.Distinct().Chunk(100))
            {
                var edit = new JsonObject { [idsName] = new JsonArray([.. ids.Select(i => (JsonNode)i)]) };
                if (body.Monitored is { } monitored) edit["monitored"] = monitored;
                if (body.QualityProfileId is { } profile) edit["qualityProfileId"] = profile;
                try { await client.Put(path, edit, ct); }
                finally { await changed(ids); } // CACHE-04, even if the answer was lost on the way back
            }
            return Results.NoContent();
        });
    }

    // UI-15: answers once the *arr has finished the search (polled every second, up to 3 minutes), so the button's spinner
    // lasts as long as the search does. Still running after that: 202 with running. Leaving the page cancels the wait only.
    private static async Task<IResult> Search(ArrClient client, Instance instance, object command, Func<HistoryEvent, bool> mine, CancellationToken ct)
    {
        var id = await client.PostCommand(command, ct);
        return await client.WaitForCommand(id, 1, 180, ct) switch
        {
            CommandOutcome.Failed => Results.Json(new { error = "The search failed; see the *arr's logs." }, statusCode: StatusCodes.Status502BadGateway),
            CommandOutcome.TimedOut => Results.Json(new { running = true }, statusCode: StatusCodes.Status202Accepted),
            _ => await Grabbed(client, instance, id, mine, ct) is { } grabbed ? Results.Ok(new { grabbed }) : Results.NoContent(),
        };
    }

    /// <summary>LIB-88: how many releases the *arr grabbed for the item since the search was queued, by the *arr's own clock; null when it can't say.</summary>
    private static async Task<int?> Grabbed(ArrClient client, Instance instance, int command, Func<HistoryEvent, bool> mine, CancellationToken ct)
    {
        try
        {
            if ((await client.Get<CommandStatus>($"command/{command}", ct)).Queued is not { } queued) return null;
            return (await HistoryWatcher.Since(client, instance, queued, ct))
                .Where(e => e.EventType == "grabbed" && mine(e)).DistinctBy(e => e.SourceTitle).Count(); // a season pack is an event per episode
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException or JsonException)
        {
            return null; // the search itself worked
        }
    }

    /// <summary>VENC-05: the instance's files waiting or encoding now, by file id.</summary>
    private static async Task<Dictionary<int, EncodeStatus?>> EncodeJobs(HuntarrDb db, Guid id, CancellationToken ct) =>
        (await db.EncodeJobs.AsNoTracking()
            .Where(j => j.InstanceId == id && !EncodeJob.Removals.Contains(j.Format) && (j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running || j.Status == EncodeStatus.Held))
            .Select(j => new { j.TrackFileId, j.Status }).ToListAsync(ct))
        .OrderByDescending(j => j.Status == EncodeStatus.Running) // VENC-18: a movie can be queued as several versions
        .DistinctBy(j => j.TrackFileId).ToDictionary(j => j.TrackFileId, j => (EncodeStatus?)j.Status);

    /// <summary>VENC-18: the preset each copy still in the encode history was made with, by its path.</summary>
    private static async Task<Dictionary<string, string>> EncodedWith(HuntarrDb db, Guid id, CancellationToken ct) =>
        (await db.EncodeJobs.AsNoTracking().Where(j => j.InstanceId == id && j.App == ArrApp.Radarr && j.Status == EncodeStatus.Done && j.OutputPath != null)
            .OrderByDescending(j => j.Id).Select(j => new { j.OutputPath, j.Quality }).ToListAsync(ct))
        .DistinctBy(j => j.OutputPath).ToDictionary(j => j.OutputPath!, j => j.Quality);

    /// <summary>VENC-05/18: a movie file's encoded copies.</summary>
    private static List<MovieFileRow> CopyRows(Transcode.EncodePaths paths, string? file, Dictionary<string, string> presets) =>
        [.. paths.Versions(file).Select(c => new MovieFileRow("encoded", Path.GetFileName(c.Path), new FileInfo(c.Path).Length,
            Version: c.Version, Preset: presets.GetValueOrDefault(c.Path) ?? c.Version))];

    /// <summary>Runs <paramref name="action"/> against an instance. <paramref name="item"/> is what the page shows ("show"), for when the *arr no longer has it (UI-62).</summary>
    internal static async Task<IResult> With(ArrApp? kind, Guid id, HuntarrDb db, ArrClientFactory arr, CancellationToken ct,
        Func<ArrClient, Instance, Task<IResult>> action, bool cache = false, string? item = null)
    {
        if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.DeletedAt == null && (kind == null || i.App == kind), ct)
            is not { } i)
            return Results.Json(new { error = $"This {kind?.ToString() ?? "app"} instance is no longer set up in RnHuntarr." }, statusCode: StatusCodes.Status404NotFound);
        if (i.ApiUrl.Length == 0 || !i.HasApiKey)
            return Results.Json(new { error = "This instance has no URL or API key set." }, statusCode: StatusCodes.Status409Conflict);
        try
        {
            var result = await action(arr.Create(i, await db.GeneralSettings.SingleAsync(ct)), i);
            return cache ? new Cached(result) : result;
        }
        catch (HttpRequestException e) when (cache && e.StatusCode == HttpStatusCode.NotFound)
        {
            return Results.NotFound();
        }
        catch (HttpRequestException e) when (item != null && e.StatusCode == HttpStatusCode.NotFound)
        {
            return Results.Json(new { error = $"{i.App} no longer has this {item}." }, statusCode: StatusCodes.Status404NotFound);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return Results.Json(new { error = ArrErrors.Describe(e, i.App) }, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>Lets the browser keep a cover for a day instead of asking again on every page.</summary>
    private sealed class Cached(IResult inner) : IResult
    {
        public Task ExecuteAsync(HttpContext context)
        {
            context.Response.Headers.CacheControl = "private, max-age=86400";
            return inner.ExecuteAsync(context);
        }
    }
}
