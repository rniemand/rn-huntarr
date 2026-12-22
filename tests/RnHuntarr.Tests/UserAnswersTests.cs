using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>USERS U4: what a user gets from the endpoints they share with admins: no addresses or folders, and only what can be played.</summary>
public sealed class UserAnswersTests : IAsyncLifetime
{
    /// <summary>Can't read any video, and says so with its path, as ffprobe does.</summary>
    private sealed class BrokenFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public override Task<MediaProbe> Probe(string path, CancellationToken ct) => throw new EncodeException($"ffprobe can't read the file: {path}: Invalid data");
    }

    private readonly string _dir = Directory.CreateTempSubdirectory("rnh-secret-").FullName;
    private readonly TestApp _app = new(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(new BrokenFfmpeg())));
    private HttpClient _admin = null!, _user = null!;
    private readonly Dictionary<string, string> _ids = [];
    private bool _down;

    private string File(string name) => JsonSerializer.Serialize(Path.Combine(_dir, name));

    public async Task InitializeAsync()
    {
        await System.IO.File.WriteAllTextAsync(Path.Combine(_dir, "broken.mkv"), "x");
        const string image = """[{"coverType": "poster", "url": "/MediaCover/7/poster.jpg"}]""";
        var show = $$"""{"id": 7, "title": "Dark", "year": 2017, "titleSlug": "dark", "path": {{File("tv")}}, "images": {{image}}, "statistics": {"episodeFileCount": 1, "episodeCount": 2, "totalEpisodeCount": 2, "sizeOnDisk": 5} }""";
        string Movie(int id, string title, string? file) => $$"""{"id": {{id}}, "title": "{{title}}", "year": 1998, "titleSlug": "m{{id}}", "path": {{File("movies")}}, "hasFile": {{(file is null ? "false" : "true")}}, "images": {{image}}"""
            + (file is null ? "}" : $$""", "movieFile": {"id": {{id}}, "movieId": {{id}}, "size": 5, "path": {{File(file)}}, "relativePath": "{{file}}"} }""");
        const string episodes = """
            [{"id": 7, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 1, "title": "Dark one", "hasFile": true, "episodeFileId": 7},
             {"id": 8, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 2, "title": "Dark two", "hasFile": false}]
            """;
        const string tracks = """[{"id": 7, "albumId": 7, "title": "Dark song", "hasFile": true, "trackFileId": 7}, {"id": 8, "albumId": 7, "title": "Dark gap"}]""";
        const string albums = """
            [{"id": 7, "artistId": 7, "title": "Dark album", "foreignAlbumId": "a-7", "releaseDate": "2001-01-01T00:00:00Z", "statistics": {"trackFileCount": 1}, "artist": {"artistName": "Dark band"}},
             {"id": 8, "artistId": 7, "title": "Dark missing", "foreignAlbumId": "a-8", "statistics": {"trackFileCount": 0}},
             {"id": 9, "artistId": 7, "title": "Dark later", "foreignAlbumId": "a-9", "releaseDate": "2011-01-01T00:00:00Z", "statistics": {"trackFileCount": 1}}]
            """;
        _app.Arr.Respond = (path, _) => _down ? throw new HttpRequestException($"http://secret:1 refused {_dir}") : Task.FromResult(path.Split('?')[0] switch
        {
            "series" => Json($"[{show}]"),
            "series/7" => Json(show),
            "episode" => Json(episodes),
            "episode/7" => Json("""{"id": 7, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 1, "title": "Dark one", "hasFile": true, "episodeFileId": 7}"""),
            "episodefile" => Json($$"""[{"id": 7, "seriesId": 7, "seasonNumber": 1, "size": 5, "path": {{File("gone.mkv")}}}]"""),
            "episodefile/7" => Json($$"""{"id": 7, "seriesId": 7, "seasonNumber": 1, "size": 5, "path": {{File("gone.mkv")}}}"""),
            "movie" => Json($"[{Movie(7, "Dark City", "gone.mkv")}, {Movie(8, "Dark Waters", null)}, {Movie(9, "Dark Star", "broken.mkv")}]"),
            "movie/7" => Json(Movie(7, "Dark City", "gone.mkv")),
            "movie/9" => Json(Movie(9, "Dark Star", "broken.mkv")),
            "moviefile/7" => Json($$"""{"id": 7, "movieId": 7, "size": 5, "path": {{File("gone.mkv")}}}"""),
            "artist" => Json("""[{"id": 7, "artistName": "Dark band", "foreignArtistId": "b-7", "statistics": {"trackFileCount": 1}}, {"id": 8, "artistName": "Dark nobody", "foreignArtistId": "b-8"}]"""),
            "album" => Json(albums),
            "artist/7" => Json("""{"id": 7, "artistName": "Dark band", "overview": "Four.", "images": [{"coverType": "poster", "url": "/MediaCover/7/poster.jpg?lastWrite=1"}]}"""),
            "album/7" => Json("""{"id": 7, "title": "Dark album", "artist": {"artistName": "Dark band"}}"""),
            "track" => Json(path == "track?artistId=8" ? "[]" : tracks),
            "trackfile" => Json(path == "trackfile?albumId=8" ? "[]" : $$"""[{"id": 7, "artistId": 7, "albumId": 7, "size": 5, "path": {{File("gone.flac")}}}]"""),
            "trackfile/7" => Json($$"""{"id": 7, "path": {{File("gone.flac")}}}"""),
            _ => Status(HttpStatusCode.NotFound),
        });
        _admin = _app.Api();
        foreach (var app in new[] { "sonarr", "radarr", "lidarr" })
        {
            using var r = await _admin.PostAsJsonAsync($"/api/apps/{app}/instances", new { api_url = $"http://secret-{app}:8989", api_key = "0123456789abcdef0123456789abcdef" });
            Assert.Equal(HttpStatusCode.Created, r.StatusCode);
            _ids[app] = (string)(await r.Content.ReadFromJsonAsync<JsonNode>())!["id"]!;
        }
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.Users.Add(new() { Username = "guest", Role = UserRole.User, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        _user = _app.Api(signIn: false);
        (await _user.PostAsJsonAsync("/api/auth/login", new { username = "guest", password = TestApp.Password })).EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_dir, recursive: true);
    }

    private static async Task<(HttpStatusCode Status, string Headers, string Text)> Ask(HttpClient client, string method, string url, object? body = null)
    {
        using var r = await client.SendAsync(new(new(method), url) { Content = method == "GET" ? null : JsonContent.Create(body ?? new { }) });
        return (r.StatusCode, Uri.UnescapeDataString(string.Join('\n', r.Headers.SelectMany(h => h.Value))), await r.Content.ReadAsStringAsync());
    }

    private static readonly object Body = new { title = "Dark song", artist = "Dark band", position = 1, duration = 100, name = "List", watched = true, movie_id = 7, series_id = 7 };

    [Fact]
    public async Task Nothing_a_user_receives_names_an_address_or_a_folder()
    {
        (await _user.PutAsJsonAsync($"/api/instances/{_ids["lidarr"]}/likes/7", Body)).EnsureSuccessStatusCode(); // so the songs lists hold something
        // the account's own endpoints have nothing of the *arrs, and would end the session
        var calls = UserAccess.OpenToUsers.Where(n => !n.Contains("/api/user") && !n.StartsWith("DELETE")).SelectMany(name => _ids.Values.Select(id =>
        {
            var (method, url) = (name.Split(' ')[0], name.Split(' ')[1]);
            url = Regex.Replace(url.Replace("{id}", id).Replace("{**path}", "7/poster.jpg").Replace("{session}", Guid.NewGuid().ToString()), @"\{[^}]+\}", "7");
            return (Method: method, Url: url + (url == "/api/search" ? "?q=dark" : "?series_id=7&language=en"));
        })).Distinct().ToList();
        var answered = 0;
        foreach (var down in new[] { false, true })
        {
            _down = down;
            foreach (var (method, url) in calls)
                foreach (var refresh in method == "GET" ? new[] { "", "&refresh=true" } : [""]) // cached, and asked of the *arr
                {
                    var (status, headers, text) = await Ask(_user, method, url + refresh, Body);
                    if (status == HttpStatusCode.OK) answered++;
                    text = $"{headers}\n{text}";
                    Assert.False(text.Contains("secret", StringComparison.OrdinalIgnoreCase) || text.Contains("http://"), $"{method} {url}{refresh} ({status}): {text}");
                }
        }
        Assert.True(answered > 40, $"only {answered} answers held anything");
    }

    [Fact]
    public async Task Admins_keep_the_full_messages_and_details()
    {
        var (sonarr, radarr, lidarr) = ($"/api/instances/{_ids["sonarr"]}", $"/api/instances/{_ids["radarr"]}", $"/api/instances/{_ids["lidarr"]}");
        foreach (var (method, url) in new[]
        {
            ("POST", $"{radarr}/watch/7"), ("POST", $"{radarr}/watch/9"), ("POST", $"{sonarr}/watch/7"), ("GET", $"{radarr}/videofiles/7/download"),
            ("GET", $"{lidarr}/trackfiles/7/stream"), ("GET", $"{lidarr}/albums/7/download"),
        })
        {
            var (admin, user) = (await Ask(_admin, method, url), await Ask(_user, method, url));
            Assert.Equal(admin.Status, user.Status);
            Assert.Contains("rnh-secret-", admin.Text);
            Assert.Contains("The server can't", JsonNode.Parse(user.Text)!["error"]!.GetValue<string>());
        }

        var (full, plain) = (await _admin.GetFromJsonAsync<JsonNode>($"{radarr}/movies/7"), await _user.GetFromJsonAsync<JsonNode>($"{radarr}/movies/7"));
        Assert.Equal(("http://secret-radarr:8989/movie/m7", 1), ((string)full!["link"]!, full["files"]!.AsArray().Count));
        Assert.Equal((null, null, 7, "Dark City"), (plain!["link"], plain["files"], (int)plain["movie_file_id"]!, (string)plain["title"]!));
        Assert.NotNull((await _admin.GetFromJsonAsync<JsonNode>($"{sonarr}/series/7"))!["path"]);
    }

    [Fact]
    public async Task Search_gives_a_user_only_what_can_be_played()
    {
        async Task<List<JsonNode>> Search(HttpClient client, string q = "dark") => [.. (await client.GetFromJsonAsync<JsonArray>($"/api/search?q={q}"))!.Select(h => h!)];
        var (all, playable) = (await Search(_admin), await Search(_user));
        Assert.Equal("Dark Waters", (string)(await Search(_admin, "dark waters"))[0]["title"]!);
        Assert.Empty(await Search(_user, "dark waters"));
        Assert.All(all, h => Assert.NotNull(h["link"]));
        Assert.Equal(["Dark", "Dark City", "Dark Star", "Dark album", "Dark band", "Dark later", "Dark one", "Dark song"], playable.Select(h => (string)h["title"]!).Order(StringComparer.Ordinal));
        Assert.All(playable, h => Assert.Null(h["link"]));

        using (var r = await _admin.PutAsJsonAsync($"/api/instances/{_ids["radarr"]}", new { enabled = false })) r.EnsureSuccessStatusCode();
        Assert.Empty(await Search(_user, "dark star")); // My Media leaves a disabled one out too
        Assert.NotEmpty(await Search(_admin, "dark star"));
    }

    [Fact]
    public async Task Sources_are_the_enabled_libraries()
    {
        using (var r = await _admin.PutAsJsonAsync($"/api/instances/{_ids["radarr"]}", new { enabled = false })) r.EnsureSuccessStatusCode();
        var sources = (await _user.GetFromJsonAsync<JsonArray>("/api/media/sources"))!;
        Assert.Equal([("sonarr", _ids["sonarr"]), ("lidarr", _ids["lidarr"])], sources.Select(s => ((string)s!["app"]!, (string)s["instance_id"]!)));
        Assert.Equal(["app", "instance_id", "name", "primary"], sources[0]!.AsObject().Select(p => p.Key).Order());
    }

    [Fact]
    public async Task Music_holds_only_what_is_downloaded()
    {
        var lidarr = _ids["lidarr"];
        var artists = (await _user.GetFromJsonAsync<JsonNode>("/api/media/artists"))!;
        Assert.Equal(("Dark band", 1, lidarr), ((string)Assert.Single(artists["artists"]!.AsArray())!["name"]!, (int)artists["artists"]![0]!["songs"]!, (string)artists["artists"]![0]!["instance_id"]!));
        Assert.Empty(artists["unreachable"]!.AsArray());

        var artist = (await _user.GetFromJsonAsync<JsonNode>($"/api/media/{lidarr}/artists/7"))!;
        Assert.Equal(("Dark band", "Four.", $"/api/instances/{lidarr}/cover/7/poster.jpg"), ((string)artist["name"]!, (string)artist["overview"]!, (string)artist["poster"]!));
        Assert.Equal(["Dark later", "Dark album"], artist["albums"]!.AsArray().Select(a => (string)a!["title"]!)); // newest first, the missing one left out

        var album = (await _user.GetFromJsonAsync<JsonNode>($"/api/media/{lidarr}/albums/7"))!;
        Assert.Equal(("Dark album", "Dark band", 7), ((string)album["title"]!, (string)album["artist"]!, (int)album["artist_id"]!));
        Assert.Equal((7, 7), ((int)Assert.Single(album["songs"]!.AsArray())!["id"]!, (int)album["songs"]![0]!["file_id"]!));

        Assert.Equal(HttpStatusCode.NotFound, (await Ask(_user, "GET", $"/api/media/{_ids["radarr"]}/artists/7")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Ask(_user, "GET", $"/api/media/{lidarr}/albums/8")).Status);
        _down = true;
        artists = (await _user.GetFromJsonAsync<JsonNode>("/api/media/artists?refresh=true"))!;
        Assert.Single(artists["artists"]!.AsArray()); // as they were
        Assert.Single(artists["unreachable"]!.AsArray());
    }

    [Fact]
    public async Task A_user_sees_lyrics_but_does_not_change_them()
    {
        var url = $"/api/instances/{_ids["lidarr"]}/lyrics/7";
        async Task<string> Look(HttpClient client, object body) => (string)JsonNode.Parse((await Ask(client, "POST", $"{url}/lookup", body)).Text)!["text"]!;
        var arr = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path.StartsWith("/api/get?") ? Task.FromResult(Json("""{"duration": 200, "plainLyrics": "Found"}""")) : arr(path, ct);
        var song = new { title = "Dark song", artist = "Dark band", duration = 200 };
        Assert.Equal("Found", await Look(_user, song));

        Assert.Equal(HttpStatusCode.Forbidden, (await Ask(_user, "POST", $"{url}/lookup", new { song.title, song.artist, song.duration, replace = true })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Ask(_user, "PUT", url, new { text = "Mine" })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Ask(_user, "DELETE", url)).Status);

        (await _admin.DeleteAsync(url)).EnsureSuccessStatusCode();
        var force = new { song.title, song.artist, song.duration, force = true };
        Assert.Equal("", await Look(_user, force)); // removed by an admin: stays so
        Assert.Equal("Found", await Look(_admin, force));
    }
}
