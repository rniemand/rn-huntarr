using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>MEDIA-04/09/18: every instance's playable titles in one list.</summary>
public sealed class MediaTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string MovieJson = """
        [{"id": 1, "title": "Dune", "year": 2021, "hasFile": true, "genres": ["Drama"], "added": "2020-01-01T00:00:00Z",
          "ratings": {"imdb": {"votes": 9, "value": 8.04}, "tmdb": {"value": 7}}, "movieFile": {"id": 5, "dateAdded": "2024-02-03T00:00:00Z"},
          "images": [{"coverType": "poster", "url": "/MediaCover/1/poster.jpg?lastWrite=1"}]},
         {"id": 2, "title": "Not here", "year": 2022, "hasFile": false},
         {"id": 3, "title": "Unrated", "year": 2001, "hasFile": true, "ratings": {"imdb": {"value": 0}, "tmdb": {"value": 6.5}}}]
        """;
    private const string SeriesJson = """
        [{"id": 1, "title": "Firefly", "year": 2002, "added": "2023-01-01T00:00:00Z", "ratings": {"votes": 1, "value": 9}, "genres": ["Western"],
          "statistics": {"episodeFileCount": 2, "episodeCount": 3, "totalEpisodeCount": 3}},
         {"id": 2, "title": "Nothing yet", "statistics": {"episodeFileCount": 0}}]
        """;
    // episode 1 was watched and then deleted; 2 and 3 have files
    private const string EpisodeJson = """
        [{"id": 1, "seriesId": 1, "seasonNumber": 1, "episodeNumber": 1, "hasFile": false},
         {"id": 2, "seriesId": 1, "seasonNumber": 1, "episodeNumber": 2, "hasFile": true, "episodeFileId": 2},
         {"id": 3, "seriesId": 1, "seasonNumber": 1, "episodeNumber": 3, "hasFile": true, "episodeFileId": 3}]
        """;
    /// <summary>MEDIA-15: "broken" can't be read, "short" has no frame there; "slow" waits for Go.</summary>
    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public int Made, Now, Most;
        public readonly SemaphoreSlim Go = new(0);
        public override Task<MediaProbe> Probe(string path, CancellationToken ct) => File.ReadAllText(path) == "broken" ? throw new EncodeException("ffprobe can't read the file: no")
            : Task.FromResult(new MediaProbe(1000, [new(0, "video", "mjpeg", Picture: true), new(1, "video", "h264")]));
        public override async Task Encode(IReadOnlyList<string> args, Action<TimeSpan>? progress, CancellationToken ct)
        {
            if (!args.Contains("mjpeg")) throw new EncodeException("no GPU"); // the player looking for one
            Interlocked.Increment(ref Made);
            var now = Interlocked.Increment(ref Now);
            lock (Go) Most = Math.Max(Most, now);
            try
            {
                var text = File.ReadAllText(args[args.ToList().IndexOf("-i") + 1]["file:".Length..]);
                if (text == "slow") await Go.WaitAsync(ct);
                if (text != "short") File.WriteAllText(args[^1], $"picture of {text}");
            }
            finally { Interlocked.Decrement(ref Now); }
        }
        private sealed class Run : IFfmpegRun
        {
            public readonly TaskCompletionSource<(int, string)> Exit = new();
            public Task<(int Code, string Error)> Exited => Exit.Task;
            public void Kill() => Exit.TrySetResult((0, ""));
        }
        public override IFfmpegRun Start(IReadOnlyList<string> args)
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(args[^1])!, "0.ts"), "segment");
            return new Run();
        }
    }

    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly string _tv = Directory.CreateTempSubdirectory("rnh-media-").FullName;
    private string _episodes = EpisodeJson, _files = "[]";
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private bool _radarrDown;
    private readonly Dictionary<string, string> _more = []; // answers by the start of the path, before the usual ones
    private string _history = """{"records": []}""", _calendar = "[]";

    public MediaTests()
    {
        _app = new(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(_ffmpeg)));
        _http = _app.Api();
        _app.Arr.Respond = (path, _) =>
        {
            if (_radarrDown && path.StartsWith("movie", StringComparison.Ordinal)) throw new HttpRequestException(HttpRequestError.ConnectionError);
            if (_more.FirstOrDefault(m => path.Contains(m.Key)) is { Value: { } more }) return Task.FromResult(Json(more));
            return Task.FromResult(path.Split('?')[0] switch
            {
                "movie" => Json(MovieJson),
                "series" => Json(SeriesJson),
                "episode" => Json(_episodes),
                "episodefile" => Json(_files),
                "episode/3" => Json(JsonNode.Parse(EpisodeJson)![2]!.ToJsonString()),
                "history" => Json(_history),
                "calendar" => Json(_calendar),
                "qualityprofile" => Json("[]"),
                _ => Json("{}"),
            });
        };
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_tv, recursive: true);
    }

    private async Task<Guid> Create(string app, string name)
    {
        using var res = await _http.PostAsync($"/api/apps/{app}/instances", JsonContent.Create(new { name, api_url = $"http://{name}:1", api_key = Key }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
    }

    private async Task Change(Func<HuntarrDb, Task> change)
    {
        using var scope = _app.Services.CreateScope();
        await change(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }

    private Task Watched(Guid instance, int series, int item, bool watched = true, double position = 0) => Change(async db =>
    {
        db.WatchProgress.Add(new() { UserId = (await db.Users.SingleAsync()).Id, InstanceId = instance, SeriesId = series, ItemId = item, Watched = watched,
            Position = position, Duration = 100, UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
    });

    private async Task<JsonNode> Titles(string query = "") => JsonNode.Parse(await _http.GetStringAsync($"/api/media/titles{query}"))!;
    private static JsonNode One(JsonNode titles, string title) => titles["titles"]!.AsArray().Single(t => (string?)t!["title"] == title)!;

    [Fact]
    public async Task Lists_the_titles_that_have_a_file_from_both_apps()
    {
        var radarr = await Create("radarr", "movies");
        await Create("sonarr", "shows");
        var all = await Titles();
        Assert.Equal(["Dune", "Firefly", "Unrated"], all["titles"]!.AsArray().Select(t => (string)t!["title"]!).Order());

        var dune = One(all, "Dune");
        Assert.Equal("movie", (string?)dune["kind"]);
        Assert.Null(dune["instance_name"]); // the only Radarr
        Assert.Equal(8, (double)dune["rating"]!);
        Assert.Equal(2024, dune["added"]!.GetValue<DateTimeOffset>().Year); // the file's date, not the movie's
        Assert.Equal($"/api/instances/{radarr}/cover/1/poster.jpg", (string?)dune["poster"]);
        Assert.Equal(6.5, (double)One(all, "Unrated")["rating"]!); // no votes on IMDb: TMDB's
        Assert.Equal(2, (int)One(all, "Firefly")["unwatched"]!);
        Assert.Empty(all["unreachable"]!.AsArray());
    }

    [Fact] // MEDIA-19
    public async Task Says_what_a_shows_files_are_the_most_common_first()
    {
        _files = """
            [{"id": 1, "path": "/tv/a.mkv", "mediaInfo": {"videoCodec": "x265", "resolution": "3840x1600", "videoDynamicRange": "HDR"}}, {"id": 2, "path": "/tv/b.mkv", "mediaInfo": {"videoCodec": "h264", "resolution": "3840x2160", "videoDynamicRange": ""}},
             {"id": 3, "path": "/tv/c.mkv", "mediaInfo": {"videoCodec": "x264"}}, {"id": 4, "path": "/tv/d.mkv"}]
            """;
        await Create("radarr", "movies");
        var sonarr = await Create("sonarr", "shows");
        var show = Assert.Single(JsonNode.Parse(await _http.GetStringAsync("/api/media/codecs"))!.AsArray())!;
        Assert.Equal(sonarr, show["instance_id"]!.GetValue<Guid>());
        Assert.Equal(["H.264 MKV", "HEVC MKV"], show["codecs"]!.AsArray().Select(c => (string)c!));
        Assert.Equal("4K HDR", (string?)show["uhd"]); // MEDIA-20: the best of them
    }

    [Theory] // MEDIA-19
    [InlineData("/m/a.mkv", "x264", "H.264 MKV"), InlineData("/m/a.mp4", "h265", "HEVC MP4"), InlineData("/m/a.mkv", "AV1", "AV1 MKV"),
     InlineData(null, "AVC", "H.264"), InlineData("/m/a.mkv", "", null), InlineData("/m/a.mkv", null, null)]
    public void Codecs_have_one_name(string? path, string? codec, string? expected) => Assert.Equal(expected, MediaPlan.Codec(path, new(VideoCodec: codec)));

    [Theory] // MEDIA-20
    [InlineData("3840x1600", "HDR", "4K HDR"), InlineData("2880x2160", "", "4K"), InlineData("1920x1080", "HDR", "HDR"),
     InlineData("2560x1440", null, null), InlineData(null, null, null), InlineData("odd", " ", null)]
    public void Says_4K_and_HDR(string? resolution, string? range, string? expected) =>
        Assert.Equal(expected, MediaPlan.Uhd(new(Resolution: resolution, VideoDynamicRange: range)));

    [Fact]
    public async Task Shows_what_is_watched()
    {
        var radarr = await Create("radarr", "movies");
        var sonarr = await Create("sonarr", "shows");
        await Watched(radarr, 0, 1, watched: false, position: 40);
        await Watched(radarr, 0, 3);
        await Watched(sonarr, 1, 1); // its file is gone
        await Watched(sonarr, 1, 2);
        var all = await Titles();
        Assert.Equal((false, 40), ((bool)One(all, "Dune")["watched"]!, (double)One(all, "Dune")["position"]!));
        Assert.True((bool)One(all, "Unrated")["watched"]!);
        Assert.Equal((false, 1), ((bool)One(all, "Firefly")["watched"]!, (int)One(all, "Firefly")["unwatched"]!));

        await Watched(sonarr, 1, 3);
        Assert.True((bool)One(await Titles(), "Firefly")["watched"]!);
    }

    /// <summary>MEDIA-29</summary>
    [Fact]
    public async Task Says_what_is_in_progress()
    {
        var radarr = await Create("radarr", "movies");
        var sonarr = await Create("sonarr", "shows");
        await Watched(radarr, 0, 1, watched: false, position: 40);
        await Watched(radarr, 0, 3);
        async Task<string> Started() => string.Join(",", (await Titles())["titles"]!.AsArray().Where(t => (bool)t!["started"]!).Select(t => (string)t!["title"]!));
        Assert.Equal("Dune", await Started());
        await Watched(sonarr, 1, 2);
        Assert.Equal("Dune,Firefly", await Started());
        await Watched(sonarr, 1, 3); // nothing left
        Assert.Equal("Dune", await Started());
    }

    /// <summary>MEDIA-31</summary>
    [Fact]
    public async Task History_lists_what_was_watched_newest_first_and_a_season_marked_at_once_as_one()
    {
        var radarr = await Create("radarr", "movies");
        var sonarr = await Create("sonarr", "shows");
        await Watched(sonarr, 1, 2);
        await Watched(radarr, 0, 1, watched: false, position: 40);
        await Watched(radarr, 0, 3, watched: false, position: 5); // only opened
        await Watched(radarr, 0, 99); // no longer in Radarr
        async Task<JsonNode> History(string query = "") => JsonNode.Parse(await _http.GetStringAsync($"/api/media/history{query}"))!;
        static string Line(JsonNode? c) => $"{c!["kind"]} {c["title"]} {c["code"]} {c["new"]} {c["watched"]}";
        var all = await History();
        Assert.Equal(["movie Dune  0 false", "episode Firefly S01E02 0 true"], all["items"]!.AsArray().Select(Line));
        Assert.Equal(2, (int)all["total"]!);
        Assert.Empty((await History("?page=2"))["items"]!.AsArray());

        Assert.Equal(HttpStatusCode.NoContent, (await Mark(sonarr, new { series_id = 1, watched = true })).StatusCode);
        Assert.Equal(["show Firefly  2 true", "movie Dune  0 false"], (await History())["items"]!.AsArray().Select(Line));

        // MEDIA-35
        var at = Uri.EscapeDataString((string)(await History())["items"]![0]!["at"]!);
        await Send(HttpMethod.Delete, $"/api/media/{sonarr}/history?at={at}", HttpStatusCode.BadRequest);
        await Send(HttpMethod.Delete, $"/api/media/{sonarr}/history?series_id=1&at={at}", HttpStatusCode.OK);
        Assert.Equal(["movie Dune  0 false"], (await History())["items"]!.AsArray().Select(Line));
        // MEDIA-110
        await Watched(sonarr, 1, 2);
        Assert.Equal((1, 1, 2), ((int)(await History("?kind=movie"))["total"]!, (int)(await History("?kind=show"))["total"]!, (int)(await History($"?month={DateTime.Now:yyyy-MM}"))["total"]!));
        Assert.Equal((0, $"{DateTime.Now:yyyy-MM}"), ((int)(await History("?month=2001-01"))["total"]!, (string)Assert.Single((await History("?month=2001-01"))["months"]!.AsArray())!));
        await Change(async db => { db.WatchProgress.Add(new() { UserId = 999, InstanceId = radarr, ItemId = 1, Watched = true, UpdatedAt = DateTime.UtcNow }); await db.SaveChangesAsync(); });
        await Send(HttpMethod.Delete, "/api/media/history");
        Assert.Equal(0, (int)(await History())["total"]!);
        await Change(async db => Assert.Equal(999, (await db.WatchProgress.SingleAsync()).UserId)); // someone else's stays

        // MEDIA-109: back, with what was watched since as the last time
        await Watched(sonarr, 1, 2);
        await Send(HttpMethod.Post, "/api/media/history/restore");
        Assert.Equal(["episode Firefly S01E02 0 true", "movie Dune  0 false"], (await History())["items"]!.AsArray().Select(Line).Distinct());
        await Change(async db => Assert.Equal(1, await db.WatchProgress.CountAsync(p => p.UserId == 1 && p.ItemId == 2)));
        await Send(HttpMethod.Post, "/api/media/history/restore", HttpStatusCode.NotFound); // once
    }

    [Fact] // WATCH-56
    public async Task Each_viewing_stays_in_the_history_and_a_show_starts_over()
    {
        var (radarr, sonarr) = (await Create("radarr", "movies"), await Create("sonarr", "shows"));
        await Watched(radarr, 0, 1);
        await Watched(sonarr, 1, 1);
        await Watched(sonarr, 1, 2);
        Task Age(double days) => Change(async db =>
        {
            foreach (var p in await db.WatchProgress.ToListAsync()) p.UpdatedAt = p.UpdatedAt.AddDays(-days);
            foreach (var v in await db.PastViewings.ToListAsync()) v.At = v.At.AddDays(-days);
            await db.SaveChangesAsync();
        });
        async Task<JsonArray> History() => JsonNode.Parse(await _http.GetStringAsync("/api/media/history"))!["items"]!.AsArray();
        async Task<string> Lines() => string.Join(", ", (await History()).Select(c => $"{c!["title"]}{c["code"]} {c["watched"]}"));
        Task Play(double position) => Send(HttpMethod.Put, $"/api/instances/{radarr}/watch/1/progress", body: new { position, duration = 100 });
        async Task<int> Before() => JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{radarr}/watch"))![0]!["before"]!.AsArray().Count;
        async Task<int> Seconds() => (int)JsonNode.Parse(await _http.GetStringAsync("/api/media/viewing"))!["seconds"]!;

        await Play(50); // back into it right after its end: still the same viewing
        await Play(99);
        Assert.Equal("Dune true, FireflyS01E02 true, FireflyS01E01 true", await Lines());
        await Age(3);
        await Play(99); // only its credits
        Assert.Equal(0, await Before());
        await Play(0);
        Assert.Equal(("Dune true, FireflyS01E02 true, FireflyS01E01 true", 1), (await Lines(), await Before())); // opened isn't begun
        await Play(50);
        Assert.Equal("Dune false, Dune true, FireflyS01E02 true, FireflyS01E01 true", await Lines());
        await Play(97);
        Assert.Equal(("Dune true, Dune true, FireflyS01E02 true, FireflyS01E01 true", 1), (await Lines(), await Before()));

        // the last time goes: watched the time before; Undo puts both back
        async Task<JsonNode> Remove(Guid instance, string of, int entry)
        {
            var at = Uri.EscapeDataString((string)(await History())[entry]!["at"]!);
            using var res = await _http.DeleteAsync($"/api/media/{instance}/history?{of}&at={at}");
            return (await res.Content.ReadFromJsonAsync<JsonNode>())!;
        }
        var last = (string)(await History())[0]!["at"]!;
        Assert.Empty((await Remove(radarr, "movie_id=1", 0))["items"]!.AsArray());
        Assert.Equal(("Dune true, FireflyS01E02 true, FireflyS01E01 true", 0), (await Lines(), await Before()));
        Assert.True((bool)One(await Titles(), "Dune")["watched"]!);
        using (var res = await Mark(radarr, new { movie_id = 1, watched = true, position = 0, duration = 100, updated_at = last })) Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal(("Dune true, Dune true, FireflyS01E02 true, FireflyS01E01 true", 1), (await Lines(), await Before()));
        // the time before goes, and comes back
        var gone = await Remove(radarr, "movie_id=1", 1);
        Assert.Equal(1, (int)Assert.Single(gone["items"]!.AsArray())!["item_id"]!);
        Assert.Equal(0, await Before());
        await Send(HttpMethod.Put, $"/api/media/{radarr}/history", body: gone);
        await Send(HttpMethod.Put, $"/api/media/{radarr}/history", body: gone);
        Assert.Equal(1, await Before());
        await Send(HttpMethod.Put, $"/api/media/{sonarr}/history", HttpStatusCode.BadRequest, gone); // a show without its number

        // marked by hand: its Undo leaves no second viewing
        var was = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{sonarr}/watch?series_id=1"))!.AsArray().Single(p => (int)p!["item_id"]! == 1)!;
        await Mark(sonarr, new { series_id = 1, episode_id = 1, watched = true });
        Assert.Equal("FireflyS01E01 true, Dune true, Dune true, FireflyS01E02 true, FireflyS01E01 true", await Lines());
        await Mark(sonarr, new { series_id = 1, episode_id = 1, watched = true, position = 0, duration = 100, updated_at = (string)was["updated_at"]! });
        Assert.Equal("Dune true, Dune true, FireflyS01E02 true, FireflyS01E01 true", await Lines());

        var spent = await Seconds();
        await Send(HttpMethod.Post, $"/api/media/{sonarr}/again/1");
        Assert.Equal("Dune true, Dune true, FireflyS01E02 true, FireflyS01E01 true", await Lines());
        Assert.Equal("[]", await _http.GetStringAsync($"/api/instances/{sonarr}/watch?series_id=1"));
        Assert.Equal(HttpStatusCode.NoContent, (await _http.GetAsync($"/api/instances/{sonarr}/watch/continue?series_id=1")).StatusCode);
        Assert.Equal(spent, await Seconds());
        await Send(HttpMethod.Post, $"/api/media/{radarr}/again/1", HttpStatusCode.NotFound);

        await Send(HttpMethod.Delete, "/api/media/history");
        Assert.Equal("", await Lines());
    }

    [Fact] // MEDIA-41, WATCH-56
    public void Each_viewing_counts_once()
    {
        var id = Guid.NewGuid();
        DateTime On(int day) => new(2026, 1, day, 12, 0, 0, DateTimeKind.Utc);
        WatchedTime Timed(int day) => new() { InstanceId = id, ItemId = 1, Day = new(2026, 1, day), Seconds = 7 };
        PastViewing Past(int day) => new() { InstanceId = id, ItemId = 1, Duration = 100, At = On(day) };
        string All(WatchedTime[] timed, WatchProgress last, params PastViewing[] past) => string.Join(" ", RnHuntarr.Media.Viewing.All(timed, [last], past, TimeZoneInfo.Utc)
            .OrderBy(t => t.Day).Select(t => $"{t.Day.Day}:{t.Seconds}"));
        WatchProgress Last(int day, double position = 0) => new() { InstanceId = id, ItemId = 1, Watched = true, Position = position, Duration = 100, UpdatedAt = On(day) };
        Assert.Equal("3:100 9:100", All([], Last(9), Past(3))); // both in Plex
        Assert.Equal("3:100 9:7", All([Timed(9)], Last(9), Past(3)));
        Assert.Equal("2:7 3:7 9:100", All([Timed(2), Timed(3)], Last(9), Past(3)));
        Assert.Equal("3:100 9:40", All([], Last(9, 40), Past(3))); // being watched again
        Assert.Equal("3:7", All([Timed(3)], Last(3), Past(3)));
        Assert.Equal("5:7", All([Timed(5)], Last(3)));
    }

    [Fact] // MEDIA-34
    public async Task Home_shows_what_comes_soon_the_next_first()
    {
        static string In(double days) => $"{DateTime.UtcNow.AddDays(days):yyyy-MM-ddTHH:mm:ssZ}";
        string Episode(int series, int number, double days, string more = "\"monitored\": true") =>
            $$"""{"id": {{number}}, "seriesId": {{series}}, "seasonNumber": 2, "episodeNumber": {{number}}, "airDateUtc": "{{In(days)}}", {{more}} }""";
        await Create("sonarr", "shows");
        _calendar = $"[{Episode(1, 5, 9)}, {Episode(1, 4, 2)}, {Episode(2, 1, 5)}, {Episode(1, 3, -1)}, {Episode(1, 2, 1, "\"monitored\": false")}, {Episode(2, 9, 14.5)}]";
        Assert.Equal("Firefly S02E04, Nothing yet S02E01", Row(await Home(), "soon"));

        await Create("radarr", "movies");
        _calendar = $$"""
            [{"id": 2, "title": "Not here", "monitored": true, "inCinemas": "{{In(1)}}", "digitalRelease": "{{In(3)}}", "physicalRelease": "{{In(8)}}" }, {"id": 1, "monitored": true, "hasFile": true, "digitalRelease": "{{In(3)}}" },
             {"id": 3, "monitored": true, "inCinemas": "{{In(3)}}" }]
            """;
        var movie = Assert.Single((await Home("?refresh=true"))["soon"]!.AsArray())!;
        Assert.Equal(("Not here", In(3)[..10]), ((string?)movie["title"], ((string)movie["at"]!)[..10]));
    }

    [Fact] // MEDIA-36
    public async Task Albums_are_the_newest_and_what_was_played()
    {
        var lidarr = await Create("lidarr", "music");
        _more["artist"] = """[{"id": 1, "artistName": "Band", "genres": ["Rock"], "statistics": {"trackFileCount": 2}}]""";
        _more["album"] = """
            [{"id": 1, "artistId": 1, "title": "Old", "added": "2020-01-01T00:00:00Z", "statistics": {"trackFileCount": 1}}, {"id": 2, "artistId": 1, "title": "New", "added": "2024-01-01T00:00:00Z", "statistics": {"trackFileCount": 1}},
             {"id": 3, "artistId": 1, "title": "Empty", "added": "2025-01-01T00:00:00Z", "statistics": {"trackFileCount": 0}}]
            """;
        await Change(async db =>
        {
            var user = (await db.Users.SingleAsync()).Id;
            foreach (var (track, album, count, day) in new[] { (11, 1, 2, 1), (12, 1, 2, 2), (21, 2, 3, 3) })
            {
                db.Songs.Add(new() { InstanceId = lidarr, TrackId = track, ArtistId = 1, AlbumId = album });
                db.TrackPlays.Add(new() { InstanceId = lidarr, TrackId = track, UserId = user, Count = count, LastPlayedAt = new(2024, 1, day, 0, 0, 0, DateTimeKind.Utc) });
            }
            db.TrackPlays.Add(new() { InstanceId = lidarr, TrackId = 11, UserId = user + 1, Count = 50, LastPlayedAt = DateTime.UtcNow }); // someone else's
            await db.SaveChangesAsync();
        });
        var albums = JsonNode.Parse(await _http.GetStringAsync("/api/media/albums"))!;
        string Names(string row) => string.Join(", ", albums[row]!.AsArray().Select(a => (string)a!["title"]!));
        Assert.Equal(("New, Old", "New, Old", "Old, New", "Band"), (Names("added"), Names("recent"), Names("most"), (string?)albums["added"]![0]!["artist"]));
        var all = JsonNode.Parse(await _http.GetStringAsync("/api/media/albums/all"))!["albums"]!.AsArray(); // MEDIA-102
        Assert.Equal(["Old 4 Rock", "New 3 Rock"], all.Select(a => $"{a!["title"]} {a["plays"]} {a["genres"]![0]}"));
    }

    [Fact] // MEDIA-37, MEDIA-38
    public async Task Titles_like_those_watched_and_film_series_come_from_what_is_here()
    {
        _more["movie"] = """
            [{"id": 1, "title": "Dune", "year": 2021, "hasFile": true, "genres": ["Sci-Fi"], "collection": {"title": "Dune Collection", "tmdbId": 9}},
             {"id": 2, "title": "Dune 2", "year": 2024, "hasFile": true, "genres": ["Sci-Fi"], "collection": {"title": "Dune Collection", "tmdbId": 9}},
             {"id": 3, "title": "Alone", "hasFile": true, "genres": ["Sci-Fi"], "collection": {"title": "One", "tmdbId": 8}}, {"id": 4, "title": "Not here", "hasFile": false, "genres": ["Sci-Fi"], "collection": {"title": "One", "tmdbId": 8}},
             {"id": 5, "title": "Arrival", "hasFile": true, "genres": ["Sci-Fi"]}, {"id": 6, "title": "Begun", "hasFile": true, "genres": ["Sci-Fi"]}, {"id": 7, "title": "Cars", "hasFile": true, "genres": ["Family"]}]
            """;
        var radarr = await Create("radarr", "movies");
        async Task<JsonArray> Because() => JsonNode.Parse(await _http.GetStringAsync("/api/media/because"))!.AsArray();
        Assert.Empty(await Because());
        await Watched(radarr, 0, 1);
        await Watched(radarr, 0, 7); // nothing is like it
        await Watched(radarr, 0, 6, watched: false, position: 40);
        var row = Assert.Single(await Because())!;
        Assert.Equal("Dune", (string?)row["title"]);
        Assert.Equal(["Alone", "Arrival", "Dune 2"], row["titles"]!.AsArray().Select(t => (string)t!["title"]!).Order());

        var series = Assert.Single(JsonNode.Parse(await _http.GetStringAsync("/api/media/collections"))!["collections"]!.AsArray())!;
        Assert.Equal("Dune Collection", (string?)series["title"]);
        Assert.Equal([("Dune", true), ("Dune 2", false)], series["films"]!.AsArray().Select(t => ((string)t!["title"]!, (bool)t["watched"]!)));
        Assert.Empty(series["missing"]!.AsArray()); // Radarr's collections couldn't be read
    }

    [Fact] // MEDIA-46
    public async Task Films_that_are_not_here_are_shown_with_their_series_and_cast()
    {
        _more["movie"] = """
            [{"id": 1, "title": "Dune", "tmdbId": 11, "hasFile": true, "collection": {"title": "Dune Collection", "tmdbId": 9}},
             {"id": 2, "title": "Dune 2", "tmdbId": 12, "hasFile": true, "collection": {"title": "Dune Collection", "tmdbId": 9}}, {"id": 3, "title": "Wanted", "tmdbId": 13, "hasFile": false}]
            """;
        _more["exclusions"] = """[{"tmdbId": 15}]""";
        _more["rootfolder"] = "[]";
        _more["collection"] = """
            [{"id": 5, "title": "Dune Collection", "movies": [{"tmdbId": 11, "title": "Dune", "status": "released"}, {"tmdbId": 13, "title": "Wanted", "status": "released"}, {"tmdbId": 14, "title": "Messiah", "year": 2026, "status": "released",
               "images": [{"coverType": "poster", "remoteUrl": "https://image.tmdb.org/t/p/original/m.jpg"}]}, {"tmdbId": 15, "title": "Excluded", "status": "released"}, {"tmdbId": 16, "title": "Later", "status": "announced"}]}]
            """;
        _more["person/7"] = """
            {"id": 7, "name": "Tim", "combined_credits": {"cast": [{"media_type": "movie", "id": 11, "title": "Dune", "release_date": "2021-01-01"}, {"media_type": "movie", "id": 21, "title": "Lesser", "release_date": "2019-01-01", "vote_count": 5},
             {"media_type": "movie", "id": 22, "title": "Known", "release_date": "2018-01-01", "vote_count": 500, "poster_path": "/k.jpg"}, {"media_type": "movie", "id": 23, "title": "Talk show", "character": "Self", "release_date": "2018-01-01"},
             {"media_type": "movie", "id": 24, "title": "To come", "release_date": "2999-01-01"}, {"media_type": "movie", "id": 25, "title": "No date"}]}}
            """;
        var radarr = await Create("radarr", "movies");
        (await _http.PutAsJsonAsync("/api/settings/general", new { tmdb_api_key = "v3-key" })).EnsureSuccessStatusCode();
        await Change(async db => { db.MediaRequests.Add(new() { UserId = 1, InstanceId = radarr, Key = 22, App = ArrApp.Radarr, Title = "Known", CreatedAt = DateTime.UtcNow }); await db.SaveChangesAsync(); });

        var series = Assert.Single(JsonNode.Parse(await _http.GetStringAsync("/api/media/collections"))!["collections"]!.AsArray())!;
        var messiah = Assert.Single(series["missing"]!.AsArray())!;
        Assert.Equal((14, "Messiah", "https://image.tmdb.org/t/p/w185/m.jpg", false), ((int)messiah["key"]!, (string)messiah["title"]!, (string?)messiah["poster"], (bool)messiah["asked"]!));
        var person = JsonNode.Parse(await _http.GetStringAsync("/api/media/people/7"))!;
        Assert.Equal([("Known", 2018, true), ("Lesser", 2019, false)], person["missing"]!.AsArray().Select(f => ((string)f!["title"]!, (int)f["year"]!, (bool)f["asked"]!)));
    }

    [Fact] // CAL-01
    public async Task The_calendar_link_works_without_signing_in_until_it_is_replaced()
    {
        _calendar = """
            [{"id": 1, "title": "Dune, Part; Two", "year": 2024, "monitored": true, "digitalRelease": "2024-03-01T00:00:00Z", "physicalRelease": "2024-04-01T00:00:00Z"}, {"id": 2, "title": "Unwanted", "monitored": false, "inCinemas": "2024-03-01T00:00:00Z"}]
            """;
        await Create("radarr", "movies");
        using var guest = _app.Api(signIn: false);
        async Task<string?> Link(HttpMethod method) => (string?)JsonNode.Parse(await (await _http.SendAsync(new(method, "/api/calendar-link"))).Content.ReadAsStringAsync())!["path"];
        Assert.Null(await Link(HttpMethod.Get));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/api/calendar/x/releases.ics")).StatusCode);
        var first = await Link(HttpMethod.Post);
        Assert.Equal(first, await Link(HttpMethod.Get));
        var res = await guest.GetAsync(first);
        Assert.Equal("text/calendar", res.Content.Headers.ContentType!.MediaType);
        var text = await res.Content.ReadAsStringAsync();
        Assert.Contains("DTSTART;VALUE=DATE:20240301\r\nDTEND;VALUE=DATE:20240302\r\nSUMMARY:Dune\\, Part\\; Two (2024)\r\nDESCRIPTION:Digital release\r\n", text);
        Assert.Equal((2, false), (text.Split("BEGIN:VEVENT").Length - 1, text.Contains("Unwanted")));
        Assert.DoesNotContain(first!.Split('/')[3], await _http.GetStringAsync("/api/settings/general"));
        (await _http.PutAsJsonAsync("/api/settings/general", new { api_timeout = 100 })).EnsureSuccessStatusCode(); // other settings leave it alone
        Assert.Equal(first, await Link(HttpMethod.Get));

        _app.Arr.Respond = (_, _) => throw new HttpRequestException(HttpRequestError.ConnectionError);
        await Change(db => db.ArrCache.ExecuteDeleteAsync());
        await _http.DeleteAsync("/api/library-cache");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await guest.GetAsync(first)).StatusCode); // not an empty calendar

        var second = await Link(HttpMethod.Post);
        Assert.NotEqual(first, second);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(first)).StatusCode);
        await _http.DeleteAsync("/api/calendar-link");
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(second)).StatusCode);
    }

    [Fact]
    public void Long_calendar_lines_are_folded_between_characters()
    {
        var text = RnHuntarr.Arr.CalendarFeed.Text([new("1", DateTimeOffset.UnixEpoch, TimeSpan.FromMinutes(30), string.Concat(Enumerable.Repeat("é🎬", 40)) + "\nEND:VEVENT", null)], DateTimeOffset.UnixEpoch);
        Assert.All(text.Split("\r\n"), l => Assert.True(System.Text.Encoding.UTF8.GetByteCount(l) <= 75));
        Assert.Contains(string.Concat(Enumerable.Repeat("é🎬", 40)) + "\\nEND:VEVENT\r\n", text.Replace("\r\n ", ""));
    }

    [Fact] // USERS-34, USERS-35
    public async Task An_admin_sees_who_is_here_and_what_plays()
    {
        var film = Path.Combine(_tv, "film.mkv");
        await File.WriteAllTextAsync(film, "film");
        _more["movie/1"] = $$"""{"id": 1, "title": "Dune", "hasFile": true, "movieFile": {"id": 5, "path": {{JsonSerializer.Serialize(film)}}} }""";
        var radarr = await Create("radarr", "movies");
        async Task<JsonNode> Me() => Assert.Single(JsonNode.Parse(await _http.GetStringAsync("/api/users"))!.AsArray())!;
        Assert.Empty((await Me())["playing"]!.AsArray());
        Assert.InRange((DateTimeOffset)(await Me())["last_seen_at"]!, DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow);

        (await _http.PostAsJsonAsync($"/api/instances/{radarr}/watch/1", new { })).EnsureSuccessStatusCode();
        (await _http.PutAsJsonAsync($"/api/instances/{radarr}/watch/1/progress", new { position = 200, duration = 1000 })).EnsureSuccessStatusCode();
        var playing = Assert.Single((await Me())["playing"]!.AsArray())!;
        Assert.StartsWith("Dune", (string?)playing["title"]);
        Assert.Equal((200, 1000, false), ((double)playing["position"]!, (double)playing["duration"]!, (bool)playing["song"]!));
    }

    [Fact] // WATCH-38
    public async Task The_seek_bars_pictures_are_there_once_turned_on()
    {
        var film = Path.Combine(_tv, "film.mkv");
        await File.WriteAllTextAsync(film, "film");
        _more["movie/1"] = $$"""{"id": 1, "title": "Dune", "hasFile": true, "movieFile": {"id": 5, "path": {{JsonSerializer.Serialize(film)}}} }""";
        var radarr = await Create("radarr", "movies");
        async Task<JsonNode> Start()
        {
            using var res = await _http.PostAsJsonAsync($"/api/instances/{radarr}/watch/1", new { });
            return (await res.Content.ReadFromJsonAsync<JsonNode>())!;
        }
        var off = await Start();
        Assert.False((bool)off["pictures"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/watch/{off["session"]}/picture?at=20")).StatusCode);

        (await _http.PutAsJsonAsync("/api/settings/general", new { video_seek_pictures = true })).EnsureSuccessStatusCode();
        var on = await Start();
        Assert.True((bool)on["pictures"]!);
        Assert.Equal("picture of film", await _http.GetStringAsync($"/api/watch/{on["session"]}/picture?at=20"));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/watch/{Guid.NewGuid()}/picture?at=20")).StatusCode);
        var args = WatchPlan.Picture("a.mkv", new(1000, [new(0, "video", "h264")]), "out.jpg", 20);
        Assert.Equal(("20", true), (args[args.IndexOf("-ss") + 1], args.IndexOf("-ss") < args.IndexOf("-i")));
    }

    /// <summary>MEDIA-32</summary>
    [Fact]
    public async Task More_about_a_movie_comes_from_radarr_without_a_key()
    {
        _more["credit?"] = """
            [{"personName": "Second", "character": "", "order": 1, "type": "cast", "images": [{"coverType": "headshot", "remoteUrl": "https://evil.example/x.jpg"}]},
             {"personName": "First", "character": "Paul", "order": 0, "type": "cast", "images": [{"coverType": "headshot", "remoteUrl": "https://image.tmdb.org/t/p/original/a.jpg"}]},
             {"personName": "Denis", "order": 0, "type": "crew", "job": "Director", "personTmdbId": 9}, {"personName": "Hans", "order": 1, "type": "crew", "job": "Composer"}]
            """;
        _more["movie"] = """
            [{"id": 1, "title": "Dune", "hasFile": true, "genres": ["Drama", "Sci-Fi"], "youTubeTrailerId": "abcDEF-_123", "collection": {"title": "Dune Collection", "tmdbId": 7}},
             {"id": 2, "title": "Dune 2", "hasFile": true, "genres": ["Drama", "Sci-Fi"], "collection": {"title": "Dune Collection", "tmdbId": 7}},
             {"id": 3, "title": "Dune 3", "hasFile": false, "genres": ["Drama", "Sci-Fi"], "collection": {"title": "Dune Collection", "tmdbId": 7}},
             {"id": 4, "title": "Arrival", "hasFile": true, "genres": ["Drama", "Sci-Fi", "Mystery"]},
             {"id": 5, "title": "Cars", "hasFile": true, "genres": ["Family"]}]
            """;
        var radarr = await Create("radarr", "movies");
        var more = JsonNode.Parse(await _http.GetStringAsync($"/api/media/{radarr}/more/1"))!;
        Assert.Equal(("abcDEF-_123", "Dune Collection"), ((string)more["trailer"]!, (string)more["collection"]!));
        Assert.Equal(["Dune 2"], more["together"]!.AsArray().Select(t => (string)t!["title"]!));
        Assert.Equal(["Arrival"], more["similar"]!.AsArray().Select(t => (string)t!["title"]!));
        Assert.Equal([("First", "Paul", "https://image.tmdb.org/t/p/w185/a.jpg"), ("Second", null, null)],
            more["cast"]!.AsArray().Select(p => ((string)p!["name"]!, (string?)p["role"], (string?)p["picture"])));
        Assert.Equal([("Denis", 0)], more["makers"]!.AsArray().Select(p => ((string)p!["name"]!, (int)p["id"]!))); // MEDIA-65; nobody's page without a TMDB key
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url.Contains("themoviedb"));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/media/{radarr}/more/999")).StatusCode);
    }

    /// <summary>MEDIA-32</summary>
    [Fact]
    public async Task More_about_a_show_comes_from_tmdb_and_its_absence_is_no_error()
    {
        _more["append_to_response"] = """
            {"videos": {"results": [{"site": "YouTube", "type": "Teaser", "key": "teaser00"}, {"site": "YouTube", "type": "Trailer", "key": "trailer0"}]},
             "credits": {"cast": [{"name": "Nathan", "character": "Mal", "id": 7, "profile_path": "/n.jpg", "order": 0}]}, "created_by": [{"id": 12, "name": "Joss"}], "recommendations": {"results": [{"id": 30}, {"id": 404}, {"id": 20}]}}
            """;
        _more["series"] = """
            [{"id": 1, "title": "Firefly", "tmdbId": 10, "genres": ["Western"], "statistics": {"episodeFileCount": 1}}, {"id": 2, "title": "Second", "tmdbId": 20, "statistics": {"episodeFileCount": 1}},
             {"id": 3, "title": "First", "tmdbId": 30, "statistics": {"episodeFileCount": 1}}, {"id": 4, "title": "By genre", "genres": ["Western"], "statistics": {"episodeFileCount": 1}},
             {"id": 5, "title": "Nothing here", "genres": ["Western"], "statistics": {"episodeFileCount": 0}}]
            """;
        var sonarr = await Create("sonarr", "shows");
        async Task<JsonNode> More() => JsonNode.Parse(await _http.GetStringAsync($"/api/media/{sonarr}/more/1"))!;
        static string Names(JsonNode more) => string.Join(",", more["similar"]!.AsArray().Select(t => (string)t!["title"]!));
        var without = await More();
        Assert.Equal((null, 0, "By genre"), ((string?)without["trailer"], without["cast"]!.AsArray().Count, Names(without)));

        (await _http.PutAsJsonAsync("/api/settings/general", new { tmdb_api_key = "v3-key" })).EnsureSuccessStatusCode();
        var with = await More();
        Assert.Equal(("trailer0", "Mal", "First,Second,By genre"), ((string)with["trailer"]!, (string)Assert.Single(with["cast"]!.AsArray())!["role"]!, Names(with)));
        Assert.Equal(7, (int)Assert.Single(with["cast"]!.AsArray())!["id"]!);
        Assert.Equal((12, "Joss"), ((int)Assert.Single(with["makers"]!.AsArray())!["id"]!, (string)with["makers"]![0]!["name"]!)); // MEDIA-65

        _more.Remove("append_to_response"); // MEDIA-44: a person is asked with it too
        _more["person/7"] = """
            {"id": 7, "name": "Nathan", "profile_path": "/n.jpg", "combined_credits": {"cast": [{"media_type": "tv", "id": 10}, {"media_type": "movie", "id": 20}, {"media_type": "tv", "id": 999}]}}
            """;
        var person = JsonNode.Parse(await _http.GetStringAsync("/api/media/people/7"))!;
        Assert.Equal(("Nathan", "https://image.tmdb.org/t/p/w185/n.jpg", "Firefly"),
            ((string)person["name"]!, (string)person["picture"]!, (string)Assert.Single(person["titles"]!.AsArray())!["title"]!)); // the show with a movie's id isn't theirs
    }

    [Fact]
    public async Task Names_the_instance_when_an_app_has_several_and_skips_a_disabled_one()
    {
        await Create("radarr", "hd");
        var uhd = await Create("radarr", "uhd");
        await Create("sonarr", "shows");
        var all = await Titles();
        Assert.Equal(["hd", "uhd"], all["titles"]!.AsArray().Where(t => (string?)t!["title"] == "Dune").Select(t => (string)t!["instance_name"]!).Order());
        Assert.Null(One(all, "Firefly")["instance_name"]);

        await Change(db => db.Instances.Where(i => i.Id == uhd).ExecuteUpdateAsync(u => u.SetProperty(i => i.Enabled, false)));
        Assert.Null(One(await Titles(), "Dune")["instance_name"]);
    }

    [Fact]
    public async Task An_unreachable_instance_does_not_hide_the_others()
    {
        _radarrDown = true;
        await Create("radarr", "movies");
        await Create("sonarr", "shows");
        var all = await Titles();
        Assert.Equal("Firefly", (string?)Assert.Single(all["titles"]!.AsArray())!["title"]);
        var down = Assert.Single(all["unreachable"]!.AsArray())!;
        Assert.Equal("movies", (string?)down["name"]);
        Assert.Null(down["age"]); // nothing kept

        _radarrDown = false;
        await Titles();
        _radarrDown = true;
        all = await Titles("?refresh=true");
        Assert.NotNull(One(all, "Dune")); // CACHE-06: the last known list
        Assert.NotNull(Assert.Single(all["unreachable"]!.AsArray())!["age"]);
    }

    private async Task<JsonNode> Home(string query = "") => JsonNode.Parse(await _http.GetStringAsync($"/api/media/home{query}"))!;
    private static string Row(JsonNode home, string row) => string.Join(", ", home[row]!.AsArray().Select(c => $"{c!["title"]} {c["code"]}".Trim()));

    [Fact]
    public async Task Home_goes_on_with_what_was_watched_last_first()
    {
        var radarr = await Create("radarr", "movies");
        var sonarr = await Create("sonarr", "shows");
        Assert.Equal("", Row(await Home(), "continue"));
        Assert.Equal("Dune, Unrated", Row(await Home(), "movies")); // Unrated has no date; Not here has no file

        await Watched(radarr, 0, 1, watched: false, position: 40);
        await Watched(radarr, 0, 3, watched: false, position: 5); // only opened
        await Watched(sonarr, 1, 2);
        await Change(db => db.WatchProgress.Where(p => p.SeriesId == 1).ExecuteUpdateAsync(u => u.SetProperty(p => p.UpdatedAt, new DateTime(2024, 1, 1))));
        await Change(db => db.WatchProgress.Where(p => p.ItemId == 1).ExecuteUpdateAsync(u => u.SetProperty(p => p.UpdatedAt, new DateTime(2023, 1, 1))));
        var home = await Home();
        Assert.Equal("Firefly S01E03, Dune", Row(home, "continue"));
        var episode = home["continue"]![0]!;
        Assert.Equal(("episode", 3, 1, 1), ((string)episode["kind"]!, (int)episode["id"]!, (int)episode["series_id"]!, (int)episode["season"]!));
        Assert.Equal(40, (double)home["continue"]![1]!["position"]!);

        await Watched(sonarr, 1, 3); // nothing left
        Assert.Equal("Dune", Row(await Home(), "continue"));
    }

    [Fact]
    public async Task Home_shows_each_show_with_new_episodes_once()
    {
        static string Import(int series, int number, string date, string type = "downloadFolderImported", bool file = true) => $$"""
            {"eventType": "{{type}}", "date": "{{date}}", "seriesId": {{series}}, "episodeId": {{number}},
             "episode": {"seasonNumber": 1, "episodeNumber": {{number}}, "title": "Part {{number}}", "hasFile": {{(file ? "true" : "false")}} } }
            """;
        void History(params string[] records) => _history = $$"""{"records": [{{string.Join(",", records)}}] }""";
        await Create("sonarr", "shows");
        await Create("radarr", "movies");
        Assert.Equal("", Row(await Home(), "episodes"));

        History(Import(1, 3, "2024-05-02T10:00:00Z"), Import(1, 3, "2024-05-02T09:00:00Z") /* then upgraded */, Import(1, 2, "2024-05-01T00:00:00Z") /* a day before */,
            Import(2, 1, "2024-05-03T00:00:00Z") /* no files */, Import(1, 1, "2024-05-02T09:00:00Z", file: false), Import(1, 2, "2024-05-02T09:00:00Z", "grabbed"));
        var card = Assert.Single((await Home("?refresh=true"))["episodes"]!.AsArray())!;
        Assert.Equal(("Firefly", "S01E03", "Part 3", 1), ((string)card["title"]!, (string)card["code"]!, (string)card["episode_title"]!, (int)card["new"]!));

        History(Import(1, 3, "2024-05-02T10:00:00Z"), Import(1, 2, "2024-05-02T09:00:00Z"));
        card = Assert.Single((await Home("?refresh=true"))["episodes"]!.AsArray())!;
        Assert.Equal((null, 2), ((string?)card["code"], (int)card["new"]!));

        _history = "[]"; // a Sonarr that answers something else: only this row goes without
        await Change(db => db.ArrCache.ExecuteDeleteAsync());
        var home = await Home();
        Assert.Equal(("", "Dune, Unrated", 0), (Row(home, "episodes"), Row(home, "movies"), home["unreachable"]!.AsArray().Count));
    }

    [Fact] // MEDIA-22
    public async Task Home_shows_each_show_that_aired_lately_once()
    {
        var now = DateTimeOffset.UtcNow;
        string Aired(int series, int number, double daysAgo, bool file = true) => $$"""
            {"id": {{number}}, "seriesId": {{series}}, "seasonNumber": 1, "episodeNumber": {{number}}, "title": "Part {{number}}",
             "airDateUtc": "{{now.AddDays(-daysAgo).UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}}", "hasFile": {{(file ? "true" : "false")}}, "monitored": false}
            """;
        void Calendar(params string[] episodes) => _calendar = $"[{string.Join(",", episodes)}]";
        await Create("sonarr", "shows");
        Assert.Equal("", Row(await Home(), "aired"));

        Calendar(Aired(1, 1, 9), Aired(1, 2, 2), Aired(1, 3, 1, file: false), Aired(1, 4, -0.01) /* later today */, Aired(2, 1, 1) /* a show without files */);
        var card = Assert.Single((await Home("?refresh=true"))["aired"]!.AsArray())!;
        Assert.Equal(("show", "Firefly", "S01E02", "Part 2", 1, 1),
            ((string)card["kind"]!, (string)card["title"]!, (string)card["code"]!, (string)card["episode_title"]!, (int)card["season"]!, (int)card["new"]!));
        Assert.Equal(now.AddDays(-2), (DateTimeOffset)card["at"]!, TimeSpan.FromSeconds(1));

        Calendar(Aired(1, 1, 2), Aired(1, 2, 2)); // released in one go
        card = Assert.Single((await Home("?refresh=true"))["aired"]!.AsArray())!;
        Assert.Equal((null, 2), ((string?)card["code"], (int)card["new"]!));

        Calendar(Aired(1, 1, 14.1)); // the first day is read whole
        Assert.Equal("", Row(await Home("?refresh=true"), "aired"));

        _calendar = "{}"; // a Sonarr that answers something else: only this row goes without
        await Change(db => db.ArrCache.ExecuteDeleteAsync());
        var home = await Home();
        Assert.Equal(("", 0), (Row(home, "aired"), home["unreachable"]!.AsArray().Count));
    }

    private async Task Send(HttpMethod method, string path, HttpStatusCode status = HttpStatusCode.NoContent, object? body = null)
    {
        using var res = await _http.SendAsync(new(method, path) { Content = body is null ? null : JsonContent.Create(body) });
        Assert.Equal(status, res.StatusCode);
    }

    [Fact]
    public async Task Removed_from_continue_watching_until_played_again()
    {
        var radarr = await Create("radarr", "movies");
        var sonarr = await Create("sonarr", "shows");
        await Watched(radarr, 0, 1, watched: false, position: 40);
        await Watched(sonarr, 1, 2);
        Assert.Equal("Firefly S01E03, Dune", Row(await Home(), "continue"));
        await Change(async db => // someone else's place in the same movie stays
        {
            db.WatchProgress.Add(new() { UserId = 99, InstanceId = radarr, ItemId = 1, Position = 40, Duration = 100 });
            await db.SaveChangesAsync();
        });

        await Send(HttpMethod.Delete, $"/api/media/{sonarr}/continue/1");
        Assert.Equal("Dune", Row(await Home(), "continue"));
        await Send(HttpMethod.Delete, $"/api/media/{radarr}/continue/1");
        Assert.Equal("", Row(await Home(), "continue"));
        await Send(HttpMethod.Put, $"/api/media/{sonarr}/continue/1"); // MEDIA-23: Undo, each in its old place
        await Send(HttpMethod.Put, $"/api/media/{radarr}/continue/1");
        Assert.Equal("Firefly S01E03, Dune", Row(await Home(), "continue"));
        await Send(HttpMethod.Delete, $"/api/media/{sonarr}/continue/1");
        await Send(HttpMethod.Delete, $"/api/media/{radarr}/continue/1");
        await Change(async db => Assert.False((await db.WatchProgress.SingleAsync(p => p.UserId == 99)).Hidden));
        Assert.Equal(40, (double)One(await Titles(), "Dune")["position"]!); // the place isn't forgotten

        using (var res = await Mark(sonarr, new { series_id = 1, episode_id = 2, watched = true })) Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        await Change(async db => await db.WatchProgress.Where(p => p.SeriesId == 1).ExecuteDeleteAsync());
        await Watched(sonarr, 1, 1);
        await Send(HttpMethod.Delete, $"/api/media/{sonarr}/continue/1");
        using (var res = await Mark(sonarr, new { series_id = 1, episode_id = 2, watched = true })) Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal("", Row(await Home(), "continue")); // marking isn't playing

        await Send(HttpMethod.Put, $"/api/instances/{sonarr}/watch/3/progress", body: new { position = 50, duration = 100 });
        await Send(HttpMethod.Put, $"/api/instances/{radarr}/watch/1/progress", body: new { position = 50, duration = 100 });
        Assert.Equal("Dune, Firefly S01E03", Row(await Home(), "continue"));
        await Send(HttpMethod.Delete, $"/api/media/{Guid.NewGuid()}/continue/1", HttpStatusCode.NotFound);
    }

    [Fact] // MEDIA-40
    public async Task Thumbs_steer_because_you_watched()
    {
        var radarr = await Create("radarr", "movies");
        _more["movie"] = "[" + string.Join(',', Enumerable.Range(1, 5).Select(n => $$"""{"id": {{n}}, "title": "M{{n}}", "hasFile": true, "genres": ["Drama", "War"]}""")) + "]";
        async Task<string> Because() => string.Join(" | ", JsonNode.Parse(await _http.GetStringAsync("/api/media/because"))!.AsArray()
            .Select(r => $"{r!["title"]}{((bool)r["liked"]! ? "+" : "")}: {string.Join(' ', r["titles"]!.AsArray().Select(t => (string)t!["title"]!).Order())}"));
        async Task<bool?> Mine(int item) => (bool?)JsonNode.Parse(await _http.GetStringAsync($"/api/media/{radarr}/rating/{item}"))!["up"];
        await Watched(radarr, 0, 1);
        Assert.Equal("M1: M2 M3 M4 M5", await Because());

        await Send(HttpMethod.Put, $"/api/media/{radarr}/rating/2", body: new { up = false });
        await Send(HttpMethod.Put, $"/api/media/{radarr}/rating/2", body: new { up = false });
        Assert.Equal("M1: M3 M4 M5", await Because());
        await Send(HttpMethod.Put, $"/api/media/{radarr}/rating/1", body: new { up = false }); // watched, and not liked
        Assert.Equal("", await Because());
        await Send(HttpMethod.Put, $"/api/media/{radarr}/rating/1", body: new { up = true });
        Assert.Equal(("M1+: M3 M4 M5", true, false, null), (await Because(), await Mine(1), await Mine(2), await Mine(3)));
        var thumbs = JsonNode.Parse(await _http.GetStringAsync("/api/media/ratings"))!; // MEDIA-43
        Assert.Equal(("M1", "M2"), ((string)Assert.Single(thumbs["up"]!.AsArray())!["title"]!, (string)Assert.Single(thumbs["down"]!.AsArray())!["title"]!));
        await Send(HttpMethod.Delete, $"/api/media/{radarr}/rating/2");
        Assert.Equal("M1+: M2 M3 M4 M5", await Because());
        await Send(HttpMethod.Put, $"/api/media/{radarr}/rating/1", HttpStatusCode.BadRequest, new { });
        await Send(HttpMethod.Put, $"/api/media/{Guid.NewGuid()}/rating/1", HttpStatusCode.NotFound, new { up = true });
    }

    [Theory] // MEDIA-41
    [InlineData(100, 110, 10, 10)]
    [InlineData(100, 700, 10, 10)] // skipped ahead
    [InlineData(100, 105, 30, 5)] // paused
    [InlineData(100, 90, 10, 0)] // went back
    [InlineData(100, 4000, 7200, 0)] // on another day
    public void Only_what_played_counts_as_watched(double before, double after, int passed, double seconds)
    {
        var now = DateTime.UtcNow;
        Assert.Equal(seconds, RnHuntarr.Media.Viewing.Between(before, now.AddSeconds(-passed), after, now), 3);
    }

    [Fact] // MEDIA-41
    public async Task Viewing_adds_up_a_year()
    {
        var (radarr, sonarr) = (await Create("radarr", "movies"), await Create("sonarr", "shows"));
        await Watched(radarr, 0, 1); // before the time was kept: its length
        await Watched(sonarr, 1, 2, watched: false, position: 40);
        await Watched(sonarr, 1, 3);
        await Change(async db =>
        {
            var user = (await db.Users.SingleAsync()).Id;
            foreach (var (day, seconds) in new[] { (new DateOnly(2020, 3, 1), 600), (new DateOnly(2020, 5, 2), 300) })
                db.WatchedTimes.Add(new() { UserId = user, InstanceId = sonarr, SeriesId = 1, ItemId = 3, Day = day, Seconds = seconds });
            db.WatchedTimes.Add(new() { UserId = 99, InstanceId = sonarr, SeriesId = 1, ItemId = 3, Day = new(2020, 5, 2), Seconds = 5000 }); // someone else's
            await db.SaveChangesAsync();
        });
        var now = JsonNode.Parse(await _http.GetStringAsync("/api/media/viewing"))!;
        Assert.Equal((140, 1, 1), ((int)now["seconds"]!, (int)now["movies"]!, (int)now["episodes"]!)); // episode 3 was timed, so not counted twice
        Assert.Equal(["Dune", "Firefly"], now["titles"]!.AsArray().Select(t => (string)t!["title"]!));
        var then = JsonNode.Parse(await _http.GetStringAsync("/api/media/viewing?year=2020"))!;
        Assert.Equal((900, 600, 300), ((int)then["seconds"]!, (int)then["months"]![2]!, (int)then["months"]![4]!));
        Assert.Equal([DateTime.Now.Year, 2020], then["years"]!.AsArray().Select(y => (int)y!));
        Assert.Equal("Western", (string)Assert.Single(then["genres"]!.AsArray())!["name"]!);

        await Send(HttpMethod.Delete, "/api/media/history");
        Assert.Empty(JsonNode.Parse(await _http.GetStringAsync("/api/media/viewing"))!["years"]!.AsArray());
    }

    [Fact]
    public async Task My_list_holds_movies_and_shows_newest_first()
    {
        var radarr = await Create("radarr", "movies");
        var sonarr = await Create("sonarr", "shows");
        Assert.Null(One(await Titles(), "Dune")["listed"]);
        async Task<bool> On(Guid id, int item) => (bool)JsonNode.Parse(await _http.GetStringAsync($"/api/media/{id}/list/{item}"))!["listed"]!;
        Assert.False(await On(radarr, 1));
        foreach (var path in new[] { $"{radarr}/list/1", $"{radarr}/list/1", $"{radarr}/list/2" /* no file */, $"{sonarr}/list/1", $"{sonarr}/list/2" /* no files */ })
            await Send(HttpMethod.Put, $"/api/media/{path}");
        await Change(async db => // someone else's
        {
            Assert.Equal(4, await db.MediaList.CountAsync());
            db.MediaList.Add(new() { UserId = 99, InstanceId = radarr, ItemId = 3 });
            await db.SaveChangesAsync();
        });
        var home = await Home();
        Assert.Equal("Firefly, Dune", Row(home, "list"));
        Assert.Equal(["show", "movie"], home["list"]!.AsArray().Select(c => (string)c!["kind"]!));
        var titles = (await Titles())["titles"]!.AsArray();
        Assert.Equal([("Dune", true), ("Firefly", true), ("Not here", false), ("Nothing yet", false)], titles.Where(t => t!["listed"] is not null).Select(t => ((string)t!["title"]!, (bool)t["here"]!)).Order()); // MEDIA-66
        Assert.All(titles.Where(t => !(bool)t!["here"]!), t => Assert.False((bool)t!["watched"]!));
        Assert.True(await On(radarr, 1));

        await Send(HttpMethod.Delete, $"/api/media/{radarr}/list/1");
        await Send(HttpMethod.Delete, $"/api/media/{radarr}/list/1");
        Assert.Equal((false, "Firefly"), (await On(radarr, 1), Row(await Home(), "list")));
        await Send(HttpMethod.Put, $"/api/media/{Guid.NewGuid()}/list/1", HttpStatusCode.NotFound);
        await Send(HttpMethod.Put, $"/api/media/{await Create("lidarr", "music")}/list/1", HttpStatusCode.NotFound);
    }

    [Fact] // MEDIA-63, MEDIA-64
    public async Task Titles_say_what_they_can_be_heard_and_read_in()
    {
        _more["movie/3"] = """{"id": 3, "title": "Unrated", "hasFile": true, "movieFile": {"id": 6, "movieId": 3, "mediaInfo": {"audioLanguages": "eng/fre", "subtitles": "und"}}}""";
        _more["movie/1"] = """{"id": 1, "title": "Dune", "hasFile": true, "movieFile": {"id": 5, "movieId": 1, "mediaInfo": {"audioLanguages": "ger"}}}""";
        _more["movie"] = """
            [{"id": 1, "title": "Dune", "hasFile": true, "movieFile": {"id": 5}}, {"id": 2, "title": "Not here"},
             {"id": 3, "title": "Unrated", "hasFile": true, "movieFile": {"id": 6, "mediaInfo": {"audioLanguages": "eng/fre", "subtitles": "und"}}}]
            """;
        _files = """[{"id": 2, "seriesId": 1, "seasonNumber": 1, "mediaInfo": {"audioLanguages": "jpn", "subtitles": "eng"}}, {"id": 3, "seriesId": 1, "seasonNumber": 1, "mediaInfo": {"audioLanguages": "jpn"}}]""";
        var (radarr, sonarr) = (await Create("radarr", "movies"), await Create("sonarr", "shows"));
        await Change(async db =>
        {
            db.MediaFiles.Add(new() { InstanceId = radarr, FileId = 5, MediaId = 1, Path = "/m/1.mkv", AudioLanguages = "en/und", SubtitleLanguages = "nl", SubtitleFiles = """[{"file": "a.fr.srt", "language": "fr"}, {"file": "a.srt"}]""" });
            db.MediaFiles.Add(new() { InstanceId = sonarr, FileId = 2, MediaId = 1, Path = "/t/2.mkv", AudioLanguages = "ja", SubtitleLanguages = "en" });
            db.MediaFiles.Add(new() { InstanceId = sonarr, FileId = 9, MediaId = 2, Path = "/t/9.mkv", AudioLanguages = "ko" }); // of a show without files
            await db.SaveChangesAsync();
        });
        static string Said(JsonNode? of) => $"{string.Join("+", of!["audio"]!.AsArray())}|{string.Join("+", of["subtitles"]!.AsArray())}";
        async Task<JsonNode> Get(string path) => JsonNode.Parse(await _http.GetStringAsync(path))!;
        Assert.Equal("en|nl+fr", Said(await Get($"/api/instances/{radarr}/movies/1"))); // the scan knows better than Radarr
        Assert.Equal("en+fr|", Said(await Get($"/api/instances/{radarr}/movies/3")));
        Assert.Equal(["ja|en", "ja|"], (await Get($"/api/instances/{sonarr}/series/1/episodes")).AsArray().Where(e => (bool)e!["has_file"]!).OrderBy(e => (int)e!["id"]!).Select(Said));
        Assert.Equal(["en+fr|", "en|nl+fr", "ja|en"], (await Get("/api/media/languages")).AsArray().Select(Said).Order(StringComparer.Ordinal));
    }

    [Fact] // MEDIA-66
    public async Task A_movie_that_is_not_here_says_when_it_comes()
    {
        var out_ = DateTimeOffset.UtcNow.AddDays(30);
        _more["movie"] = $$"""[{"id": 1, "title": "Dune"}, {"id": 2, "title": "Not here", "monitored": true, "digitalRelease": "{{out_:o}}"}]""";
        _more["queue?"] = """{"records": [{"id": 1, "movieId": 2, "downloadId": "A", "size": 100, "sizeleft": 25, "timeleft": "00:05:00"}, {"id": 2, "movieId": 7, "size": 9, "sizeleft": 9}]}""";
        var radarr = await Create("radarr", "movies");
        var coming = JsonNode.Parse(await _http.GetStringAsync($"/api/media/{radarr}/coming/2"))!;
        Assert.Equal(("home", 0.75, 300, true), ((string)coming["release"]!["kind"]!, (double)coming["progress"]!, (int)coming["seconds_left"]!, (bool)coming["wanted"]!));
        coming = JsonNode.Parse(await _http.GetStringAsync($"/api/media/{radarr}/coming/1"))!;
        Assert.Equal((null, null, false), (coming["release"], coming["progress"], (bool)coming["wanted"]!));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/media/{radarr}/coming/99")).StatusCode);
    }

    /// <summary>Episode n of show 1 is file n, with this text; the page's address for its picture.</summary>
    private void Files(params string[] texts)
    {
        _episodes = JsonSerializer.Serialize(texts.Select((_, n) => new { id = n + 1, seriesId = 1, seasonNumber = 1, episodeNumber = n + 1, hasFile = true, episodeFileId = n + 1 }));
        _files = JsonSerializer.Serialize(texts.Select((text, n) =>
        {
            var path = Path.Combine(_tv, $"{n + 1}.mkv");
            File.WriteAllText(path, text);
            return new { id = n + 1, seriesId = 1, path };
        }));
    }
    private Task<HttpResponseMessage> Picture(Guid sonarr, int episode, CancellationToken ct = default) =>
        _http.GetAsync($"/api/instances/{sonarr}/series/1/episodes/{episode}/picture?file={episode}", ct);
    private async Task<string> Shown(Guid sonarr, int episode)
    {
        using var res = await Picture(sonarr, episode);
        Assert.Equal(res.IsSuccessStatusCode ? "max-age=86400, private" : "no-store", res.Headers.CacheControl!.ToString());
        return res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync() : res.StatusCode.ToString();
    }

    [Fact]
    public async Task An_episodes_picture_is_made_once_and_goes_with_the_covers()
    {
        var sonarr = await Create("sonarr", "shows");
        Files("one", "broken", "short", "gone");
        File.Delete(Path.Combine(_tv, "4.mkv"));
        Assert.Equal(["picture of one", "picture of one"], [await Shown(sonarr, 1), await Shown(sonarr, 1)]);
        Assert.Equal(1, _ffmpeg.Made);
        Assert.Equal(["episode_1.jpg"], Directory.GetFiles(Path.Combine(_app.ConfigDir, "covers", sonarr.ToString("N"))).Select(Path.GetFileName));

        foreach (var episode in new[] { 2, 3, 3, 4, 9 }) Assert.Equal("NotFound", await Shown(sonarr, episode));
        Assert.Equal(2, _ffmpeg.Made); // the short one isn't tried again
        File.WriteAllText(Path.Combine(_tv, "4.mkv"), "back");
        Assert.Equal("picture of back", await Shown(sonarr, 4)); // a file that wasn't there is

        _files = _files.Replace("\"id\":1,", "\"id\":77,"); // replaced
        _episodes = _episodes.Replace("\"episodeFileId\":1}", "\"episodeFileId\":77}");
        File.WriteAllText(Path.Combine(_tv, "1.mkv"), "better");
        using (var res = await _http.DeleteAsync("/api/library-cache")) Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal("picture of better", await Shown(sonarr, 1));

        await Watched(sonarr, 1, 1);
        Assert.Equal($"/api/instances/{sonarr}/series/1/episodes/2/picture?file=2", (string?)(await Home())["continue"]![0]!["picture"]);
        using var stranger = await _app.Api(signIn: false).GetAsync($"/api/instances/{sonarr}/series/1/episodes/1/picture");
        Assert.Equal(HttpStatusCode.Unauthorized, stranger.StatusCode);
    }

    [Fact]
    public async Task Two_pictures_are_made_at_once_and_none_for_a_page_that_was_left()
    {
        var sonarr = await Create("sonarr", "shows");
        Files("slow", "slow", "slow", "slow");
        async Task Until(Func<bool> done) { for (var n = 0; !done(); n++) { Assert.True(n < 500, "It took too long."); await Task.Delay(10); } }
        using var left = new CancellationTokenSource();
        var waits = new[] { 1, 1, 2, 3 }.Select(e => Picture(sonarr, e)).ToList();
        await Until(() => _ffmpeg.Now == 2);
        var gone = Picture(sonarr, 4, left.Token);
        await Task.Delay(100);
        left.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gone);
        _ffmpeg.Go.Release(10);
        foreach (var res in await Task.WhenAll(waits)) using (res) Assert.Equal("picture of slow", await res.Content.ReadAsStringAsync());
        Assert.Equal((3, 2), (_ffmpeg.Made, _ffmpeg.Most)); // the first was asked for twice
    }

    [Fact]
    public async Task No_picture_is_made_while_a_film_is_converted_to_play()
    {
        var sonarr = await Create("sonarr", "shows");
        Files("one");
        var sessions = _app.Services.GetRequiredService<WatchSessions>();
        var film = sessions.Add(Path.Combine(_tv, "1.mkv"), new(100, [new(0, "video", "h264")]), direct: false)!.Value;
        await sessions.Segment(film, 0, default);
        Assert.True(sessions.Converting);
        Assert.Equal("NotFound", await Shown(sonarr, 1));
        Assert.Equal(0, _ffmpeg.Made);
        sessions.End(film);
        Assert.Equal("picture of one", await Shown(sonarr, 1));
    }

    [Fact]
    public void A_picture_is_a_fifth_of_the_way_in_and_in_normal_colours()
    {
        var args = string.Join(' ', WatchPlan.Picture("/tv/-x.mkv", new(1234, [new(0, "video", "mjpeg", Picture: true), new(2, "video", "hevc", Transfer: "smpte2084")]), "/c/x.tmp"));
        Assert.Contains("-ss 246.8 -i file:/tv/-x.mkv -map 0:2 -frames:v 1 ", args);
        Assert.Contains("min(480,iw)", args);
        Assert.Contains("tonemap", args);
    }

    private Task<HttpResponseMessage> Mark(Guid instance, object body) => _http.PutAsync($"/api/media/{instance}/watched", JsonContent.Create(body));

    [Fact] // MEDIA-24
    public async Task Undoing_a_mark_restores_the_place_and_when_it_was_watched()
    {
        var radarr = await Create("radarr", "movies");
        var sonarr = await Create("sonarr", "shows");
        await Watched(radarr, 0, 1, watched: false, position: 40);
        await Watched(sonarr, 1, 1);
        await Watched(sonarr, 1, 2);
        foreach (var (instance, item, of) in new[] { (radarr, 1, (object)new { movie_id = 1 }), (sonarr, 1, new { series_id = 1, episode_id = 1 }) })
        {
            async Task<JsonNode> Place() => JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{instance}/watch"))!.AsArray().Single(p => (int)p!["item_id"]! == item)!;
            var was = await Place();
            var mark = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(of))!;
            mark["watched"] = !(bool)was["watched"]!;
            Assert.Equal(HttpStatusCode.NoContent, (await Mark(instance, mark)).StatusCode);
            foreach (var key in new[] { "watched", "position", "duration", "updated_at" }) mark[key] = was[key]!.DeepClone();
            Assert.Equal(HttpStatusCode.NoContent, (await Mark(instance, mark)).StatusCode);
            Assert.Equal(was.ToJsonString(), (await Place()).ToJsonString());
        }
        Assert.Equal("Firefly S01E03, Dune", Row(await Home(), "continue")); // the show still goes on after its second episode
        Assert.Equal(HttpStatusCode.BadRequest, (await Mark(sonarr, new { series_id = 1, watched = true, position = 0, duration = 0, updated_at = "2026-01-01T00:00:00Z" })).StatusCode);
    }

    [Fact]
    public async Task Marks_a_movie_watched_and_not_watched()
    {
        var radarr = await Create("radarr", "movies");
        await Watched(radarr, 0, 1, watched: false, position: 40);
        async Task<JsonArray> Rows() => JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{radarr}/watch"))!.AsArray();

        foreach (var movie in new[] { 1, 3, 3 }) // one begun, one without a row, and again
            Assert.Equal(HttpStatusCode.NoContent, (await Mark(radarr, new { movie_id = movie, watched = true })).StatusCode);
        var rows = await Rows();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal((true, 0), ((bool)r!["watched"]!, (double)r["position"]!)));
        Assert.True((bool)One(await Titles(), "Dune")["watched"]!);

        Assert.Equal(HttpStatusCode.NoContent, (await Mark(radarr, new { movie_id = 1, watched = false })).StatusCode);
        Assert.Equal(3, (int)Assert.Single(await Rows())!["item_id"]!);
    }

    [Fact]
    public async Task Marks_an_episode_a_season_and_a_show()
    {
        var sonarr = await Create("sonarr", "shows");
        await Watched(sonarr, 1, 2, watched: false, position: 40);
        async Task<string> Rows() => string.Join(' ', JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{sonarr}/watch"))!.AsArray()
            .Select(r => $"{r!["series_id"]}/{r["item_id"]}:{r["position"]}{((bool)r["watched"]! ? "w" : "")}").Order());
        async Task Set(object body) => Assert.Equal(HttpStatusCode.NoContent, (await Mark(sonarr, body)).StatusCode);

        await Set(new { series_id = 1, watched = true });
        Assert.Equal("1/2:0w 1/3:0w", await Rows()); // 1 has no file
        await Set(new { series_id = 1, episode_id = 3, watched = false });
        Assert.Equal("1/2:0w", await Rows());
        Assert.Equal(3, (int)JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{sonarr}/watch/continue?series_id=1"))!["item_id"]!);
        await Set(new { series_id = 1, season = 2, watched = true }); // an empty season
        await Set(new { series_id = 1, season = 1, watched = true });
        Assert.Equal("1/2:0w 1/3:0w", await Rows());
        await Watched(sonarr, 1, 1); // watched, and its file deleted since
        await Set(new { series_id = 1, watched = false });
        Assert.Equal("", await Rows());
        await Set(new { series_id = 1, episode_id = 2, watched = true, up_to = true }); // MEDIA-27: none after it, nor 1 without a file
        Assert.Equal("1/2:0w", await Rows());
        await Set(new { series_id = 1, watched = false });
        await Set(new { series_id = 1, episode_id = 3, watched = true, up_to = true });
        Assert.Equal("1/2:0w 1/3:0w", await Rows());

        Assert.Equal(HttpStatusCode.NotFound, (await Mark(sonarr, new { series_id = 1, episode_id = 77, watched = true })).StatusCode);
    }

    [Fact]
    public async Task Marking_needs_one_title_of_the_instances_kind()
    {
        var radarr = await Create("radarr", "movies");
        var sonarr = await Create("sonarr", "shows");
        Assert.Equal(HttpStatusCode.BadRequest, (await Mark(radarr, new { watched = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Mark(radarr, new { movie_id = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Mark(radarr, new { movie_id = 1, series_id = 1, watched = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Mark(radarr, new { series_id = 1, watched = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Mark(sonarr, new { movie_id = 1, watched = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Mark(Guid.NewGuid(), new { movie_id = 1, watched = true })).StatusCode);
    }

    [Fact]
    public async Task Needs_a_sign_in()
    {
        await Titles(); // the account exists
        foreach (var path in new[] { "titles", "home", $"{Guid.NewGuid()}/list/1" })
        {
            using var res = await _app.Api(signIn: false).GetAsync($"/api/media/{path}");
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }
    }

    [Fact] // MEDIA-57
    public async Task History_can_be_searched()
    {
        var (radarr, sonarr) = (await Create("radarr", "movies"), await Create("sonarr", "shows"));
        await Watched(radarr, 0, 1);
        await Watched(sonarr, 1, 2);
        async Task<string> Found(string q) => string.Join(",", JsonNode.Parse(await _http.GetStringAsync($"/api/media/history?q={Uri.EscapeDataString(q)}"))!["items"]!.AsArray().Select(c => (string)c!["title"]!));
        Assert.Equal(("Dune", "Firefly", "", 2), (await Found("dun"), await Found("FIREFLY"), await Found("zebra"), (await Found(" ")).Split(',').Length));
    }

    [Fact] // MEDIA-60
    public async Task Finds_the_people_who_are_in_something_here()
    {
        _more["search/person"] = """{"results": [{"id": 7, "name": "Nathan", "known_for_department": "Acting"}, {"id": 8, "name": "Nathalie"}]}""";
        _more["person/7"] = """{"id": 7, "name": "Nathan", "combined_credits": {"cast": [{"media_type": "movie", "id": 11}], "crew": [{"media_type": "movie", "id": 12, "job": "Director"}, {"media_type": "movie", "id": 13, "job": "Gaffer"}]}}""";
        _more["person/8"] = """{"id": 8, "name": "Nathalie", "combined_credits": {"cast": [{"media_type": "movie", "id": 999}]}}""";
        _more["movie"] = """[{"id": 1, "title": "A", "tmdbId": 11, "hasFile": true}, {"id": 2, "title": "B", "tmdbId": 12, "hasFile": true}, {"id": 3, "title": "C", "tmdbId": 13, "hasFile": true}]""";
        await Create("radarr", "movies");
        async Task<JsonArray> People(string q) => JsonNode.Parse(await _http.GetStringAsync($"/api/media/people?q={q}"))!.AsArray();
        Assert.Empty(await People("nath")); // no TMDB key
        (await _http.PutAsJsonAsync("/api/settings/general", new { tmdb_api_key = "v3-key" })).EnsureSuccessStatusCode();
        Assert.Empty(await People("na"));
        var one = Assert.Single(await People("nath"))!;
        Assert.Equal((7, "Acting", 2), ((int)one["id"]!, (string)one["known"]!, (int)one["titles"]!));
    }
}
