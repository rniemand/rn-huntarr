using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RnHuntarr.Subtitles;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>SUBS-01..04: which files miss subtitles, and fetching them from Gestdown and OpenSubtitles.com.</summary>
public sealed class SubtitleTests : IAsyncLifetime
{
    private const string Srt = "1\n00:00:01,000 --> 00:00:02,000\nHello\n";

    private readonly string _media = Directory.CreateTempSubdirectory("rnh-subs-").FullName;
    private readonly TestApp _app = new();
    private readonly HttpClient _http;
    private Func<string, HttpResponseMessage?> _source = _ => null;

    public SubtitleTests()
    {
        _http = _app.Api();
        object Movie(int id, string title, string? subtitles, string path) => new
        {
            id, title, year = 2020, hasFile = true, tmdbId = 600 + id, imdbId = $"tt000{id}",
            movieFile = new { id = id * 10, movieId = id, path, size = 5, mediaInfo = subtitles is null ? null : new { subtitles, audioLanguages = "eng" } },
        };
        object[] movies =
        [
            Movie(1, "Embedded", "fre/eng", Write("Embedded/Embedded.mkv")),
            Movie(2, "Local", "", Write("Local/Local.mkv")),
            Movie(3, "Forced", "ger", Write("Forced/Forced.mkv")),
            Movie(4, "Bare", null, Write("Bare/Bare.mkv", new string('x', 70000))),
            Movie(5, "Elsewhere", "", Path.Combine(_media, "gone", "Elsewhere.mkv")),
        ];
        Write("Local/Local.en.srt");
        Write("Forced/Forced.eng.forced.srt");
        Write("Bare/Other.en.srt");
        object File(int id, int season, string path) => new { id, seriesId = 1, seasonNumber = season, path = Write(path), size = 5, releaseGroup = "GRP", mediaInfo = new { subtitles = "" } };
        object[] files = [File(11, 1, "Show/S1/Show - S01E01.mkv"), File(12, 1, "Show/S1/Show - S01E02-E03.mkv")];
        object[] episodes =
        [
            new { id = 1, seasonNumber = 1, episodeNumber = 1, title = "One", hasFile = true, episodeFileId = 11, seriesId = 1 },
            new { id = 2, seasonNumber = 1, episodeNumber = 2, title = "Two", hasFile = true, episodeFileId = 12, seriesId = 1 },
            new { id = 3, seasonNumber = 1, episodeNumber = 3, title = "Three", hasFile = true, episodeFileId = 12, seriesId = 1 },
        ];
        var show = new { id = 1, title = "Show", year = 2010, tvdbId = 77, tmdbId = 88 };
        string Body(object o) => JsonSerializer.Serialize(o);
        _app.Arr.Respond = (path, _) => Task.FromResult(_source(path) ?? path switch
        {
            "movie" => Json(Body(movies)),
            "series" => Json(Body(new[] { show })),
            "series/1" => Json(Body(show)),
            "episode?seriesId=1" => Json(Body(episodes)),
            "episodefile?seriesId=1" => Json(Body(files)),
            "episodefile/11" => Json(Body(files[0])),
            "episodefile/12" => Json(Body(files[1])),
            "episode?episodeFileId=11" => Json(Body(episodes[..1])),
            "episode?episodeFileId=12" => Json(Body(episodes[1..])),
            "moviefile/40" => Json(Body(new { id = 40, movieId = 4, path = Path.Combine(_media, "Bare", "Bare.mkv"), sceneName = "Bare.2020.1080p.WEB-DL-GRP", releaseGroup = "GRP" })),
            "movie/4" => Json(Body(movies[3])),
            _ => Status(HttpStatusCode.NotFound),
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_media, true);
    }

    private string Write(string path, string text = "video")
    {
        var full = Path.Combine(_media, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    private async Task<string> Instance(string kind)
    {
        using var res = await _http.PostAsync($"/api/apps/{kind}/instances", JsonContent.Create(new { api_url = "http://arr:1", api_key = "0123456789abcdef0123456789abcdef" }));
        return $"/api/instances/{JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]}";
    }

    private async Task<JsonNode> Missing(string instance, string language = "en", string more = "") =>
        JsonNode.Parse(await _http.GetStringAsync($"{instance}/missing-subtitles?language={language}{more}"))!;

    private async Task<(HttpStatusCode Status, JsonNode Body)> Fetch(string instance, int file)
    {
        using var res = await _http.PostAsync($"{instance}/videofiles/{file}/subtitles?language=en", null);
        return (res.StatusCode, JsonNode.Parse(await res.Content.ReadAsStringAsync())!);
    }

    private Task<HttpResponseMessage> Account(object settings) => _http.PutAsJsonAsync("/api/settings/general", settings);

    [Fact] // SUBS-01
    public async Task Files_with_neither_embedded_nor_local_subtitles_are_missing()
    {
        var radarr = await Instance("radarr");
        var report = await Missing(radarr);
        Assert.Equal(["Bare", "Elsewhere", "Forced"], report["files"]!.AsArray().Select(f => f!["title"]!.GetValue<string>()));
        Assert.Equal((5, 1), (report["checked"]!.GetValue<int>(), report["unseen"]!.GetValue<int>()));
        Assert.Null(report["files"]![0]!["embedded"]); // Radarr hasn't analysed it
        Assert.Equal("de", report["files"]![2]!["embedded"]![0]!.GetValue<string>());
        Assert.DoesNotContain("Embedded", (await Missing(radarr, "fr"))["files"]!.AsArray().Select(f => f!["title"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync($"{radarr}/missing-subtitles?language=../x")).StatusCode);

        var episodes = (await Missing(await Instance("sonarr")))["files"]!.AsArray();
        Assert.Equal("[1]|[2,3]", string.Join('|', episodes.Select(e => e!["episodes"]!.ToJsonString())));
    }

    [Fact] // SUBS-23
    public async Task A_sent_file_is_saved_beside_the_video_under_its_name_and_never_over_another()
    {
        var radarr = await Instance("radarr");
        async Task<(HttpStatusCode, string?)> Send(string text, string language = "en")
        {
            using var res = await _http.PostAsync($"{radarr}/videofiles/40/subtitles/file?language={language}", new StringContent(text));
            var body = JsonNode.Parse(await res.Content.ReadAsStringAsync())!;
            return (res.StatusCode, (string?)(body["name"] ?? body["error"]));
        }
        await Missing(radarr);
        Assert.Equal((HttpStatusCode.OK, "Bare.en.srt"), await Send(Srt));
        Assert.DoesNotContain("Bare", (await Missing(radarr))["files"]!.AsArray().Select(f => (string)f!["title"]!)); // SUBS-05
        Assert.Equal((HttpStatusCode.OK, "Bare.en.2.srt"), await Send(Srt.Replace("Hello", "Better")));
        Assert.Equal(Srt, await File.ReadAllTextAsync(Path.Combine(_media, "Bare", "Bare.en.srt")));
        Assert.Equal(["en", "en"], RnHuntarr.Subtitles.SubtitleFiles.For("Bare.mkv", ["Bare.en.srt", "Bare.en.2.srt"]).Select(l => l.Language));

        Assert.Equal((HttpStatusCode.Conflict, "This isn't an SRT subtitle file."), await Send("<html>not one</html>"));
        Assert.Equal(HttpStatusCode.Conflict, (await Send(Srt + new string('x', RnHuntarr.Subtitles.SubtitleEndpoints.MaxFile))).Item1);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Srt, "../x")).Item1);
        Assert.Equal(4, Directory.GetFiles(Path.Combine(_media, "Bare")).Length); // the video, another's subtitle and the two
    }

    [Fact] // SUBS-05
    public async Task The_last_list_shows_at_once_and_is_checked_again()
    {
        var radarr = await Instance("radarr");
        async Task<string> Titles(string more = "") => string.Join(',', (await Missing(radarr, "en", more))["files"]!.AsArray().Select(f => f!["title"]!.GetValue<string>()));
        Assert.Equal("Bare,Elsewhere,Forced", await Titles());

        Write("Bare/Bare.en.srt"); // by something else than RnHuntarr
        using (var last = await _http.GetAsync($"{radarr}/missing-subtitles?language=en")) Assert.Equal("stale", last.Headers.GetValues("X-Cache").Single());
        Assert.Equal("Bare,Elsewhere,Forced", await Titles());
        Assert.Equal("Elsewhere,Forced", await Titles("&refresh=true&changed=true"));
        Assert.Equal("Elsewhere,Forced", await Titles());
        int Reads() => _app.Arr.Requests.Count(r => r.Url.EndsWith("/movie"));
        Assert.Equal(1, Reads()); // the folders only
        await Titles("&refresh=true"); // the reload button
        Assert.Equal(2, Reads());
    }

    [Fact] // SUBS-02/03
    public async Task An_episode_gets_the_subtitle_of_its_release_from_gestdown()
    {
        var sonarr = await Instance("sonarr");
        _source = path => path switch
        {
            "/shows/external/tvdb/77" => Json("""{"shows": [{"id": "abc"}]}"""),
            "/subtitles/get/abc/1/1/en" => Json("""
                {"matchingSubtitles": [{"subtitleId": "popular", "version": "LOL", "completed": true, "downloadCount": 900},
                  {"subtitleId": "partial", "version": "GRP", "completed": false}, {"subtitleId": "ours", "version": "720p.GRP", "completed": true, "downloadCount": 1}]}
                """),
            "/subtitles/download/ours" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.Latin1.GetBytes(Srt.Replace("Hello", "Café"))) },
            _ => null,
        };
        await Missing(sonarr); // SUBS-05: the fetched one leaves the kept list
        var (status, body) = await Fetch(sonarr, 11);
        Assert.Equal((HttpStatusCode.OK, "release"), (status, body["match"]!.GetValue<string>()));
        Assert.Contains("Café", File.ReadAllText(Path.Combine(_media, "Show/S1/Show - S01E01.en.srt"))); // written as UTF-8
        Assert.Equal(12, Assert.Single((await Missing(sonarr))["files"]!.AsArray())!["file_id"]!.GetValue<int>());
        Assert.Equal(["Show - S01E01.en.srt", "Show - S01E01.mkv", "Show - S01E02-E03.mkv"], Directory.GetFiles(Path.Combine(_media, "Show/S1")).Select(Path.GetFileName).Order());

        Assert.Equal(HttpStatusCode.NotFound, (await Fetch(sonarr, 12)).Status); // two episodes in one file
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url.Contains("/subtitles/get/abc/1/2"));
    }

    [Fact] // SUBS-02/04
    public async Task A_movie_needs_an_account_then_gets_the_subtitle_timed_for_its_file()
    {
        var radarr = await Instance("radarr");
        var (status, body) = await Fetch(radarr, 40);
        Assert.Equal((HttpStatusCode.Conflict, true), (status, body["stop"]!.GetValue<bool>()));

        using var saved = await Account(new { open_subtitles_api_key = " key ", open_subtitles_username = "me", open_subtitles_password = "secret" });
        var settings = await saved.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret", settings);
        Assert.Contains("\"has_open_subtitles_password\":true", settings);

        _source = path => path switch
        {
            _ when path.StartsWith("subtitles?") => Json("""
                {"data": [{"attributes": {"release": "Bare.2020.WEB-DL-GRP", "download_count": 9, "files": [{"file_id": 1}]}},
                  {"attributes": {"release": "x", "moviehash_match": true, "files": [{"file_id": 2}]}}]}
                """),
            "login" => Json("""{"token": "jwt"}"""),
            "download" => Json("""{"link": "https://www.opensubtitles.com/download/x.srt"}"""),
            "/download/x.srt" => new(HttpStatusCode.Found) { Headers = { Location = new Uri("https://dl.opensubtitles.org/y.srt") } },
            "/y.srt" => new(HttpStatusCode.OK) { Content = new StringContent(Srt) },
            _ => null,
        };
        (status, body) = await Fetch(radarr, 40);
        Assert.Equal((HttpStatusCode.OK, "exact", "Bare.en.srt"), (status, body["match"]!.GetValue<string>(), body["name"]!.GetValue<string>()));
        var sent = _app.Arr.Requests;
        Assert.Matches(@"subtitles\?ai_translated=exclude&foreign_parts_only=exclude&languages=en&moviehash=[0-9a-f]{16}&tmdb_id=604$", sent.Single(r => r.Url.Contains("/subtitles?")).Url);
        var download = sent.Single(r => r.Url.EndsWith("/v1/download"));
        Assert.Equal(("key", "Bearer jwt"), (download.Headers["Api-Key"], download.Headers["Authorization"]));
        Assert.Contains("\"file_id\":2", download.Body);
        Assert.All(sent.Where(r => r.Url.EndsWith(".srt")), r => Assert.DoesNotContain("Api-Key", r.Headers.Keys)); // the key stays with the API
    }

    [Fact] // SUBS-06
    public async Task Plex_is_told_about_a_new_subtitle()
    {
        var sonarr = await Instance("sonarr");
        var down = false;
        _source = path => path switch
        {
            "/shows/external/tvdb/77" => Json("""{"shows": [{"id": "abc"}]}"""),
            "/subtitles/get/abc/1/1/en" => Json("""{"matchingSubtitles": [{"subtitleId": "ours", "version": "GRP", "completed": true}]}"""),
            "/subtitles/download/ours" => new(HttpStatusCode.OK) { Content = new StringContent(Srt) },
            "/library/sections" => Json("""{"MediaContainer": {"Directory": [{"key": "2", "type": "show"}, {"key": "3", "type": "show"} ] } }"""),
            _ when path.StartsWith("/library/sections/") && path.Contains("type=2&") =>
                Json($$"""{"MediaContainer": {"Metadata": [{"ratingKey": "{{path[18]}}0", "Guid": [{"id": "tvdb://77"} ] } ] } }"""),
            _ when path.StartsWith("/library/sections/") => Json("""{"MediaContainer": {}}"""),
            _ when path.Contains("/allLeaves?") => Json($$"""{"MediaContainer": {"Metadata": [{"ratingKey": "{{path[18]}}1", "parentIndex": 1, "index": 1}, {"ratingKey": "{{path[18]}}2", "parentIndex": 1, "index": 2} ] } }"""),
            _ when path.EndsWith("/refresh") => Status(down ? HttpStatusCode.InternalServerError : HttpStatusCode.OK),
            _ => null,
        };
        async Task<string?> Told()
        {
            var (status, body) = await Fetch(sonarr, 11);
            Assert.Equal(HttpStatusCode.OK, status);
            File.Delete(Path.Combine(_media, "Show/S1/Show - S01E01.en.srt"));
            return body["plex"]?.ToJsonString();
        }
        Assert.Null(await Told()); // not connected
        (await _http.PutAsJsonAsync("/api/plex/settings", new { api_url = "http://plex:32400", api_key = "token" })).EnsureSuccessStatusCode();
        Assert.Equal("true", await Told());
        Assert.Equal(["PUT http://plex:32400/library/metadata/21/refresh", "PUT http://plex:32400/library/metadata/31/refresh"], // both copies, that episode only
            _app.Arr.Requests.Where(r => r.Url.EndsWith("/refresh")).Select(r => $"{r.Method} {r.Url}"));
        down = true;
        Assert.Equal("false", await Told()); // the subtitle is saved all the same
    }

    [Fact] // SUBS-02
    public async Task A_used_up_quota_stops_and_isnt_asked_again_until_it_resets()
    {
        var radarr = await Instance("radarr");
        (await Account(new { open_subtitles_api_key = "key" })).Dispose();
        _source = path => path.StartsWith("subtitles?") ? Json("""{"data": [{"attributes": {"release": "x", "files": [{"file_id": 1}]}}]}""")
            : path == "download" ? Json("""{"remaining": -1}""", HttpStatusCode.NotAcceptable) : null;
        for (var i = 0; i < 2; i++)
        {
            var (status, body) = await Fetch(radarr, 40);
            Assert.Equal((HttpStatusCode.Conflict, true), (status, body["stop"]!.GetValue<bool>()));
            Assert.Contains("used up", body["error"]!.GetValue<string>());
        }
        Assert.Single(_app.Arr.Requests, r => r.Url.EndsWith("/v1/download"));
    }

    [Theory]
    [InlineData("en", "en"), InlineData("eng", "en"), InlineData("en-US", "en"), InlineData("English", "en"), InlineData("ger", "de"), InlineData("deu", "de"),
     InlineData("fre", "fr"), InlineData("chi", "zh"), InlineData("Norwegian", "no"), InlineData("nob", "no"), InlineData("und", null), InlineData("", null), InlineData("forced", null)]
    public void Languages_are_read_in_any_form(string written, string? code) => Assert.Equal(code, SubtitleFiles.Code(written));

    [Fact]
    public void Names_say_the_language_and_whether_its_forced()
    {
        SubtitleFiles.Local[] expected = [new("/m/Film (2020).en.hi.srt", "en", false, true), new("/m/Subs/film (2020).hi.srt", "hi", false, false),
            new("/m/Film (2020).eng.Forced.ass", "en", true, false), new("/m/Film (2020).srt", null, false, false), new("/m/Film (2020).SDH.fr.srt", "fr", false, true)];
        Assert.Equal(expected, SubtitleFiles.For("/m/Film (2020).mkv", ["/m/Film (2020).en.hi.srt", "/m/Subs/film (2020).hi.srt", "/m/Film (2020).eng.Forced.ass",
            "/m/Film (2020).srt", "/m/Film (2020).SDH.fr.srt", "/m/Film (2020) 2.en.srt"]));
    }

    [Fact] // the documented example of OpenSubtitles' hash: size plus the 64-bit words of both ends
    public async Task The_hash_adds_the_size_and_both_ends()
    {
        var bytes = new byte[200_000];
        bytes[0] = 1;
        bytes[^8] = 2;
        var path = Path.Combine(_media, "hash.mkv");
        await File.WriteAllBytesAsync(path, bytes);
        Assert.Equal((200_000 + 1 + 2).ToString("x16"), await SubtitleFiles.Hash(path, CancellationToken.None));
    }
}
