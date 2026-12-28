using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Cast;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>A PIN for an account (AUTH-15), guests who add songs (PLAY-51), lists as channels (MEDIA-100) and waking up to music (CAST-17).</summary>
public sealed class GuestsAndWakeUpsTests : IAsyncLifetime
{
    private sealed class Nobody : ICastFinder
    {
        public Task<List<CastDevice>> Find(CancellationToken ct) => Task.FromResult(new List<CastDevice>());
        public Task<List<IPEndPoint>> Listening(IEnumerable<IPAddress> at, CancellationToken ct) => Task.FromResult(new List<IPEndPoint>());
    }

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 28, 6, 0, 0, TimeSpan.Zero)); // a Monday
    private readonly string _song = Path.Combine(Path.GetTempPath(), $"rnh-{Guid.NewGuid():N}.mp3");
    private readonly FakeTv _tv = new();
    private readonly TestApp _app;
    private HttpClient _admin = null!, _anna = null!;
    private Guid _radarr, _sonarr, _lidarr;
    private readonly Dictionary<string, int> _ids = [];

    public GuestsAndWakeUpsTests()
    {
        File.WriteAllText(_song, "song");
        _clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        _app = new(s => s.AddSingleton<ICastFinder>(new Nobody()), clock: _clock);
    }

    public async Task InitializeAsync()
    {
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
        {
            "movie" => Json("""[{"id": 1, "title": "Alien", "year": 1979, "tmdbId": 348, "hasFile": true, "runtime": 117}]"""),
            "series" => Json("""[{"id": 7, "title": "Bluey", "tvdbId": 1, "runtime": 7, "statistics": {"episodeFileCount": 2}}, {"id": 8, "title": "Dark", "tvdbId": 2, "runtime": 50, "statistics": {"episodeFileCount": 2}}]"""),
            "episode" => Json(path.Contains("seriesId=7")
                ? """[{"id": 71, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "episodeFileId": 1}, {"id": 72, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 2, "hasFile": true, "episodeFileId": 2}]"""
                : """[{"id": 81, "seriesId": 8, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "episodeFileId": 3}, {"id": 82, "seriesId": 8, "seasonNumber": 1, "episodeNumber": 2, "hasFile": true, "episodeFileId": 4}, {"id": 80, "seriesId": 8, "seasonNumber": 0, "episodeNumber": 1, "hasFile": true, "episodeFileId": 5}]"""),
            "artist" => Json("""[{"id": 5, "artistName": "Portishead", "foreignArtistId": "p"}]"""),
            "artist/5" => Json("""{"id": 5, "artistName": "Portishead", "foreignArtistId": "p"}"""),
            "album" => Json("""[{"id": 51, "artistId": 5, "title": "Dummy", "foreignAlbumId": "d"}]"""),
            "album/51" => Json("""{"id": 51, "artistId": 5, "title": "Dummy", "foreignAlbumId": "d", "artist": {"id": 5, "artistName": "Portishead"}}"""),
            "track" => Json("""[{"id": 91, "title": "Roads", "hasFile": true, "trackFileId": 9, "albumId": 51, "artistId": 5}, {"id": 92, "title": "Glory Box", "hasFile": true, "trackFileId": 10, "albumId": 51, "artistId": 5}, {"id": 93, "title": "Roads (lost)", "hasFile": false, "trackFileId": 0, "albumId": 51, "artistId": 5}]"""),
            "trackfile/9" => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 9, path = _song }) },
            _ => Json("[]"),
        });
        _admin = _app.Api();
        (_radarr, _sonarr, _lidarr) = (await Create("radarr"), await Create("sonarr"), await Create("lidarr"));
        await Db(async db =>
        {
            db.Users.Add(new() { Username = "anna", Role = UserRole.User, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            foreach (var u in await db.Users.ToListAsync()) _ids[u.Username] = u.Id;
            await db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.CastDevices, _tv.Address).SetProperty(g => g.CastUrl, "http://192.168.1.5:9705"));
        });
        _anna = _app.Api(signIn: false);
        (await _anna.PostAsJsonAsync("/api/auth/login", new { username = "anna", password = TestApp.Password })).EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync() { await _app.DisposeAsync(); _tv.Dispose(); File.Delete(_song); }

    private async Task Db(Func<HuntarrDb, Task> what)
    {
        using var scope = _app.Services.CreateScope();
        await what(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }

    private async Task<Guid> Create(string app)
    {
        using var res = await _admin.PostAsJsonAsync($"/api/apps/{app}/instances", new { api_url = $"http://{app}:1", api_key = "0123456789abcdef0123456789abcdef" });
        return (await res.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
    }

    private static async Task<(HttpStatusCode Status, JsonNode? Body)> Send(HttpClient who, string method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(new(method), url) { Content = method == "GET" ? null : JsonContent.Create(body ?? new { }) };
        using var res = await who.SendAsync(request);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    private static async Task Until(Func<Task<bool>> so)
    {
        for (var i = 0; i < 200; i++, await Task.Delay(25)) if (await so()) return;
        throw new TimeoutException();
    }

    [Fact] // AUTH-15
    public async Task Switching_to_an_account_with_a_pin_takes_it_and_guessing_ends()
    {
        async Task<HttpStatusCode> Pin(string? pin, string password) => (await Send(_anna, "PUT", "/api/user/pin", new { pin, password })).Status;
        Assert.Equal(HttpStatusCode.BadRequest, await Pin("47a1", "wrong"));
        await Db(db => db.Users.Where(u => u.Username == "anna").ExecuteUpdateAsync(u => u.SetProperty(x => x.PinHash, RnHuntarr.Auth.HashPassword("4711")))); // signing in and PINs share a limit of 5 a minute

        // an admin's browser, where anna signs in too; back to the admin takes the password, to anna the PIN
        Assert.Equal(HttpStatusCode.OK, (await Send(_admin, "POST", "/api/auth/login?keep=true", new { username = "anna", password = TestApp.Password })).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(_admin, "POST", "/api/auth/login?keep=true", new { username = "tester", password = TestApp.Password })).Status);
        var other = (await Send(_admin, "GET", "/api/auth/accounts")).Body!.AsArray().Single()!;
        Assert.Equal(("anna", false, true), ((string)other["username"]!, (bool)other["password"]!, (bool)other["pin"]!));
        async Task<(HttpStatusCode, bool)> Switch(string? pin) => await Send(_admin, "POST", "/api/auth/switch", new { user_id = _ids["anna"], pin }) is var r ? (r.Status, r.Body?["pin_required"] is not null) : default;
        Assert.Equal((HttpStatusCode.Forbidden, true), await Switch(null));
        for (var i = 1; i < RnHuntarr.Accounts.MostTries; i++) Assert.Equal((HttpStatusCode.Forbidden, true), await Switch("0000"));
        Assert.Equal((HttpStatusCode.Forbidden, false), await Switch("0000"));
        Assert.Equal((HttpStatusCode.NotFound, false), await Switch("4711")); // it isn't signed in here any more
        Assert.Empty((await Send(_admin, "GET", "/api/auth/accounts")).Body!.AsArray());
    }

    [Fact] // AUTH-15
    public async Task The_right_pin_switches()
    {
        await Send(_admin, "POST", "/api/auth/login?keep=true", new { username = "anna", password = TestApp.Password });
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_admin, "PUT", "/api/user/pin", new { pin = "4711", password = TestApp.Password })).Status);
        Assert.True((bool)(await Send(_admin, "GET", "/api/user/pin")).Body!["set"]!);
        await Send(_admin, "POST", "/api/auth/login?keep=true", new { username = "tester", password = TestApp.Password });
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(_admin, "POST", "/api/auth/switch", new { user_id = _ids["anna"], pin = "1111" })).Status);
        Assert.True((await Send(_admin, "POST", "/api/auth/switch", new { user_id = _ids["anna"], pin = "4711" })).Status is HttpStatusCode.OK or HttpStatusCode.NoContent);
        Assert.Equal("anna", (string)(await Send(_admin, "GET", "/api/auth/mode")).Body!["username"]!);
    }

    [Fact] // PLAY-51
    public async Task Guests_add_songs_without_an_account_and_reach_nothing_else()
    {
        var guest = _app.Api(signIn: false);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(guest, "POST", "/api/guest", new { code = "" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_anna, "POST", "/api/guests/take", new { after = 0 })).Status);
        var made = (await Send(_anna, "POST", "/api/guests", new { origin = "http://192.168.1.5:9705" })).Body!;
        Assert.StartsWith("data:image/png", (string)made["qr_code"]!);
        Assert.Null((await Send(_anna, "POST", "/api/guests", new { origin = "http://localhost:9705" })).Body!["qr_code"]);
        var code = ((string)made["url"]!).Split('#')[1];
        Assert.False((bool)(await Send(guest, "POST", "/api/guest", new { code })).Body!["here"]!);

        JsonArray found = [];
        await Until(async () => (found = (await Send(guest, "POST", "/api/guest/songs", new { code, q = "roads" })).Body!["songs"]!.AsArray()).Count > 0);
        Assert.Equal("Roads", (string)found.Single()!["title"]!); // not the one without a file
        Assert.Equal(["album", "artist", "instance_id", "title", "track_id"], found[0]!.AsObject().Select(p => p.Key).Order());
        async Task<HttpStatusCode> Add(int track, string? name = null) => (await Send(guest, "POST", "/api/guest/add", new { code, instance_id = _lidarr, track_id = track, name })).Status;
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.Conflict, HttpStatusCode.NotFound), (await Add(91, " Sam "), await Add(91), await Add(93)));

        async Task<JsonArray> Take(long after) => (await Send(_anna, "POST", "/api/guests/take", new { after, title = "Wandering Star", artist = "Portishead", next = new[] { "Numb" } })).Body!["songs"]!.AsArray();
        var song = (await Take(0)).Single()!;
        Assert.Equal((1, "Sam", 9, "Dummy"), ((int)song["id"]!, (string)song["by"]!, (int)song["song"]!["track_file_id"]!, (string)song["song"]!["album"]!));
        Assert.Single(await Take(0)); // an answer that got lost
        Assert.Empty(await Take(1));
        Assert.Equal(1, (long)(await Send(_anna, "POST", "/api/guests", new { origin = "http://192.168.1.5:9705" })).Body!["taken"]!);
        var view = (await Send(guest, "POST", "/api/guest", new { code })).Body!;
        Assert.Equal((true, "anna", "Wandering Star", "Numb"), ((bool)view["here"]!, (string)view["host"]!, (string)view["title"]!, (string)view["next"]![0]!));

        foreach (var url in new[] { "/api/songs?q=roads", "/api/guests", "/api/wake-ups", $"/api/instances/{_lidarr}/trackfiles/9/stream" }) Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(url)).StatusCode);
        _clock.Advance(RnHuntarr.Watch.Guests.Again);
        Assert.Equal(HttpStatusCode.NoContent, await Add(91));
        await Send(_anna, "DELETE", "/api/guests");
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), ((await Send(guest, "POST", "/api/guest", new { code })).Status, await Add(92)));
        code = ((string)(await Send(_anna, "POST", "/api/guests", new { origin = "http://192.168.1.5:9705" })).Body!["url"]!).Split('#')[1];
        _clock.Advance(RnHuntarr.Watch.Guests.Lasts);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(guest, "POST", "/api/guest", new { code })).Status);
    }

    [Fact] // MEDIA-100
    public async Task A_channel_goes_from_one_show_to_another()
    {
        var id = (long)(await Send(_anna, "POST", "/api/media/lists", new { name = "Evening", shared = false, mix = "order" })).Body!["id"]!;
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "POST", "/api/media/lists", new { name = "Odd", shared = false, mix = "backwards" })).Status);
        foreach (var show in new[] { 7, 8 }) await Send(_anna, "PUT", $"/api/media/{_sonarr}/lists/{id}/{show}");
        await Send(_anna, "PUT", $"/api/media/{_radarr}/lists/{id}/1");
        await Send(_anna, "PUT", $"/api/media/{_sonarr}/watched", new { series_id = 7, episode_id = 71, watched = true });
        async Task<HashSet<int>> After(Guid instance, int item)
        {
            var all = new HashSet<int>();
            for (var i = 0; i < 60; i++)
            {
                var next = (await Send(_anna, "GET", $"/api/media/lists/{id}/next?instance_id={instance}&item_id={item}")).Body!;
                Assert.True((bool)next["mixed"]!);
                all.Add((int)next["item_id"]!);
            }
            return all;
        }
        Assert.Equal([1, 72], (await After(_sonarr, 8)).Order()); // where anna is in the other show, or the movie
        Assert.Equal([72, 81], (await After(_radarr, 1)).Order());
        await Send(_anna, "PUT", $"/api/media/lists/{id}", new { name = "Evening", shared = false }); // says nothing about it: stays
        Assert.Equal("order", (string)(await Send(_anna, "GET", "/api/media/lists")).Body![0]!["mix"]!);
        await Send(_anna, "PUT", $"/api/media/lists/{id}", new { name = "Evening", shared = false, mix = "random" });
        Assert.Equal([71, 72, 81, 82], (await After(_radarr, 1)).Order()); // watched ones too, no specials
        await Send(_anna, "PUT", $"/api/media/lists/{id}", new { name = "Evening", shared = false, mix = "" });
        Assert.False((bool)(await Send(_anna, "GET", $"/api/media/lists/{id}/next")).Body!["mixed"]!);
    }

    [Theory] // CAST-17
    [InlineData("2026-12-28T06:59:59", null)]
    [InlineData("2026-12-28T07:00:00", "2026-12-28")]
    [InlineData("2026-12-28T07:04:59", "2026-12-28")]
    [InlineData("2026-12-28T07:05:00", null)] // too late
    [InlineData("2026-12-29T07:00:00", null)] // not on Tuesdays
    public void It_rings_on_its_days_and_not_much_later(string local, string? day) =>
        Assert.Equal(day, WakeUps.Due(new() { Enabled = true, At = new(7, 0), Days = 1 << (int)DayOfWeek.Monday }, DateTime.Parse(local))?.ToString("yyyy-MM-dd"));

    [Fact] // CAST-17
    public void Just_before_midnight_is_still_that_day()
    {
        var w = new WakeUp { Enabled = true, At = new(23, 58), Days = 1 << (int)DayOfWeek.Monday };
        var after = new DateTime(2026, 12, 29, 0, 1, 0);
        Assert.Equal(new DateOnly(2026, 12, 28), WakeUps.Due(w, after));
        w.Done = new(2026, 12, 28);
        Assert.Null(WakeUps.Due(w, after));
        Assert.Equal(new DateTime(2027, 1, 4, 23, 58, 0), WakeUps.Next(w, after));
    }

    [Fact] // CAST-18
    public async Task The_next_time_can_be_skipped_and_the_one_after_rings()
    {
        await _anna.GetAsync("/api/cast/devices");
        object Body(int days, int volume = 23) => new { playlist_id = 0, device = "tv-1", at = "07:00:00", days, volume, shuffle = false, enabled = true };
        var url = $"/api/wake-ups/{(long)(await Send(_anna, "POST", "/api/wake-ups", Body(127))).Body!["id"]!}";
        async Task<(string?, string?)> Next() { var w = (await Send(_anna, "GET", "/api/wake-ups")).Body!["list"]![0]!; return ((string?)w["skipped"], (string?)w["next"]); }
        Assert.Equal((null, "2026-12-28T07:00:00"), await Next());
        for (var i = 0; i < 2; i++) Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "POST", $"{url}/skip", new { skip = true })).Status); // pressed twice is still one
        Assert.Equal(("2026-12-28T07:00:00", "2026-12-29T07:00:00"), await Next());
        await Send(_anna, "PUT", url, Body(127, 40)); // louder, and still skipped
        Assert.Equal(("2026-12-28T07:00:00", "2026-12-29T07:00:00"), await Next());
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_admin, "POST", $"{url}/skip", new { skip = false })).Status);
        await Send(_anna, "POST", $"{url}/skip", new { skip = false });
        Assert.Equal((null, "2026-12-28T07:00:00"), await Next());
        await Send(_anna, "PUT", url, Body(0));
        Assert.Equal(HttpStatusCode.Conflict, (await Send(_anna, "POST", $"{url}/skip", new { skip = true })).Status); // once: turn it off

        var w = new WakeUp { Enabled = true, At = new(7, 0), Days = 127, Done = new(2026, 12, 28) };
        Assert.Null(WakeUps.Due(w, new(2026, 12, 28, 7, 0, 0)));
        Assert.Equal(new DateOnly(2026, 12, 29), WakeUps.Due(w, new(2026, 12, 29, 7, 0, 0)));
        Assert.Null(WakeUps.Skipped(w, new(2026, 12, 28, 7, 0, 0))); // it is behind us
    }

    [Fact] // CAST-17, LIKE-04
    public async Task Liked_songs_can_wake_you_up_and_disliked_ones_can_be_played()
    {
        await _anna.GetAsync("/api/cast/devices");
        var made = await Send(_anna, "POST", "/api/wake-ups", new { playlist_id = 0, device = "tv-1", at = "07:00:00", days = 127, volume = 23, shuffle = false, enabled = true });
        var url = $"/api/wake-ups/{(long)made.Body!["id"]!}/try";
        Assert.Equal("Liked songs", (string)(await Send(_anna, "GET", "/api/wake-ups")).Body!["list"]![0]!["playlist"]!);
        Assert.Contains("None of your liked songs", (string)(await Send(_anna, "POST", url)).Body!["error"]!);

        var song = new { artist_id = 5, album_id = 51, title = "Roads", artist = "Portishead", album = "Dummy" };
        await Send(_anna, "PUT", $"/api/instances/{_lidarr}/dislikes/91", song);
        var disliked = Assert.Single((await Send(_anna, "GET", "/api/dislikes/tracks")).Body!["tracks"]!.AsArray())!;
        Assert.True((string)disliked["title"]! == "Roads" && (int)disliked["track_file_id"]! > 0);
        await Send(_anna, "PUT", $"/api/instances/{_lidarr}/likes/91", song);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "POST", url)).Status);
        await Until(async () => (string?)(await Send(_anna, "GET", "/api/cast")).Body!.AsArray().LastOrDefault()?["song"]?["title"] == "Roads");
    }

    [Fact] // CAST-19
    public async Task An_album_can_wake_you_up()
    {
        await _anna.GetAsync("/api/cast/devices");
        object Body(Guid? instance, int album, long playlist = 0) => new { playlist_id = playlist, album_instance_id = instance, album_id = album, device = "tv-1", at = "07:00:00", days = 127, volume = 23, shuffle = false, enabled = true };
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "POST", "/api/wake-ups", Body(Guid.Parse($"{_radarr}"), 51))).Status); // no music there
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "POST", "/api/wake-ups", Body(Guid.Parse($"{_lidarr}"), -1))).Status);
        var url = $"/api/wake-ups/{(long)(await Send(_anna, "POST", "/api/wake-ups", Body(Guid.Parse($"{_lidarr}"), 51))).Body!["id"]!}";
        async Task<JsonNode> Mine() => (await Send(_anna, "GET", "/api/wake-ups")).Body!["list"]![0]!;
        var mine = await Mine();
        Assert.Equal(("Dummy by Portishead", 51), ((string)mine["playlist"]!, (int)mine["album_id"]!));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "POST", $"{url}/try")).Status);
        await Until(async () => (string?)(await Send(_anna, "GET", "/api/cast")).Body!.AsArray().LastOrDefault()?["song"]?["title"] == "Roads");
        await Send(_anna, "PUT", url, Body(null, 0)); // and back to a playlist
        Assert.Equal(("Liked songs", 0), ((string)(await Mine())["playlist"]!, (int)(await Mine())["album_id"]!));
    }

    [Fact] // CAST-17
    public async Task A_playlist_starts_by_itself_quietly_and_gets_louder()
    {
        var playlist = (long)(await Send(_anna, "POST", "/api/saved-queues", new { name = "Morning", tracks = new[] { new { instance_id = _lidarr, track_id = 91, artist_id = 5, album_id = 51, title = "Roads", artist = "Portishead", album = "Dummy" } } })).Body!["id"]!;
        await _anna.GetAsync("/api/cast/devices");
        object Body(string at, int days, string device = "tv-1", int volume = 23, bool enabled = true, long? list = null) => new { playlist_id = list ?? playlist, device, at, days, volume, shuffle = true, enabled };
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "POST", "/api/wake-ups", Body("07:00:00", 0, device: "10.0.0.1"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_admin, "POST", "/api/wake-ups", Body("07:00:00", 0))).Status); // not the admin's playlist
        var made = await Send(_anna, "POST", "/api/wake-ups", Body("07:00:00", 0));
        Assert.Equal(HttpStatusCode.OK, made.Status);
        var url = $"/api/wake-ups/{(long)made.Body!["id"]!}";
        async Task<JsonNode> Mine() => (await Send(_anna, "GET", "/api/wake-ups")).Body!["list"]![0]!;
        Assert.Equal(("Morning", "Lounge", "2026-12-28T07:00:00"), ((string)(await Mine())["playlist"]!, (string)(await Mine())["device_name"]!, (string)(await Mine())["next"]!));
        Assert.Empty((await Send(_admin, "GET", "/api/wake-ups")).Body!["list"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_admin, "DELETE", url)).Status);
        var before = (await Mine()).ToJsonString();
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "DELETE", url)).Status);
        Assert.Empty((await Send(_anna, "GET", "/api/wake-ups")).Body!["list"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_admin, "POST", $"{url}/restore")).Status); // not the admin's to bring back
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "POST", $"{url}/restore")).Status);
        Assert.Equal(before, (await Mine()).ToJsonString());

        var wake = _app.Services.GetRequiredService<WakeUps>();
        await wake.Look(default);
        Assert.Null(_tv.App);
        _clock.Advance(TimeSpan.FromHours(1));
        await Task.WhenAll(wake.Look(default), wake.Look(default));
        async Task<JsonNode?> Now() => (await Send(_anna, "GET", "/api/cast")).Body!.AsArray().LastOrDefault();
        await Until(async () => (string?)(await Now())?["state"] == "playing");
        Assert.Equal("Roads", (string)(await Now())!["song"]!["title"]!);
        Assert.StartsWith("http://192.168.1.5:9705/", _tv.Url);
        Assert.Equal((0.05, 1, false), (_tv.Volume, _tv.Heard.Count(h => (string?)h["type"] == "LOAD"), (bool)(await Mine())["enabled"]!)); // once: it is off now
        var loudest = 0.05;
        for (var i = 0; i < 400 && _tv.Volume < 0.229; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(10));
            await Task.Delay(15);
            Assert.InRange(_tv.Volume, loudest, 0.2301);
            loudest = _tv.Volume;
        }
        Assert.Equal(0.23, _tv.Volume, 3);

        // something plays there: it stays, and the account hears why
        Assert.Contains("plays something already", (string)(await Send(_anna, "POST", $"{url}/try")).Body!["error"]!);
        await Send(_anna, "DELETE", $"/api/saved-queues/{playlist}");
        Assert.Null((await Mine())["playlist"]);
        await Db(db => db.WakeUps.ExecuteUpdateAsync(w => w.SetProperty(x => x.Enabled, true).SetProperty(x => x.Done, (DateOnly?)null).SetProperty(x => x.At, new TimeOnly(_clock.GetUtcNow().Hour, _clock.GetUtcNow().Minute))));
        await wake.Look(default);
        var told = "";
        await Until(async () => { await Db(async db => told = await db.InboxMessages.Where(m => m.UserId == _ids["anna"] && m.Kind == "wake_ups").Select(m => m.Title + ": " + m.Body).FirstOrDefaultAsync() ?? ""); return told.Length > 0; });
        Assert.EndsWith("on Lounge: The playlist is gone.", told);
        // QUEUE-18: the same playlist again, though another has its name by now
        await Send(_anna, "POST", "/api/saved-queues", new { name = "Morning", tracks = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_admin, "POST", $"/api/saved-queues/{playlist}/restore")).Status);
        Assert.Equal("Morning (2)", (string)(await Send(_anna, "POST", $"/api/saved-queues/{playlist}/restore")).Body!["name"]!);
        Assert.Equal("Morning (2)", (string)(await Mine())["playlist"]!);
        Assert.Single((await Send(_anna, "GET", $"/api/saved-queues/{playlist}")).Body!["tracks"]!.AsArray());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_admin, "DELETE", $"/api/users/{_ids["anna"]}")).Status);
        await Db(async db => Assert.False(await db.WakeUps.AnyAsync()));
    }
}
