using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Arr;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>LIB-26: the global search across every Sonarr, Radarr and Lidarr instance.</summary>
public sealed class SearchTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public SearchTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "series" => Json("""[{"id": 7, "title": "Firefly", "year": 2002, "titleSlug": "firefly", "images": [{"coverType": "poster", "url": "/MediaCover/7/poster.jpg?lastWrite=1"}]}, {"id": 8, "title": "Dark", "year": 2017}]"""),
            "episode?seriesId=7" => Json("""[{"seriesId": 7, "seasonNumber": 1, "episodeNumber": 1, "title": "Serenity"}, {"seriesId": 7, "seasonNumber": 1, "episodeNumber": 2, "title": "The Train Job"}]"""),
            "episodefile?seriesId=7" or "episodefile?seriesId=8" => Json("[]"),
            "episode?seriesId=8" => Json("""[{"seriesId": 8, "seasonNumber": 1, "episodeNumber": 1, "title": "Secrets"}, {"seriesId": 8, "seasonNumber": 1, "episodeNumber": 2, "title": null}]"""),
            "movie" => Json("""[{"id": 3, "title": "Serenity", "year": 2005, "titleSlug": "serenity-2005"}, {"id": 4, "title": "Dark City", "year": 1998}]"""),
            "artist" => Json("""[{"id": 2, "artistName": "Portishead", "foreignArtistId": "p-1"}]"""),
            "album" => Json("""[{"id": 20, "artistId": 2, "title": "Dummy", "foreignAlbumId": "d-1"}]"""),
            "track?artistId=2" => Json("""[{"id": 201, "albumId": 20, "title": "Sour Times", "hasFile": true, "trackFileId": 9}, {"id": 202, "albumId": 20, "title": "Dark Train"}]"""),
            _ => Status(HttpStatusCode.NotFound),
        });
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

    private async Task<JsonArray> Search(string q, string options = "")
    {
        using var res = await _http.GetAsync($"/api/search?q={Uri.EscapeDataString(q)}{options}");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsArray();
    }

    [Fact]
    public async Task Finds_shows_episodes_movies_artists_albums_and_tracks_best_first()
    {
        var sonarr = await Create("sonarr");
        var radarr = await Create("radarr");
        var lidarr = await Create("lidarr");

        var serenity = await Search("serenity");
        Assert.Equal((9, true), ((int)(await Search("sour times"))[0]!["song"]!["track_file_id"]!, (bool)(await Search("sour times"))[0]!["song"]!["has_file"]!)); // UI-52: playable
        Assert.Equal(["Movie", "Episode"], serenity.Select(h => h!["kind"]!.GetValue<string>())); // same title: the movie first
        Assert.Equal($"/radarr/{radarr}/3", serenity[0]!["path"]!.GetValue<string>());
        Assert.Equal("http://radarr:8989/movie/serenity-2005", serenity[0]!["link"]!.GetValue<string>());
        Assert.Equal($"/sonarr/{sonarr}/7/1", serenity[1]!["path"]!.GetValue<string>());
        Assert.Equal("Firefly · S01E01", serenity[1]!["subtitle"]!.GetValue<string>());
        Assert.Null(serenity[0]!["image"]); // LIB-45: the movie has none; the episode shows its show's poster
        Assert.Equal($"/api/instances/{sonarr}/cover/7/poster.jpg", serenity[1]!["image"]!.GetValue<string>());

        Assert.All(serenity, h => Assert.Null(h!["watch_id"])); // UI-78: neither is downloaded

        var dark = await Search("dark");
        Assert.Equal(["Dark", "Dark City", "Dark Train", "Secrets"], dark.Select(h => h!["title"]!.GetValue<string>()));
        Assert.Equal($"/lidarr/{lidarr}/2/20", dark[2]!["path"]!.GetValue<string>());
        Assert.Equal("http://lidarr:8989/album/d-1", dark[2]!["link"]!.GetValue<string>());

        // every word, across the episode title and its show
        Assert.Equal(["The Train Job"], (await Search("firefly train")).Select(h => h!["title"]!.GetValue<string>()));
        Assert.Equal("Portishead", (await Search("portis"))[0]!["title"]!.GetValue<string>());
        Assert.Empty(await Search(""));
        Assert.Empty(await Search("zzz"));
    }

    [Fact] // QUEUE-05
    public async Task Finds_songs_by_title_artist_or_album()
    {
        await Create("sonarr");
        var lidarr = await Create("lidarr");
        async Task<JsonNode> Songs(string q, string field = "") =>
            JsonNode.Parse(await _http.GetStringAsync($"/api/songs?q={Uri.EscapeDataString(q)}{(field == "" ? "" : $"&field={field}")}"))!;
        string[] Titles(JsonNode r) => r["songs"]!.AsArray().Select(s => s!["title"]!.GetValue<string>()).ToArray();

        var byArtist = await Songs("portishead");
        Assert.True(byArtist["complete"]!.GetValue<bool>());
        Assert.Equal(["Dark Train", "Sour Times"], byArtist["songs"]!.AsArray().Select(s => s!["title"]!.GetValue<string>()));
        var sour = byArtist["songs"]![1]!;
        Assert.Equal((lidarr, 201, 2, 20, "Portishead", "Dummy", true), (sour["instance_id"]!.GetValue<string>(), sour["track_id"]!.GetValue<int>(),
            sour["artist_id"]!.GetValue<int>(), sour["album_id"]!.GetValue<int>(), sour["artist"]!.GetValue<string>(), sour["album"]!.GetValue<string>(),
            sour["has_file"]!.GetValue<bool>()));
        Assert.Equal(["Sour Times"], (await Songs("sour")).AsObject()["songs"]!.AsArray().Select(s => s!["title"]!.GetValue<string>()));
        Assert.Equal(2, (await Songs("dummy"))["songs"]!.AsArray().Count); // by album
        Assert.Empty((await Songs("serenity"))["songs"]!.AsArray()); // not a song
        Assert.Empty((await Songs(" "))["songs"]!.AsArray());
        // a field narrows the match: artist and album list all their songs, title matches the title alone
        Assert.Equal(["Dark Train", "Sour Times"], Titles(await Songs("portis", "artist")));
        Assert.Empty(Titles(await Songs("sour", "artist")));
        Assert.Equal(["Dark Train", "Sour Times"], Titles(await Songs("dum", "album")));
        Assert.Empty(Titles(await Songs("portishead", "title")));
        Assert.Equal(["Dark Train"], Titles(await Songs("dark", "title")));
    }

    [Fact]
    public async Task Skips_an_instance_that_fails_and_caps_at_ten()
    {
        await Create("radarr");
        await Create("sonarr");
        _app.Arr.Respond = (path, _) => Task.FromResult(path == "movie"
            ? Json("[" + string.Join(",", Enumerable.Range(1, 15).Select(n => $$"""{"id": {{n}}, "title": "Movie {{n}}", "year": 2000}""")) + "]")
            : Status(HttpStatusCode.InternalServerError));

        Assert.Equal(10, (await Search("movie")).Count);
        Assert.Equal(10, (await Search("movi")).Count);
        // both libraries read once: the failed one is not asked again on the next keystroke
        Assert.Equal(1, _app.Arr.Requests.Count(r => r.Url.EndsWith("/series")));
        Assert.Equal(1, _app.Arr.Requests.Count(r => r.Url.EndsWith("/movie")));
    }

    [Fact]
    public async Task Searches_one_library_and_leaves_out_episodes_and_tracks_when_asked()
    {
        await Create("sonarr");
        await Create("radarr");
        await Create("lidarr");

        // LIB-44: titles only builds no deep part, so no per-show or per-artist reads
        Assert.Equal(["Dark", "Dark City"], (await Search("dark", "&deep=false")).Select(h => h!["title"]!.GetValue<string>()));
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url.Contains("episode?") || r.Url.Contains("track?"));
        Assert.Equal(["Dark City"], (await Search("dark", "&deep=false&library=radarr")).Select(h => h!["title"]!.GetValue<string>()));
        Assert.Equal(["Dark Train"], (await Search("dark", "&library=lidarr")).Select(h => h!["title"]!.GetValue<string>()).Where(t => t != "Dummy"));
        using var bad = await _http.GetAsync("/api/search?q=dark&library=readarr");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Reads_through_the_library_cache()
    {
        var radarr = await Create("radarr");
        using (var page = await _http.GetAsync($"/api/instances/{radarr}/movies")) Assert.Equal(HttpStatusCode.OK, page.StatusCode);

        Assert.Equal("Serenity", (await Search("serenity"))[0]!["title"]!.GetValue<string>());
        Assert.Equal(1, _app.Arr.Requests.Count(r => r.Url.EndsWith("/movie"))); // LIB-44: the library page's entry, not a second read
    }

    private async Task<(string[] Titles, bool Partial)> Quick(string q)
    {
        using var res = await _http.GetAsync($"/api/search?q={Uri.EscapeDataString(q)}&quick=true");
        return ([.. JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsArray().Select(h => h!["title"]!.GetValue<string>())], res.Headers.Contains("X-Search-Partial"));
    }

    [Fact] // LIB-70
    public async Task A_quick_search_answers_without_the_library_still_being_read()
    {
        await Create("sonarr");
        await Create("radarr");
        var (respond, radarr) = (_app.Arr.Respond, new TaskCompletionSource());
        _app.Arr.Respond = async (path, body) =>
        {
            if (path == "movie") await radarr.Task;
            return await respond(path, body);
        };

        await Search("dark", "&library=sonarr"); // Sonarr is in
        var first = await Quick("dark");
        Assert.True(first.Partial);
        Assert.Contains("Dark", first.Titles);
        Assert.DoesNotContain("Dark City", first.Titles);

        radarr.SetResult();
        Assert.Contains("Dark City", (await Search("dark")).Select(h => h!["title"]!.GetValue<string>()));
        Assert.False((await Quick("dark")).Partial);
    }

    [Fact] // LIB-70
    public async Task While_a_changed_list_is_read_again_the_last_snapshot_answers_without_what_changed()
    {
        var radarr = Guid.Parse(await Create("radarr"));
        Assert.Equal(2, (await Search("i")).Count);
        var (respond, slow) = (_app.Arr.Respond, new TaskCompletionSource());
        _app.Arr.Respond = async (path, body) =>
        {
            if (path != "movie") return await respond(path, body);
            await slow.Task;
            return Json("""[{"id": 4, "title": "Dark City", "year": 1998}, {"id": 5, "title": "Alien", "year": 1979}]""");
        };
        var cache = _app.Services.GetRequiredService<ArrCache>();

        await cache.Invalidate(radarr, "movies", "movie/3"); // deleted: gone at once, the rest still found
        var during = await Quick("i");
        Assert.True(during.Partial);
        Assert.Equal(["Dark City"], during.Titles);

        slow.SetResult();
        Assert.Equal(["Alien", "Dark City"], (await Search("i")).Select(h => h!["title"]!.GetValue<string>()));
    }

    [Fact] // LIB-70, CACHE-08/09
    public async Task A_dropped_library_leaves_nothing_to_find_until_it_is_read_again()
    {
        var radarr = Guid.Parse(await Create("radarr"));
        Assert.Single(await Search("serenity"));
        var never = new TaskCompletionSource<HttpResponseMessage>();
        _app.Arr.Respond = (_, _) => never.Task;

        await _app.Services.GetRequiredService<ArrCache>().Drop(radarr);
        var after = await Quick("serenity");
        Assert.Empty(after.Titles);
        Assert.True(after.Partial);
        never.SetResult(Status(HttpStatusCode.NotFound));
    }

    [Theory]
    [InlineData("dark", "Dark", 1000)]
    [InlineData("dark", "Dark City", 795)]
    [InlineData("city", "Dark City", 595)]
    [InlineData("ark", "Dark", 399)]
    [InlineData("firefly job", "The Train Job", 0)]
    [InlineData("spiderman", "Spider-Man: Homecoming", 388)] // LIB-105: punctuation, accents and spaces don't matter
    [InlineData("wall-e", "WALL·E", 1000)]
    [InlineData("walle", "WALL·E", 399)]
    [InlineData("amelie", "Amélie", 1000)]
    [InlineData("ocean's eleven", "Ocean’s Eleven", 1000)]
    [InlineData("!!!", "!!!", 1000)]
    [InlineData("hear", "The Ark", 0)] // not from inside a word into the next
    public void Scores_title_matches(string q, string title, int score) => Assert.Equal(score, SearchIndex.Score(q, title, null));

    [Fact]
    public void Words_may_match_the_subtitle() => Assert.True(SearchIndex.Score("firefly job", "The Train Job", "Firefly · S01E02") > 0);

    [Theory] // LIB-107
    [InlineData("godfahter", "The Godfather", 1)]
    [InlineData("interstelar", "Interstellar", 1)]
    [InlineData("spidermn", "Spider-Man", 1)]
    [InlineData("the godfathr", "The Godfather", 1)]
    [InlineData("interstal", "Interstellar", 1)] // not typed to its end
    [InlineData("amelei", "Amélie", 1)]
    [InlineData("dark", "Bark", 1)]
    [InlineData("dark waters", "Dark later", null)]
    [InlineData("arc", "Ark", null)] // too short to guess
    [InlineData("dune", "Fargo", null)]
    [InlineData("godfather zzzz", "The Godfather", null)]
    [InlineData("!!!", "Dune", null)]
    public void Counts_slips(string q, string title, int? typos) => Assert.Equal(typos, new SearchQuery(q).Typos(SearchQuery.Plain(title)));

    [Fact] // LIB-107
    public async Task A_misspelt_name_finds_what_is_named_almost_like_it()
    {
        await Create("radarr");
        async Task<(string, bool)> Ask(string q)
        {
            using var res = await _http.GetAsync($"/api/search?q={q}");
            return (string.Join(", ", JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsArray().Select(h => (string)h!["title"]!)), res.Headers.Contains("X-Search-Close"));
        }
        Assert.Equal(("Serenity", true), await Ask("serentiy"));
        Assert.Equal(("Serenity", false), await Ask("serenity"));
        Assert.Equal(("", false), await Ask("zzzzzz"));
    }
}
