using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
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
    private readonly TestApp _app = new();
    private readonly HttpClient _http;
    private bool _radarrDown;
    private string _history = """{"records": []}""";

    public MediaTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) =>
        {
            if (_radarrDown && path.StartsWith("movie", StringComparison.Ordinal)) throw new HttpRequestException(HttpRequestError.ConnectionError);
            return Task.FromResult(path.Split('?')[0] switch
            {
                "movie" => Json(MovieJson),
                "series" => Json(SeriesJson),
                "episode" => Json(EpisodeJson),
                "episode/3" => Json(JsonNode.Parse(EpisodeJson)![2]!.ToJsonString()),
                "history" => Json(_history),
                "episodefile" or "qualityprofile" => Json("[]"),
                _ => Json("{}"),
            });
        };
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _app.DisposeAsync();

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
        Assert.Equal(["Dune", "Firefly"], titles.Where(t => t!["listed"] is not null).Select(t => (string)t!["title"]!).Order());
        Assert.True(await On(radarr, 1));

        await Send(HttpMethod.Delete, $"/api/media/{radarr}/list/1");
        await Send(HttpMethod.Delete, $"/api/media/{radarr}/list/1");
        Assert.Equal((false, "Firefly"), (await On(radarr, 1), Row(await Home(), "list")));
        await Send(HttpMethod.Put, $"/api/media/{Guid.NewGuid()}/list/1", HttpStatusCode.NotFound);
        await Send(HttpMethod.Put, $"/api/media/{await Create("lidarr", "music")}/list/1", HttpStatusCode.NotFound);
    }

    private Task<HttpResponseMessage> Mark(Guid instance, object body) => _http.PutAsync($"/api/media/{instance}/watched", JsonContent.Create(body));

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
}
