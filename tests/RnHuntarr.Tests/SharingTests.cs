using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>Sharing with chosen accounts (MEDIA-91), how accounts look (USERS-44), covers (QUEUE-28), moments (WATCH-65), history from elsewhere (MEDIA-90) and listening together (PLAY-47).</summary>
public sealed class SharingTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private HttpClient _admin = null!, _anna = null!, _kid = null!;
    private Guid _radarr, _sonarr, _lidarr;
    private int _annaId, _kidId;

    public async Task InitializeAsync()
    {
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
        {
            "movie" => Json("""[{"id": 1, "title": "Alien", "year": 1979, "tmdbId": 348, "certification": "R", "hasFile": true, "runtime": 117}, {"id": 2, "title": "Up", "year": 2009, "tmdbId": 14160, "certification": "PG", "hasFile": true}]"""),
            "series" => Json("""[{"id": 7, "title": "Bluey", "tvdbId": 353546, "certification": "TV-Y", "statistics": {"episodeFileCount": 2}}]"""),
            "episode" => Json("""[{"id": 71, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "episodeFileId": 1}, {"id": 72, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 2, "hasFile": true, "episodeFileId": 2}]"""),
            _ => Json("[]"),
        });
        _admin = _app.Api();
        (_radarr, _sonarr, _lidarr) = (await Create("radarr"), await Create("sonarr"), await Create("lidarr"));
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            foreach (var name in new[] { "anna", "kid" })
                db.Users.Add(new() { Username = name, Role = UserRole.User, MaxAge = name == "kid" ? 10 : null, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            (_annaId, _kidId) = (db.Users.Single(u => u.Username == "anna").Id, db.Users.Single(u => u.Username == "kid").Id);
        }
        (_anna, _kid) = (await SignIn("anna"), await SignIn("kid"));
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<Guid> Create(string app)
    {
        using var res = await _admin.PostAsJsonAsync($"/api/apps/{app}/instances", new { api_url = $"http://{app}:1", api_key = "0123456789abcdef0123456789abcdef" });
        return (await res.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
    }

    private async Task<HttpClient> SignIn(string username)
    {
        var client = _app.Api(signIn: false);
        (await client.PostAsJsonAsync("/api/auth/login", new { username, password = TestApp.Password })).EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<(HttpStatusCode Status, JsonNode? Body)> Send(HttpClient who, string method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(new(method), url) { Content = method == "GET" ? null : JsonContent.Create(body ?? new { }) };
        using var res = await who.SendAsync(request);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }
    private static async Task<int> Count(HttpClient who, string url) => (await Send(who, "GET", url)).Body!.AsArray().Count;
    private static List<int> Ids(JsonNode? of) => [.. of!.AsArray().Select(n => (int)n!)];

    [Fact]
    public async Task A_list_is_seen_only_by_those_it_is_shared_with()
    {
        const string lists = "/api/media/lists";
        var id = (long)(await Send(_admin, "POST", lists, new { name = "Two of us", shared = true, shared_with = new[] { _annaId, 9999 } })).Body!["id"]!;
        var list = $"{lists}/{id}";
        Assert.Equal((1, 0), (await Count(_anna, lists), await Count(_kid, lists)));
        Assert.Equal([_annaId], Ids((await Send(_admin, "GET", lists)).Body![0]!["shared_with"]));
        Assert.Null((await Send(_anna, "GET", lists)).Body![0]!["shared_with"]); // who else is the owner's to know
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), ((await Send(_anna, "PUT", $"/api/media/{_radarr}/lists/{id}/2")).Status, (await Send(_kid, "PUT", $"/api/media/{_radarr}/lists/{id}/2")).Status));

        Assert.Equal(HttpStatusCode.NoContent, (await Send(_admin, "PUT", list, new { name = "Two", shared = true })).Status); // an older page: as it was
        Assert.Equal((1, 0), (await Count(_anna, lists), await Count(_kid, lists)));
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_admin, "PUT", list, new { name = "Two", shared = true, shared_with = new[] { 9999 } })).Status); // nobody left must not become everyone
        Assert.Equal(0, await Count(_kid, lists));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_admin, "PUT", list, new { name = "Two", shared = true, shared_with = Array.Empty<int>() })).Status);
        Assert.Equal((1, 1), (await Count(_anna, lists), await Count(_kid, lists)));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_admin, "PUT", list, new { name = "Two", shared = false, shared_with = new[] { _annaId } })).Status);
        Assert.Equal((0, 0), (await Count(_anna, lists), await Count(_kid, lists)));
    }

    [Fact]
    public async Task A_playlist_is_shared_with_chosen_accounts_and_has_a_cover()
    {
        const string queues = "/api/saved-queues";
        object Song(int file, int album) => new { instance_id = _lidarr, track_file_id = file, track_id = file, artist_id = 5, album_id = album, title = $"Song {file}", artist = "ABBA", album = $"Album {album}" };
        var tracks = new[] { Song(1, 51), Song(2, 51), Song(3, 52), Song(4, 53), Song(5, 54), Song(6, 55) };
        var (status, made) = await Send(_admin, "POST", queues, new { name = "Drive", tracks, shared = true, shared_with = new[] { _annaId } });
        Assert.True(status is HttpStatusCode.OK or HttpStatusCode.Created, made?.ToJsonString());
        var one = $"{queues}/{made!["id"]}";
        Assert.Equal((1, 0), (await Count(_anna, queues), await Count(_kid, queues)));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NotFound), ((await Send(_anna, "GET", one)).Status, (await Send(_kid, "GET", one)).Status));

        async Task<List<string>> Covers() => [.. (await Send(_admin, "GET", queues)).Body![0]!["covers"]!.AsArray().Select(c => (string)c!)];
        string Of(int album) => $"/api/instances/{_lidarr}/cover/Albums/{album}/cover.jpg";
        Assert.Equal([Of(51), Of(52), Of(53), Of(54)], await Covers()); // each album once
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_kid, "PUT", $"{one}/cover", new { instance_id = _lidarr, album_id = 53 })).Status);
        Assert.True((await Send(_admin, "PUT", $"{one}/cover", new { instance_id = _lidarr, album_id = 53 })).Status is HttpStatusCode.OK or HttpStatusCode.NoContent);
        Assert.Equal([Of(53)], await Covers());
        Assert.Equal(53, (int)(await Send(_admin, "GET", one)).Body!["cover"]!["album_id"]!);
        Assert.True((await Send(_admin, "PUT", $"{one}/cover", new { instance_id = (Guid?)null, album_id = (int?)null })).Status is HttpStatusCode.OK or HttpStatusCode.NoContent);
        Assert.Equal(4, (await Covers()).Count);
    }

    [Fact]
    public async Task An_account_picks_its_colour_and_picture()
    {
        Assert.True((await Send(_anna, "PUT", "/api/user/look", new { colour = "teal", icon = "fox" })).Status is HttpStatusCode.OK or HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "PUT", "/api/user/look", new { colour = "red;}", icon = "" })).Status);
        var anna = (await Send(_kid, "GET", "/api/accounts")).Body!.AsArray().Single(a => (string)a!["username"]! == "anna")!;
        Assert.Equal(("teal", "fox"), ((string)anna["colour"]!, (string)anna["icon"]!));
        Assert.Equal(["colour", "icon", "id", "username"], anna.AsObject().Select(p => p.Key).Order()); // nothing else about anyone
    }

    [Fact]
    public async Task A_moment_is_kept_of_what_plays_and_is_ones_own()
    {
        const string moments = "/api/media/moments";
        var body = new { instance_id = _radarr, item_id = 1, position = 61.5, note = " The table scene " };
        Assert.Equal(HttpStatusCode.Conflict, (await Send(_anna, "POST", moments, body)).Status);
        _app.Services.GetRequiredService<WatchSessions>().Opened(_annaId, _radarr, 1, "Alien");
        Assert.Equal(HttpStatusCode.Conflict, (await Send(_kid, "POST", moments, body)).Status); // plays nothing
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "POST", moments, body with { note = new string('x', 201) })).Status);
        var id = (long)(await Send(_anna, "POST", moments, body)).Body!["id"]!;
        var kept = Assert.Single((await Send(_anna, "GET", moments)).Body!.AsArray())!;
        Assert.Equal(("Alien", "The table scene", 61.5, "radarr"), ((string)kept["title"]!, (string)kept["note"]!, (double)kept["position"]!, (string)kept["app"]!));
        Assert.Equal((0, HttpStatusCode.NotFound), (await Count(_admin, moments), (await Send(_admin, "DELETE", $"{moments}/{id}")).Status));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.BadRequest), ((await Send(_admin, "PUT", $"{moments}/{id}", new { note = "Mine" })).Status, (await Send(_anna, "PUT", $"{moments}/{id}", new { note = new string('x', 201) })).Status));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", $"{moments}/{id}", new { note = " Dinner " })).Status);
        Assert.Equal("Dinner", (string)(await Send(_anna, "GET", moments)).Body![0]!["note"]!);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "DELETE", $"{moments}/{id}")).Status);
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NoContent), ((await Send(_admin, "POST", $"{moments}/{id}/restore")).Status, (await Send(_anna, "POST", $"{moments}/{id}/restore")).Status));
        Assert.Equal(1, await Count(_anna, moments));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_admin, "DELETE", $"/api/users/{_annaId}")).Status);
        using var scope = _app.Services.CreateScope();
        Assert.Empty(scope.ServiceProvider.GetRequiredService<HuntarrDb>().SavedMoments); // goes with the account
    }

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var to = new MemoryStream();
        using (var zip = new ZipArchive(to, ZipArchiveMode.Create))
            foreach (var (name, text) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        return to.ToArray();
    }

    [Fact]
    public void Exports_are_read_by_what_is_in_them()
    {
        var utc = TimeZoneInfo.Utc;
        var letterboxd = HistoryFile.Read(Zip(
            ("diary.csv", "Date,Name,Year,Letterboxd URI,Rating,Rewatch,Tags,Watched Date\r\n2024-02-03,\"Me, \"\"You\"\"\",2012,https://x,4,,,2024-02-01\r\n"),
            ("watched.csv", "Date,Name,Year,Letterboxd URI\n2024-02-03,\"Me, \"\"You\"\"\",2012,https://x\n2023-05-06,Up,2009,https://y"),
            ("watchlist.csv", "Date,Name,Year,Letterboxd URI\n2023-05-06,Alien,1979,https://z"),
            ("deleted/diary.csv", "Date,Name,Year,Letterboxd URI,Rating,Rewatch,Tags,Watched Date\n2024-02-03,Coco,2017,https://x,4,,,2024-02-01")), "export.zip", utc);
        Assert.Equal([("Me, \"You\"", 2012, new DateTime(2024, 2, 1, 12, 0, 0)), ("Up", 2009, new DateTime(2023, 5, 6, 12, 0, 0))], letterboxd.Watched.Select(w => (w.Title, w.Year, w.At)));

        var trakt = HistoryFile.Read(Encoding.UTF8.GetBytes("""
            [{"watched_at": "2024-01-02T20:00:00.000Z", "type": "movie", "movie": {"title": "Up", "year": 2009, "ids": {"tmdb": 14160}}},
             {"last_watched_at": "2024-01-03T20:00:00Z", "show": {"title": "Bluey", "ids": {"tvdb": 353546}}, "seasons": [{"number": 1, "episodes": [{"number": 2, "last_watched_at": "2024-01-03T20:00:00Z"}]}]},
             {"rated_at": "2024-01-02T20:00:00Z", "rating": 8, "movie": {"title": "Alien", "ids": {"tmdb": 348}}}, 5, {"movie": 3}]
            """), "history.json", utc);
        Assert.Equal([("Up", 14160, null, null, 0), ("Bluey", null, 353546, 1, 2)], trakt.Watched.Select(w => (w.Title, w.TmdbId, w.TvdbId, w.Season, w.Episode)));
        Assert.Equal((new DateTime(2024, 1, 2, 20, 0, 0), DateTimeKind.Utc), (trakt.Watched[0].At, trakt.Watched[0].At.Kind));

        foreach (var bad in new byte[][] { [], "hello"u8.ToArray(), "PK broken"u8.ToArray(), "[{"u8.ToArray() }) Assert.Throws<FormatException>(() => HistoryFile.Read(bad, "x", utc));
        Assert.Equal([new(false, "Alien", 1979, null, null)], letterboxd.Wanted); // MEDIA-96
        Assert.Single(HistoryFile.Read("Date,Name,Year\n2023-05-06,Alien,1979"u8.ToArray(), "watchlist.csv", utc).Wanted);
    }

    [Fact]
    public async Task History_from_elsewhere_is_shown_first_and_then_kept_once()
    {
        var file = Encoding.UTF8.GetBytes("""
            [{"watched_at": "2024-01-02T20:00:00Z", "movie": {"title": "Alien", "year": 1979, "ids": {"tmdb": 348}}}, {"watched_at": "2024-01-02T20:00:00Z", "movie": {"title": "Up", "year": 2009, "ids": {"tmdb": 14160}}},
             {"watched_at": "2023-01-02T20:00:00Z", "movie": {"title": "Up", "year": 2009, "ids": {"tmdb": 14160}}}, {"watched_at": "2024-01-02T20:00:00Z", "movie": {"title": "Gone", "year": 1999, "ids": {"tmdb": 5}}},
             {"watched_at": "2024-01-04T20:00:00Z", "show": {"title": "Bluey", "ids": {"tvdb": 353546}}, "episode": {"season": 1, "number": 2}}]
            """);
        async Task<(int, int, int, string)> Import(HttpClient who, bool save)
        {
            using var res = await who.PostAsync($"/api/media/history/import?name=history.json&save={(save ? "true" : "false")}", new ByteArrayContent(file));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var r = (await res.Content.ReadFromJsonAsync<JsonNode>())!;
            return ((int)r["movies"]!, (int)r["episodes"]!, (int)r["new"]!, string.Join(", ", r["missing"]!.AsArray()));
        }
        async Task<int> Total(HttpClient who) => (int)(await Send(who, "GET", "/api/media/history")).Body!["total"]!;
        Assert.Equal((2, 1, 3, "Gone (1999)"), await Import(_anna, save: false));
        Assert.Equal(0, await Total(_anna));
        await Import(_anna, save: true);
        var total = await Total(_anna);
        Assert.Equal(4, total); // Up twice
        Assert.Equal((2, 1, 0, "Gone (1999)"), await Import(_anna, save: true));
        Assert.Equal((total, 0), (await Total(_anna), await Total(_admin)));
        Assert.Equal((1, 1, 2, "Alien (1979), Gone (1999)"), await Import(_kid, save: false)); // over the age limit is as if it isn't here
        using var bad = await _anna.PostAsync("/api/media/history/import?name=x", new ByteArrayContent("hello"u8.ToArray()));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Listeners_share_one_queue_and_the_first_change_wins()
    {
        object Song(string key, int file, Guid? of = null) => new { key, instance_id = of ?? _lidarr, track_file_id = file, track_id = file, artist_id = 5, album_id = 51, title = $"Song {key}", artist = "ABBA", album = "Arrival" };
        const string rooms = "/api/listen-together";
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_admin, "POST", rooms, new { songs = new[] { Song("a", 1, _radarr) } })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_admin, "POST", rooms, new { songs = new[] { Song("a", 1), Song("a", 2) } })).Status);
        var (_, room) = await Send(_admin, "POST", rooms, new { songs = new[] { Song("a", 1), Song("b", 2) }, index = 0, position = 10, paused = true });
        var path = $"{rooms}/{room!["code"]}";
        Assert.Equal(0, await Count(_anna, rooms)); // nobody is in it yet

        async Task<(StreamReader, HttpResponseMessage)> Listen(HttpClient client)
        {
            var res = await client.GetAsync($"{path}/events", HttpCompletionOption.ResponseHeadersRead);
            res.EnsureSuccessStatusCode();
            return (new(await res.Content.ReadAsStreamAsync()), res);
        }
        async Task<JsonNode> Until(StreamReader from, Func<JsonNode, bool> what)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (true)
                if ((await from.ReadLineAsync(limit.Token))?.Split("data: ") is ["", var json] && JsonNode.Parse(json)! is var e && what(e["state"]!)) return e;
        }
        static string Keys(JsonNode state) => string.Concat(state["songs"]!.AsArray().Select(s => (string)s!["key"]!));
        var (hers, annas) = await Listen(_anna);
        var first = await Until(hers, _ => true);
        Assert.Equal(("ab", 10), (Keys(first["state"]!), (double)first["state"]!["position"]!));
        var (mine, _) = await Listen(_admin);
        var (me, her) = ((Guid)(await Until(mine, s => s["members"]!.AsArray().Count == 2))["member"]!, (Guid)first["member"]!);
        var version = (long)first["state"]!["queue_version"]!;

        Assert.Equal(HttpStatusCode.OK, (await Send(_anna, "POST", path, new { member = her, queue_version = version, songs = new[] { Song("a", 1), Song("b", 2), Song("c", 3) }, index = 1, position = 0, paused = false })).Status);
        var heard = (await Until(mine, s => s["songs"] is not null))["state"]!;
        Assert.Equal(("abc", 1, false, "Song b"), (Keys(heard), (int)heard["index"]!, (bool)heard["paused"]!, (string)heard["title"]!));
        var (late, now) = await Send(_admin, "POST", path, new { member = me, queue_version = version, songs = new[] { Song("a", 1), Song("b", 2), Song("d", 4) }, index = 1, position = 0 });
        Assert.Equal((HttpStatusCode.Conflict, "abc"), (late, Keys(now!)));

        await Send(_admin, "POST", path, new { member = me, queue_version = version + 1, key = "a", paused = true, position = 99 }); // about the song before
        await Send(_admin, "POST", path, new { member = me, queue_version = version + 1, key = "b", paused = true, position = 42 });
        Assert.Equal(42, (double)(await Until(hers, s => (bool)s["paused"]! && (int)s["index"]! == 1))["state"]!["position"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_admin, "POST", path, new { member = Guid.NewGuid(), queue_version = version, key = "b" })).Status);
        Assert.Equal(1, await Count(_kid, rooms));
        annas.Dispose();
        await Until(mine, s => s["members"]!.AsArray().Count == 1);
    }

    [Fact]
    public async Task An_invitation_to_listen_leads_to_the_room()
    {
        var (_, room) = await Send(_admin, "POST", "/api/listen-together", new { songs = new[] { new { key = "a", instance_id = _lidarr, track_file_id = 1, title = "Waterloo", artist = "ABBA", album = "Waterloo" } } });
        Assert.True((await Send(_admin, "POST", $"/api/media/invite/listen/{room!["code"]}", new { users = new[] { _annaId } })).Status is HttpStatusCode.OK or HttpStatusCode.NoContent);
        var message = Assert.Single((await Send(_anna, "GET", "/api/messages")).Body!.AsArray())!;
        Assert.Equal(($"/media/listen?code={room["code"]}", User.FirstId), ((string)message["url"]!, (int)message["from"]!));
        Assert.Equal(0, await Count(_kid, "/api/messages"));
    }
}
