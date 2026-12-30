using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Sabnzbd;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

public sealed class SabnzbdTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public SabnzbdTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path.Contains("mode=queue&start") ? Json(Fixture("sabnzbd/queue.json"))
            : path.Contains("mode=server_stats") ? Json(Fixture("sabnzbd/server_stats.json"))
            : path.Contains("mode=history") ? Json(Fixture("sabnzbd/history.json"))
            : Json("""{"status": true}"""));
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<(HttpStatusCode Status, JsonObject Body)> Send(HttpMethod method, string path, object? body = null)
    {
        using var req = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        using var res = await _http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.Length > 0 && text[0] == '{' ? JsonNode.Parse(text)!.AsObject() : []);
    }

    private async Task<string> Create(object? body = null)
    {
        var (status, created) = await Send(HttpMethod.Post, "/api/sabnzbd/instances", body ?? new { api_url = "http://sab:8080/", api_key = Key });
        Assert.Equal(HttpStatusCode.Created, status);
        return created["id"]!.GetValue<string>();
    }

    private static string[] Fields(JsonObject problem) => problem["errors"]!.AsObject().Select(e => e.Key).ToArray();

    [Fact]
    public async Task Instances_are_created_named_updated_and_deleted_and_never_return_the_key()
    {
        var id = await Create();
        var list = await _http.GetFromJsonAsync<JsonArray>("/api/sabnzbd/instances");
        var saved = Assert.Single(list!)!.AsObject();
        Assert.Equal("SABnzbd 1", saved["name"]!.GetValue<string>());
        Assert.Equal("http://sab:8080", saved["api_url"]!.GetValue<string>());
        Assert.True(saved["has_api_key"]!.GetValue<bool>());
        Assert.True(saved["enabled"]!.GetValue<bool>());
        Assert.DoesNotContain(Key, list!.ToJsonString());

        // A partial update keeps the stored key.
        var (status, updated) = await Send(HttpMethod.Put, $"/api/sabnzbd/instances/{id}", new { name = "Usenet", enabled = false });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("Usenet", false, true), (updated["name"]!.GetValue<string>(), updated["enabled"]!.GetValue<bool>(), updated["has_api_key"]!.GetValue<bool>()));

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/api/sabnzbd/instances/{id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Delete, $"/api/sabnzbd/instances/{id}")).Status);
        Assert.Empty((await _http.GetFromJsonAsync<JsonArray>("/api/sabnzbd/instances"))!);
    }

    private async Task<string?> PrimaryName() =>
        (await _http.GetFromJsonAsync<JsonArray>("/api/sabnzbd/instances"))!
            .Where(i => i!["primary"]!.GetValue<bool>()).Select(i => i!["name"]!.GetValue<string>()).SingleOrDefault();

    [Fact]
    public async Task Exactly_one_instance_is_primary_and_saves_cannot_change_it()
    {
        await Create(new { name = "A", api_url = "http://a:8080", primary = false });
        var b = await Create(new { name = "B", api_url = "http://b:8080", primary = true });
        var c = await Create(new { name = "C", api_url = "http://c:8080" });
        Assert.Equal("A", await PrimaryName()); // the first is primary; a body's "primary" is ignored

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{c}/primary")).Status);
        Assert.Equal("C", await PrimaryName());
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Put, $"/api/sabnzbd/instances/{c}", new { primary = false })).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Put, $"/api/sabnzbd/instances/{b}", new { primary = true })).Status);
        Assert.Equal("C", await PrimaryName());

        // Deleting the primary promotes the first remaining one by name.
        await Send(HttpMethod.Delete, $"/api/sabnzbd/instances/{c}");
        Assert.Equal("A", await PrimaryName());
        await Send(HttpMethod.Delete, $"/api/sabnzbd/instances/{b}"); // not primary: no change
        Assert.Equal("A", await PrimaryName());
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{Guid.NewGuid()}/primary")).Status);
    }

    [Fact]
    public async Task Invalid_urls_duplicates_and_a_tenth_instance_are_rejected()
    {
        var (status, problem) = await Send(HttpMethod.Post, "/api/sabnzbd/instances", new { api_url = "ftp://sab" });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["api_url"], Fields(problem));

        var first = await Create(new { name = "Main", api_url = "http://sab:8080" });
        (status, problem) = await Send(HttpMethod.Post, "/api/sabnzbd/instances", new { name = "main", api_url = "http://SAB:8080/" });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["name", "api_url"], Fields(problem));
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Put, $"/api/sabnzbd/instances/{first}", new { name = "Main" })).Status);

        for (var n = 2; n <= 9; n++) await Create(new { });
        (status, problem) = await Send(HttpMethod.Post, "/api/sabnzbd/instances", new { });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["instances"], Fields(problem));
    }

    [Fact]
    public async Task Queue_is_read_and_normalised()
    {
        var id = await Create();
        var (status, body) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/queue");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body["online"]!.GetValue<bool>());
        var q = body["queue"]!;
        Assert.Equal(("Downloading", false, 12595.2, "3.1 GB", "0:04:18", 3, "4.4.1"),
            (q["status"]!.GetValue<string>(), q["paused"]!.GetValue<bool>(), q["kb_per_sec"]!.GetValue<double>(),
             q["size_left"]!.GetValue<string>(), q["time_left"]!.GetValue<string>(), q["total_items"]!.GetValue<int>(), q["version"]!.GetValue<string>()));
        var items = q["items"]!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.Equal(("SABnzbd_nzo_a1b2c3", "Some.Show.S01E01.1080p.WEB-DL", "Downloading", 45, "2.0 GB", "1.1 GB", "tv", "Normal"),
            (items[0]!["id"]!.GetValue<string>(), items[0]!["name"]!.GetValue<string>(), items[0]!["status"]!.GetValue<string>(),
             items[0]!["percentage"]!.GetValue<int>(), items[0]!["size"]!.GetValue<string>(), items[0]!["size_left"]!.GetValue<string>(),
             items[0]!["category"]!.GetValue<string>(), items[0]!["priority"]!.GetValue<string>()));
        Assert.Null(items[1]!["category"]); // SABnzbd's "*" = default category

        var req = Assert.Single(_app.Arr.Requests);
        Assert.Equal($"http://sab:8080/api?mode=queue&start=0&limit=20&output=json&apikey={Key}", req.Url);
        Assert.Equal(["arr"], _app.Clients.Names); // the same verified client as the *arrs (DEF-06)
    }

    [Fact]
    public async Task Download_stats_are_read_in_bytes()
    {
        var id = await Create();
        var (status, body) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/stats");

        Assert.Equal(HttpStatusCode.OK, status);
        var s = body["stats"]!;
        Assert.Equal((1234567890L, 98765432100L, 456789012345L, 9876543210123L),
            (s["day"]!.GetValue<long>(), s["week"]!.GetValue<long>(), s["month"]!.GetValue<long>(), s["total"]!.GetValue<long>()));
        Assert.Equal($"http://sab:8080/api?mode=server_stats&output=json&apikey={Key}", Assert.Single(_app.Arr.Requests).Url);

        // SAB-13: per server, by name, each day's bytes and articles oldest first
        var servers = s["servers"]!.AsArray();
        Assert.Equal(["backup.example.com", "news.example.com"], servers.Select(x => x!["name"]!.GetValue<string>()));
        Assert.Empty(servers[0]!["daily"]!.AsArray());
        var days = servers[1]!["daily"]!.AsArray();
        Assert.Equal(["2026-12-15", "2026-12-16"], days.Select(d => d!["date"]!.GetValue<string>()));
        Assert.Equal((1000000000L, 1000L, 990L), (days[0]!["bytes"]!.GetValue<long>(), days[0]!["articles_tried"]!.GetValue<long>(), days[0]!["articles_success"]!.GetValue<long>()));
        Assert.Equal(9876543210123L, servers[1]!["total"]!.GetValue<long>());
    }

    [Fact]
    public async Task History_is_read_a_page_at_a_time()
    {
        var id = await Create();
        var (status, body) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/history?page=2&page_size=10");

        Assert.Equal(HttpStatusCode.OK, status);
        var h = body["history"]!;
        Assert.Equal((42, 5, 2), (h["total_entries"]!.GetValue<int>(), h["total_pages"]!.GetValue<int>(), h["current_page"]!.GetValue<int>()));
        var e = h["entries"]!.AsArray();
        Assert.Equal(3, e.Count);
        Assert.Equal(("SABnzbd_nzo_h2", "Some.Movie.2023.2160p.UHD", "Completed", "18.4 GB", "movies"),
            (e[1]!["id"]!.GetValue<string>(), e[1]!["name"]!.GetValue<string>(), e[1]!["status"]!.GetValue<string>(),
             e[1]!["size"]!.GetValue<string>(), e[1]!["category"]!.GetValue<string>()));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796900000).UtcDateTime, e[1]!["completed"]!.GetValue<DateTime>().ToUniversalTime());
        Assert.EndsWith("ago", e[1]!["how_long_ago"]!.GetValue<string>());
        Assert.Null(e[1]!["fail_message"]);
        // Still post-processing: no completion time yet.
        Assert.Equal(("Extracting", ""), (e[0]!["status"]!.GetValue<string>(), e[0]!["how_long_ago"]!.GetValue<string>()));
        Assert.Null(e[0]!["completed"]);
        Assert.Equal(("Failed", "Aborted, cannot be completed"), (e[2]!["status"]!.GetValue<string>(), e[2]!["fail_message"]!.GetValue<string>()));
        Assert.Null(e[2]!["category"]); // "*" = default category

        Assert.Equal($"http://sab:8080/api?mode=history&start=10&limit=10&output=json&apikey={Key}", Assert.Single(_app.Arr.Requests).Url);
    }

    [Fact]
    public async Task History_passes_its_filters_to_sabnzbd()
    {
        var id = await Create();
        await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/history?page=1&page_size=10&search=%20some%20film%20&category=tv%20shows&failed_only=true");
        Assert.Contains("mode=history&start=0&limit=10&search=some film&category=tv shows&failed_only=1&", Uri.UnescapeDataString(Assert.Single(_app.Arr.Requests).Url));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync($"/api/sabnzbd/instances/{id}/history?search={new string('x', 201)}")).StatusCode);
    }

    [Theory]
    [InlineData("", "start=0&limit=20")]
    [InlineData("?page=0&page_size=5", "start=0&limit=10")]
    [InlineData("?page=3&page_size=5000", "start=2000&limit=1000")]
    public async Task History_page_and_size_are_clamped(string query, string expected)
    {
        var id = await Create();
        await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/history{query}");
        Assert.Contains($"mode=history&{expected}&", Assert.Single(_app.Arr.Requests).Url);
    }

    [Fact]
    public async Task History_failures_and_unknown_instances()
    {
        var id = await Create();
        _app.Arr.Respond = (_, _) => Task.FromResult(Json("API Key Incorrect", HttpStatusCode.Forbidden));
        var (_, body) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/history");
        Assert.Equal((false, "The API key is wrong (SABnzbd refused it)."), (body["online"]!.GetValue<bool>(), body["error"]!.GetValue<string>()));
        Assert.Null(body["history"]);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{Guid.NewGuid()}/history")).Status);
    }

    [Fact]
    public async Task Stats_failures_and_unknown_instances()
    {
        var id = await Create();
        _app.Arr.Respond = (_, _) => Task.FromResult(Json("API Key Incorrect", HttpStatusCode.Forbidden));
        var (_, body) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/stats");
        Assert.Equal((false, "The API key is wrong (SABnzbd refused it)."), (body["online"]!.GetValue<bool>(), body["error"]!.GetValue<string>()));
        Assert.Null(body["stats"]);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{Guid.NewGuid()}/stats")).Status);
    }

    [Fact] // SAB-15
    public async Task Speeds_are_kept_while_the_card_is_closed_then_forgotten()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = new TestApp(clock: clock);
        using var http = app.Api();
        var kb = 100;
        app.Arr.Respond = (_, _) => Task.FromResult(kb < 0 ? Json("", HttpStatusCode.InternalServerError)
            : Json($$"""{"queue": {"status": "Downloading", "paused": {{(kb == 0 ? "true" : "false")}}, "kbpersec": "{{(kb == 0 ? 7 : kb)}}", "slots": [] } }"""));
        var created = await (await http.PostAsJsonAsync("/api/sabnzbd/instances", new { api_url = "http://sab:8080", api_key = Key })).Content.ReadFromJsonAsync<JsonObject>();
        var url = $"/api/sabnzbd/instances/{created!["id"]}/queue";
        async Task<double?[]> Speeds() => [.. (await http.GetFromJsonAsync<JsonObject>(url))!["speeds"]!.AsArray().Select(s => s!["kb"]?.GetValue<double>())];
        var history = app.Services.GetRequiredService<SabnzbdSpeedHistory>();
        async Task After(double seconds, int speed)
        {
            kb = speed;
            clock.Advance(TimeSpan.FromSeconds(seconds));
            await history.Sample(default);
        }

        Assert.Equal([100], await Speeds());
        await After(3, 1); // the card, read every 3 s, is due itself: not read twice
        await After(2, 200);
        await After(5, -1); // offline
        await After(5, 0); // paused
        kb = 300;
        Assert.Equal([100, 200, null, 0, 300], await Speeds());

        clock.Advance(SabnzbdSpeedHistory.Window + TimeSpan.FromSeconds(1));
        Assert.Equal([300], await Speeds()); // older ones drop off

        var asked = app.Arr.Requests.Count;
        await After(SabnzbdSpeedHistory.KeepFor.TotalSeconds + 1, 400); // nobody looked for that long
        Assert.Equal(asked, app.Arr.Requests.Count);
    }

    [Theory] // SAB-16
    [InlineData("?page=3&page_size=10", "start=20&limit=10")]
    [InlineData("?page=2&page_size=50", "start=50&limit=50")]
    [InlineData("?page=0&page_size=9999", "start=0&limit=1000")]
    public async Task Queue_is_read_a_page_at_a_time(string query, string sent)
    {
        var id = await Create();
        var (status, _) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/queue{query}");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal($"http://sab:8080/api?mode=queue&{sent}&output=json&apikey={Key}", Assert.Single(_app.Arr.Requests).Url);
    }

    [Fact]
    public async Task Paused_items_count_although_noofslots_total_leaves_them_out()
    {
        var id = await Create();
        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""
            {"queue": {"status": "Paused", "paused": true, "noofslots": 1, "noofslots_total": 0,
              "slots": [{"nzo_id": "x", "filename": "A", "status": "Paused", "percentage": "0"}]}}
            """));
        var (_, body) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/queue");
        Assert.Equal(1, body["queue"]!["total_items"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("""{"status": false, "error": "API Key Incorrect"}""", 200, "SABnzbd: API Key Incorrect")]
    [InlineData("API Key Incorrect", 403, "The API key is wrong (SABnzbd refused it).")]
    [InlineData("", 500, "SABnzbd returned a server error (500).")]
    [InlineData("<html></html>", 200, "The response is not from a SABnzbd API.")]
    public async Task Queue_failures_are_reported_without_failing_the_request(string response, int code, string message)
    {
        var id = await Create();
        _app.Arr.Respond = (_, _) => Task.FromResult(Json(response, (HttpStatusCode)code));

        var (status, body) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/queue");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((false, message), (body["online"]!.GetValue<bool>(), body["error"]!.GetValue<string>()));
        Assert.Null(body["queue"]);
    }

    [Fact]
    public async Task A_disabled_instance_is_not_contacted()
    {
        var id = await Create(new { api_url = "http://sab:8080", api_key = Key, enabled = false });
        var (_, body) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/queue");
        Assert.Equal("Disabled.", body["error"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{id}/pause")).Status);
        Assert.Empty(_app.Arr.Requests);
    }

    [Theory]
    [InlineData("pause", null, "mode=pause")]
    [InlineData("resume", null, "mode=resume")]
    [InlineData("pause", "SABnzbd_nzo_a1b2c3", "mode=queue&name=pause&value=SABnzbd_nzo_a1b2c3")]
    [InlineData("resume", "SABnzbd_nzo_d4e5f6", "mode=queue&name=resume&value=SABnzbd_nzo_d4e5f6")]
    public async Task Pause_and_resume_the_queue_or_one_item(string action, string? item, string query)
    {
        var id = await Create();
        var path = item is null ? $"/api/sabnzbd/instances/{id}/{action}" : $"/api/sabnzbd/instances/{id}/queue/{item}/{action}";

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Post, path)).Status);
        Assert.Equal($"http://sab:8080/api?{query}&output=json&apikey={Key}", Assert.Single(_app.Arr.Requests).Url);
    }

    [Fact] // SAB-22
    public async Task The_remaining_queue_size_counts_paused_downloads()
    {
        var id = await Create();
        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""
            {"queue": {"mbleft": "1.50", "slots": [{"nzo_id": "a", "status": "Downloading", "mbleft": "1.50"}, {"nzo_id": "b", "status": "Paused", "mbleft": "2048.00"}] } }
            """));
        var size = await _http.GetFromJsonAsync<JsonObject>($"/api/sabnzbd/instances/{id}/queue-size");
        Assert.Equal((true, 2049L * 1024 * 1024 + 512 * 1024), (size!["online"]!.GetValue<bool>(), size["remaining"]!.GetValue<long>()));
        Assert.Equal($"http://sab:8080/api?mode=queue&start=0&limit=0&output=json&apikey={Key}", _app.Arr.Requests[^1].Url);

        _app.Arr.Respond = (_, _) => Task.FromResult(Json("", HttpStatusCode.InternalServerError));
        size = await _http.GetFromJsonAsync<JsonObject>($"/api/sabnzbd/instances/{id}/queue-size");
        Assert.False(size!["online"]!.GetValue<bool>());
        Assert.Null(size["remaining"]);
    }

    [Fact] // SAB-21
    public async Task The_queue_can_be_searched_by_words_across_its_pages()
    {
        var id = await Create();
        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""
            {"queue": {"status": "Downloading", "noofslots": 4, "noofslots_total": 3, "slots": [
              {"nzo_id": "a", "filename": "The.Office.S01E01"}, {"nzo_id": "b", "filename": "Some.Office"},
              {"nzo_id": "c", "filename": "the office s01e02"}, {"nzo_id": "d", "filename": "The_Office_S02E01"}] } }
            """));
        async Task<(string Ids, int Matching, int Total)> Find(string query)
        {
            var q = (await _http.GetFromJsonAsync<JsonObject>($"/api/sabnzbd/instances/{id}/queue?{query}"))!["queue"]!;
            return (string.Join(',', q["items"]!.AsArray().Select(i => i!["id"])), q["matching_items"]!.GetValue<int>(), q["total_items"]!.GetValue<int>());
        }
        Assert.Equal(("a,c,d", 3, 4), await Find("search=OFFICE%20the"));
        Assert.Equal($"http://sab:8080/api?mode=queue&start=0&limit=0&output=json&apikey={Key}", _app.Arr.Requests[^1].Url); // all of it
        Assert.Equal(("", 3, 4), await Find("search=the%20office&page=2&page_size=10")); // one page of matches
        foreach (var typed in new[] { "office%20s01", "s01%20office", "office.s01", "the-office_S01", ".office.%20-%20s01" })
            Assert.Equal(("a,c", 2, 4), await Find($"search={typed}"));
        Assert.Equal(("", 0, 4), await Find("search=nothing"));
        Assert.Equal(("a,b,c,d", 4, 4), await Find("search=.-_")); // no words
        Assert.Equal(("a,b,c,d", 4, 4), await Find("search=%20"));
        var many = string.Join(',', Enumerable.Range(0, 24).Select(n => $$"""{"nzo_id": "n{{n}}", "filename": "{{(n % 2 == 0 ? "Even" : "Odd")}}.{{n}}"}"""));
        _app.Arr.Respond = (_, _) => Task.FromResult(Json($$"""{"queue": {"noofslots": 24, "slots": [{{many}}] } }"""));
        Assert.Equal(("n21,n23", 12, 24), await Find("search=odd&page=2&page_size=10"));
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/queue?search={new string('x', 201)}")).Status);
    }

    [Theory] // SAB-20
    [InlineData("pause", "Downloading", "Paused")]
    [InlineData("resume", "Paused", "Queued")]
    public async Task Every_download_can_be_paused_or_resumed_by_itself(string action, string from, string skipped)
    {
        var id = await Create();
        var slots = Enumerable.Range(0, 60).Select(n => $$"""{"nzo_id": "n{{n}}", "status": "{{from}}"}""").Append($$"""{"nzo_id": "skip", "status": "{{skipped}}"}""");
        var ok = "true";
        _app.Arr.Respond = (url, _) => Task.FromResult(Json(url.Contains("name=") ? $$"""{"status": {{ok}} }"""
            : $$"""{"queue": {"slots": [{{string.Join(',', slots)}}] } }"""));
        var path = $"/api/sabnzbd/instances/{id}/queue/{action}";

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Post, path)).Status);
        string Batch(int start, int count) =>
            $"http://sab:8080/api?mode=queue&name={action}&value={string.Join(',', Enumerable.Range(start, count).Select(n => $"n{n}"))}&output=json&apikey={Key}";
        Assert.Equal([$"http://sab:8080/api?mode=queue&start=0&limit=0&output=json&apikey={Key}", Batch(0, 50), Batch(50, 10)], _app.Arr.Requests.Select(r => r.Url));

        ok = "false";
        var (status, body) = await Send(HttpMethod.Post, path);
        Assert.Equal((HttpStatusCode.BadGateway, $"SABnzbd did not {action} all the downloads."), (status, body["error"]!.GetValue<string>()));
    }

    [Theory] // SAB-18
    [InlineData("pause", "", "n0,n2")]
    [InlineData("resume", "", "n1")]
    [InlineData("delete", "&del_files=1", "n0,n1,n2")]
    public async Task Chosen_downloads_are_changed_together_leaving_out_those_already_gone(string action, string options, string expected)
    {
        var id = await Create();
        var path = $"/api/sabnzbd/instances/{id}/queue-items/{action}";
        _app.Arr.Respond = (url, _) => Task.FromResult(Json(url.Contains("name=") ? """{"status": true}""" : """
            {"queue": {"slots": [{"nzo_id": "n0", "status": "Queued"}, {"nzo_id": "n1", "status": "Paused"}, {"nzo_id": "n2", "status": "Downloading"}, {"nzo_id": "other", "status": "Queued"},
              {"nzo_id": "other2", "status": "Paused"}] } }
            """));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Post, path, new { ids = new[] { "n0", "n1", "n2", "finished" } })).Status);
        Assert.Equal($"http://sab:8080/api?mode=queue&name={action}&value={expected}{options}&output=json&apikey={Key}", _app.Arr.Requests[^1].Url);

        var before = _app.Arr.Requests.Count;
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Post, path, new { ids = new[] { "finished" } })).Status);
        Assert.Equal(before + 1, _app.Arr.Requests.Count); // the queue is read, and nothing is asked
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, path, new { ids = Array.Empty<string>() })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, path, new { })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{Guid.NewGuid()}/queue-items/{action}", new { ids = new[] { "n0" } })).Status);
    }

    [Fact] // SAB-18
    public async Task Many_downloads_are_deleted_in_batches_and_a_refusal_is_a_502()
    {
        var id = await Create();
        var ids = Enumerable.Range(0, 120).Select(n => $"n{n}").ToArray();
        var ok = "true";
        _app.Arr.Respond = (url, _) => Task.FromResult(Json(url.Contains("name=") ? $$"""{"status": {{ok}}}""" : $$"""{"queue": {"slots": [{{string.Join(',', ids.Select(i => $$"""{"nzo_id": "{{i}}"}"""))}}] } }"""));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{id}/queue-items/delete", new { ids })).Status);
        Assert.Equal(3, _app.Arr.Requests.Count(r => r.Url.Contains("name=delete")));

        ok = "false";
        var (status, error) = await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{id}/queue-items/delete", new { ids });
        Assert.Equal((HttpStatusCode.BadGateway, "SABnzbd did not delete all the downloads."), (status, error["error"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_refused_pause_is_a_502_with_the_reason()
    {
        var id = await Create();
        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""{"status": false}"""));
        var (status, body) = await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{id}/pause");
        Assert.Equal((HttpStatusCode.BadGateway, "SABnzbd did not pause the queue."), (status, body["error"]!.GetValue<string>()));
    }

    [Fact] // SAB-23
    public async Task A_failed_download_is_retried_when_sabnzbd_still_can()
    {
        var id = await Create();
        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""
            {"history": {"noofslots": 4, "slots": [
              {"nzo_id": "a", "status": "Failed", "retry": 1}, {"nzo_id": "b", "status": "Failed", "retry": 0},
              {"nzo_id": "c", "status": "Failed"}, {"nzo_id": "d", "status": "Completed", "retry": 0}]}}
            """));
        var (_, page) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/history");
        Assert.Equal([true, false, true, false], page["history"]!["entries"]!.AsArray().Select(e => e!["can_retry"]!.GetValue<bool>()));

        var path = $"/api/sabnzbd/instances/{id}/history/a/retry";
        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""{"status": true, "nzo_id": "z"}"""));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Post, path)).Status);
        Assert.Equal($"http://sab:8080/api?mode=retry&value=a&output=json&apikey={Key}", _app.Arr.Requests[^1].Url);

        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""{"status": false}"""));
        var (status, body) = await Send(HttpMethod.Post, path);
        Assert.Equal((HttpStatusCode.BadGateway, "SABnzbd did not retry the download."), (status, body["error"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Deleting_a_history_entry_asks_sabnzbd_and_reports_a_refusal()
    {
        var id = await Create();
        var path = $"/api/sabnzbd/instances/{id}/history/SABnzbd_nzo_h3";
        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""{"status": true}""")); // the default answers mode=history with a page

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, path)).Status);
        Assert.Equal($"http://sab:8080/api?mode=history&name=delete&value=SABnzbd_nzo_h3&output=json&apikey={Key}",
            Assert.Single(_app.Arr.Requests).Url);

        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""{"status": false}"""));
        var (status, body) = await Send(HttpMethod.Delete, path);
        Assert.Equal((HttpStatusCode.BadGateway, "SABnzbd did not delete the history entry."), (status, body["error"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Delete, $"/api/sabnzbd/instances/{Guid.NewGuid()}/history/x")).Status);
    }

    [Fact] // SAB-12
    public async Task Queue_items_carry_their_labels_and_can_be_deleted_with_their_files()
    {
        var id = await Create();
        _app.Arr.Respond = (url, _) => Task.FromResult(Json(url.Contains("name=delete") ? """{"status": true, "nzo_ids": ["x"]}""" : """
            {"queue": {"status": "Paused", "paused": false, "noofslots": 2,
              "slots": [{"nzo_id": "x", "filename": "A", "status": "Paused", "percentage": "3", "labels": ["ENCRYPTED"]},
                        {"nzo_id": "y", "filename": "B", "status": "Downloading", "percentage": "50"}]}}
            """));
        var (_, body) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/queue");
        Assert.Equal(["ENCRYPTED"], body["queue"]!["items"]![0]!["labels"]!.AsArray().Select(l => l!.GetValue<string>()));
        Assert.Empty(body["queue"]!["items"]![1]!["labels"]!.AsArray());

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/api/sabnzbd/instances/{id}/queue/x")).Status);
        Assert.Equal($"http://sab:8080/api?mode=queue&name=delete&value=x&del_files=1&output=json&apikey={Key}", _app.Arr.Requests[^1].Url);

        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""{"status": false}"""));
        var (status, err) = await Send(HttpMethod.Delete, $"/api/sabnzbd/instances/{id}/queue/x");
        Assert.Equal((HttpStatusCode.BadGateway, "SABnzbd did not delete the download."), (status, err["error"]!.GetValue<string>()));
    }

    [Fact] // HOME-05
    public async Task Queue_labels_cover_the_whole_queue_once_each()
    {
        var id = await Create();
        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""
            {"queue": {"status": "Downloading", "noofslots": 3, "slots": [{"nzo_id": "x", "labels": ["ENCRYPTED"]},
              {"nzo_id": "y", "labels": ["ENCRYPTED", "DUPLICATE"]}, {"nzo_id": "z"}]}}
            """));
        var (_, body) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/queue-labels");
        Assert.Equal(["ENCRYPTED", "DUPLICATE"], body["labels"]!.AsArray().Select(l => l!.GetValue<string>()));
        Assert.Contains("mode=queue&start=0&limit=0&", _app.Arr.Requests[^1].Url);

        _app.Arr.Respond = (_, _) => Task.FromResult(Status(HttpStatusCode.InternalServerError));
        (_, body) = await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/queue-labels");
        Assert.Null(body["labels"]);
    }

    [Theory] // SAB-26
    [InlineData(5120, "100M", "5120K")]
    [InlineData(0, "100M", "100%")] // back to the line speed set in SABnzbd
    [InlineData(0, "", "0")]
    public async Task The_speed_can_be_limited(int kb, string line, string sent)
    {
        var id = await Create();
        _app.Arr.Respond = (url, _) => Task.FromResult(Json(url.Contains("get_config") ? $$$"""{"config": {"misc": {"bandwidth_max": "{{{line}}}" } } }"""
            : url.Contains("mode=queue") ? """{"queue": {"status": "Idle", "speedlimit": "5", "speedlimit_abs": "5242880", "slots": []}}""" : """{"status": true}"""));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{id}/speed-limit?kb={kb}")).Status);
        Assert.Equal($"http://sab:8080/api?mode=config&name=speedlimit&value={Uri.EscapeDataString(sent)}&output=json&apikey={Key}", _app.Arr.Requests[^1].Url);
        Assert.Equal(5120, (await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/queue")).Body["queue"]!["limit_kb"]!.GetValue<double>());
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{id}/speed-limit?kb=50")).Status);
    }

    [Fact] // SAB-14
    public async Task Queue_items_can_be_moved_and_the_queue_sorted()
    {
        var id = await Create();
        _app.Arr.Respond = (url, _) => Task.FromResult(Json(url.Contains("mode=switch") ? """{"result": {"priority": 0, "position": 2}}""" : """{"status": true}"""));

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{id}/queue/x/move?position=2")).Status);
        Assert.Equal($"http://sab:8080/api?mode=switch&value=x&value2=2&output=json&apikey={Key}", _app.Arr.Requests[^1].Url);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{id}/queue/sort?by=size&dir=desc")).Status);
        Assert.Equal($"http://sab:8080/api?mode=queue&name=sort&sort=size&dir=desc&output=json&apikey={Key}", _app.Arr.Requests[^1].Url);

        var calls = _app.Arr.Requests.Count;
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{id}/queue/x/move?position=-1")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{id}/queue/sort?by=nope")).Status);
        Assert.Equal(calls, _app.Arr.Requests.Count); // nothing sent to SABnzbd

        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""{"result": {"priority": 0, "position": -1}}"""));
        var (status, err) = await Send(HttpMethod.Post, $"/api/sabnzbd/instances/{id}/queue/x/move?position=0");
        Assert.Equal((HttpStatusCode.BadGateway, "SABnzbd did not move the download."), (status, err["error"]!.GetValue<string>()));
    }

    [Fact] // IMPORT-04
    public async Task Category_folders_resolve_under_the_completed_folder()
    {
        var id = await Create();
        _app.Arr.Respond = (url, _) => Task.FromResult(Json(url.Contains("section=misc") ? """{"config": {"misc": {"complete_dir": "/downloads/complete/"}}}""" : """
            {"config": [{"name": "*", "dir": ""}, {"name": "tv", "dir": "tv"}, {"name": "movies", "dir": "/media/films"}]}
            """));
        var list = await _http.GetFromJsonAsync<JsonObject>($"/api/sabnzbd/instances/{id}/category-folders");
        Assert.Equal(["*=/downloads/complete", "tv=/downloads/complete/tv", "movies=/media/films"],
            list!["categories"]!.AsArray().Select(c => $"{c!["name"]}={c["path"]}"));
    }

    [Fact] // SAB-11
    public async Task Categories_are_listed_saved_and_removed()
    {
        var id = await Create();
        var path = $"/api/sabnzbd/instances/{id}/category-settings";
        _app.Arr.Respond = (url, _) => Task.FromResult(Json(url.Contains("mode=del_config") ? """{"status": true}""" : """
            {"config": [{"name": "*", "order": 0, "pp": "3", "script": "None", "dir": "", "newzbin": "", "priority": 0},
                        {"name": "tv", "order": 1, "pp": "", "script": "Default", "dir": "tv", "newzbin": "", "priority": -100}]}
            """));
        var list = await _http.GetFromJsonAsync<JsonObject>(path);
        Assert.True(list!["online"]!.GetValue<bool>());
        var tv = list["categories"]!.AsArray()[1]!;
        Assert.Equal(("tv", "tv", "", -100), (tv["name"]!.GetValue<string>(), tv["dir"]!.GetValue<string>(), tv["pp"]!.GetValue<string>(), tv["priority"]!.GetValue<int>()));
        Assert.Equal($"http://sab:8080/api?mode=get_config&section=categories&output=json&apikey={Key}", Assert.Single(_app.Arr.Requests).Url);

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Put, $"{path}/Movies", new { dir = "films/hd", pp = "3", priority = 1 })).Status);
        Assert.Equal($"http://sab:8080/api?mode=set_config&section=categories&keyword=movies&dir=films%2Fhd&pp=3&priority=1&output=json&apikey={Key}",
            _app.Arr.Requests[^1].Url);

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"{path}/tv")).Status);
        Assert.Equal($"http://sab:8080/api?mode=del_config&section=categories&keyword=tv&output=json&apikey={Key}", _app.Arr.Requests[^1].Url);

        var before = _app.Arr.Requests.Count;
        var (status, problem) = await Send(HttpMethod.Put, $"{path}/x", new { pp = "9", priority = 5 });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["pp", "priority"], Fields(problem));
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Delete, $"{path}/*")).Status);
        Assert.Equal(before, _app.Arr.Requests.Count); // nothing sent to SABnzbd

        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""{"status": false, "error": "Configuration locked"}"""));
        var (locked, body) = await Send(HttpMethod.Put, $"{path}/tv", new { dir = "tv" });
        Assert.Equal((HttpStatusCode.BadGateway, "SABnzbd: Configuration locked"), (locked, body["error"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Test_connection_reports_the_version_and_reuses_the_stored_key_only_for_the_saved_url()
    {
        var (_, ok) = await Send(HttpMethod.Post, "/api/sabnzbd/test-connection", new { api_url = "http://sab:8080/", api_key = Key });
        Assert.Equal((true, "Connected to SABnzbd 4.4.1.", "4.4.1"),
            (ok["success"]!.GetValue<bool>(), ok["message"]!.GetValue<string>(), ok["version"]!.GetValue<string>()));

        var id = await Create();
        var (status, _) = await Send(HttpMethod.Post, "/api/sabnzbd/test-connection", new { api_url = "http://sab:8080", instance_id = id });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains($"apikey={Key}", _app.Arr.Requests[^1].Url);

        var before = _app.Arr.Requests.Count;
        (status, var problem) = await Send(HttpMethod.Post, "/api/sabnzbd/test-connection", new { api_url = "http://evil:8080", instance_id = id });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["api_key"], Fields(problem));
        Assert.Equal(before, _app.Arr.Requests.Count);

        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""{"status": false, "error": "API Key Incorrect"}"""));
        var (_, bad) = await Send(HttpMethod.Post, "/api/sabnzbd/test-connection", new { api_url = "http://sab:8080", api_key = "wrong" });
        Assert.Equal((false, "SABnzbd: API Key Incorrect"), (bad["success"]!.GetValue<bool>(), bad["message"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Ssl_verify_off_uses_the_unverified_client()
    {
        var id = await Create();
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Put, "/api/settings/general", new { ssl_verify = false })).Status);
        await Send(HttpMethod.Get, $"/api/sabnzbd/instances/{id}/queue");
        Assert.Equal(["arr-no-ssl-verify"], _app.Clients.Names);
    }

    [Fact] // SAB-28
    public async Task Progress_is_told_by_download_id_and_without_who_does_not_answer()
    {
        await Create();
        await Create(new { api_url = "http://away:8080", api_key = Key });
        _app.Arr.Respond = (path, _) => _app.Arr.Requests[^1].Url.StartsWith("http://away") ? throw new HttpRequestException("refused")
            : Task.FromResult(Json("""{"queue": {"slots": [{"nzo_id": "SABnzbd_nzo_a", "status": "Downloading", "percentage": "41", "timeleft": "0:16:44"}, {"nzo_id": "b", "status": "Queued", "percentage": "0", "timeleft": "1:02:03:04"}]}}"""));
        var all = (await _http.GetFromJsonAsync<JsonArray>("/api/sabnzbd/progress"))!;
        Assert.Equal(["SABnzbd_nzo_a Downloading 41 0:16:44", "b Queued 0 1.02:03:04"], all.Select(p => $"{p!["id"]} {p["status"]} {p["percentage"]} {p["time_left"]}"));
    }
}
