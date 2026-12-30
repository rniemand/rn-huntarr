using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using RnHuntarr.Plex;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>PLEX-01..11: what was watched in Plex, copied to the RnHuntarr accounts and back, and its artwork.</summary>
public sealed class PlexTests : IAsyncLifetime
{
    private const string Token = "owner-token";
    private readonly TestApp _app = new();
    private readonly HttpClient _http;
    private readonly Dictionary<string, (string Movies, string Episodes)> _watched = new() { [Token] = ("", ""), ["friend-token"] = ("", "") };
    private static readonly long PlexNow = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
    private readonly List<string> _sent = [];
    private static HttpResponseMessage Image(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, null, "image/jpeg") };
    private int _pictures;
    private bool _plexDown, _noTranscoder;
    private bool _radarrDown, _plexTvDown, _namesDown, _refuses, _garbled;

    public PlexTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(Answer(path, _app.Arr.Requests[^1].Headers.GetValueOrDefault("X-Plex-Token")));
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private HttpResponseMessage Answer(string path, string? token)
    {
        if (path == "movie") return _radarrDown ? Status(HttpStatusCode.ServiceUnavailable) : Json("""[{"id": 5, "title": "Dune", "tmdbId": 438631}]""");
        if (path is "movie/5") return Json("""{"id": 5, "title": "Dune", "tmdbId": 438631, "overview": "From Radarr", "images": [{"coverType": "poster", "url": "/MediaCover/5/poster.jpg"}, {"coverType": "logo", "url": "/MediaCover/5/logo.png"}]}""");
        if (path is "series/7") return Json("""{"id": 7, "title": "Lost", "tvdbId": 73739, "overview": "From Sonarr", "seasons": [{"seasonNumber": 1}, {"seasonNumber": 2}]}""");
        if (path.StartsWith("episodefile?", StringComparison.Ordinal)) return Json("""[{"id": 1, "seriesId": 7}, {"id": 3, "seriesId": 7}]""");
        if (path.StartsWith("mediacover/", StringComparison.Ordinal)) return Image(path);
        if (path == "series") return Json("""[{"id": 7, "title": "Lost", "tvdbId": 73739}]""");
        if (path.StartsWith("episode?", StringComparison.Ordinal))
            return Json("""
                [{"id": 71, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "episodeFileId": 1},
                 {"id": 72, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 2, "hasFile": true, "episodeFileId": 1},
                 {"id": 73, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 3, "hasFile": true, "episodeFileId": 3}]
                """);
        if (path.EndsWith("/shared_servers", StringComparison.Ordinal))
            return _plexTvDown || token != Token ? Status(HttpStatusCode.Unauthorized) : new(HttpStatusCode.OK) { Content = new StringContent("""
                <?xml version="1.0" encoding="UTF-8"?>
                <MediaContainer machineIdentifier="abc"><SharedServer id="1" username="friend" userID="4242" accessToken="friend-token"><Section id="1" key="1"/></SharedServer><SharedServer id="2" username="" userID="77" accessToken="kid-token"/></MediaContainer>
                """) };
        if (token is null || !_watched.TryGetValue(token, out var watched)) return path.StartsWith('/') ? Status(HttpStatusCode.Unauthorized) : Json("[]");
        string Container(string list, string items) => $$"""{"MediaContainer": {"{{list}}": [{{items}}] } }""";
        if (path.StartsWith("/photo/", StringComparison.Ordinal))
        {
            _pictures++;
            if (_plexDown) throw new HttpRequestException("refused");
            return _noTranscoder ? Status(HttpStatusCode.NotFound) : Image(Uri.UnescapeDataString(path[(path.IndexOf("&url=", StringComparison.Ordinal) + 5)..]));
        }
        if (path.Contains("?&")) return Status(HttpStatusCode.BadRequest); // as Plex does
        if (path == "/library/metadata/10/art/300") return Image("original");
        if (path.StartsWith("/:/", StringComparison.Ordinal))
        {
            _sent.Add($"{token} {path.Replace("&identifier=com.plexapp.plugins.library", "")}");
            if (path.Contains("key=10&")) _watched[token] = (Movie(PlexNow, views: path.StartsWith("/:/scrobble", StringComparison.Ordinal) ? 1 : 0), watched.Episodes);
            return new(HttpStatusCode.OK);
        }
        if (_refuses && path.StartsWith("/library/sections/2/", StringComparison.Ordinal))
        {
            var no = new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent($"<h1>400 Bad\r\nRequest</h1> X-Plex-Token=other {token}") };
            no.Headers.Add("Server", "nginx");
            return no;
        }
        if (_garbled && path == "/library/sections") return new(HttpStatusCode.OK) { Content = new StringContent("<html>Sign in</html>") };
        return path switch
        {
            "/library/metadata/10" => Json(Container("Metadata", watched.Movies)),
            "/library/metadata/33" => Json(Container("Metadata", Episode(3, PlexNow))),
            _ when path.StartsWith("/library/metadata/20/allLeaves?", StringComparison.Ordinal) =>
                Json(Container("Metadata", string.Join(",", Enumerable.Range(1, 3).Select(n => Episode(n, 0).Replace("\"viewCount\": 1", "\"viewCount\": 0"))))),
            "/" => Json("""{"MediaContainer": {"machineIdentifier": "abc", "version": "1.41", "myPlexUsername": "me"}}"""),
            "/accounts" => _namesDown ? Status(HttpStatusCode.NotFound) : Json(Container("Account", """{"id": 0, "name": ""}, {"id": 1, "name": "Me"}, {"id": 77, "name": "Kid"}""")),
            "/library/sections" => Json(Container("Directory", """{"key": "1", "type": "movie"}, {"key": "2", "type": "show"}, {"key": "3", "type": "artist"}""")),
            _ when path.StartsWith("/library/sections/1/all?type=1&", StringComparison.Ordinal) => Json(Container("Metadata", watched.Movies)),
            _ when path.StartsWith("/library/sections/2/all?type=4&", StringComparison.Ordinal) => Json(Container("Metadata", watched.Episodes)),
            _ when path.StartsWith("/library/sections/2/all?type=3&", StringComparison.Ordinal) =>
                Json(Container("Metadata", """{"ratingKey": "25", "parentRatingKey": "20", "index": 1, "thumb": "/library/metadata/25/thumb/100"}""")),
            _ when path.StartsWith("/library/sections/2/all?type=2&", StringComparison.Ordinal) =>
                Json(Container("Metadata", """{"ratingKey": "20", "title": "Lost", "summary": "Show from Plex", "thumb": "/library/metadata/20/thumb/100", "updatedAt": 5, "Guid": [{"id": "imdb://tt1"}, {"id": "tvdb://73739"}]}""")),
            _ => Status(HttpStatusCode.NotFound),
        };
    }

    private static string Movie(long at, int views = 1, int offset = 0, int tmdb = 438631) =>
        $$"""{"ratingKey": "10", "title": "Dune", "lastViewedAt": {{at}}, "viewCount": {{views}}, "viewOffset": {{offset}}, "duration": 9000000, "summary": "From Plex", "thumb": "/library/metadata/10/thumb/200", "art": "/library/metadata/10/art/300", "Guid": [{"id": "tmdb://{{tmdb}}"}]}""";
    private static string Episode(int number, long at) =>
        $$"""{"ratingKey": "3{{number}}", "grandparentRatingKey": "20", "grandparentTitle": "Lost", "parentIndex": 1, "index": {{number}}, "summary": "{{(number == 1 ? "Pilot from Plex" : "")}}", "thumb": "/library/metadata/3{{number}}/thumb/400", "lastViewedAt": {{at}}, "viewCount": 1, "duration": 2400000}""";

    private async Task<T> Db<T>(Func<HuntarrDb, Task<T>> run)
    {
        using var scope = _app.Services.CreateScope();
        return await run(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }
    private Task<List<WatchProgress>> Rows(int user) => Db(db => db.WatchProgress.AsNoTracking().Where(p => p.UserId == user).OrderBy(p => p.ItemId).ToListAsync());

    private async Task<PlexSync.State> Sync()
    {
        var sync = _app.Services.GetRequiredService<PlexSync>();
        await sync.Sync(CancellationToken.None);
        return sync.Status;
    }

    private async Task Connect(params (long Account, int User)[] accounts)
    {
        foreach (var app in new[] { "radarr", "sonarr" })
            (await _http.PostAsync($"/api/apps/{app}/instances", JsonContent.Create(new { name = app, api_url = $"http://{app}:1", api_key = "0123456789abcdef0123456789abcdef" }))).EnsureSuccessStatusCode();
        (await _http.PutAsJsonAsync("/api/plex/settings", new { api_url = "http://plex:32400/", api_key = Token })).EnsureSuccessStatusCode();
        await Map(accounts);
    }
    private async Task Map(params (long Account, int User)[] accounts) =>
        (await _http.PutAsJsonAsync("/api/plex/accounts", new { accounts = accounts.Select(a => new { account_id = a.Account, user_id = a.User }) })).EnsureSuccessStatusCode();

    [Fact]
    public async Task Sync_now_says_it_is_syncing_until_it_is_done()
    {
        await Connect((1, 1));
        foreach (var _ in new[] { 1, 2 }) // pressed twice
        {
            var res = await _http.PostAsync("/api/plex/sync", null);
            Assert.True((bool)(await res.Content.ReadFromJsonAsync<JsonObject>())!["syncing"]!);
        }
        Assert.False((await Sync()).Syncing);
    }

    [Fact]
    public async Task Each_account_gets_its_own_plays()
    {
        (await _http.PostAsJsonAsync("/api/users", new { username = "friend", password = "a-long-password-1", role = "user" })).EnsureSuccessStatusCode();
        var friend = await Db(db => db.Users.Where(u => u.Username == "friend").Select(u => u.Id).SingleAsync());
        _watched[Token] = (Movie(1000, views: 0, offset: 600_000), Episode(3, 2000));
        _watched["friend-token"] = (Movie(3000), Episode(1, 4000));
        await Connect((1, 1), (4242, friend));

        Assert.Null((await Sync()).Error);
        Assert.Equal([(5, 0, false, 600d, 9000d), (73, 7, true, 0d, 2400d)], (await Rows(1)).Select(r => (r.ItemId, r.SeriesId, r.Watched, r.Position, r.Duration)));
        // the friend's episode shares its file with the next, as when it's played here
        Assert.Equal([(5, true, 3000L), (71, true, 4000L), (72, true, 4000L)],
            (await Rows(friend)).Select(r => (r.ItemId, r.Watched, new DateTimeOffset(r.UpdatedAt, TimeSpan.Zero).ToUnixTimeSeconds())));

        (await _http.DeleteAsync($"/api/users/{friend}")).EnsureSuccessStatusCode();
        Assert.Equal([1L], await Db(db => db.PlexAccounts.Select(a => a.AccountId).ToListAsync()));
    }

    [Fact]
    public async Task What_was_unmarked_here_stays_so_until_it_is_played_again_and_newer_plays_here_win()
    {
        _watched[Token] = (Movie(1000), "");
        await Connect((1, 1));
        await Sync();
        await Db(db => db.WatchProgress.ExecuteDeleteAsync());
        await Sync();
        Assert.Empty(await Rows(1));

        await Db(async db =>
        {
            db.WatchProgress.Add(new() { UserId = 1, InstanceId = await db.Instances.Where(i => i.App == ArrApp.Radarr).Select(i => i.Id).SingleAsync(), ItemId = 5, Position = 50, Duration = 9000, UpdatedAt = DateTimeOffset.FromUnixTimeSeconds(5000).UtcDateTime });
            return await db.SaveChangesAsync();
        });
        _watched[Token] = (Movie(4000), "");
        await Sync();
        Assert.Equal((true, 50d), (Assert.Single(await Rows(1)) is var here ? (here.Watched, here.Position) : default)); // seen before, being watched again here
        _watched[Token] = (Movie(6000), "");
        await Sync();
        Assert.Equal(0, Assert.Single(await Rows(1)).Position);

        await Db(db => db.WatchProgress.ExecuteDeleteAsync());
        await Map();
        await Map((1, 1)); // chosen again: everything is read again
        await Sync();
        Assert.Single(await Rows(1));
    }

    [Fact]
    public async Task Plays_wait_for_an_app_that_is_down_and_unknown_titles_are_skipped()
    {
        _watched[Token] = (Movie(1000), Episode(3, 2000));
        await Connect((1, 1));
        _radarrDown = true;
        Assert.Contains("radarr", (await Sync()).Error);
        Assert.Equal([73], (await Rows(1)).Select(r => r.ItemId));
        _radarrDown = false;
        Assert.Null((await Sync()).Error);
        Assert.Equal([5, 73], (await Rows(1)).Select(r => r.ItemId));

        _watched[Token] = (Movie(9000, tmdb: 1), "");
        Assert.Null((await Sync()).Error);
        Assert.Equal(1000, new DateTimeOffset((await Rows(1))[0].UpdatedAt, TimeSpan.Zero).ToUnixTimeSeconds());
    }

    private Task Art() => _app.Services.GetRequiredService<PlexArt>().Refresh(true, CancellationToken.None);
    private Task<Guid> Id(ArrApp app) => Db(db => db.Instances.Where(i => i.App == app).Select(i => i.Id).SingleAsync());
    private static string[] Covers(JsonNode? of) => [.. of!["images"]?.AsArray().Select(i => $"{i!["cover_type"]} {i["url"]}") ?? []];

    [Fact]
    public async Task Artwork_and_descriptions_come_from_Plex_when_it_has_them()
    {
        _watched[Token] = (Movie(0), "");
        await Connect();
        var (radarr, sonarr) = (await Id(ArrApp.Radarr), await Id(ArrApp.Sonarr));
        async Task<JsonNode?> Get(string path) => await _http.GetFromJsonAsync<JsonNode>($"/api/instances/{path}");
        Assert.Equal("From Radarr", (string?)(await Get($"{radarr}/movies/5"))!["overview"]);

        await Art();
        var movie = await Get($"{radarr}/movies/5"); // over what was cached before
        Assert.Equal("From Plex", (string?)movie!["overview"]);
        Assert.Equal(["poster /MediaCover/5/plex-10-thumb-200.jpg", "fanart /MediaCover/5/plex-10-art-300.jpg", "logo /MediaCover/5/logo.png"], Covers(movie));
        Assert.Equal("poster /MediaCover/5/plex-10-thumb-200.jpg", Covers((await Get($"{radarr}/movies"))![0])[0]);

        var show = await Get($"{sonarr}/series/7");
        Assert.Equal("Show from Plex", (string?)show!["overview"]);
        Assert.Equal(["poster /MediaCover/7/plex-20-thumb-100.jpg"], Covers(show)); // it has no fanart there
        Assert.Equal(["poster /MediaCover/7/plex-25-thumb-100.jpg"], Covers(show["seasons"]![0]));
        Assert.Empty(Covers(show["seasons"]![1]));
        Assert.Equal(["Pilot from Plex", null, null], (await Get($"{sonarr}/series/7/episodes"))!.AsArray().Select(e => (string?)e!["overview"]));

        using (var picture = await _http.GetAsync($"/api/instances/{sonarr}/series/7/episodes/71/picture?file=1"))
            Assert.Equal("/library/metadata/31/thumb/400", await picture.Content.ReadAsStringAsync());

        (await _http.PutAsJsonAsync("/api/plex/settings", new { enabled = false })).EnsureSuccessStatusCode();
        await Art();
        Assert.Equal("From Radarr", (string?)(await Get($"{radarr}/movies/5"))!["overview"]);
    }

    [Fact]
    public async Task Pictures_from_Plex_are_kept_and_the_apps_own_stand_in()
    {
        _watched[Token] = (Movie(0), "");
        await Connect();
        await Art();
        var radarr = await Id(ArrApp.Radarr);
        async Task<(string Text, string? Cache)> Cover(string file)
        {
            var res = await _http.GetAsync($"/api/instances/{radarr}/cover/5/{file}");
            if (res.StatusCode == HttpStatusCode.Redirect)
            {
                Assert.Equal("no-store", res.Headers.CacheControl?.ToString());
                res = await _http.GetAsync(res.Headers.Location);
            }
            return (await res.Content.ReadAsStringAsync(), res.Headers.CacheControl?.ToString());
        }
        foreach (var _ in new[] { 1, 2 })
        {
            var (text, kept) = await Cover("plex-10-thumb-200.jpg");
            Assert.Equal("/library/metadata/10/thumb/200", text);
            Assert.Contains("max-age=31536000", kept);
        }
        Assert.Equal(1, _pictures);
        _noTranscoder = true;
        Assert.Equal("original", (await Cover("plex-10-art-300.jpg")).Text);
        Assert.Equal("mediacover/5/poster-500.jpg", (await Cover("plex-99-thumb-1.jpg")).Text); // not one of its pictures: never asked for
        Assert.Equal(2, _pictures);

        _plexDown = true;
        Assert.Equal("mediacover/5/poster-360.jpg", (await Cover("plex-10-thumb-200.jpg?size=360")).Text);
        Assert.Equal("mediacover/5/fanart-360.jpg", (await Cover("plex-10-art-300.jpg?size=360")).Text);
        Assert.Equal(3, _pictures); // not asked again for a minute
        Assert.Equal("/library/metadata/10/thumb/200", (await Cover("plex-10-thumb-200.jpg")).Text);
    }

    [Fact] // PLEX-14
    public async Task Pages_do_not_wait_for_a_slow_Plex_and_have_its_answer_the_next_time()
    {
        _watched[Token] = (Movie(0), "");
        await Connect();
        await Art();
        var (radarr, sonarr) = (await Id(ArrApp.Radarr), await Id(ArrApp.Sonarr));
        var answers = new TaskCompletionSource();
        var usual = _app.Arr.Respond;
        _app.Arr.Respond = async (path, ct) =>
        {
            var slow = path.StartsWith("/photo/", StringComparison.Ordinal) || path.Contains("/allLeaves", StringComparison.Ordinal);
            var answer = await usual(path, ct);
            if (slow) await answers.Task;
            return answer;
        };
        async Task<string?> Pilot() => (string?)(await _http.GetFromJsonAsync<JsonNode>($"/api/instances/{sonarr}/series/7/episodes"))![0]!["overview"];
        async Task<HttpStatusCode> Poster(int size) => (await _http.GetAsync($"/api/instances/{radarr}/cover/5/plex-10-thumb-200.jpg{(size == 500 ? "" : "?size=360")}")).StatusCode;

        Assert.Null(await Pilot()); // waits a moment, once
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal((HttpStatusCode.Redirect, HttpStatusCode.Redirect), (await Poster(500), await Poster(360))); // Radarr's
        Assert.Null(await Pilot());
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 1.5);

        answers.SetResult();
        for (var until = DateTime.UtcNow.AddSeconds(10); await Pilot() is null && DateTime.UtcNow < until;) await Task.Delay(50);
        Assert.Equal("Pilot from Plex", await Pilot());
        Assert.Equal(HttpStatusCode.OK, await Poster(500));
    }

    [Fact] // PLEX-16
    public async Task Background_work_goes_one_at_a_time_and_holds_up_nobody_else()
    {
        var gate = new PlexGate(new Microsoft.Extensions.Time.Testing.FakeTimeProvider());
        var (first, second) = (new TaskCompletionSource<int>(), false);
        var sync = gate.Run(PlexLane.Background, () => first.Task, default);
        var next = gate.Run(PlexLane.Background, () => { second = true; return Task.FromResult(2); }, default);
        foreach (var lane in new[] { PlexLane.Page, PlexLane.Live, PlexLane.Person }) Assert.Equal(1, await gate.Run(lane, () => Task.FromResult(1), default));
        Assert.False(second);
        first.SetException(new TimeoutException());
        await Assert.ThrowsAsync<TimeoutException>(() => sync);
        Assert.Equal(2, await next);
        Assert.False(gate.Down); // it may just take long

        await Assert.ThrowsAsync<TimeoutException>(() => gate.Run<int>(PlexLane.Page, () => throw new TimeoutException(), default));
        var asked = false;
        await Assert.ThrowsAsync<TimeoutException>(() => gate.Run(PlexLane.Live, () => { asked = true; return Task.FromResult(1); }, default));
        Assert.False(asked);
        Assert.Equal(1, await gate.Run(PlexLane.Background, () => Task.FromResult(1), default));
        await gate.Run(PlexLane.Person, () => Task.FromResult(1), default); // it answers again
        Assert.False(gate.Down);
    }

    [Fact] // PLEX-17
    public async Task What_plays_on_Plex_is_told_without_the_players_address()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        var playing = new PlexPlaying(_app.Services.GetRequiredService<IServiceScopeFactory>(), _app.Services.GetRequiredService<PlexApi>(), _app.Services.GetRequiredService<RnHuntarr.Watch.WatchSessions>(), clock, _app.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PlexPlaying>>());
        Assert.False((await playing.Get(default)).Connected);
        await Connect();
        await Art();
        var (asked, away) = (0, false);
        var usual = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) =>
        {
            if (path != "/status/sessions") return usual(path, ct);
            asked++;
            return away ? throw new HttpRequestException(HttpRequestError.ConnectionError) : Task.FromResult(Json("""
                {"MediaContainer": {"size": 3, "Metadata": [
                  {"sessionKey": "5", "type": "episode", "title": "Pilot", "grandparentTitle": "Lost", "parentIndex": 1, "index": 1, "viewOffset": 60000, "duration": 2400000, "grandparentRatingKey": "20",
                   "thumb": "/library/metadata/31/thumb/400", "grandparentThumb": "/library/metadata/20/thumb/100", "User": {"id": "77", "title": "Kid"},
                   "Player": {"address": "203.0.113.9", "remotePublicAddress": "203.0.113.9", "title": "Living room", "product": "Plex for Android (TV)", "state": "paused"},
                   "Session": {"id": "s/1", "location": "wan"}, "TranscodeSession": {"videoDecision": "transcode", "audioDecision": "copy"}},
                  {"sessionKey": "6", "type": "movie", "ratingKey": "10", "title": "Dune", "year": 2021, "Player": {"title": "Chrome", "product": "Chrome", "state": "playing"}},
                  {"sessionKey": "7", "type": "clip", "title": "Trailer"}]}}
                """));
        };
        clock.Advance(TimeSpan.FromSeconds(10));
        var streams = (await playing.Get(default)).Streams;
        Assert.Equal(new PlexStream("5", "episode", "Lost", "S01E01 · Pilot", "Kid", "Living room · Plex for Android (TV)", "paused", 60, 2400, true, "Converting the video", "/library/metadata/20/thumb/100", 20, 1, "s/1"), streams[0]);
        Assert.Equal(new PlexStream("6", "movie", "Dune", "2021", "", "Chrome", "playing", 0, 0, false, "Direct play", "", 10), streams[1]);
        Assert.Equal("other", streams[2].Kind);
        await playing.Get(default); // someone else looks too
        Assert.Equal(1, asked);

        var json = await _http.GetStringAsync("/api/plex/playing");
        Assert.DoesNotContain("203.0.113", json);
        Assert.DoesNotContain("/library/", json);
        Assert.DoesNotContain("s/1", json);
        using (var picture = await _http.GetAsync($"/api/plex/playing/{(string)JsonNode.Parse(json)!["streams"]![0]!["picture"]!}"))
            Assert.Equal("/library/metadata/20/thumb/100", await picture.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/plex/playing/99-thumb-1")).StatusCode); // it isn't playing

        away = true;
        clock.Advance(TimeSpan.FromSeconds(10));
        var last = await playing.Get(default);
        Assert.Equal((3, true), (last.Streams.Count, last.Error is not null));
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Empty((await playing.Get(default)).Streams);
    }

    [Fact] // PLEX-15
    public async Task Plex_hears_of_changed_files_one_by_one_once_it_is_quiet_and_again_when_it_was_away()
    {
        _watched[Token] = (Movie(0), "");
        await Connect();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        var log = new Warnings();
        var art = new PlexArt(_app.Services.GetRequiredService<IServiceScopeFactory>(), _app.Services.GetRequiredService<PlexApi>(), _app.Services.GetRequiredService<PlexGate>(), clock, log);
        await art.Refresh(true, default);
        var (told, now, most, away) = (new List<string>(), 0, 0, false);
        var usual = _app.Arr.Respond;
        _app.Arr.Respond = async (path, ct) =>
        {
            if (!path.EndsWith("/refresh", StringComparison.Ordinal) && !path.EndsWith("/analyze", StringComparison.Ordinal)) return await usual(path, ct);
            if (away) throw new HttpRequestException(HttpRequestError.ConnectionError);
            most = Math.Max(most, Interlocked.Increment(ref now));
            await Task.Delay(5, ct);
            Interlocked.Decrement(ref now);
            lock (told) told.Add(string.Join('/', path.Split('/')[^2..]));
            return Status(HttpStatusCode.OK);
        };
        async Task<int> After(TimeSpan time, int wanted)
        {
            for (var i = 0; i < 60; i++) // in steps, as the job sets its timer again
            {
                clock.Advance(time / 60);
                await Task.Delay(5);
            }
            for (var i = 0; i < 100 && told.Count < wanted; i++) await Task.Delay(20);
            return told.Count;
        }

        art.FileChanged(true, 438631, 0, []);
        Assert.Equal(0, await After(TimeSpan.FromSeconds(40), 0));
        art.FileChanged(false, 73739, 1, [1]);
        art.FileChanged(false, 73739, 1, [1]); // its audio too
        Assert.Equal(0, await After(TimeSpan.FromSeconds(40), 0)); // more may come
        Assert.Equal(4, await After(TimeSpan.FromMinutes(2), 4));
        Assert.Equal((1, "10/refresh, 10/analyze, 31/refresh, 31/analyze"), (most, string.Join(", ", told)));

        away = true;
        art.FileChanged(true, 438631, 0, []);
        art.FileChanged(false, 73739, 1, [1]);
        Assert.Equal(4, await After(TimeSpan.FromMinutes(40), 0));
        Assert.Equal(1, log.Count);
        away = false;
        Assert.Equal(8, await After(TimeSpan.FromHours(1), 8));
        Assert.Equal(1, log.Count);
    }

    private sealed class Warnings : Microsoft.Extensions.Logging.ILogger<PlexArt>
    {
        public int Count;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id, TState state, Exception? e, Func<TState, Exception?, string> text)
        {
            if (level >= Microsoft.Extensions.Logging.LogLevel.Warning) Interlocked.Increment(ref Count);
        }
    }

    private async Task Play(int item, int series, bool watched, double position) => await Db(async db =>
    {
        var instance = await db.Instances.Where(i => i.App == (series > 0 ? ArrApp.Sonarr : ArrApp.Radarr)).Select(i => i.Id).SingleAsync();
        var row = await db.WatchProgress.SingleOrDefaultAsync(p => p.ItemId == item && p.UserId == 1);
        if (row is null) db.WatchProgress.Add(row = new() { UserId = 1, InstanceId = instance, ItemId = item, SeriesId = series });
        (row.Watched, row.Position, row.Duration, row.UpdatedAt) = (watched, position, 9000, DateTime.UtcNow);
        return await db.SaveChangesAsync();
    });
    private async Task<HttpStatusCode> Send(params object[] accounts) => (await _http.PutAsJsonAsync("/api/plex/accounts", new { accounts })).StatusCode;

    [Fact]
    public async Task Plays_made_here_go_to_Plex_once_and_are_not_read_back()
    {
        _watched[Token] = (Movie(0, views: 0), "");
        await Connect((1, 1));
        await Play(5, 0, true, 0);
        await Sync();
        Assert.Empty(_sent); // off by default

        Assert.Equal(HttpStatusCode.NoContent, await Send(new { account_id = 1, user_id = 1, send = true }));
        await Sync();
        Assert.Empty(_sent); // from before it was turned on

        await Play(5, 0, true, 0);
        await Play(73, 7, false, 600);
        _radarrDown = true;
        Assert.Contains("radarr", (await Sync()).Error);
        Assert.Equal([$"{Token} /:/progress?key=33&time=600000&state=stopped"], _sent);
        _radarrDown = false;
        Assert.Null((await Sync()).Error);
        Assert.Equal($"{Token} /:/scrobble?key=10", _sent[^1]);

        await Db(db => db.WatchProgress.Where(p => p.ItemId == 5).ExecuteDeleteAsync()); // marked as unwatched before the next sync
        await Sync();
        await Sync();
        Assert.Equal([73], (await Rows(1)).Select(r => r.ItemId));
        Assert.Equal(2, _sent.Count);
        Assert.Empty(await Db(db => db.PlexSent.Where(s => s.Key == 10).ToListAsync()));

        _watched[Token] = (Movie(PlexNow + 60), ""); // played in Plex again
        await Sync();
        Assert.Equal([5, 73], (await Rows(1)).Select(r => r.ItemId));
        Assert.Equal(2, _sent.Count); // what came from there isn't sent back
    }

    [Fact]
    public async Task What_Plex_already_has_is_not_sent_and_one_account_gets_the_plays()
    {
        _watched[Token] = (Movie(1000), "");
        await Connect();
        Assert.Equal(HttpStatusCode.BadRequest, await Send(new { account_id = 1, user_id = 1, send = true }, new { account_id = 4242, user_id = 1, send = true }));
        Assert.Equal(HttpStatusCode.NoContent, await Send(new { account_id = 1, user_id = 1, send = true }, new { account_id = 4242, user_id = 1 }));
        var listed = await _http.GetFromJsonAsync<JsonObject>("/api/plex/accounts");
        Assert.Equal([true, false], listed!["accounts"]!.AsArray().Where(a => a!["user_id"] is not null).Select(a => (bool)a!["send"]!));

        await Sync();
        await Play(5, 0, true, 0); // watched there already
        await Play(6, 0, true, 0); // Radarr doesn't know it
        await Sync();
        Assert.Empty(_sent);
        await Play(5, 0, true, 700); // begun again
        await Sync();
        await Sync();
        Assert.Equal([$"{Token} /:/progress?key=10&time=700000&state=stopped"], _sent);
    }

    [Fact]
    public async Task The_owner_still_syncs_when_plex_tv_does_not_answer()
    {
        _watched[Token] = (Movie(1000), "");
        await Connect((1, 1), (4242, 1));
        _plexTvDown = true;
        Assert.Contains("other accounts", (await Sync()).Error);
        Assert.Single(await Rows(1));
        var listed = await _http.GetFromJsonAsync<JsonObject>("/api/plex/accounts"); // saving it again mustn't drop the friend
        Assert.Equal([1L, 4242L], listed!["accounts"]!.AsArray().Select(a => (long)a!["account_id"]!));
    }

    [Fact]
    public async Task A_failure_says_which_request_was_refused_and_what_was_answered()
    {
        await Connect((1, 1));
        _refuses = true;
        var failed = await Sync();
        Assert.Equal("Unexpected response (400).", failed.Error);
        var detail = Assert.Single(failed.Details);
        Assert.StartsWith("Plex account 1: GET http://plex:32400/library/sections/2/all?type=4&", detail);
        Assert.Contains("was refused by nginx after ", detail);
        Assert.EndsWith("400 Bad Request. The answer: <h1>400 Bad Request</h1> X-Plex-Token=[REDACTED] [REDACTED]", detail);
        Assert.Contains("400 Bad Request", await _http.GetStringAsync("/api/plex/status"));
        (_refuses, _garbled) = (false, true);
        Assert.EndsWith("The answer: <html>Sign in</html>", Assert.Single((await Sync()).Details));
        _garbled = false;
        Assert.Empty((await Sync()).Details);
        // the address being tried is only named, its answer isn't shown (SEC-09)
        Assert.DoesNotContain("The answer", PlexApi.Detail(new HttpRequestException("x") { Data = { ["plex-answered"] = "secret" } }, body: false));
    }

    [Fact]
    public async Task The_token_stays_here_and_the_accounts_are_listed()
    {
        var saved = await (await _http.PutAsJsonAsync("/api/plex/settings", new { api_url = "http://plex:32400/", api_key = Token })).Content.ReadAsStringAsync();
        Assert.DoesNotContain(Token, saved);
        var listed = await _http.GetStringAsync("/api/plex/accounts");
        Assert.DoesNotContain("-token", listed);
        static IEnumerable<string> Names(string json) => JsonNode.Parse(json)!["accounts"]!.AsArray().Select(a => (string)a!["name"]!);
        Assert.Equal(["Me (owner)", "friend", "Kid"], Names(listed)); // a home member has no plex.tv username
        _namesDown = true;
        Assert.Equal(["me (owner)", "Account 77", "friend"], Names(await _http.GetStringAsync("/api/plex/accounts")));

        async Task<HttpResponseMessage> Test(object body) => await _http.PostAsJsonAsync("/api/plex/test-connection", body);
        Assert.Contains("shared with 2 other accounts.", await (await Test(new { api_url = "http://plex:32400" })).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await Test(new { api_url = "http://evil:32400" })).StatusCode);
        Assert.Contains("\"success\":false", await (await Test(new { api_url = "http://plex:32400", api_key = "friend-token" })).Content.ReadAsStringAsync());
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url.Contains("-token"));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync("/api/plex/accounts", new { accounts = new[] { new { account_id = 1, user_id = 99 } } })).StatusCode);
    }

    [Fact]
    public async Task A_large_library_is_read_page_by_page_until_nothing_is_new()
    {
        await Connect();
        var starts = new List<string>();
        _app.Arr.Respond = (path, _) =>
        {
            if (path == "/library/sections") return Task.FromResult(Json("""{"MediaContainer": {"Directory": [{"key": "1", "type": "movie"}]}}"""));
            var start = int.Parse(System.Web.HttpUtility.ParseQueryString(path.Split('?')[1])["X-Plex-Container-Start"]!);
            starts.Add($"{start}");
            return Task.FromResult(Json($$"""{"MediaContainer": {"Metadata": [{{string.Join(",", Enumerable.Range(start, 500).Select(n => Movie(2000 - n, tmdb: n + 1)))}}] } }"""));
        };
        var plays = await _app.Services.GetRequiredService<PlexApi>().GetPlays(new() { ApiUrl = "http://plex:32400", ApiKey = Token }, Token, 1300, new(), CancellationToken.None);
        Assert.Equal((700, 1301L, 2000L), (plays.Count, plays[0].At, plays[^1].At));
        Assert.Equal(["0", "500", "1000"], starts);
    }

    [Fact] // PLEX-21, PLEX-22
    public async Task What_plays_links_to_the_library_and_can_be_stopped()
    {
        _watched[Token] = (Movie(0), "");
        await Connect();
        await Art();
        var (radarr, sonarr) = (await Id(ArrApp.Radarr), await Id(ArrApp.Sonarr));
        var (usual, answer) = (_app.Arr.Respond, HttpStatusCode.Forbidden);
        var stops = new List<string>();
        _app.Arr.Respond = (path, ct) =>
        {
            if (path.StartsWith("/status/sessions/terminate", StringComparison.Ordinal)) { stops.Add(path); return Task.FromResult(Status(answer)); }
            return path != "/status/sessions" ? usual(path, ct) : Task.FromResult(Json("""
                {"MediaContainer": {"Metadata": [
                  {"sessionKey": "5", "type": "episode", "title": "Pilot", "grandparentTitle": "Lost", "grandparentRatingKey": "20", "parentIndex": 1, "index": 1, "Session": {"id": "s/1"}},
                  {"sessionKey": "6", "type": "movie", "title": "Dune", "ratingKey": "10", "Session": {"id": "s2"}},
                  {"sessionKey": "7", "type": "movie", "title": "Not in Radarr", "ratingKey": "99"}, {"sessionKey": "8", "type": "track", "title": "A song", "ratingKey": "10"}]}}
                """));
        };
        var links = (await _http.GetFromJsonAsync<Dictionary<string, string>>("/api/plex/playing/links"))!;
        Assert.Equal(new() { ["5"] = $"/sonarr/{sonarr}/7/1", ["6"] = $"/radarr/{radarr}/5" }, links);

        async Task<HttpStatusCode> Stop(string id, string? reason) { using var r = await _http.PostAsJsonAsync($"/api/plex/playing/{id}/stop", new { reason }); return r.StatusCode; }
        Assert.Equal(HttpStatusCode.NotFound, await Stop("99", null));
        Assert.Equal(HttpStatusCode.NotFound, await Stop("7", null)); // Plex gave nothing to stop it by
        Assert.Equal(HttpStatusCode.BadRequest, await Stop("5", new string('x', 201)));
        Assert.Empty(stops);
        Assert.Equal(HttpStatusCode.BadGateway, await Stop("5", null)); // refused: it still plays
        answer = HttpStatusCode.OK;
        Assert.Equal(HttpStatusCode.NoContent, await Stop("5", " Bed & sleep "));
        Assert.Equal("/status/sessions/terminate?sessionId=s%2F1&reason=Bed%20%26%20sleep", stops[^1]);
        Assert.Equal(["6", "7", "8"], (await _app.Services.GetRequiredService<PlexPlaying>().Get(default)).Streams.Select(s => s.Id));
    }
}
