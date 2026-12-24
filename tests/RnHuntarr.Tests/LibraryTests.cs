using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using RnHuntarr.Arr;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>LIB-01/03/05: a Sonarr instance's series and episodes, a Radarr instance's movies and a Lidarr instance's artists and albums, read through RnHuntarr (fixtures from Sonarr 4.0.20).</summary>
public sealed class LibraryTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    // Lidarr 2.x shapes, trimmed.
    private const string Artists = """
        [{"id": 2, "artistName": "Portishead", "status": "ended", "monitored": true, "foreignArtistId": "8f6bd1e4-fbe1-4f50-aa9b-94c450ec0f11",
          "statistics": {"albumCount": 2, "trackFileCount": 11, "trackCount": 22, "totalTrackCount": 22, "sizeOnDisk": 500000000}},
         {"id": 1, "artistName": "massive Attack", "status": "continuing", "monitored": false}]
        """;
    private const string Albums = """
        [{"id": 21, "title": "Third", "albumType": "Album", "releaseDate": "2008-04-28T00:00:00Z", "monitored": true,
          "statistics": {"trackFileCount": 0, "trackCount": 11, "totalTrackCount": 11, "sizeOnDisk": 0}},
         {"id": 20, "title": "Dummy", "albumType": "Album", "releaseDate": "1994-08-22T00:00:00Z", "monitored": true, "foreignAlbumId": "76df3287-6cda-33eb-8e9a-044b5e15ffdd",
          "statistics": {"trackFileCount": 11, "trackCount": 11, "totalTrackCount": 11, "sizeOnDisk": 500000000}}]
        """;

    private const string Tracks = """
        [{"id": 2, "trackNumber": "2", "absoluteTrackNumber": 2, "mediumNumber": 1, "title": "Sour Times", "duration": 254000, "hasFile": true, "trackFileId": 301},
         {"id": 1, "trackNumber": "1", "absoluteTrackNumber": 1, "mediumNumber": 1, "title": "Mysterons", "duration": 302000, "hasFile": true}]
        """;

    private const string Show = """
        {"id": 7, "title": "Firefly", "monitored": true, "qualityProfileId": 4,
         "seasons": [{"seasonNumber": 0, "monitored": false}, {"seasonNumber": 1, "monitored": true}]}
        """;

    private static HttpResponseMessage Image(string text) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text)) { Headers = { ContentType = new("image/jpeg") } } };

    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public LibraryTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path == "series" ? Json(Fixture("sonarr/series.json"))
            : path == "episode?seriesId=1" ? Json(Fixture("sonarr/episode-series1.json"))
            : path == "episodefile?seriesId=1" ? Json("[]")
            : path == "episode?seriesId=7" ? Json("""
                [{"id": 102, "seasonNumber": 1, "episodeNumber": 2, "hasFile": false, "monitored": true, "episodeFileId": 0},
                 {"id": 101, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "monitored": true, "episodeFileId": 55}]
                """)
            : path == "episodefile?seriesId=7" ? Json("""[{"id": 55, "size": 1503238553, "quality": {"quality": {"id": 3, "name": "WEBDL-1080p"}}}]""")
            : path == "movie" ? Json(Fixture("radarr/movie.json"))
            : path == "artist" ? Json(Artists)
            : path == "album?artistId=2" ? Json(Albums)
            : path == "trackfile?artistId=2" ? Json("""
                [{"id": 301, "albumId": 20, "path": "/music/Portishead/Dummy/01.flac", "quality": {"quality": {"id": 6, "name": "FLAC"}}},
                 {"id": 302, "albumId": 20, "path": "/music/Portishead/Dummy/02.mp3", "quality": {"quality": {"id": 4, "name": "MP3-320"}}},
                 {"id": 303, "albumId": 20, "path": "/music/Portishead/Dummy/03.flac", "quality": {"quality": {"id": 6, "name": "FLAC"}}}]
                """)
            : path == "series/1" ? Json(JsonNode.Parse(Fixture("sonarr/series.json"))![0]!.ToJsonString())
            : path == "movie/1" ? Json(JsonNode.Parse(Fixture("radarr/movie.json"))![0]!.ToJsonString())
            : path == "track?albumId=20" ? Json(Tracks)
            : path == "series/7" ? Json(Show)
            : path == "episode/101" ? Json("""{"id": 101, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "monitored": true, "episodeFileId": 55}""")
            : path == "episode/102" ? Json("""{"id": 102, "seasonNumber": 1, "episodeNumber": 2, "hasFile": false, "monitored": true, "episodeFileId": 0}""")
            : path is "episode/monitor" or "episodefile/55" or "series/7?deleteFiles=true&addImportListExclusion=false"
                or "movie/2?deleteFiles=true&addImportExclusion=false" or "moviefile/1" or "trackfile/301" or "trackfile/302" ? Json("[]")
            : path == "trackfile?albumId=20" ? Json("""[{"id": 301, "size": 5242880, "mediaInfo": {"audioBitrate": "1004 kbps"}, "quality": {"quality": {"id": 6, "name": "FLAC"}}}, {"id": 302}]""")
            : path == "trackfile?albumId=21" ? Json("[]")
            : path == "movie/2" ? Json(JsonNode.Parse(Fixture("radarr/movie.json"))![1]!.ToJsonString())
            : path == "calendar?start=2026-11-30T00:00:00Z&end=2027-01-11T00:00:00Z&unmonitored=true&includeSeries=true" ? Json("""
                [{"id": 9, "seriesId": 7, "seasonNumber": 2, "episodeNumber": 1, "title": "Later", "airDateUtc": "2026-12-20T01:00:00Z",
                  "hasFile": false, "monitored": false, "series": {"title": "Firefly"}},
                 {"id": 8, "seriesId": 3, "seasonNumber": 1, "episodeNumber": 4, "title": "Sooner", "airDateUtc": "2026-12-03T20:00:00Z",
                  "hasFile": true, "monitored": true, "series": {"title": "Andor"}}]
                """)
            : path == "calendar?start=2026-11-30T00:00:00Z&end=2027-01-11T00:00:00Z&unmonitored=true" ? Json("""
                [{"id": 2, "title": "Zodiac", "year": 2007, "digitalRelease": "2026-12-18T00:00:00Z", "hasFile": false, "monitored": true,
                  "isAvailable": true},
                 {"id": 1, "title": "Arrival", "year": 2026, "inCinemas": "2026-12-04T00:00:00Z", "physicalRelease": "2027-01-08T00:00:00Z",
                  "hasFile": false, "monitored": true, "isAvailable": false}]
                """)
            : path == "calendar?start=2026-11-30T00:00:00Z&end=2027-01-11T00:00:00Z&unmonitored=true&includeArtist=true" ? Json("""
                [{"id": 31, "artistId": 2, "title": "Third", "albumType": "Album", "releaseDate": "2026-12-18T00:00:00Z", "monitored": true,
                  "artist": {"artistName": "Portishead"}},
                 {"id": 30, "artistId": 1, "title": "Heligoland", "albumType": "EP", "releaseDate": "2026-12-04T00:00:00Z", "monitored": false,
                  "statistics": {"albumCount": 0, "trackFileCount": 2, "trackCount": 10, "totalTrackCount": 10, "sizeOnDisk": 0},
                  "artist": {"artistName": "Massive Attack"}}]
                """)
            : path == "release?episodeId=102" ? Json("""
                [{"guid": "abc", "indexerId": 4, "indexer": "NZBgeek", "title": "Firefly.S01E02.1080p.WEB-DL", "size": 2147483648,
                  "ageHours": 30.5, "quality": {"quality": {"id": 3, "name": "WEBDL-1080p"}}, "protocol": "usenet", "approved": true,
                  "rejections": [], "customFormatScore": 10, "qualityWeight": 1501},
                 {"guid": "def", "indexerId": 5, "indexer": "Tracker", "title": "Firefly.S01E02.720p.HDTV", "size": 734003200,
                  "ageHours": 9000, "quality": {"quality": {"id": 4, "name": "HDTV-720p"}}, "protocol": "torrent", "seeders": 12,
                  "leechers": 3, "approved": false, "rejections": ["Existing file on disk is of equal or higher preference"],
                  "customFormatScore": 0}]
                """)
            : path == "release?seriesId=1&seasonNumber=2" ? Json("""
                [{"guid": "pack", "indexerId": 4, "indexer": "NZBgeek", "title": "Firefly.S02.1080p.WEB-DL", "size": 20000000000, "ageHours": 30,
                  "quality": {"quality": {"id": 3, "name": "WEBDL-1080p"}}, "protocol": "usenet", "approved": true, "rejections": []}]
                """)
            : path == "release?movieId=2" ? Json("""
                [{"guid": "m1", "indexerId": 6, "indexer": "NZBgeek", "title": "Movie.2010.2160p.UHD.BluRay", "size": 40000000000,
                  "ageHours": 2000, "quality": {"quality": {"id": 19, "name": "Bluray-2160p"}}, "protocol": "usenet", "approved": true,
                  "rejections": [], "customFormatScore": 50}]
                """)
            : path == "release?albumId=20" ? Json("""
                [{"guid": "a1", "indexerId": 7, "indexer": "Redacted", "title": "Portishead - Dummy (1994) [FLAC]", "size": 300000000,
                  "ageHours": 50, "quality": {"quality": {"id": 6, "name": "FLAC"}}, "qualityWeight": 600, "protocol": "torrent",
                  "seeders": 20, "leechers": 0, "approved": true, "rejections": []}]
                """)
            : path == "release" ? Json("{}")
            : path == "command" ? Json("""{"id": 9, "name": "EpisodeSearch", "status": "queued"}""")
            : path == "command/9" ? Json("""{"id": 9, "name": "EpisodeSearch", "status": "completed"}""")
            : path == "artist/2" ? Json(JsonNode.Parse(Artists)![0]!.ToJsonString())
            : path == "album/20" ? Json(JsonNode.Parse(Albums)![1]!.ToJsonString())
            : path == "mediacover/artist/1/poster-500.jpg" ? Image("small")
            : path == "mediacover/album/20/cover.jpg" ? Image("full")
            : path == "mediacover/2/poster-500.jpg" ? Json("{}")
            : path == "mediacover/5/poster-500.jpg" ? Image("sonarr")
            : path == "mediacover/5/fanart-360.jpg" ? Image("fanart small")
            : path == "mediacover/5/fanart.jpg" ? Image("fanart")
            : path.StartsWith("/MediaCover/") ? Status(HttpStatusCode.Found) // the web path redirects to the login page
            : Status(HttpStatusCode.NotFound));
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create(string app)
    {
        using var res = await _http.PostAsync($"/api/apps/{app}/instances",
            System.Net.Http.Json.JsonContent.Create(new { api_url = $"http://{app}:8989", api_key = Key }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private async Task<(HttpStatusCode, JsonNode?)> Get(string url)
    {
        using var res = await _http.GetAsync(url);
        var raw = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, raw.Length > 0 ? JsonNode.Parse(raw) : null);
    }

    [Fact]
    public async Task Lists_series_by_title_and_episodes_in_order()
    {
        var id = await Create("sonarr");

        var (status, series) = await Get($"/api/instances/{id}/series");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["Firefly", "Sherlock"], series!.AsArray().Select(s => s!["title"]!.GetValue<string>()));
        Assert.Equal(2002, series[0]!["year"]!.GetValue<int>());

        var (epStatus, episodes) = await Get($"/api/instances/{id}/series/1/episodes");
        Assert.Equal(HttpStatusCode.OK, epStatus);
        var keys = episodes!.AsArray().Select(e => (e!["season_number"]!.GetValue<int>(), e["episode_number"]!.GetValue<int>())).ToList();
        Assert.NotEmpty(keys);
        Assert.Equal(keys.Order(), keys);
        Assert.Contains(episodes.AsArray(), e => e!["has_file"]!.GetValue<bool>());
    }

    [Fact] // LIB-71
    public void Titles_are_listed_without_a_leading_article()
    {
        string?[] titles = ["Zodiac", "The Wire", "theodora", "An Education", "A", "Fargo", "A Quiet Place", null];
        Assert.Equal([null, "A", "An Education", "Fargo", "A Quiet Place", "theodora", "The Wire", "Zodiac"], titles.OrderByTitle(t => t));
    }

    [Fact]
    public async Task Lists_radarr_movies_by_title_with_file_quality()
    {
        var id = await Create("radarr");

        var (status, movies) = await Get($"/api/instances/{id}/movies");

        Assert.Equal(HttpStatusCode.OK, status);
        var list = movies!.AsArray();
        Assert.Equal(["Inception", "The Matrix", "Pulp Fiction"], list.Select(m => m!["title"]!.GetValue<string>())); // LIB-71
        var matrix = list.Single(m => m!["title"]!.GetValue<string>() == "The Matrix")!;
        Assert.Equal(("HDTV-720p", true), (matrix["quality"]!.GetValue<string>(), matrix["has_file"]!.GetValue<bool>()));
        Assert.Equal("R", matrix["certification"]!.GetValue<string>()); // LIB-31
        Assert.Null(list.Single(m => m!["title"]!.GetValue<string>() == "Inception")!["certification"]);
        Assert.Equal(HttpStatusCode.NotFound, (await Get($"/api/instances/{await Create("sonarr")}/movies")).Item1);
    }

    [Fact]
    public async Task Radarr_movies_can_be_marked_as_favourites()
    {
        var id = await Create("radarr");
        async Task<bool> Favorite(int movie) =>
            (await Get($"/api/instances/{id}/movies")).Item2!.AsArray().Single(m => m!["id"]!.GetValue<int>() == movie)!["favorite"]!.GetValue<bool>();

        for (var i = 0; i < 2; i++) // LIB-34: idempotent
            using (var put = await _http.PutAsync($"/api/instances/{id}/movies/1/favorite", null))
                Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        Assert.True(await Favorite(1));
        Assert.False(await Favorite(2));
        Assert.True((await Get($"/api/instances/{id}/movies/1")).Item2!["favorite"]!.GetValue<bool>());
        using (var put = await _http.PutAsync($"/api/instances/{await Create("sonarr")}/movies/1/favorite", null))
            Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);

        using (await _http.DeleteAsync($"/api/instances/{id}/movies/1/favorite")) { }
        Assert.False(await Favorite(1));

        using (await _http.PutAsync($"/api/instances/{id}/movies/2/favorite", null)) { }
        using (var del = await _http.DeleteAsync($"/api/instances/{id}/movies/2")) Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);
        Assert.False(await Favorite(2)); // deleting the movie drops its favourite (the fake Radarr still lists it)
    }

    [Theory]
    [InlineData("sonarr", "series")]
    [InlineData("lidarr", "artists")]
    public async Task Shows_and_artists_can_be_marked_as_favourites(string app, string kind) // LIB-103
    {
        var id = await Create(app);
        async Task<List<int>> Favorites() =>
            [.. (await Get($"/api/instances/{id}/{kind}")).Item2!.AsArray().Where(x => x!["favorite"]!.GetValue<bool>()).Select(x => x!["id"]!.GetValue<int>())];
        var first = (await Get($"/api/instances/{id}/{kind}")).Item2!.AsArray().Select(x => x!["id"]!.GetValue<int>()).First(x => app == "sonarr" || x == 2); // the fake Lidarr has only this one's page
        Assert.Empty(await Favorites());

        using (var put = await _http.PutAsync($"/api/instances/{id}/{kind}/{first}/favorite", null)) Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        using (var put = await _http.PutAsync($"/api/instances/{id}/movies/{first}/favorite", null)) Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal([first], await Favorites());
        Assert.True((await Get($"/api/instances/{id}/{kind}/{first}")).Item2!["favorite"]!.GetValue<bool>());

        using (await _http.DeleteAsync($"/api/instances/{id}/{kind}/{first}/favorite")) { }
        Assert.Empty(await Favorites());
    }

    [Fact]
    public async Task Lists_lidarr_artists_by_name_and_albums_by_release()
    {
        var id = await Create("lidarr");

        var (status, artists) = await Get($"/api/instances/{id}/artists");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["massive Attack", "Portishead"], artists!.AsArray().Select(a => a!["artist_name"]!.GetValue<string>()));
        Assert.Equal(11, artists[1]!["statistics"]!["track_file_count"]!.GetValue<int>());

        var (_, albums) = await Get($"/api/instances/{id}/artists/2/albums");
        Assert.Equal(["Dummy", "Third"], albums!.AsArray().Select(a => a!["title"]!.GetValue<string>()));
        Assert.Equal("""["FLAC","MP3-320"]""", albums[0]!["qualities"]!.ToJsonString()); // ENC-08
        Assert.Null(albums[1]!["qualities"]);
        Assert.Equal(HttpStatusCode.NotFound, (await Get($"/api/instances/{await Create("radarr")}/artists")).Item1);
    }

    [Fact]
    public async Task Albums_and_artists_say_whether_every_file_is_in_the_encoding_format()
    {
        var id = await Create("lidarr");

        // ENC-14: Dummy has FLAC and MP3 files and the format is MP3 (the default); Third has no files.
        var (_, albums) = await Get($"/api/instances/{id}/artists/2/albums");
        Assert.False(albums![0]!["in_format"]!.GetValue<bool>());
        Assert.Null(albums[1]!["in_format"]);
        var (_, formats) = await Get($"/api/instances/{id}/artists/formats");
        Assert.Equal("""{"2":false}""", formats!.ToJsonString()); // artist 1 has no files: not asked about

        var inner = _app.Arr.Respond; // every file MP3 now
        _app.Arr.Respond = (path, ct) => path == "trackfile?artistId=2"
            ? Task.FromResult(Json("""[{"id": 302, "albumId": 20, "path": "/music/Portishead/Dummy/02.MP3"}]""")) : inner(path, ct);
        // Changed in Lidarr behind RnHuntarr's back: the cache answers until a refresh (CACHE-02).
        Assert.True((await Get($"/api/instances/{id}/artists/2/albums?refresh=true")).Item2![0]!["in_format"]!.GetValue<bool>());
        Assert.Equal("""{"2":true}""", (await Get($"/api/instances/{id}/artists/formats?refresh=true")).Item2!.ToJsonString());
    }

    [Fact]
    public async Task Detail_endpoints_return_one_item()
    {
        var sonarr = await Create("sonarr");
        var series = (await Get($"/api/instances/{sonarr}/series/1")).Item2!;
        Assert.Equal(("Firefly", "http://sonarr:8989/series/firefly"), (series["title"]!.GetValue<string>(), series["link"]!.GetValue<string>())); // LIB-09

        var radarr = await Create("radarr");
        var movie = (await Get($"/api/instances/{radarr}/movies/1")).Item2!;
        Assert.Equal(("The Matrix", "HDTV-720p"), (movie["title"]!.GetValue<string>(), movie["quality"]!.GetValue<string>()));
        Assert.Equal("http://radarr:8989/movie/603", movie["link"]!.GetValue<string>());

        var lidarr = await Create("lidarr");
        var tracks = (await Get($"/api/instances/{lidarr}/albums/20/tracks")).Item2!.AsArray();
        Assert.Equal("http://lidarr:8989/artist/8f6bd1e4-fbe1-4f50-aa9b-94c450ec0f11",
            (await Get($"/api/instances/{lidarr}/artists/2")).Item2!["link"]!.GetValue<string>());
        var albums = (await Get($"/api/instances/{lidarr}/artists/2/albums")).Item2!.AsArray();
        Assert.Equal(["http://lidarr:8989/album/76df3287-6cda-33eb-8e9a-044b5e15ffdd", null], albums.Select(a => a!["link"]?.GetValue<string>()));
        Assert.Equal(["Mysterons", "Sour Times"], tracks.Select(t => t!["title"]!.GetValue<string>()));
        Assert.Equal([null, 5242880L], tracks.Select(t => t!["size"]?.GetValue<long>()));
        Assert.Equal([null, "1004 kbps"], tracks.Select(t => t!["bitrate"]?.GetValue<string>())); // LIB-29
        Assert.Equal([null, "FLAC"], tracks.Select(t => t!["quality"]?.GetValue<string>()));
    }

    [Fact]
    public async Task Covers_are_proxied_500px_first_then_the_original()
    {
        var id = await Create("lidarr");

        using var small = await _http.GetAsync($"/api/instances/{id}/cover/1/poster.jpg");
        Assert.Equal(HttpStatusCode.OK, small.StatusCode);
        Assert.Equal(("small", "image/jpeg"), (await small.Content.ReadAsStringAsync(), small.Content.Headers.ContentType!.MediaType));
        Assert.Equal((true, TimeSpan.FromDays(1)), (small.Headers.CacheControl!.Private, small.Headers.CacheControl.MaxAge));
        Assert.Contains(_app.Arr.Requests, r => r.Url == "http://lidarr:8989/api/v1/mediacover/artist/1/poster-500.jpg" && r.ApiKey == Key);

        using var full = await _http.GetAsync($"/api/instances/{id}/cover/Albums/20/cover.jpg");
        Assert.Equal("full", await full.Content.ReadAsStringAsync());

        var sonarr = await Create("sonarr");
        using var poster = await _http.GetAsync($"/api/instances/{sonarr}/cover/5/poster.jpg");
        Assert.Equal("sonarr", await poster.Content.ReadAsStringAsync());
        Assert.Contains(_app.Arr.Requests, r => r.Url == "http://sonarr:8989/api/v3/mediacover/5/poster-500.jpg");

        foreach (var _ in new[] { 1, 2 }) // MEDIA-06: from the *arr, then from the disk: the two sizes stay apart
        {
            Assert.Equal("fanart", await _http.GetStringAsync($"/api/instances/{sonarr}/cover/5/fanart.jpg"));
            Assert.Equal("fanart small", await _http.GetStringAsync($"/api/instances/{sonarr}/cover/5/fanart.jpg?size=360"));
        }
        using (var other = await _http.GetAsync($"/api/instances/{sonarr}/cover/5/fanart.jpg?size=361")) Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);

        // LIB-45: kept on disk, so asking again costs no *arr call, until the library cache is cleared
        var asked = _app.Arr.Requests.Count;
        using (var again = await _http.GetAsync($"/api/instances/{id}/cover/1/poster.jpg"))
            Assert.Equal(("small", "image/jpeg"), (await again.Content.ReadAsStringAsync(), again.Content.Headers.ContentType!.MediaType));
        Assert.Equal(asked, _app.Arr.Requests.Count);
        Assert.True(File.Exists(Path.Combine(_app.ConfigDir, "covers", Guid.Parse(id).ToString("N"), "1_poster.jpg")));
        using (var clear = await _http.DeleteAsync("/api/library-cache")) Assert.Equal(HttpStatusCode.NoContent, clear.StatusCode);
        using (var fresh = await _http.GetAsync($"/api/instances/{id}/cover/1/poster.jpg")) Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        Assert.Equal(asked + 1, _app.Arr.Requests.Count);
    }

    [Theory]
    [InlineData("2/poster.jpg")] // not an image
    [InlineData("3/poster.jpg")] // missing in the *arr
    [InlineData("1/..%2F..%2Fapi%2Fv1%2Fsystem%2Fstatus")] // not a cover path
    [InlineData("1/poster.svg")]
    [InlineData("Albums/20/cover.jpg")] // Lidarr only
    public async Task Covers_are_images_only(string path)
    {
        var id = await Create("sonarr");
        var before = _app.Arr.Requests.Count;

        using var res = await _http.GetAsync($"/api/instances/{id}/cover/{path}");

        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        if (!path.StartsWith('2') && !path.StartsWith('3')) Assert.Equal(before, _app.Arr.Requests.Count);
    }

    [Theory] // LIB-08
    [InlineData("sonarr", "series/7/monitored", "series/7", "", false)]
    [InlineData("sonarr", "series/7/seasons/0/monitored", "series/7", "seasons.0", true)]
    [InlineData("sonarr", "series/7/seasons/1/monitored", "series/7", "seasons.1", false)]
    [InlineData("radarr", "movies/1/monitored", "movie/1", "", false)]
    [InlineData("lidarr", "artists/2/monitored", "artist/2", "", false)]
    [InlineData("lidarr", "albums/20/monitored", "album/20", "", false)]
    public async Task Monitored_toggles_put_the_item_back_with_the_flag_changed(string app, string url, string arrPath, string part, bool value)
    {
        var id = await Create(app);
        var original = JsonNode.Parse((await (await _app.Arr.Respond(arrPath, default)).Content.ReadAsStringAsync()))!;

        using var res = await _http.PutAsync($"/api/instances/{id}/{url}", System.Net.Http.Json.JsonContent.Create(new { monitored = value }));
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);

        var put = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Put);
        Assert.EndsWith($"/{arrPath}", put.Url);
        var sent = JsonNode.Parse(put.Body!)!;
        var target = part == "" ? original : original["seasons"]![int.Parse(part[8..])]!;
        target["monitored"] = value;
        Assert.True(JsonNode.DeepEquals(original, sent), sent.ToJsonString()); // only the flag changes
    }

    [Fact] // LIB-65: each toggle puts the whole show back
    public async Task Two_seasons_toggled_at_once_both_stick()
    {
        var id = await Create("sonarr");
        var show = JsonNode.Parse(Show)!;
        foreach (var s in show["seasons"]!.AsArray()) s!["monitored"] = true;
        var saved = show.ToJsonString();
        _app.Arr.Respond = async (path, _) =>
        {
            if (path != "series/7") return Status(HttpStatusCode.NotFound);
            if (_app.Arr.Requests.Last(r => r.Url.EndsWith("/series/7")) is { Method: var m, Body: { } body } && m == HttpMethod.Put) saved = body;
            var answer = saved;
            await Task.Delay(50); // long enough for both to have read it
            return Json(answer);
        };

        var both = await Task.WhenAll(new[] { 0, 1 }.Select(n => _http.PutAsync($"/api/instances/{id}/series/7/seasons/{n}/monitored",
            System.Net.Http.Json.JsonContent.Create(new { monitored = false }))));

        Assert.All(both, r => Assert.Equal(HttpStatusCode.NoContent, r.StatusCode));
        Assert.All(JsonNode.Parse(saved)!["seasons"]!.AsArray().Where(s => (int)s!["seasonNumber"]! < 2), s => Assert.False((bool)s!["monitored"]!));
    }

    [Theory] // LIB-55, LIB-61, LIB-66
    [InlineData("lidarr", "artists/2", "artist/2")]
    [InlineData("sonarr", "series/7", "series/7")]
    [InlineData("radarr", "movies/1", "movie/1")]
    public async Task Quality_profile_change_puts_the_item_back_with_only_the_profile_changed(string app, string item, string arrPath)
    {
        var id = await Create(app);
        var expected = app switch
        {
            "lidarr" => JsonNode.Parse(Artists)![0]!,
            "radarr" => JsonNode.Parse(Fixture("radarr/movie.json"))![0]!,
            _ => JsonNode.Parse(Show)!,
        };
        if (app == "radarr") Assert.Equal((int)expected["qualityProfileId"]!, (int)(await Get($"/api/instances/{id}/{item}")).Item2!["quality_profile_id"]!);
        expected["qualityProfileId"] = 6;
        var url = $"/api/instances/{id}/{item}/quality-profile";

        using var missing = await _http.PutAsync(url, System.Net.Http.Json.JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var res = await _http.PutAsync(url, System.Net.Http.Json.JsonContent.Create(new { quality_profile_id = 6 }));
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);

        var put = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Put);
        Assert.EndsWith($"/{arrPath}", put.Url);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(put.Body!)), put.Body);
    }

    [Theory] // LIB-68
    [InlineData("sonarr", "series", "series/editor", "seriesIds")]
    [InlineData("radarr", "movies", "movie/editor", "movieIds")]
    [InlineData("lidarr", "artists", "artist/editor", "artistIds")]
    public async Task Several_items_are_changed_with_the_arrs_editor(string app, string items, string editor, string ids)
    {
        var old = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path == editor ? Task.FromResult(Json("[]")) : old(path, ct);
        var id = await Create(app);
        var url = $"/api/instances/{id}/{items}/edit";
        foreach (var bad in new object[] { new { monitored = true }, new { ids = Array.Empty<int>(), monitored = true }, new { ids = new[] { 0 }, monitored = true },
            new { ids = new[] { 1 } }, new { ids = new[] { 1 }, quality_profile_id = 0 } })
        {
            using var refused = await _http.PutAsJsonAsync(url, bad);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Method == HttpMethod.Put);

        using var monitored = await _http.PutAsJsonAsync(url, new { ids = new[] { 1, 2, 2 }, monitored = false });
        using var quality = await _http.PutAsJsonAsync(url, new { ids = Enumerable.Range(1, 101), quality_profile_id = 6 });
        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NoContent], [monitored.StatusCode, quality.StatusCode]);

        var puts = _app.Arr.Requests.Where(r => r.Method == HttpMethod.Put).ToList();
        Assert.All(puts, p => Assert.EndsWith($"/{editor}", p.Url));
        Assert.Equal([$$"""{"{{ids}}":[1,2],"monitored":false}""", $$"""{"{{ids}}":[{{string.Join(',', Enumerable.Range(1, 100))}}],"qualityProfileId":6}""",
            $$"""{"{{ids}}":[101],"qualityProfileId":6}"""], puts.Select(p => p.Body));
    }

    [Fact]
    public async Task Monitored_toggle_needs_a_value_and_a_known_season()
    {
        var id = await Create("sonarr");
        using var missing = await _http.PutAsync($"/api/instances/{id}/series/7/monitored", System.Net.Http.Json.JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var season = await _http.PutAsync($"/api/instances/{id}/series/7/seasons/9/monitored",
            System.Net.Http.Json.JsonContent.Create(new { monitored = true }));
        Assert.Equal(HttpStatusCode.NotFound, season.StatusCode);
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Method == HttpMethod.Put);
    }

    [Fact] // LIB-14
    public async Task Episodes_carry_their_file_quality_and_size()
    {
        var id = await Create("sonarr");
        var episodes = (await Get($"/api/instances/{id}/series/7/episodes")).Item2!.AsArray();
        Assert.Equal(("WEBDL-1080p", 1503238553L), (episodes[0]!["quality"]!.GetValue<string>(), episodes[0]!["size"]!.GetValue<long>()));
        Assert.Null(episodes[1]!["quality"]); // no file
        Assert.Null(episodes[1]!["size"]);
    }

    [Fact] // LIB-11
    public async Task Episode_monitor_sends_the_episode_id_and_flag()
    {
        var id = await Create("sonarr");
        using var res = await _http.PutAsync($"/api/instances/{id}/episodes/101/monitored", System.Net.Http.Json.JsonContent.Create(new { monitored = false }));
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var put = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Put);
        Assert.EndsWith("/api/v3/episode/monitor", put.Url);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"episodeIds": [101], "monitored": false}"""), JsonNode.Parse(put.Body!)), put.Body);

        using var missing = await _http.PutAsync($"/api/instances/{id}/episodes/101/monitored", System.Net.Http.Json.JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
    }

    [Fact] // LIB-11
    public async Task Episode_delete_removes_its_own_file_only()
    {
        var id = await Create("sonarr");
        using var res = await _http.DeleteAsync($"/api/instances/{id}/episodes/101/file");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.EndsWith("/api/v3/episodefile/55", Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Delete).Url);

        using var none = await _http.DeleteAsync($"/api/instances/{id}/episodes/102/file"); // no file: nothing to delete
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Delete);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"/api/instances/{await Create("radarr")}/episodes/101/file")).StatusCode);
    }

    [Fact] // LIB-27
    public async Task Show_delete_removes_the_series_and_its_files()
    {
        var id = await Create("sonarr");
        using var res = await _http.DeleteAsync($"/api/instances/{id}/series/7");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.EndsWith("/api/v3/series/7?deleteFiles=true&addImportListExclusion=false",
            Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Delete).Url);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"/api/instances/{await Create("radarr")}/series/7")).StatusCode);
    }

    [Fact] // LIB-28
    public async Task Movie_delete_removes_the_movie_and_its_files()
    {
        var id = await Create("radarr");
        using var res = await _http.DeleteAsync($"/api/instances/{id}/movies/2");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.EndsWith("/api/v3/movie/2?deleteFiles=true&addImportExclusion=false",
            Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Delete).Url);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"/api/instances/{await Create("sonarr")}/movies/2")).StatusCode);
    }

    [Fact] // LIB-11
    public async Task Episode_search_posts_an_episode_search()
    {
        var id = await Create("sonarr");
        using var res = await _http.PostAsync($"/api/instances/{id}/episodes/101/search", null);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var post = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"name": "EpisodeSearch", "episodeIds": [101]}"""), JsonNode.Parse(post.Body!)), post.Body);
    }

    [Fact] // LIB-49
    public async Task Season_search_posts_a_season_search()
    {
        var id = await Create("sonarr");
        using var res = await _http.PostAsync($"/api/instances/{id}/series/5/seasons/2/search", null);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var post = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"name": "SeasonSearch", "seriesId": 5, "seasonNumber": 2}"""), JsonNode.Parse(post.Body!)), post.Body);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"/api/instances/{await Create("radarr")}/series/5/seasons/2/search", null)).StatusCode);
    }

    [Fact] // LIB-88
    public async Task A_search_says_how_many_releases_were_grabbed_for_its_item()
    {
        var old = _app.Arr.Respond;
        var history = Json("[]");
        _app.Arr.Respond = (path, ct) => path == "command/9" ? Task.FromResult(Json("{\"id\": 9, \"status\": \"completed\", \"queued\": \"2026-12-01T10:00:00Z\"}"))
            : path.StartsWith("history/since?date=2026-12-01T10", StringComparison.Ordinal) ? Task.FromResult(history) : old(path, ct);
        var id = await Create("sonarr");
        async Task<int> Found(string search)
        {
            using var res = await _http.PostAsync($"/api/instances/{id}/{search}", null);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["grabbed"]!.GetValue<int>();
        }
        Assert.Equal(0, await Found("series/5/seasons/2/search"));

        const string events = """
            [{"eventType": "grabbed", "seriesId": 5, "episodeId": 1, "episode": {"seasonNumber": 2}, "sourceTitle": "Pack"},
             {"eventType": "grabbed", "seriesId": 5, "episodeId": 2, "episode": {"seasonNumber": 2}, "sourceTitle": "Pack"},
             {"eventType": "grabbed", "seriesId": 5, "episodeId": 3, "episode": {"seasonNumber": 3}, "sourceTitle": "Other season"},
             {"eventType": "grabbed", "seriesId": 6, "episodeId": 4, "episode": {"seasonNumber": 2}, "sourceTitle": "Other show"},
             {"eventType": "downloadFolderImported", "seriesId": 5, "episodeId": 1, "episode": {"seasonNumber": 2}, "sourceTitle": "Imported"}]
            """;
        history = Json(events);
        Assert.Equal(1, await Found("series/5/seasons/2/search"));
        history = Json(events);
        Assert.Equal(2, await Found("series/5/search-missing"));
        history = Json(events);
        Assert.Equal(1, await Found("episodes/4/search"));
    }

    [Fact] // LIB-76
    public async Task Search_missing_searches_only_that_shows_missing_episodes()
    {
        var id = await Create("sonarr");
        using var res = await _http.PostAsync($"/api/instances/{id}/series/5/search-missing", null);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var post = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"name": "MissingEpisodeSearch", "seriesId": 5, "monitored": true}"""), JsonNode.Parse(post.Body!)), post.Body);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"/api/instances/{await Create("radarr")}/series/5/search-missing", null)).StatusCode);
    }

    [Fact] // LIB-22
    public async Task Calendar_lists_episodes_in_the_range_with_their_show_in_air_order()
    {
        var id = await Create("sonarr");
        var episodes = (await _http.GetFromJsonAsync<JsonArray>(
            $"/api/instances/{id}/calendar?start=2026-11-30T02:00:00%2B02:00&end=2027-01-11T00:00:00Z"))!;
        Assert.Equal([8, 9], episodes.Select(e => (int)e!["id"]!));
        Assert.Equal("Andor", (string?)episodes[0]!["series_title"]);
        Assert.Equal(3, (int)episodes[0]!["series_id"]!);
        Assert.False((bool)episodes[1]!["monitored"]!);

        using var tooLong = await _http.GetAsync($"/api/instances/{id}/calendar?start=2026-01-01T00:00:00Z&end=2026-06-01T00:00:00Z");
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        using var missing = await _http.GetAsync($"/api/instances/{id}/calendar?start=2026-01-01T00:00:00Z");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
    }

    [Fact] // LIB-23
    public async Task Calendar_lists_radarr_movies_with_their_release_dates_by_title()
    {
        var id = await Create("radarr");
        var movies = (await _http.GetFromJsonAsync<JsonArray>($"/api/instances/{id}/calendar?start=2026-11-30T00:00:00Z&end=2027-01-11T00:00:00Z"))!;
        Assert.Equal(["Arrival", "Zodiac"], movies.Select(m => (string)m!["title"]!));
        Assert.Equal(DateTimeOffset.Parse("2026-12-04T00:00:00Z"), (DateTimeOffset)movies[0]!["in_cinemas"]!);
        Assert.Null(movies[0]!["digital_release"]);
        Assert.False((bool)movies[0]!["is_available"]!);
    }

    [Fact] // LIB-24
    public async Task Calendar_lists_lidarr_albums_with_their_artist_by_release_date()
    {
        var id = await Create("lidarr");
        var albums = (await _http.GetFromJsonAsync<JsonArray>($"/api/instances/{id}/calendar?start=2026-11-30T00:00:00Z&end=2027-01-11T00:00:00Z"))!;
        Assert.Equal([30, 31], albums.Select(a => (int)a!["id"]!));
        Assert.Equal("Massive Attack", (string?)albums[0]!["artist_name"]);
        Assert.Equal(1, (int)albums[0]!["artist_id"]!);
        Assert.Equal(2, (int)albums[0]!["statistics"]!["track_file_count"]!);
        Assert.EndsWith("/api/v1/calendar?start=2026-11-30T00:00:00Z&end=2027-01-11T00:00:00Z&unmonitored=true&includeArtist=true",
            _app.Arr.Requests.Last().Url);
    }

    [Fact] // LIB-53
    public async Task Season_releases_are_listed()
    {
        var id = await Create("sonarr");
        var release = Assert.Single((await _http.GetFromJsonAsync<JsonArray>($"/api/instances/{id}/series/1/seasons/2/releases"))!)!;
        Assert.Equal("pack", (string?)release["guid"]);
    }

    [Fact] // LIB-17
    public async Task Episode_releases_are_listed_and_grabbed_by_guid_and_indexer()
    {
        var id = await Create("sonarr");
        var releases = (await _http.GetFromJsonAsync<JsonArray>($"/api/instances/{id}/episodes/102/releases"))!;
        Assert.Equal(2, releases.Count);
        Assert.Equal("WEBDL-1080p", (string?)releases[0]!["quality"]);
        Assert.Equal(4, (int)releases[0]!["indexer_id"]!);
        Assert.Equal(1501, (int)releases[0]!["quality_weight"]!); // LIB-20
        Assert.Equal(12, (int)releases[1]!["seeders"]!);
        Assert.Equal("Existing file on disk is of equal or higher preference", (string?)releases[1]!["rejections"]![0]);

        using var res = await _http.PostAsJsonAsync($"/api/instances/{id}/releases", new { guid = "abc", indexer_id = 4 });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var post = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        Assert.EndsWith("/api/v3/release", post.Url);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"guid": "abc", "indexerId": 4}"""), JsonNode.Parse(post.Body!)), post.Body);

        using var bad = await _http.PostAsJsonAsync($"/api/instances/{id}/releases", new { guid = "" , indexer_id = 4 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact] // LIB-19
    public async Task Movie_releases_are_listed_and_grabbed()
    {
        var id = await Create("radarr");
        var releases = (await _http.GetFromJsonAsync<JsonArray>($"/api/instances/{id}/movies/2/releases"))!;
        Assert.Equal("Bluray-2160p", (string?)Assert.Single(releases)!["quality"]);

        using var res = await _http.PostAsJsonAsync($"/api/instances/{id}/releases", new { guid = "m1", indexer_id = 6 });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.EndsWith("/api/v3/release", Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post).Url);
    }

    [Fact] // LIB-21
    public async Task Album_releases_are_listed_and_grabbed_through_lidarrs_v1_api()
    {
        var id = await Create("lidarr");
        var release = Assert.Single((await _http.GetFromJsonAsync<JsonArray>($"/api/instances/{id}/albums/20/releases"))!)!;
        Assert.Equal("FLAC", (string?)release["quality"]);
        Assert.Equal(0, (int)release["custom_format_score"]!); // Lidarr may not send one

        using var res = await _http.PostAsJsonAsync($"/api/instances/{id}/releases", new { guid = "a1", indexer_id = 7 });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.EndsWith("/api/v1/release", Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post).Url);
    }

    [Fact] // LIB-17
    public async Task Grabbing_a_release_sonarr_no_longer_has_says_to_search_again()
    {
        var id = await Create("sonarr");
        var respond = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path == "release" ? Task.FromResult(Status(HttpStatusCode.NotFound)) : respond(path, ct);
        using var res = await _http.PostAsJsonAsync($"/api/instances/{id}/releases", new { guid = "gone", indexer_id = 4 });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains("search again", await res.Content.ReadAsStringAsync());
    }

    [Fact] // LIB-12
    public async Task Movie_delete_removes_its_own_file_and_search_posts_a_movie_search()
    {
        var id = await Create("radarr");
        using var res = await _http.DeleteAsync($"/api/instances/{id}/movies/1/file");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.EndsWith("/api/v3/moviefile/1", Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Delete).Url);
        using var none = await _http.DeleteAsync($"/api/instances/{id}/movies/2/file"); // no file: nothing to delete
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Delete);

        using var search = await _http.PostAsync($"/api/instances/{id}/movies/1/search", null);
        Assert.Equal(HttpStatusCode.NoContent, search.StatusCode);
        var post = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"name": "MoviesSearch", "movieIds": [1]}"""), JsonNode.Parse(post.Body!)), post.Body);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"/api/instances/{await Create("sonarr")}/movies/1/search", null)).StatusCode);
    }

    [Fact] // LIB-13
    public async Task Album_delete_removes_its_track_files_and_search_posts_an_album_search()
    {
        var id = await Create("lidarr");
        using var res = await _http.DeleteAsync($"/api/instances/{id}/albums/20/files");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal(["/api/v1/trackfile/301", "/api/v1/trackfile/302"],
            _app.Arr.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => new Uri(r.Url).AbsolutePath));
        using var none = await _http.DeleteAsync($"/api/instances/{id}/albums/21/files"); // no files: nothing to delete
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);

        using var search = await _http.PostAsync($"/api/instances/{id}/albums/20/search", null);
        Assert.Equal(HttpStatusCode.NoContent, search.StatusCode);
        var post = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"name": "AlbumSearch", "albumIds": [20]}"""), JsonNode.Parse(post.Body!)), post.Body);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"/api/instances/{await Create("radarr")}/albums/20/search", null)).StatusCode);
    }

    [Fact] // LIB-78
    public async Task Search_missing_searches_only_that_artists_missing_albums()
    {
        var id = await Create("lidarr");
        using var res = await _http.PostAsync($"/api/instances/{id}/artists/2/search-missing", null);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var post = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"name": "MissingAlbumSearch", "artistId": 2}"""), JsonNode.Parse(post.Body!)), post.Body);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"/api/instances/{await Create("sonarr")}/artists/2/search-missing", null)).StatusCode);
    }

    [Fact] // LPROF-01
    public async Task An_album_search_first_moves_its_artist_to_the_chosen_quality_profile()
    {
        var old = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path switch
        {
            "qualityprofile" => Task.FromResult(Json("""[{"id": 1, "name": "Any"}, {"id": 7, "name": "MP3"}]""")),
            "album/20" => Task.FromResult(Json("""{"id": 20, "artistId": 2, "monitored": true, "artist": {"id": 2, "monitored": true, "qualityProfileId": 1}}""")),
            "artist/editor" => Task.FromResult(Json("[]")),
            _ => old(path, ct),
        };
        var id = await Create("lidarr");
        var (_, profiles) = await Get($"/api/instances/{id}/quality-profiles");
        Assert.Equal(["Any", "MP3"], profiles!.AsArray().Select(p => p!["name"]!.GetValue<string>()));
        using var saved = await _http.PutAsJsonAsync($"/api/instances/{id}", new { quality_profile_id = 7 });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using var search = await _http.PostAsync($"/api/instances/{id}/albums/20/search", null);
        Assert.Equal(HttpStatusCode.NoContent, search.StatusCode);
        Assert.Equal([HttpMethod.Put, HttpMethod.Post], _app.Arr.Requests.Where(r => r.Method != HttpMethod.Get).Select(r => r.Method));
        Assert.Equal("""{"artistIds":[2],"qualityProfileId":7}""", _app.Arr.Requests.Single(r => r.Method == HttpMethod.Put).Body);
    }

    [Theory] // LPROF-01
    [InlineData("sonarr", "episodes/101/search", "series/editor", """{"seriesIds":[7],"qualityProfileId":9}""")]
    [InlineData("sonarr", "series/7/seasons/1/search", "series/editor", """{"seriesIds":[7],"qualityProfileId":9}""")]
    [InlineData("sonarr", "series/7/search-missing", "series/editor", """{"seriesIds":[7],"qualityProfileId":9}""")]
    [InlineData("radarr", "movies/1/search", "movie/editor", """{"movieIds":[1],"qualityProfileId":9}""")]
    [InlineData("lidarr", "artists/2/search-missing", "artist/editor", """{"artistIds":[2],"qualityProfileId":9}""")]
    public async Task A_search_first_moves_what_it_searches_to_the_chosen_quality_profile(string app, string search, string editor, string body)
    {
        var old = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path == "qualityprofile" ? Task.FromResult(Json("""[{"id": 4, "name": "HD"}, {"id": 9, "name": "Small"}]"""))
            : path == "episode/101" ? Task.FromResult(Json("""{"id": 101, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 1, "monitored": true}"""))
            : path == "artist/2" ? Task.FromResult(Json("""{"id": 2, "monitored": true, "qualityProfileId": 4}"""))
            : path == editor ? Task.FromResult(Json("[]")) : old(path, ct);
        var id = await Create(app);
        Assert.Equal(HttpStatusCode.OK, (await Get($"/api/instances/{id}/quality-profiles")).Item1);
        using var saved = await _http.PutAsJsonAsync($"/api/instances/{id}", new { quality_profile_id = 9 });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using var res = await _http.PostAsync($"/api/instances/{id}/{search}", null);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var sent = _app.Arr.Requests.Where(r => r.Method != HttpMethod.Get).ToList();
        Assert.Equal([HttpMethod.Put, HttpMethod.Post], sent.Select(r => r.Method));
        Assert.EndsWith(editor, sent[0].Url);
        Assert.Equal(body, sent[0].Body);
    }

    [Fact]
    public async Task Other_apps_are_not_found_and_arr_errors_are_502()
    {
        var radarr = await Create("radarr");
        Assert.Equal(HttpStatusCode.NotFound, (await Get($"/api/instances/{radarr}/series")).Item1);

        var sonarr = await Create("sonarr");
        var (status, body) = await Get($"/api/instances/{sonarr}/series/99/episodes");
        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Contains("404", body!["error"]!.GetValue<string>());
    }

    // UI-62
    [Theory]
    [InlineData("sonarr", "/api/instances/{0}/series/99", "Sonarr no longer has this show.")]
    [InlineData("radarr", "/api/instances/{0}/movies/99", "Radarr no longer has this movie.")]
    [InlineData("lidarr", "/api/instances/{0}/artists/99", "Lidarr no longer has this artist.")]
    [InlineData("lidarr", "/api/media/{0}/artists/99", "Lidarr no longer has this artist.")]
    public async Task An_item_or_instance_that_is_gone_says_so(string app, string path, string error)
    {
        var (status, body) = await Get(string.Format(path, await Create(app)));
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal(error, body!["error"]!.GetValue<string>());

        (status, body) = await Get(string.Format(path, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Contains("no longer set up in RnHuntarr", body!["error"]!.GetValue<string>());
    }
}
