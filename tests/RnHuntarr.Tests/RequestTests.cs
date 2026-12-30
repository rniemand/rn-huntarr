using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>REQ: a user asks for a movie or show; an admin has it added, or declines.</summary>
public sealed class RequestTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private HttpClient _admin = null!, _user = null!, _other = null!;
    private Guid _radarr, _sonarr;
    private bool _added, _refuses; // the movie is in Radarr; Radarr won't add one

    public async Task InitializeAsync()
    {
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "movie" when _app.Arr.Requests[^1].Method == HttpMethod.Post => _refuses ? Status(HttpStatusCode.InternalServerError) : Json("{}", HttpStatusCode.Created),
            "movie/lookup?term=heat" or "movie/lookup?term=tmdb:949" => Json($$"""[{"id": {{(_added ? 5 : 0)}}, "title": "Heat", "year": 1995, "tmdbId": 949}, {"id": 8, "title": "Heat 2", "tmdbId": 950}]"""),
            "movie/lookup?term=tmdb:950" => Json("""[{"id": 8, "title": "Heat 2", "tmdbId": 950}]"""),
            "movie/lookup/tmdb?tmdbId=949" => Json("""{"title": "Heat", "year": 1995, "tmdbId": 949}"""),
            "movie" => Json(_added ? """[{"id": 5, "title": "Heat", "year": 1995, "tmdbId": 949, "hasFile": true}]""" : "[]"),
            "series/lookup?term=tvdb:500" => Json("""[{"title": "Firefly", "year": 2002, "tvdbId": 500}]"""),
            "series" => Json("[]"),
            "rootfolder" => Json("""[{"path": "/a"}]"""),
            _ when path.Contains("lookup") => Json("[]"),
            _ => Status(HttpStatusCode.NotFound),
        });
        _admin = _app.Api();
        async Task<Guid> Create(string app)
        {
            using var res = await _admin.PostAsJsonAsync($"/api/apps/{app}/instances", new { api_url = $"http://{app}:1", api_key = "0123456789abcdef0123456789abcdef" });
            return (await res.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
        }
        (_radarr, _sonarr) = (await Create("radarr"), await Create("sonarr"));
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            foreach (var name in new[] { "guest", "other" })
                db.Users.Add(new() { Username = name, Role = UserRole.User, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        (_user, _other) = (await SignIn("guest"), await SignIn("other"));
    }

    private async Task<HttpClient> SignIn(string username)
    {
        var client = _app.Api(signIn: false);
        (await client.PostAsJsonAsync("/api/auth/login", new { username, password = TestApp.Password })).EnsureSuccessStatusCode();
        return client;
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private Task<HttpStatusCode> Ask(HttpClient who, int key) => Post(who, "/api/media/requests", new { instance_id = _radarr, key });
    private static async Task<HttpStatusCode> Post(HttpClient who, string url, object? body = null)
    {
        using var res = await who.PostAsJsonAsync(url, body ?? new { });
        return res.StatusCode;
    }
    private static async Task<List<JsonNode>> List(HttpClient who) => [.. (await who.GetFromJsonAsync<JsonArray>("/api/media/requests"))!.Select(r => r!)];

    [Fact] // REQ-32
    public async Task Another_instance_can_be_asked()
    {
        using var made = await _admin.PostAsJsonAsync("/api/apps/radarr/instances", new { name = "4K", api_url = "http://uhd:1", api_key = "0123456789abcdef0123456789abcdef" });
        var uhd = (await made.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
        async Task<JsonNode> Find(string more = "") => (await _user.GetFromJsonAsync<JsonNode>($"/api/media/requests/search?kind=movie&term=heat{more}"))!;
        Assert.Equal(_radarr, (await Find())["instance_id"]!.GetValue<Guid>());
        Assert.Equal(uhd, (await Find($"&instance={uhd}"))["instance_id"]!.GetValue<Guid>());
        Assert.StartsWith("http://uhd:1/", _app.Arr.Requests[^1].Url);
        using var wrong = await _user.GetAsync($"/api/media/requests/search?kind=movie&term=heat&instance={_sonarr}");
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, await Post(_user, "/api/media/requests", new { instance_id = uhd, key = 949 }));
        Assert.True((await Find($"&instance={uhd}"))["results"]![0]!["requested"]!.GetValue<bool>());
        Assert.False((await Find())["results"]![0]!["requested"]!.GetValue<bool>()); // the other one can be asked as well
        Assert.Equal(uhd, Assert.Single(await List(_user))["instance_id"]!.GetValue<Guid>());
    }

    [Theory] // REQ-28
    [InlineData("https://www.imdb.com/title/tt0113277/?ref_=nv_sr", null, "tt0113277", 0)]
    [InlineData("Heat (1995) https://m.imdb.com/de/title/tt0113277", null, "tt0113277", 0)]
    [InlineData("tt0113277", null, "tt0113277", 0)]
    [InlineData("https://www.themoviedb.org/movie/949-heat?language=en", "movie", null, 949)]
    [InlineData("themoviedb.org/tv/1437/season/1", "show", null, 1437)]
    [InlineData("https://www.imdb.com/name/nm0000199/", "none", null, 0)]
    [InlineData("https://evil.test/title/tt0113277", "none", null, 0)]
    [InlineData("Heat", "none", null, 0)]
    public void Finds_the_title_in_a_link(string text, string? kind, string? imdb, int tmdb) =>
        Assert.Equal(kind == "none" ? null : new(kind, imdb, tmdb), RnHuntarr.Media.TitleLink.Of(text));

    [Fact] // REQ-28
    public async Task A_link_finds_its_title()
    {
        var respond = _app.Arr.Respond;
        _app.Arr.Respond = (path, m) => path.StartsWith("series/lookup?term=imdb", StringComparison.Ordinal) ? Task.FromResult(Status(HttpStatusCode.ServiceUnavailable))
            : respond(path.Replace("term=imdb%3Att0113277", "term=heat").Replace("term=tmdb%3A949", "term=tmdb:949"), m);
        async Task<string> Titles(string kind, string link)
        {
            using var res = await _user.GetAsync($"/api/media/requests/search?kind={kind}&term={Uri.EscapeDataString(link)}");
            return res.IsSuccessStatusCode ? string.Join(", ", (await res.Content.ReadFromJsonAsync<JsonNode>())!["results"]!.AsArray().Select(r => (string)r!["title"]!)) : res.StatusCode.ToString();
        }
        Assert.Equal("Heat, Heat 2", await Titles("movie", "https://www.imdb.com/title/tt0113277/"));
        Assert.Equal("", await Titles("show", "https://www.imdb.com/title/tt0113277/")); // Sonarr answers a movie's id with an error
        Assert.StartsWith("Heat", await Titles("movie", "https://www.themoviedb.org/movie/949-heat"));
        Assert.Equal("", await Titles("show", "https://www.themoviedb.org/movie/949-heat"));
        Assert.Equal("BadRequest", await Titles("movie", "https://example.com/heat"));
    }

    [Fact] // REQ-27
    public async Task A_request_is_approved_as_this_admin_added_last()
    {
        var respond = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path switch
        {
            "qualityprofile" => Task.FromResult(Json("""[{"id": 4, "name": "Any"}, {"id": 6, "name": "HD"}]""")),
            "rootfolder" => Task.FromResult(Json("""[{"path": "/a"}, {"path": "/b"}]""")),
            _ => respond(path, ct),
        };
        (await _admin.PutAsJsonAsync("/api/prefs", new Dictionary<string, string> { [$"rn-huntarr.home.discover.{_radarr}"] = """{"profile": 6, "folder": "/b"}""", [$"rn-huntarr.home.discover.{_sonarr}"] = """{"profile": 99, "folder": "/gone", "episodes": "pilot"}""" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, await Ask(_user, 949));
        var id = (long)Assert.Single(await List(_admin))["id"]!;
        Assert.Equal(HttpStatusCode.Forbidden, await Post(_user, $"/api/media/requests/{id}/approve?usual=true"));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/requests/{id}/approve?usual=true"));
        var sent = JsonNode.Parse(_app.Arr.Requests.Last(q => q.Body?.Contains("Heat") == true).Body!)!;
        Assert.Equal((6, "/b"), ((int)sent["qualityProfileId"]!, (string)sent["rootFolderPath"]!));
        Assert.True((bool)Assert.Single(await List(_admin))["approved"]!);
    }

    [Fact]
    public async Task An_approved_request_is_added_and_answers_everyone_who_asked()
    {
        var hits = (await _user.GetFromJsonAsync<JsonNode>("/api/media/requests/search?kind=movie&term=heat"))!["results"]!.AsArray();
        Assert.Equal([(949, false), (950, true)], hits.Select(h => ((int)h!["key"]!, (bool)h["here"]!)));
        Assert.Equal([null, 8], hits.Select(h => (int?)h!["item_id"])); // REQ-19: where it is in the library
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent, HttpStatusCode.NoContent), (await Ask(_user, 949), await Ask(_user, 949), await Ask(_other, 949)));
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.NotFound), (await Ask(_user, 950), await Ask(_user, 1))); // here already; no such movie
        Assert.Equal((1, 2), ((await List(_user)).Count, (await List(_admin)).Count));

        var id = (long)(await List(_user))[0]["id"]!;
        Assert.Equal("Heat", (string?)(await List(_user))[0]["title"]);
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (await Post(_user, $"/api/media/requests/{id}/approve", new { quality_profile_id = 6 }), await Post(_user, $"/api/media/requests/{id}/decline")));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(_admin, $"/api/media/requests/{id}/approve"));
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Method == HttpMethod.Post);

        _refuses = true;
        Assert.Equal(HttpStatusCode.BadGateway, await Post(_admin, $"/api/media/requests/{id}/approve", new { quality_profile_id = 6 }));
        Assert.All(await List(_admin), r => Assert.Null(r["approved"])); // still waiting
        _refuses = false;
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/requests/{id}/approve", new { quality_profile_id = 6 }));
        Assert.All(await List(_admin), r => Assert.True((bool)r["approved"]!));
        using (var scope = _app.Services.CreateScope()) Assert.All(scope.ServiceProvider.GetRequiredService<HuntarrDb>().MediaRequests, r => Assert.NotNull(r.WaitsSince)); // REQ-30
        var sent = JsonNode.Parse(_app.Arr.Requests.Last(r => r.Method == HttpMethod.Post).Body!)!;
        Assert.Equal((949, 6, "/a", true), ((int)sent["tmdbId"]!, (int)sent["qualityProfileId"]!, (string)sent["rootFolderPath"]!, (bool)sent["addOptions"]!["searchForMovie"]!));
    }

    [Fact] // REQ-04
    public async Task A_declined_request_can_be_approved_after_all_for_everyone_who_asked()
    {
        await Ask(_user, 949);
        await Ask(_other, 949);
        var id = (long)(await List(_user))[0]["id"]!;
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/requests/{id}/decline", new { reason = "On Netflix" }));
        Assert.All(await List(_admin), r => Assert.False((bool)r["approved"]!));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/requests/{id}/approve", new { quality_profile_id = 6 }));
        var all = await List(_admin);
        Assert.Equal(2, all.Count);
        Assert.All(all, r => Assert.Equal((true, null), ((bool)r["approved"]!, (string?)r["reason"])));
    }

    [Fact] // REQ-24
    public async Task A_note_goes_with_a_request()
    {
        Task<HttpStatusCode> With(string? note) => Post(_user, "/api/media/requests", new { instance_id = _radarr, key = 949, note });
        async Task<string?> Note() => (string?)Assert.Single(await List(_admin))["note"];
        Assert.Equal(HttpStatusCode.BadRequest, await With(new string('x', 301)));
        Assert.Equal(HttpStatusCode.NoContent, await With(" The long one "));
        Assert.Equal("The long one", await Note());
        await Post(_admin, $"/api/media/requests/{(await List(_admin))[0]["id"]}/decline");
        Assert.Equal((HttpStatusCode.NoContent, null), (await With(null), await Note())); // another request
    }

    [Fact]
    public async Task What_was_added_by_hand_needs_no_adding()
    {
        await Ask(_user, 949);
        await Ask(_other, 949);
        _added = true;
        var id = (long)(await List(_user))[0]["id"]!;
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/requests/{id}/approve"));
        Assert.All(await List(_admin), r => Assert.True((bool)r["approved"]!));
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task A_declined_request_can_be_asked_again_and_only_your_own_taken_back()
    {
        await Ask(_user, 949);
        Assert.Equal(HttpStatusCode.NoContent, await Post(_user, "/api/media/requests", new { instance_id = _sonarr, key = 500 }));
        var id = (long)(await List(_user)).Single(r => (string?)r["kind"] == "movie")["id"]!;
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/requests/{id}/decline", new { reason = " On Netflix " }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(_admin, $"/api/media/requests/{id}/decline", new { reason = new string('x', 301) }));
        async Task<string?> Reason() => (string?)(await List(_user)).Single(r => (long)r["id"]! == id)["reason"]; // REQ-07
        Assert.Equal("On Netflix", await Reason());
        async Task<JsonNode?> Answer() => (await List(_user)).Single(r => (long)r["id"]! == id)["approved"];
        Assert.False((bool)(await Answer())!);
        await Ask(_user, 949);
        Assert.Null(await Answer());
        Assert.Null(await Reason());

        Assert.Equal(HttpStatusCode.NotFound, (await _other.DeleteAsync($"/api/media/requests/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _user.DeleteAsync($"/api/media/requests/{id}")).StatusCode);
        Assert.Equal("Firefly", (string?)Assert.Single(await List(_user))["title"]);

        // REQ-16
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (await Post(_other, $"/api/media/requests/{id}/restore"), await Post(_admin, $"/api/media/requests/{id}/restore")));
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), (await Post(_user, $"/api/media/requests/{id}/restore"), await Post(_user, $"/api/media/requests/{id}/restore")));
        Assert.Null(await Answer());
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"/api/media/requests/{id}")).StatusCode); // an admin puts back another's
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/requests/{id}/restore"));
        Assert.Equal(2, (await List(_user)).Count);
        await _user.DeleteAsync($"/api/media/requests/{id}");
        await Ask(_user, 949);
        Assert.Equal(HttpStatusCode.Conflict, await Post(_user, $"/api/media/requests/{id}/restore")); // asked for again meanwhile
    }

    [Fact] // REQ-14
    public async Task An_account_can_have_its_requests_added_at_once_and_a_number_a_month()
    {
        var guest = (await _admin.GetFromJsonAsync<JsonArray>("/api/users"))!.Single(u => (string?)u!["username"] == "guest")!["id"];
        async Task<HttpStatusCode> Rules(object rules) => (await _admin.PutAsJsonAsync($"/api/users/{guest}/requests", rules)).StatusCode;
        async Task<int?> Left() => (int?)(await _user.GetFromJsonAsync<JsonNode>("/api/media/requests/rules"))!["left"];
        Assert.Null(await Left());
        Assert.Equal(HttpStatusCode.BadRequest, await Rules(new { requests_per_month = -1 }));
        Assert.Equal(HttpStatusCode.NoContent, await Rules(new { auto_movie_profile = 6, requests_per_month = 1 }));
        Assert.Equal(1, await Left());

        _refuses = true;
        Assert.Equal(HttpStatusCode.NoContent, await Ask(_user, 949)); // it couldn't be added, so it waits for an admin
        Assert.Null(Assert.Single(await List(_admin))["approved"]);
        Assert.Equal(HttpStatusCode.NoContent, (await _user.DeleteAsync($"/api/media/requests/{(await List(_user))[0]["id"]}")).StatusCode);
        Assert.Equal(1, await Left()); // taken back: it doesn't count
        _refuses = false;
        Assert.Equal(HttpStatusCode.OK, await Ask(_user, 949));
        Assert.Equal(6, (int)JsonNode.Parse(_app.Arr.Requests.Last(r => r.Method == HttpMethod.Post).Body!)!["qualityProfileId"]!);
        var one = Assert.Single(await List(_user));
        Assert.True((bool)one["approved"]!);

        Assert.Equal(HttpStatusCode.NoContent, (await _user.DeleteAsync($"/api/media/requests/{one["id"]}")).StatusCode); // off the list, but it was added
        Assert.Empty(await List(_user));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_user, $"/api/media/requests/{one["id"]}/restore")); // REQ-16
        Assert.Single(await List(_user));
        await _user.DeleteAsync($"/api/media/requests/{one["id"]}");
        Assert.Equal((0, HttpStatusCode.Conflict), (await Left(), await Post(_user, "/api/media/requests", new { instance_id = _sonarr, key = 500 })));
        Assert.Equal(HttpStatusCode.NoContent, await Rules(new { requests_per_month = 2 }));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_user, "/api/media/requests", new { instance_id = _sonarr, key = 500 }));
        Assert.Null(Assert.Single(await List(_user))["approved"]);
        Assert.Equal(HttpStatusCode.NoContent, await Ask(_other, 949)); // no rules: an admin answers
        Assert.Equal(HttpStatusCode.Forbidden, (await _user.PutAsJsonAsync($"/api/users/{guest}/requests", new { })).StatusCode);
    }

    [Fact] // REQ-10, REQ-09
    public async Task Seasons_can_be_asked_for_also_of_a_show_that_is_here()
    {
        var (here, two) = (false, 0); // Firefly is in Sonarr with season 1; its season 2 has this many files
        var respond = _app.Arr.Respond;
        const string Seasons = """[{"seasonNumber": 0, "monitored": true}, {"seasonNumber": 1, "monitored": true}, {"seasonNumber": 2, "monitored": true}, {"seasonNumber": 3, "monitored": true}]""";
        string Show() => $$"""{"id": 9, "title": "Firefly", "tvdbId": 500, "monitored": true, "statistics": {"episodeFileCount": 5}, "seasons": [{"seasonNumber": 1, "monitored": true, "statistics": {"episodeFileCount": 5} },{"seasonNumber": 2, "monitored": false, "statistics": {"episodeFileCount": {{two}} } }, {"seasonNumber": 3, "monitored": false}]}""";
        _app.Arr.Respond = (path, ct) => path switch
        {
            "series/lookup?term=tvdb:500" or "series/lookup?term=firefly" => Task.FromResult(Json($$"""[{"id": {{(here ? 9 : 0)}}, "title": "Firefly", "year": 2002, "tvdbId": 500, "seasons": {{Seasons}}}]""")),
            "series" when _app.Arr.Requests[^1].Method == HttpMethod.Get => Task.FromResult(Json(here ? $"[{Show()}]" : "[]")),
            "series" => Task.FromResult(Json("{}", HttpStatusCode.Created)),
            "series/9" => Task.FromResult(Json(Show())),
            "command" => Task.FromResult(Json("""{"id": 1}""", HttpStatusCode.Created)),
            _ when path.StartsWith("queue") => Task.FromResult(Json("""
                {"records": [{"id": 1, "seriesId": 9, "seasonNumber": 2, "downloadId": "a", "size": 1000, "sizeleft": 250, "timeleft": "00:10:00"}, {"id": 2, "seriesId": 9, "seasonNumber": 2, "downloadId": "a", "size": 1000, "sizeleft": 250, "timeleft": "00:10:00"},
                             {"id": 3, "seriesId": 9, "seasonNumber": 3, "downloadId": "b", "size": 1000, "sizeleft": 1000}]}
                """)),
            _ => respond(path, ct),
        };
        Task<HttpStatusCode> AskFor(HttpClient who, params int[]? seasons) => Post(who, "/api/media/requests", new { instance_id = _sonarr, key = 500, seasons });
        async Task<string> Says(HttpClient who) => string.Join(" | ", (await List(who)).OrderBy(r => (long)r["id"]!).Select(r => $"{r["seasons"]?.ToJsonString() ?? "all"} {r["approved"]?.ToJsonString() ?? "-"}{((bool)r["waits"]! ? " waits" : "")}{((bool)r["ready"]! ? " ready" : "")}"));
        async Task Fresh() { using var scope = _app.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<RnHuntarr.Arr.ArrCache>().Invalidate(_sonarr, [9], ["series"], ["series/9"]); }

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (await AskFor(_user), await AskFor(_user, 4), await Post(_user, "/api/media/requests", new { instance_id = _radarr, key = 949, seasons = new[] { 1 } })));
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (await AskFor(_user, 1), await Post(_other, "/api/media/requests", new { instance_id = _sonarr, key = 500 })));
        Assert.Equal("[1] - waits | all - waits", await Says(_admin));
        var id = (long)(await List(_user))[0]["id"]!;
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/requests/{id}/approve", new { quality_profile_id = 6 }));
        var sent = JsonNode.Parse(_app.Arr.Requests.Last(r => r.Method == HttpMethod.Post).Body!)!;
        Assert.Equal([1], sent["seasons"]!.AsArray().Where(s => (bool)s!["monitored"]!).Select(s => (int)s!["seasonNumber"]!));
        Assert.Equal((true, null), ((bool)sent["addOptions"]!["searchForMissingEpisodes"]!, sent["addOptions"]!["monitor"]));

        here = true;
        await Fresh();
        Assert.Equal("[1] true ready | [1,2,3] - waits ready", await Says(_admin)); // who asked for all of it still waits
        var hit = (await _user.GetFromJsonAsync<JsonNode>("/api/media/requests/search?kind=show&term=firefly"))!["results"]![0]!;
        Assert.Equal([(1, true), (2, false), (3, false)], hit["seasons"]!.AsArray().Select(s => ((int)s!["number"]!, (bool)s["here"]!)));
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.NoContent), (await AskFor(_user, 1), await AskFor(_user, 1, 2)));
        Assert.Equal("[2] - waits", await Says(_user));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/requests/{id}/approve"));
        var put = JsonNode.Parse(_app.Arr.Requests.Last(r => r.Method == HttpMethod.Put).Body!)!;
        Assert.Equal([1, 2], put["seasons"]!.AsArray().Where(s => (bool)s!["monitored"]!).Select(s => (int)s!["seasonNumber"]!));
        Assert.Contains("\"seasonNumber\":2", _app.Arr.Requests.Last(r => r.Url.EndsWith("/command")).Body!.Replace(" ", ""));

        var mine = (await _user.GetFromJsonAsync<JsonArray>("/api/media/requests?progress=true"))![0]!;
        Assert.False((bool)mine["wanted"]!); // REQ-29: Sonarr's answer here still has season 2 unmonitored
        Assert.Equal((0.75, 600), ((double)mine["progress"]!, (int)mine["seconds_left"]!)); // of season 2, a pack counted once
        two = 3;
        await Fresh();
        Assert.Equal("[2] true ready", await Says(_user));
    }

    [Theory] // REQ-20
    [InlineData(null, 10, null, null, "home 10"), InlineData(-30, 10, 20, null, "home 10"), InlineData(-200, 20, 10, null, "home 10"), InlineData(-200, -5, 20, null, null)]
    [InlineData(10, null, null, null, "cinemas 10"), InlineData(-10, null, null, null, "only_cinemas"), InlineData(-91, null, null, null, null)]
    [InlineData(null, null, null, "announced", "unknown"), InlineData(null, null, null, "released", null)]
    public void Says_why_a_movie_cannot_be_here_yet(int? cinemas, int? digital, int? physical, string? status, string? expected)
    {
        var now = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset? In(int? days) => days is { } d ? now.AddDays(d) : null;
        Assert.Equal(expected, RnHuntarr.Media.Release.Movie(In(cinemas), In(digital), In(physical), status, now) is { } r ? $"{r.Kind}{(r.At is { } at ? $" {(at - now).Days}" : "")}" : null);
    }

    [Fact] // REQ-20
    public async Task A_request_and_a_hit_say_when_it_comes_out()
    {
        var respond = _app.Arr.Respond;
        var digital = $"{DateTime.UtcNow.AddDays(30):yyyy-MM-dd}T00:00:00Z";
        _app.Arr.Respond = (path, ct) => path switch
        {
            "movie/lookup?term=heat" => Task.FromResult(Json($$"""[{"id": 0, "title": "Heat", "year": 1995, "tmdbId": 949, "digitalRelease": "{{digital}}"}]""")),
            "movie" when _app.Arr.Requests[^1].Method == HttpMethod.Get => Task.FromResult(Json($$"""[{"id": 5, "title": "Heat", "year": 1995, "tmdbId": 949, "hasFile": false, "digitalRelease": "{{digital}}"}]""")),
            _ => respond(path, ct),
        };
        var hit = (await _user.GetFromJsonAsync<JsonNode>("/api/media/requests/search?kind=movie&term=heat"))!["results"]![0]!;
        Assert.Equal("home", (string?)hit["release"]!["kind"]);
        await Ask(_user, 949);
        var mine = Assert.Single(await List(_user));
        Assert.Equal(("home", digital[..10]), ((string)mine["release"]!["kind"]!, ((string)mine["release"]!["at"]!)[..10]));
    }

    [Fact] // REQ-22
    public async Task Missing_episodes_of_a_show_that_is_here_can_be_asked_for()
    {
        var respond = _app.Arr.Respond;
        var (watched, files) = (false, 1);
        string Episodes(bool monitored) => $$"""
            [{"id": 1, "seriesId": 9, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "monitored": true, "airDateUtc": "2002-01-01T00:00:00Z"},
             {"id": 2, "seriesId": 9, "seasonNumber": 1, "episodeNumber": 2, "hasFile": {{(files > 1 ? "true" : "false")}}, "monitored": {{(monitored ? "true" : "false")}}, "airDateUtc": "2002-01-08T00:00:00Z"},
             {"id": 3, "seriesId": 9, "seasonNumber": 1, "episodeNumber": 3, "hasFile": false, "monitored": false, "airDateUtc": "2999-01-08T00:00:00Z"}]
            """;
        string Show() => $$"""{"id": 9, "title": "Firefly", "tvdbId": 500, "monitored": true, "statistics": {"episodeFileCount": {{files}}}, "seasons": [{"seasonNumber": 1, "monitored": true, "statistics": {"episodeFileCount": {{files}}, "episodeCount": 2, "totalEpisodeCount": 3} }]}""";
        _app.Arr.Respond = (path, ct) => Task.FromResult(path.Split('?')[0] switch
        {
            "series/lookup" => Json("""[{"id": 9, "title": "Firefly", "year": 2002, "tvdbId": 500, "seasons": [{"seasonNumber": 1}]}]"""),
            "series" => Json($"[{Show()}]"),
            "series/9" => Json(Show()),
            "episode" => Json(Episodes(watched)),
            "episode/monitor" => Json("[]", HttpStatusCode.Accepted),
            "episodefile" => Json("[]"),
            "command" => Json("""{"id": 1}""", HttpStatusCode.Created),
            _ => respond(path, ct).Result,
        });
        Task<HttpStatusCode> Rest(Guid instance, int key, int season) => Post(_user, "/api/media/requests", new { instance_id = instance, key, seasons = new[] { season }, rest = true });
        watched = true;
        Assert.Equal(HttpStatusCode.Conflict, await Rest(_sonarr, 500, 1)); // Sonarr looks for it already
        watched = false;
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (await Rest(_sonarr, 500, 1), await Rest(_sonarr, 500, 1)));
        var mine = Assert.Single(await List(_user));
        Assert.Equal((true, true, false, "[1]"), ((bool)mine["rest"]!, (bool)mine["waits"]!, (bool)mine["ready"]!, mine["seasons"]!.ToJsonString()));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/requests/{mine["id"]}/approve"));
        Assert.Contains(_app.Arr.Requests, r => r.Method == HttpMethod.Put && r.Url.EndsWith("/episode/monitor") && r.Body!.Replace(" ", "").Contains("[2,3]")); // also the one to come
        Assert.Contains(_app.Arr.Requests, r => r.Method == HttpMethod.Post && r.Url.EndsWith("/command"));

        files = 2;
        using (var scope = _app.Services.CreateScope()) await scope.ServiceProvider.GetRequiredService<RnHuntarr.Arr.ArrCache>().Invalidate(_sonarr, [9], ["series"], ["series/9"]);
        Assert.True((bool)Assert.Single(await List(_user))["ready"]!);
        Assert.Equal(HttpStatusCode.Conflict, await Rest(_sonarr, 500, 1)); // every one that aired is here
    }

    [Fact] // REQ-23
    public async Task Music_is_asked_for_by_its_id_and_waits_for_an_admin()
    {
        const string Artist = "a74b1b7f-71a5-4011-9441-d0b5e4122711", Album = "b1392450-e666-3926-a536-22c65f834433", Gone = "00000000-0000-0000-0000-000000000001";
        using var created = await _admin.PostAsJsonAsync("/api/apps/lidarr/instances", new { api_url = "http://lidarr:1", api_key = "0123456789abcdef0123456789abcdef" });
        var lidarr = (await created.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
        var respond = _app.Arr.Respond;
        var here = false;
        var artist = $$"""{"id": {{0}}, "artistName": "Radiohead", "foreignArtistId": "{{Artist}}"}""";
        _app.Arr.Respond = (path, ct) => Task.FromResult(path.Split('?')[0] switch
        {
            "artist/lookup" => path.Contains(Gone) ? Json("[]") : Json($"[{artist}]"),
            "album/lookup" => path.Contains(Gone) ? Json("[]") : Json($$"""[{"title": "OK Computer", "foreignAlbumId": "{{Album}}", "releaseDate": "1997-05-21T00:00:00Z", "artist": {{artist}}}]"""),
            "artist" when _app.Arr.Requests[^1].Method == HttpMethod.Post => Json("{}", HttpStatusCode.Created),
            "artist" => Json(here ? $$"""[{"id": 4, "artistName": "Radiohead", "foreignArtistId": "{{Artist}}", "statistics": {"trackFileCount": 3} }]""" : "[]"),
            "album" => Json(here ? $$"""[{"id": 6, "artistId": 4, "title": "OK Computer", "foreignAlbumId": "{{Album}}", "monitored": false}]""" : "[]"),
            "album/monitor" => Json("{}", HttpStatusCode.Accepted),
            "command" => Json("""{"id": 1}""", HttpStatusCode.Created),
            "metadataprofile" => Json("""[{"id": 1, "name": "Standard"}]"""),
            "qualityprofile" => Json("""[{"id": 6, "name": "Any"}]"""),
            _ => respond(path, ct).Result,
        });
        var guest = (await _admin.GetFromJsonAsync<JsonArray>("/api/users"))!.Single(u => (string?)u!["username"] == "guest")!["id"];
        (await _admin.PutAsJsonAsync($"/api/users/{guest}/requests", new { auto_movie_profile = 6, auto_show_profile = 6 })).EnsureSuccessStatusCode();
        Task<HttpStatusCode> AskFor(string mbid, bool album) => Post(_user, "/api/media/requests", new { instance_id = lidarr, mbid, album });
        async Task<JsonNode> Hit(string kind) => (await _user.GetFromJsonAsync<JsonNode>($"/api/media/requests/search?kind={kind}&term=x"))!["results"]![0]!;
        Assert.Equal((Album, "Radiohead", 1997, false), ((string)(await Hit("album"))["mbid"]!, (string)(await Hit("album"))["artist"]!, (int)(await Hit("album"))["year"]!, (bool)(await Hit("album"))["requested"]!));

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NoContent, HttpStatusCode.NoContent, HttpStatusCode.NoContent), (await AskFor(Gone, false), await AskFor(Artist, false), await AskFor(Album, true), await AskFor(Album, true)));
        var list = await List(_user);
        Assert.Equal(["album OK Computer Radiohead", "artist Radiohead "], list.Select(r => $"{r["kind"]} {r["title"]} {r["artist"]}").Order());
        Assert.All(list, r => Assert.True((bool)r["waits"]!)); // whatever this user's rules for movies and shows
        Assert.True((bool)(await Hit("artist"))["requested"]!);
        long Id(string kind) => (long)list.Single(r => (string?)r["kind"] == kind)["id"]!;
        Assert.Equal(HttpStatusCode.BadRequest, await Post(_admin, $"/api/media/requests/{Id("artist")}/approve"));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/requests/{Id("artist")}/approve", new { quality_profile_id = 6 }));
        var sent = JsonNode.Parse(_app.Arr.Requests.Last(r => r.Method == HttpMethod.Post && r.Url.EndsWith("/artist")).Body!)!;
        Assert.Equal((Artist, 6), ((string)sent["foreignArtistId"]!, (int)sent["qualityProfileId"]!));

        here = true;
        using (var scope = _app.Services.CreateScope()) await scope.ServiceProvider.GetRequiredService<RnHuntarr.Arr.ArrCache>().Invalidate(lidarr, "artists", "albums");
        Assert.Equal((true, 4), ((bool)(await List(_user)).Single(r => (string?)r["kind"] == "artist")["ready"]!, (int)(await List(_user)).Single(r => (string?)r["kind"] == "artist")["item_id"]!));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/requests/{Id("album")}/approve")); // its artist is here: no profile to choose
        Assert.Contains("6", _app.Arr.Requests.Last(r => r.Url.EndsWith("/album/monitor")).Body);
        Assert.Contains("AlbumSearch", _app.Arr.Requests.Last(r => r.Url.EndsWith("/command")).Body);
        Assert.Equal(HttpStatusCode.Conflict, await Post(_other, "/api/media/requests", new { instance_id = lidarr, mbid = Artist, album = false }));
    }

    [Fact] // REQ-21
    public async Task Popular_movies_are_suggested_without_those_asked_for()
    {
        var respond = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path.StartsWith("importlist/movie") ? Task.FromResult(Json("""
            [{"title": "Heat", "year": 1995, "tmdbId": 949, "isExisting": false, "isExcluded": false, "isTrending": true, "certification": "R"}, {"title": "Here", "tmdbId": 5, "isExisting": true, "isTrending": true},
             {"title": "Family", "year": 2020, "tmdbId": 951, "isPopular": true, "certification": "PG"}]
            """)) : path == "qualityprofile" ? Task.FromResult(Json("[]")) : respond(path, ct);
        async Task<string> Titles(string kind) => string.Join(",", (await _user.GetFromJsonAsync<JsonNode>($"/api/media/requests/suggestions?kind={kind}"))!["results"]!.AsArray().Select(r => (string)r!["title"]!));
        Assert.Equal("Heat,Family", await Titles("movie"));
        await Ask(_user, 949);
        Assert.Equal(("Family", "", ""), (await Titles("movie"), await Titles("show"), await Titles("artist"))); // no TMDB key, no Lidarr
    }
}
