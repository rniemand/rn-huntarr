using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

public sealed class ProwlarrTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public ProwlarrTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path == "system/status" ? Json("""{"appName": "Prowlarr", "version": "1.30.2.4939"}""")
            : path == "indexer" ? Json("""
                [{"id": 1, "name": "NZBgeek", "enable": true, "protocol": "usenet", "capabilities": {"categories": [{"id": 1000, "name": "Console",
                   "subCategories": [{"id": 100050, "name": "Emulation"}]}, {"id": 100010, "name": "Retro"}]}},
                 {"id": 2, "name": "1337x", "enable": false, "protocol": "torrent", "capabilities": {"categories": [{"id": 100099, "name": "Torrent only"}]}},
                 {"id": 3, "name": "DrunkenSlug", "enable": true, "protocol": "usenet", "capabilities": {"categories": [{"id": 100050, "name": "Emulation"}]}},
                 {"id": 4, "name": "Off", "enable": false, "protocol": "usenet", "capabilities": {"categories": [{"id": 100077, "name": "Disabled"}]}}]
                """)
            : path.StartsWith("search?") ? Json(SearchResults)
            : path == "indexer/categories" ? Json("""[{"id": 2000, "name": "Movies", "subCategories": [{"id": 2040, "name": "Movies/HD", "subCategories": []}]}, {"id": 5000, "name": "TV", "subCategories": []}, {"name": "broken"}]""")
            : path.Contains("mode=get_cats") ? Json("""{"categories": ["*", "movies", "tv"]}""")
            : path.Contains("mode=addurl") ? Json("""{"status": true, "nzo_ids": ["SABnzbd_nzo_1"]}""")
            : Status(HttpStatusCode.NotFound));
    }

    private const string DownloadUrl = "http://prowlarr:9696/1/download?apikey=" + Key + "&link=abc";
    private const string SearchResults = """
        [{"guid": "a", "indexerId": 1, "indexer": "NZBgeek", "title": "Old.Release", "size": 1000, "publishDate": "2020-01-01T00:00:00Z",
          "grabs": 3, "protocol": "usenet", "downloadUrl": "http://prowlarr:9696/1/download?apikey=0123456789abcdef0123456789abcdef&link=old",
          "categories": [{"id": 100045, "name": "HD Movies"}, {"id": 2000, "name": "Movies"}, {"id": 2040, "name": "Movies/HD"}]},
         {"guid": "b", "indexerId": 2, "indexer": "1337x", "title": "Torrent.Release", "size": 2000, "publishDate": "2021-01-01T00:00:00Z",
          "protocol": "torrent", "downloadUrl": "http://prowlarr:9696/2/download?apikey=0123456789abcdef0123456789abcdef&link=t"},
         {"guid": "c", "indexerId": 1, "indexer": "NZBgeek", "title": "New.Release", "size": 3000, "publishDate": "2022-01-01T00:00:00Z",
          "protocol": "usenet", "downloadUrl": "http://prowlarr:9696/1/download?apikey=0123456789abcdef0123456789abcdef&link=abc",
          "categories": [{"id": 100050, "name": "Emulation"}]}]
        """;

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<JsonArray> Search(string query)
    {
        var res = await _http.GetAsync($"/api/prowlarr/search?query={Uri.EscapeDataString(query)}");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var text = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Key, text); // download links carry Prowlarr's key, so they never reach the browser
        return JsonNode.Parse(text)!.AsArray();
    }

    [Fact]
    public async Task Search_returns_usenet_results_newest_first_and_sends_one_to_the_primary_sabnzbd()
    {
        await Put(new { api_url = "http://prowlarr:9696", api_key = Key });
        var sab = await _http.PostAsJsonAsync("/api/sabnzbd/instances", new { api_url = "http://sab:8080", api_key = Key });
        var sabId = (await sab.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<string>();

        var results = await Search("some film");
        Assert.Equal(["New.Release", "Old.Release"], results.Select(r => r!["title"]!.GetValue<string>()));
        Assert.Equal(("NZBgeek", 3000L), (results[0]!["indexer"]!.GetValue<string>(), results[0]!["size"]!.GetValue<long>()));
        // PSRCH-08: the most specific standard category, else the indexer's own
        Assert.Equal(["Emulation", "Movies/HD"], results.Select(r => r!["category"]!.GetValue<string>()));
        Assert.Equal([100050, 2040], results.Select(r => r!["category_id"]!.GetValue<int>()));
        Assert.Contains("query=some film&type=search", Uri.UnescapeDataString(_app.Arr.Requests.Single(r => r.Url.Contains("/search?")).Url));

        var cats = await _http.GetFromJsonAsync<JsonObject>($"/api/sabnzbd/instances/{sabId}/categories");
        Assert.Equal(["*", "movies", "tv"], cats!["categories"]!.AsArray().Select(c => c!.GetValue<string>()));

        var sent = await _http.PostAsJsonAsync("/api/prowlarr/send", new { id = results[0]!["id"]!.GetValue<string>(), category = "movies" });
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        var add = _app.Arr.Requests.Single(r => r.Url.Contains("mode=addurl"));
        Assert.StartsWith("http://sab:8080/api?", add.Url);
        Assert.Contains($"name={Uri.EscapeDataString(DownloadUrl)}", add.Url);
        Assert.Contains("nzbname=New.Release", add.Url);
        Assert.Contains("cat=movies", add.Url);

        // PSRCH-06: the send is kept, and a later search flags the same title.
        var again = await Search("some film");
        Assert.NotNull(again.Single(r => r!["title"]!.GetValue<string>() == "New.Release")!["sent_at"]);
        Assert.Null(again.Single(r => r!["title"]!.GetValue<string>() == "Old.Release")!["sent_at"]);
        var sentList = await _http.GetFromJsonAsync<JsonArray>("/api/prowlarr/sent");
        var row = Assert.Single(sentList!)!;
        Assert.Equal(1, await _http.GetFromJsonAsync<int>("/api/prowlarr/sent/count")); // HOME-07
        Assert.Equal(("New.Release", "NZBgeek", "movies"),
            (row["title"]!.GetValue<string>(), row["indexer"]!.GetValue<string>(), row["category"]!.GetValue<string>()));
        Assert.DoesNotContain(Key, sentList!.ToJsonString());

        // PSRCH-10: a send can be deleted, and the title is no longer flagged
        var sentId = row["id"]!.GetValue<long>();
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/prowlarr/sent/{sentId}")).StatusCode);
        Assert.Empty((await _http.GetFromJsonAsync<JsonArray>("/api/prowlarr/sent"))!);
        Assert.Equal(0, await _http.GetFromJsonAsync<int>("/api/prowlarr/sent/count"));
        Assert.Null((await Search("some film")).Single(r => r!["title"]!.GetValue<string>() == "New.Release")!["sent_at"]);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"/api/prowlarr/sent/{sentId}")).StatusCode);
    }

    [Fact]
    public async Task Categories_are_flattened_and_narrow_a_search()
    {
        Assert.Equal(HttpStatusCode.Conflict, (await _http.GetAsync("/api/prowlarr/categories")).StatusCode);
        await Put(new { api_url = "http://prowlarr:9696", api_key = Key });

        var cats = await _http.GetFromJsonAsync<JsonArray>("/api/prowlarr/categories");
        Assert.Equal([(2000, "Movies"), (2040, "Movies/HD"), (5000, "TV"), (100050, "Emulation (NZBgeek, DrunkenSlug)"), (100010, "Retro (NZBgeek)")],
            cats!.Select(c => (c!["id"]!.GetValue<int>(), c["name"]!.GetValue<string>())));

        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/prowlarr/search?query=x&category=2040")).StatusCode);
        Assert.EndsWith("&categories=2040", _app.Arr.Requests.Single(r => r.Url.Contains("/search?")).Url);
        // A blank search needs a category: it lists the category's latest releases.
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/prowlarr/search?query=&category=2040")).StatusCode);
        Assert.Contains("/search?query=&type=search&limit=100&categories=2040", _app.Arr.Requests.Last(r => r.Url.Contains("/search?")).Url);
        await Search("y");
        Assert.DoesNotContain("categories=", _app.Arr.Requests.Last(r => r.Url.Contains("/search?")).Url);
    }

    [Fact]
    public async Task Indexers_are_the_enabled_usenet_ones_and_narrow_a_search()
    {
        Assert.Equal(HttpStatusCode.Conflict, (await _http.GetAsync("/api/prowlarr/indexers")).StatusCode);
        await Put(new { api_url = "http://prowlarr:9696", api_key = Key });

        var list = await _http.GetFromJsonAsync<JsonArray>("/api/prowlarr/indexers");
        Assert.Equal([(3, "DrunkenSlug"), (1, "NZBgeek")], list!.Select(i => (i!["id"]!.GetValue<int>(), i["name"]!.GetValue<string>())));

        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/prowlarr/search?query=x&category=2040&indexer=3")).StatusCode);
        Assert.EndsWith("&categories=2040&indexerIds=3", _app.Arr.Requests.Single(r => r.Url.Contains("/search?")).Url);
    }

    [Fact]
    public async Task Send_needs_a_known_result_a_category_and_a_sabnzbd()
    {
        await Put(new { api_url = "http://prowlarr:9696", api_key = Key });
        var id = (await Search("x"))[0]!["id"]!.GetValue<string>();

        Assert.Equal(HttpStatusCode.Conflict, (await _http.PostAsJsonAsync("/api/prowlarr/send", new { id, category = "tv" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/prowlarr/send", new { id, category = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await _http.PostAsJsonAsync("/api/prowlarr/send", new { id = "unknown", category = "tv" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("/api/prowlarr/search?query=")).StatusCode);
    }

    private async Task<JsonObject> Put(object body)
    {
        var res = await _http.PutAsJsonAsync("/api/prowlarr/settings", body);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private async Task<JsonObject> Test(object body) =>
        (await (await _http.PostAsJsonAsync("/api/prowlarr/test-connection", body)).Content.ReadFromJsonAsync<JsonObject>())!;

    [Fact]
    public async Task Settings_save_without_returning_the_key_and_status_reads_the_version()
    {
        Assert.False((await _http.GetFromJsonAsync<JsonObject>("/api/prowlarr/status"))!["configured"]!.GetValue<bool>());

        var saved = await Put(new { api_url = "http://prowlarr:9696/", api_key = Key });
        Assert.Equal(("http://prowlarr:9696", true), (saved["api_url"]!.GetValue<string>(), saved["has_api_key"]!.GetValue<bool>()));
        Assert.DoesNotContain(Key, saved.ToJsonString());
        Assert.True((await Put(new { enabled = true }))["has_api_key"]!.GetValue<bool>()); // a partial save keeps the key

        var status = await _http.GetFromJsonAsync<JsonObject>("/api/prowlarr/status");
        Assert.Equal((true, "1.30.2.4939"), (status!["online"]!.GetValue<bool>(), status["version"]!.GetValue<string>()));
        Assert.Equal((4, 2), (status["indexers"]!.GetValue<int>(), status["enabled_indexers"]!.GetValue<int>()));
        var request = _app.Arr.Requests.Single(r => r.Url.EndsWith("/indexer"));
        Assert.Equal(("http://prowlarr:9696/api/v1/indexer", Key), (request.Url, request.ApiKey));
    }

    [Fact]
    public async Task Test_connection_reuses_the_saved_key_only_for_the_saved_url_and_rejects_other_apps()
    {
        await Put(new { api_url = "http://prowlarr:9696", api_key = Key });
        Assert.Equal("Connected to Prowlarr 1.30.2.4939.", (await Test(new { api_url = "http://prowlarr:9696" }))["message"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/prowlarr/test-connection", new { api_url = "http://evil:9696" })).StatusCode);

        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""{"appName": "Sonarr", "version": "4.0.0"}"""));
        var wrong = await Test(new { api_url = "http://prowlarr:9696" });
        Assert.Equal((false, "This server is Sonarr, not Prowlarr."), (wrong["success"]!.GetValue<bool>(), wrong["message"]!.GetValue<string>()));
    }
}
