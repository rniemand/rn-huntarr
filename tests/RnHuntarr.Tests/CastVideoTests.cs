using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RnHuntarr.Cast;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>CAST-10..13: videos on a TV that go on by themselves, their tracks and sleep timer, and the remote a household shares.</summary>
public sealed class CastVideoTests : IAsyncLifetime
{
    private sealed class Nobody : ICastFinder
    {
        public Task<List<CastDevice>> Find(CancellationToken ct) => Task.FromResult(new List<CastDevice>());
        public Task<List<IPEndPoint>> Listening(IEnumerable<IPAddress> at, CancellationToken ct) => Task.FromResult(new List<IPEndPoint>());
    }
    /// <summary>Every file is a video of 1000 s with an intro, English and French sound, and English subtitles.</summary>
    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public override Task<MediaProbe> Probe(string path, CancellationToken ct) => Task.FromResult(new MediaProbe(1000, [new(0, "video", "h264", "yuv420p", Width: 1920, Height: 1080),
            new(1, "audio", "aac", Default: true, Language: "eng"), new(2, "audio", "aac", Language: "fre"), new(3, "subtitle", "subrip", Language: "eng"), new(4, "subtitle", "subrip", Language: "ger")])
            { Chapters = [new(0, 30, "Start"), new(30, 90, "Intro"), new(90, 1000, "Film")] });
        public override Task<string> WebVtt(string path, int stream, CancellationToken ct) => Task.FromResult("WEBVTT\n\n00:01.000 --> 00:02.000\nHello\n");
    }

    private readonly FakeTv _tv = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("rnh-castv").FullName;
    private readonly TestApp _app;
    private HttpClient _admin = null!, _anna = null!, _kid = null!;
    private Guid _sonarr, _radarr;

    public CastVideoTests() => _app = new(s => { s.AddSingleton<ICastFinder>(new Nobody()); s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(new FakeFfmpeg())); });

    public async Task InitializeAsync()
    {
        foreach (var n in Enumerable.Range(1, 6)) File.WriteAllText(Path.Combine(_dir, $"{n}.mp4"), "video");
        string At(int n) => System.Text.Json.JsonSerializer.Serialize(Path.Combine(_dir, $"{n}.mp4"));
        string Episode(int n) => $$"""{"id": {{70 + n}}, "seriesId": 7, "seasonNumber": 1, "episodeNumber": {{n}}, "title": "E{{n}}", "hasFile": true, "episodeFileId": {{n}}}""";
        const string Show = """{"id": 7, "title": "Bluey", "certification": "TV-MA", "images": [], "statistics": {"episodeFileCount": 5}}""";
        string film = $$"""{"id": 1, "title": "Up", "year": 2009, "certification": "PG", "hasFile": true, "movieFile": {"id": 6, "path": {{At(6)}} } }""";
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
        {
            "movie" => Json($"[{film}]"), "movie/1" => Json(film),
            "series" => Json($"[{Show}]"), "series/7" => Json(Show),
            "episode" => Json($"[{string.Join(',', Enumerable.Range(1, 5).Select(Episode))}]"),
            var p when p.StartsWith("episode/") => Json(Episode(int.Parse(p[8..]) - 70)),
            var p when p.StartsWith("episodefile/") => Json($$"""{"id": {{p[12..]}}, "seriesId": 7, "path": {{At(int.Parse(p[12..]))}} }"""),
            _ => Json("[]"),
        });
        _admin = _app.Api();
        async Task<Guid> Create(string app)
        {
            using var res = await _admin.PostAsJsonAsync($"/api/apps/{app}/instances", new { api_url = $"http://{app}:1", api_key = "0123456789abcdef0123456789abcdef" });
            return (await res.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
        }
        (_sonarr, _radarr) = (await Create("sonarr"), await Create("radarr"));
        await With(async db =>
        {
            await db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.CastDevices, _tv.Address));
            foreach (var name in new[] { "anna", "kid" }) db.Users.Add(new() { Username = name, Role = UserRole.User, MaxAge = name == "kid" ? 10 : null, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        async Task<HttpClient> SignIn(string username)
        {
            var client = _app.Api(signIn: false);
            (await client.PostAsJsonAsync("/api/auth/login", new { username, password = TestApp.Password })).EnsureSuccessStatusCode();
            return client;
        }
        (_anna, _kid) = (await SignIn("anna"), await SignIn("kid"));
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        _tv.Dispose();
        Directory.Delete(_dir, true);
    }

    private async Task<T> With<T>(Func<HuntarrDb, Task<T>> use)
    {
        using var scope = _app.Services.CreateScope();
        return await use(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }
    private static async Task<JsonNode> Read(HttpResponseMessage res) => (await res.Content.ReadFromJsonAsync<JsonNode>())!;
    private async Task<JsonNode> Play(HttpClient who, Guid instance, int item, object? wants = null, string? burnLanguage = null)
    {
        var made = await Read(await who.PostAsJsonAsync($"/api/instances/{instance}/watch/{item}", new { video = new[] { "h264" }, audio = new[] { "aac" }, tv = true, burn_language = burnLanguage }));
        var res = await who.PostAsJsonAsync("/api/cast", new { device = "tv-1", session = (string)made["session"]!, wants = wants ?? new { } });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await Read(res);
    }
    private static async Task<JsonNode?> Now(HttpClient who) => (await who.GetFromJsonAsync<JsonArray>("/api/cast"))!.LastOrDefault();
    /// <summary>Longer than the 10 s after which a place is first saved.</summary>
    private static async Task<JsonNode> Until(HttpClient who, Func<JsonNode, bool> so)
    {
        for (var i = 0; i < 500; i++, await Task.Delay(50)) if (await Now(who) is { } now && so(now)) return now;
        throw new TimeoutException($"Still: {await Now(who)}");
    }
    private Task<JsonNode> Plays(int item) => Until(_anna, n => (int?)n["video"]?["item_id"] == item && (string)n["state"]! == "playing");
    private Task<HttpResponseMessage> Do(HttpClient who, JsonNode cast, string what, double value = 0) => who.PostAsJsonAsync($"/api/cast/{cast["id"]}/{what}", new { value });

    [Fact] // CAST-14
    public async Task A_tv_somebody_may_be_watching_is_left_alone()
    {
        Task<HttpResponseMessage> Rule(HttpClient who, bool ask, string? from = null, string? until = null) => who.PutAsJsonAsync("/api/cast/rule", new { id = "tv-1", ask, from, until });
        async Task<HttpResponseMessage> Start(HttpClient who, bool over = false)
        {
            var made = await Read(await who.PostAsJsonAsync($"/api/instances/{_radarr}/watch/1", new { video = new[] { "h264" }, audio = new[] { "aac" }, tv = true }));
            return await who.PostAsJsonAsync("/api/cast", new { device = "tv-1", session = (string)made["session"]!, over });
        }
        async Task<JsonNode> Tv() => (await _anna.GetFromJsonAsync<JsonNode>("/api/cast/devices"))!["devices"]![0]!;
        string At(int hours) => DateTime.Now.AddHours(hours).ToString("HH:mm");

        Assert.Equal(HttpStatusCode.Forbidden, (await Rule(_anna, true)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Rule(_admin, false, "19:00")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Rule(_admin, false, "19:00", "19:00")).StatusCode);

        (await Rule(_admin, true)).EnsureSuccessStatusCode();
        using (var asked = await Start(_anna))
        {
            Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);
            Assert.NotNull((await Read(asked))["busy"]);
        }
        Assert.DoesNotContain(_tv.Heard, h => (string?)h["type"] == "LAUNCH");
        (await Start(_anna, over: true)).EnsureSuccessStatusCode();
        await Plays(1);

        (await Rule(_admin, false, At(-2), At(2))).EnsureSuccessStatusCode();
        Assert.Equal(At(2), (string)(await Tv())["closed"]!);
        (await Start(_anna)).EnsureSuccessStatusCode(); // it is hers already
        using (var refused = await Start(_admin, over: true))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            var said = await Read(refused);
            Assert.Null(said["busy"]); // nothing to insist on
            Assert.Contains(At(2), (string)said["error"]!);
        }

        // saving the settings keeps it
        var settings = await _admin.GetFromJsonAsync<JsonNode>("/api/settings/general");
        Assert.False(settings!.AsObject().ContainsKey("cast_rules"));
        (await _admin.PutAsJsonAsync("/api/settings/general", settings)).EnsureSuccessStatusCode();
        Assert.NotNull((string?)(await Tv())["closed"]);
        (await Rule(_admin, false, At(2), At(4))).EnsureSuccessStatusCode();
        Assert.Null((string?)(await Tv())["closed"]);
        (await Rule(_admin, false)).EnsureSuccessStatusCode();
        Assert.Equal("", await With(db => db.GeneralSettings.Select(g => g.CastRules).SingleAsync()));
    }

    [Fact] // WATCH-61
    public async Task The_timing_of_a_subtitle_is_kept_for_everyone_and_for_the_tv()
    {
        async Task<JsonNode> Open(HttpClient who) => await Read(await who.PostAsJsonAsync($"/api/instances/{_radarr}/watch/1", new { video = new[] { "h264" }, audio = new[] { "aac" } }));
        static double Late(JsonNode all, string key) => (double)all.AsArray().Single(t => (string)t!["key"]! == key)!["late"]!;
        Task<HttpResponseMessage> Set(JsonNode made, double seconds, string key = "s3") => _anna.PutAsJsonAsync($"/api/watch/{made["session"]}/subtitles/{key}/late", new { seconds });

        var made = await Open(_anna);
        Assert.Equal(0, Late(made["subtitles"]!, "s3"));
        (await Set(made, 1.5)).EnsureSuccessStatusCode();
        (await Set(made, -2.25)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await Set(made, 601)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Set(made, 1, "s9")).StatusCode);
        var other = await Open(_admin);
        Assert.Equal((-2.25, 0), (Late(other["subtitles"]!, "s3"), Late(other["subtitles"]!, "s4")));
        Assert.Equal(-2.25, Late((await _admin.GetFromJsonAsync<JsonNode>($"/api/watch/{other["session"]}/subtitles"))!, "s3"));

        await Play(_anna, _radarr, 1, burnLanguage: "en");
        Assert.Equal(-2.25, (double)(await Plays(1))["video"]!["subtitles"]!.AsArray().Single(t => (string)t!["key"]! == "s3")!["late"]!);

        (await Set(made, 0)).EnsureSuccessStatusCode();
        Assert.Equal(0, await With(db => db.SubtitleTimings.CountAsync()));
        (await Set(made, 3)).EnsureSuccessStatusCode();
        File.WriteAllText(Path.Combine(_dir, "6.mp4"), "another video");
        Assert.Equal(0, Late((await Open(_admin))["subtitles"]!, "s3")); // it isn't that one's
    }

    [Fact] // CAST-10
    public async Task The_next_episodes_start_by_themselves_until_nobody_seems_to_be_there()
    {
        var first = await Play(_anna, _sonarr, 71, new { subtitles = "en", audio = "fr" }, "en");
        var now = await Plays(71);
        Assert.Equal(("Bluey", "s3", "S01E02"), ((string)now["video"]!["title"]!, (string)now["video"]!["subtitle"]!, (string)now["video"]!["next"]!["code"]!));
        Assert.False(now["video"]!.AsObject().ContainsKey("session")); // nobody else's to know
        for (var item = 72; item <= 74; item++)
        {
            await _tv.Ends("FINISHED");
            now = await Plays(item);
            Assert.Equal(("s3", 2, (string)first["id"]!, false), ((string)now["video"]!["subtitle"]!, (int)now["video"]!["audio_track"]!, (string)now["id"]!, (bool)now["asking"]!));
        }
        Assert.Equal(3, await With(db => db.WatchProgress.CountAsync(p => p.Watched)));

        await _tv.Ends("FINISHED"); // the fourth waits
        now = await Until(_anna, n => (int)n["video"]!["item_id"]! == 75 && (string)n["state"]! == "paused");
        Assert.True((bool)now["asking"]!);
        var load = _tv.Heard.Last(h => (string?)h["type"] == "LOAD");
        Assert.Equal((false, true), ((bool)load["autoplay"]!, ((string)load["media"]!["metadata"]!["subtitle"]!).StartsWith("Still watching?")));
        await Do(_anna, now, "play");
        Assert.False((bool)(await Plays(75))["asking"]!);
        await _tv.Ends("FINISHED"); // the last one
        Assert.Equal("finished", (string)(await Until(_anna, n => (string)n["state"]! == "ended"))["over"]!);
    }

    [Fact] // CAST-10, 11
    public async Task It_ends_with_this_one_when_told_to()
    {
        var cast = await Play(_anna, _sonarr, 71, new { auto_next = false });
        await Plays(71);
        Assert.Equal(HttpStatusCode.OK, (await Do(_anna, cast, "next")).StatusCode); // by hand it goes on
        await Plays(72);
        await _tv.Ends("FINISHED");
        await Until(_anna, n => (string)n["state"]! == "ended");

        cast = await Play(_anna, _sonarr, 73);
        await Plays(73);
        Assert.True((bool)(await Read(await Do(_anna, cast, "sleep", -1)))["sleep_end"]!);
        await _tv.Ends("FINISHED");
        Assert.Equal((73, "finished"), await Until(_anna, n => (string)n["state"]! == "ended") is var n ? ((int)n["video"]!["item_id"]!, (string)n["over"]!) : default);

        cast = await Play(_anna, _radarr, 1);
        await Plays(1);
        Assert.Equal(HttpStatusCode.Conflict, (await Do(_anna, cast, "next")).StatusCode);
        Assert.NotNull((await Read(await Do(_anna, cast, "sleep", 0.001)))["sleep_at"]);
        Assert.Equal("stopped", (string)(await Until(_anna, n => (string)n["state"]! == "ended"))["over"]!);
    }

    [Fact] // CAST-11
    public async Task Subtitles_and_sound_change_while_it_plays()
    {
        var cast = await Play(_anna, _sonarr, 71, new { auto_skip = true });
        await Plays(71);
        Assert.EndsWith("/video.mp4", _tv.Url);
        await Do(_anna, cast, "seek", 200);
        Task<HttpResponseMessage> Tracks(string? subtitle, int? audio_track) => _anna.PutAsJsonAsync($"/api/cast/{cast["id"]}/tracks", new { subtitle, audio_track });
        var now = await Read(await Tracks("s4", 2));
        Assert.Equal(("s4", 2), ((string)now["video"]!["subtitle"]!, (int)now["video"]!["audio_track"]!));
        now = await Plays(71);
        Assert.InRange((double)now["position"]!, 200, 215); // from the same place
        Assert.EndsWith("/index.m3u8", _tv.Url); // drawn into the picture
        Assert.Equal(HttpStatusCode.Conflict, (await Tracks("s9", 2)).StatusCode);

        await Do(_anna, cast, "next"); // and in the next one
        now = await Plays(72);
        Assert.Equal(("s4", 2), ((string)now["video"]!["subtitle"]!, (int)now["video"]!["audio_track"]!));
        await Tracks(null, 2);
        await Do(_anna, cast, "next");
        Assert.Null((await Plays(73))["video"]!["subtitle"]);

        await Do(_anna, cast, "seek", 28); // WATCH-42: the intro, from 30 to 90
        await Until(_anna, n => (double)n["position"]! >= 90);
    }

    [Fact] // CAST-10, WATCH-54
    public async Task A_list_goes_on_with_its_next_title()
    {
        await _anna.PutAsync($"/api/media/{_sonarr}/lists/0/7", null);
        await With(async db => // the movie, then the show
        {
            db.MediaList.RemoveRange(db.MediaList);
            var anna = await db.Users.SingleAsync(u => u.Username == "anna");
            db.MediaList.AddRange(new() { UserId = anna.Id, InstanceId = _radarr, ItemId = 1, Place = 1 }, new() { UserId = anna.Id, InstanceId = _sonarr, ItemId = 7, Place = 2 });
            return await db.SaveChangesAsync();
        });
        await Play(_anna, _radarr, 1, new { list = 0, any_subtitles = "de", subtitles = "en" });
        await Until(_anna, n => (string?)n["video"]!["next"]?["code"] == "Bluey" && (string)n["state"]! == "playing");
        await _tv.Ends("FINISHED");
        Assert.Equal("s4", (string)(await Plays(71))["video"]!["subtitle"]!);
    }

    [Fact] // CAST-13
    public async Task Everyone_steers_a_shared_tv_but_not_over_an_age_limit()
    {
        var cast = await Play(_anna, _sonarr, 71);
        await Plays(71);
        Assert.Null(await Now(_admin));
        Assert.Equal(HttpStatusCode.NotFound, (await Do(_admin, cast, "pause")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _anna.PutAsJsonAsync("/api/cast/shared", new { id = "tv-1", shared = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.PutAsJsonAsync("/api/cast/shared", new { id = "tv-1", shared = true })).StatusCode);
        Assert.True((bool)(await _admin.GetFromJsonAsync<JsonNode>("/api/cast/devices"))!["devices"]![0]!["shared"]!);
        Assert.Equal("anna", (string)(await Now(_admin))!["by"]!);
        Assert.Null((await Now(_anna))!["by"]);
        Assert.Equal("paused", (string)(await Read(await Do(_admin, cast, "pause")))["state"]!);
        Assert.Null(await Now(_kid)); // TV-MA
        Assert.Equal(HttpStatusCode.NotFound, (await Do(_kid, cast, "stop")).StatusCode);

        // saving the settings keeps it
        (await _admin.PutAsJsonAsync("/api/settings/general", await _admin.GetFromJsonAsync<JsonObject>("/api/settings/general"))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await Do(_admin, cast, "next")).StatusCode);
        await Plays(72);
        Assert.All(await With(db => db.WatchProgress.Join(db.Users, p => p.UserId, u => u.Id, (p, u) => u.Username).ToListAsync()), u => Assert.Equal("anna", u)); // it stays hers

        await Play(_anna, _radarr, 1); // PG
        Assert.Equal("Up", (string)(await Until(_kid, n => (string)n["state"]! == "playing"))["video"]!["title"]!);
    }

    private static Task<HttpResponseMessage> After(HttpClient who, JsonNode cast, Guid instance, int item, object? wants = null) =>
        who.PostAsJsonAsync($"/api/cast/{cast["id"]}/later", new { instance_id = instance, item_id = item, wants });
    private static string[] Waiting(JsonNode cast) => [.. cast["later"]!.AsArray().Select(l => $"{l!["title"]} {l["detail"]}".Split(" · ")[0])];
    private static string KeyOf(JsonNode cast, int at) => (string)cast["later"]![at]!["key"]!;

    [Fact] // CAST-15
    public async Task What_waits_plays_first_and_for_whoever_added_it()
    {
        var cast = await Play(_anna, _sonarr, 71, new { auto_next = false });
        await Plays(71);
        Assert.Equal(HttpStatusCode.NotFound, (await After(_admin, cast, _radarr, 1)).StatusCode); // it isn't shared
        (await _admin.PutAsJsonAsync("/api/cast/shared", new { id = "tv-1", shared = true })).EnsureSuccessStatusCode();
        var now = await Read(await After(_admin, cast, _radarr, 1, new { subtitles = "de" }));
        Assert.Equal((1, null), (now["later"]!.AsArray().Count, (string?)now["later"]![0]!["by"]));
        Assert.False(now["later"]![0]!.AsObject().ContainsKey("user"));
        Assert.Equal(HttpStatusCode.Conflict, (await After(_anna, cast, _radarr, 1)).StatusCode); // twice
        Assert.Equal(HttpStatusCode.NotFound, (await After(_anna, cast, _radarr, 99)).StatusCode);
        now = await Read(await After(_anna, cast, _sonarr, 74));
        Assert.Equal(["Up 2009", "Bluey S01E04"], Waiting(now));
        Assert.NotNull((string?)now["later"]![0]!["by"]);

        await _tv.Ends("FINISHED"); // also without the next episode by itself
        now = await Plays(1);
        Assert.Equal(("s4", (string)cast["id"]!), ((string)now["video"]!["subtitle"]!, (string)now["id"]!));
        Assert.NotNull((string?)now["by"]); // the admin's now
        Assert.Null((string?)(await Now(_admin))!["by"]);
        Assert.Equal(["Bluey S01E04"], Waiting(now));
        await Do(_admin, cast, "seek", 500);
        await Until(_admin, n => (double)n["position"]! >= 500);
        Assert.Equal(HttpStatusCode.OK, (await Do(_admin, cast, "next")).StatusCode);
        now = await Plays(74);
        Assert.Null((string?)now["by"]);
        Assert.Empty(Waiting(now));
        var places = await With(db => db.WatchProgress.Join(db.Users, p => p.UserId, u => u.Id, (p, u) => new { u.Username, p.ItemId }).ToListAsync());
        Assert.Equal("anna", places.Single(p => p.ItemId == 71).Username);
        Assert.NotEqual("anna", places.Single(p => p.ItemId == 1).Username);

        await _tv.Ends("FINISHED"); // Anna's own way for that one: the next by itself
        await Plays(75);
    }

    [Fact] // CAST-15
    public async Task What_waits_can_be_rearranged_and_is_left_out_when_it_cant_play()
    {
        (await _admin.PutAsJsonAsync("/api/cast/shared", new { id = "tv-1", shared = true })).EnsureSuccessStatusCode();
        var cast = await Play(_anna, _radarr, 1);
        await Plays(1);
        foreach (var item in new[] { 71, 72, 73 }) (await After(_anna, cast, _sonarr, item)).EnsureSuccessStatusCode();
        var now = await Read(await After(_kid, cast, _sonarr, 74));
        Assert.Contains("isn't there", (string)now["error"]!); // TV-MA
        now = (await Now(_kid))!;
        Assert.Empty(Waiting(now)); // it isn't told what waits either

        now = (await Now(_admin))!;
        now = await Read(await _admin.PutAsJsonAsync($"/api/cast/{cast["id"]}/later/{KeyOf(now, 2)}", new { by = -1 }));
        Assert.Equal(["Bluey S01E01", "Bluey S01E03", "Bluey S01E02"], Waiting(now));
        now = await Read(await _admin.PutAsJsonAsync($"/api/cast/{cast["id"]}/later/{KeyOf(now, 2)}", new { by = 1 })); // the last one stays
        Assert.Equal("Bluey S01E02", Waiting(now)[2]);
        now = await Read(await _anna.DeleteAsync($"/api/cast/{cast["id"]}/later/{KeyOf(now, 0)}"));
        Assert.Equal(["Bluey S01E03", "Bluey S01E02"], Waiting(now));

        File.Delete(Path.Combine(_dir, "3.mp4"));
        await _tv.Ends("FINISHED");
        Assert.Empty(Waiting(await Plays(72)));

        // the hours are for who has nothing there
        (await _admin.PutAsJsonAsync("/api/cast/rule", new { id = "tv-1", ask = false, from = DateTime.Now.AddHours(-2).ToString("HH:mm"), until = DateTime.Now.AddHours(2).ToString("HH:mm") })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await After(_admin, cast, _radarr, 1)).StatusCode);
        (await After(_anna, cast, _radarr, 1)).EnsureSuccessStatusCode();
        await Do(_anna, cast, "sleep", -1);
        await _tv.Ends("FINISHED"); // the timer goes first
        Assert.Equal("finished", (string)(await Until(_anna, n => (string)n["state"]! == "ended"))["over"]!);
    }

    [Fact] // CAST-16
    public async Task The_remote_says_how_much_screen_time_is_left()
    {
        await With(db => db.Users.Where(u => u.Username == "anna").ExecuteUpdateAsync(s => s.SetProperty(u => u.DailyMinutes, 4)));
        (await _admin.PutAsJsonAsync("/api/cast/shared", new { id = "tv-1", shared = true })).EnsureSuccessStatusCode();
        await Play(_anna, _sonarr, 71);
        await Plays(71);
        var screen = (await Until(_anna, n => n["screen"] is not null))["screen"]!;
        Assert.InRange((int)screen["seconds_left"]!, 1, 240);
        Assert.False((bool)screen["asked"]!);
        Assert.Null((await Now(_admin))!["screen"]); // it is hers
    }

    [Fact] // USERS-38
    public async Task It_doesnt_go_on_past_the_accounts_screen_time()
    {
        await Play(_anna, _sonarr, 71);
        await Plays(71);
        await With(db => db.Users.Where(u => u.Username == "anna").ExecuteUpdateAsync(s => s.SetProperty(u => u.DailyMinutes, 0)));
        await _tv.Ends("FINISHED");
        Assert.Contains("can't watch videos", (string)(await Until(_anna, n => (string)n["state"]! == "ended"))["error"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await _anna.PostAsJsonAsync("/api/cast", new { device = "tv-1", session = Guid.NewGuid() })).StatusCode);
    }
}
