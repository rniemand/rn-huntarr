using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>S20: GET/DELETE /api/history (HIST-02, HIST-03) and the retention prune (HIST-05).</summary>
public sealed class HistoryApiTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly TestApp _app;
    private readonly HttpClient _http;

    public HistoryApiTests()
    {
        _app = new TestApp(clock: _clock, jitterMs: () => 30_000);
        _http = _app.Api();
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private async Task<Guid> Create(string app, string name)
    {
        var response = await _http.PostAsJsonAsync($"/api/apps/{app}/instances", new { name });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private void Add(Guid instance, string app, string name, string key, TimeSpan age, string operation = "missing", string? link = null)
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        db.History.Add(new HistoryEntry
        {
            Timestamp = Now - age, DisplayName = name, EntityKey = key, InstanceId = instance, App = app, Operation = operation, ItemsInCommand = 1, LinkPath = link,
        });
        db.SaveChanges();
    }

    private async Task<JsonElement> Get(string query = "") => await _http.GetFromJsonAsync<JsonElement>("/api/history" + query);

    private static List<string> Names(JsonElement page) =>
        page.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("display_name").GetString()!).ToList();

    [Theory] // LIB-23
    [InlineData("sonarr", "episode:9", "/4/2", "/4/2")]
    [InlineData("sonarr", "episode:9", null, null)]
    [InlineData("sonarr", "series:4", null, "/4")]
    [InlineData("sonarr", "season:4_2", null, "/4/2")]
    [InlineData("radarr", "movie:7", null, "/7")]
    [InlineData("lidarr", "artist:3", null, "/3")]
    [InlineData("lidarr", "album:8", "/3/8", "/3/8")]
    [InlineData("readarr", "book:1", null, null)]
    public void LibraryPath_ComesFromTheStoredPathOrTheKey(string app, string key, string? stored, string? expected) =>
        Assert.Equal(expected, HistoryEndpoints.LibraryPath(new HistoryEntry { App = app, EntityKey = key, LibraryPath = stored }));

    [Fact]
    public async Task Links_to_the_item_on_the_instance_url() // HIST-07
    {
        var sonarr = await Create("sonarr", "Sonarr");
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.Instances.Find(sonarr)!.ApiUrl = "http://sonarr:8989/";
            db.SaveChanges();
        }
        Add(sonarr, "sonarr", "Firefly - S01E01 - Serenity", "episode:1", TimeSpan.FromMinutes(2), link: "/series/firefly");
        Add(sonarr, "sonarr", "Old row", "episode:2", TimeSpan.FromMinutes(5));

        var links = (await Get()).GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("link").GetString()).ToList();
        Assert.Equal(["http://sonarr:8989/series/firefly", null], links);
    }

    [Fact]
    public async Task Lists_newest_first_with_instance_names_and_age()
    {
        var hd = await Create("sonarr", "Sonarr HD");
        var gone = await Create("radarr", "Old Radarr");
        Add(hd, "sonarr", "Firefly - S01E01 - Serenity", "episode:1", TimeSpan.FromHours(3));
        Add(gone, "radarr", "Heat (1995)", "movie:7", TimeSpan.FromMinutes(1));
        Add(hd, "sonarr", "Firefly - S01E02 - The Train Job", "episode:2", TimeSpan.FromDays(2), "upgrade");
        await _http.PutAsJsonAsync($"/api/instances/{hd}", new { name = "Sonarr 1080p" }); // CFG-05: renames show up
        await _http.DeleteAsync($"/api/instances/{gone}");                                  // CFG-07

        var page = await Get();

        Assert.Equal(["Heat (1995)", "Firefly - S01E01 - Serenity", "Firefly - S01E02 - The Train Job"], Names(page));
        var entries = page.GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal(["Old Radarr (deleted)", "Sonarr 1080p", "Sonarr 1080p"], entries.Select(e => e.GetProperty("instance_name").GetString()));
        Assert.Equal(["1 minute ago", "3 hours ago", "2 days ago"], entries.Select(e => e.GetProperty("how_long_ago").GetString()));
        Assert.Equal(("upgrade", "episode:2", "sonarr"), (entries[2].GetProperty("operation").GetString(),
            entries[2].GetProperty("entity_key").GetString(), entries[2].GetProperty("app").GetString()));
        Assert.Equal((3, 1, 1), (page.GetProperty("total_entries").GetInt32(), page.GetProperty("total_pages").GetInt32(),
            page.GetProperty("current_page").GetInt32()));
    }

    [Theory]
    [InlineData("firefly", new[] { "Firefly - S01E01 - Serenity" })]       // display name, any case
    [InlineData("4K", new[] { "Dune (2021)" })]                          // instance name
    [InlineData("MOVIE:9", new[] { "Dune (2021)" })]                     // id
    [InlineData("radarr", new[] { "Dune (2021)", "Heat (1995)" })]       // both Radarr instance names
    [InlineData("AMÉLIE", new[] { "Amélie (2001)" })]
    [InlineData("élie", new[] { "Amélie (2001)" })]
    [InlineData("nothing like this", new string[0])]
    public async Task Search_is_case_insensitive_over_name_instance_and_id(string search, string[] expected)
    {
        var sonarr = await Create("sonarr", "Sonarr");
        var hd = await Create("radarr", "Radarr HD");
        var uhd = await Create("radarr", "Radarr 4K");
        Add(sonarr, "sonarr", "Firefly - S01E01 - Serenity", "episode:1", TimeSpan.FromHours(1));
        Add(hd, "radarr", "Heat (1995)", "movie:7", TimeSpan.FromHours(2));
        Add(uhd, "radarr", "Dune (2021)", "movie:9", TimeSpan.FromMinutes(5));
        Add(sonarr, "sonarr", "Amélie (2001)", "movie:11", TimeSpan.FromHours(3));

        Assert.Equal(expected, Names(await Get($"?search={Uri.EscapeDataString(search)}")));
    }

    [Fact]
    public async Task Filters_by_app_and_instance_and_rejects_unknown_apps()
    {
        var sonarr = await Create("sonarr", "Sonarr");
        var radarr = await Create("radarr", "Radarr");
        Add(sonarr, "sonarr", "Firefly", "episode:1", TimeSpan.FromHours(1));
        Add(radarr, "radarr", "Heat", "movie:7", TimeSpan.FromHours(2));

        Assert.Equal(["Firefly"], Names(await Get("?app=sonarr")));
        Assert.Equal(["Heat"], Names(await Get($"?instance_id={radarr}")));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("/api/history?app=swaparr")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("/api/history?app=readarr")).StatusCode);
    }

    [Fact] // HIST-09
    public async Task Filters_by_operation_and_age()
    {
        var sonarr = await Create("sonarr", "Sonarr");
        Add(sonarr, "sonarr", "New", "episode:1", TimeSpan.FromHours(1));
        Add(sonarr, "sonarr", "Better", "episode:2", TimeSpan.FromHours(2), "upgrade");
        Add(sonarr, "sonarr", "Old", "episode:3", TimeSpan.FromDays(3));

        Assert.Equal(["Better"], Names(await Get("?operation=upgrade")));
        Assert.Equal(["New", "Better"], Names(await Get("?since=" + Uri.EscapeDataString(Now.AddDays(-1).ToString("o")))));
        Assert.Equal(["New"], Names(await Get("?operation=missing&since=" + Uri.EscapeDataString("2026-12-09T13:00:00+02:00")))); // an offset is honoured
        Assert.Empty(Names(await Get("?operation=bogus")));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("/api/history?since=yesterday")).StatusCode);
    }

    [Theory]
    [InlineData(null, null, 20, 1)]   // defaults
    [InlineData("25", "1", 20, 1)]    // largest allowed size not above the request
    [InlineData("5", "1", 10, 1)]
    [InlineData("5000", "1", 1000, 1)]
    [InlineData("10", "99", 10, 3)]   // page clamped to the last
    [InlineData("10", "0", 10, 1)]
    [InlineData("10", "-4", 10, 1)]
    public async Task Page_and_page_size_are_clamped(string? pageSize, string? page, int expectedSize, int expectedPage)
    {
        var sonarr = await Create("sonarr", "Sonarr");
        for (var i = 0; i < 25; i++) Add(sonarr, "sonarr", $"Item {i:00}", $"episode:{i}", TimeSpan.FromMinutes(i));

        var query = string.Join("&", new[] { pageSize is null ? null : $"page_size={pageSize}", page is null ? null : $"page={page}" }.OfType<string>());
        var result = await Get(query.Length > 0 ? "?" + query : "");

        Assert.Equal(expectedPage, result.GetProperty("current_page").GetInt32());
        Assert.Equal((25 + expectedSize - 1) / expectedSize, result.GetProperty("total_pages").GetInt32());
        Assert.Equal(Math.Min(expectedSize, 25 - (expectedPage - 1) * expectedSize), Names(result).Count);
        Assert.Equal($"Item {(expectedPage - 1) * expectedSize:00}", Names(result)[0]); // newest first
    }

    [Fact]
    public async Task Empty_history_is_one_empty_page()
    {
        var page = await Get("?page=3");
        Assert.Empty(Names(page));
        Assert.Equal((0, 1, 1), (page.GetProperty("total_entries").GetInt32(), page.GetProperty("total_pages").GetInt32(),
            page.GetProperty("current_page").GetInt32()));
    }

    [Fact]
    public async Task Delete_clears_the_filtered_entries()
    {
        var sonarr = await Create("sonarr", "Sonarr");
        var radarr = await Create("radarr", "Radarr");
        Add(sonarr, "sonarr", "Firefly", "episode:1", TimeSpan.FromHours(1));
        Add(radarr, "radarr", "Heat", "movie:7", TimeSpan.FromHours(2));
        Add(radarr, "radarr", "Dune", "movie:9", TimeSpan.FromHours(3));

        var cleared = await (await _http.DeleteAsync("/api/history?app=radarr")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, cleared.GetProperty("deleted").GetInt32());
        Assert.Equal(["Firefly"], Names(await Get()));

        (await _http.DeleteAsync("/api/history")).EnsureSuccessStatusCode();
        Assert.Empty(Names(await Get()));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.DeleteAsync("/api/history?app=bogus")).StatusCode);
    }

    [Theory] // HIST-12
    [InlineData("search=HEAT")]
    [InlineData("search=4k")] // an instance's name
    [InlineData("operation=upgrade")]
    [InlineData("since=2026-12-09T09:30:00Z")]
    [InlineData("result=failed")]
    [InlineData("app=radarr&operation=missing&search=e")]
    [InlineData("operation=bogus")]
    public async Task Delete_clears_exactly_what_the_same_filters_list(string filters)
    {
        var films = await Create("radarr", "Films");
        var uhd = await Create("radarr", "Films 4K");
        var tv = await Create("sonarr", "TV");
        Add(films, "radarr", "Heat", "movie:1", TimeSpan.FromHours(1));
        Add(films, "radarr", "Dune", "movie:2", TimeSpan.FromHours(2), "upgrade");
        Add(uhd, "radarr", "Alien", "movie:3", TimeSpan.FromHours(3));
        Add(tv, "sonarr", "Severance", "episode:4", TimeSpan.FromHours(4));
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            var alien = db.History.Single(h => h.EntityKey == "movie:3");
            (alien.ResultTracked, alien.GrabbedAt, alien.FailedAt) = (true, Now, Now);
            db.SaveChanges();
        }
        var (all, listed) = (Names(await Get()), Names(await Get("?" + filters)));
        Assert.True(listed.Count < all.Count);

        var cleared = await (await _http.DeleteAsync("/api/history?" + filters)).Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(listed.Count, cleared.GetProperty("deleted").GetInt32());
        Assert.Equal(all.Except(listed), Names(await Get()));
    }

    [Fact] // HIST-17
    public async Task Export_is_every_matching_entry_as_csv()
    {
        var films = await Create("radarr", "Films, all");
        for (var i = 0; i < 25; i++) Add(films, "radarr", $"Item {i:00}", $"movie:{i}", TimeSpan.FromMinutes(i));
        Add(films, "radarr", "=HYPERLINK(\"x\")", "movie:90", TimeSpan.FromHours(3), "upgrade");

        using var all = await _http.GetAsync("/api/history/export");
        Assert.Equal("text/csv", all.Content.Headers.ContentType!.MediaType);
        Assert.Equal("rn-huntarr-history-2026-12-09.csv", all.Content.Headers.ContentDisposition!.FileName);
        Assert.Equal(1 + 26, (await all.Content.ReadAsStringAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length); // not a page of them

        var lines = (await _http.GetStringAsync("/api/history/export?operation=upgrade")).TrimStart('\uFEFF').Split("\r\n");
        Assert.Equal(["time,title,app,instance,operation,result,result_time,link",
            "2026-12-09T09:00:00Z,\"'=HYPERLINK(\"\"x\"\")\",radarr,\"Films, all\",upgrade,,,", ""], lines);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("/api/history/export?app=bogus")).StatusCode);
    }

    [Fact] // HIST-12: never "clear everything" because a filter couldn't be read
    public async Task Delete_with_an_unreadable_filter_clears_nothing()
    {
        Add(await Create("radarr", "Films"), "radarr", "Heat", "movie:1", TimeSpan.FromHours(1));

        Assert.Equal(HttpStatusCode.BadRequest, (await _http.DeleteAsync("/api/history?since=yesterday")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.DeleteAsync("/api/history?instance_id=films")).StatusCode);
        Assert.Single(Names(await Get()));
    }
}

public sealed class HistoryPruneTests : IDisposable
{
    private readonly HuntHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public async Task Prune_removes_entries_older_than_the_retention()
    {
        var db = _h.Db();
        db.GeneralSettings.Single().HistoryRetentionDays = 30;
        var now = _h.Clock.GetUtcNow().UtcDateTime;
        foreach (var (name, days) in new[] { ("fresh", 1.0), ("edge", 29.9), ("old", 30.1), ("ancient", 400.0) })
            db.History.Add(new HistoryEntry { Timestamp = now.AddDays(-days), DisplayName = name, InstanceId = _h.Instance.Id, App = "sonarr", Operation = "missing" });
        db.SaveChanges();

        Assert.Equal(2, await DailyPruner.PruneHistory(_h.Db(), _h.Clock));
        Assert.Equal(["edge", "fresh"], _h.Db().History.Select(h => h.DisplayName).Order());
    }

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(59, "just now")]
    [InlineData(60, "1 minute ago")]
    [InlineData(3599, "59 minutes ago")]
    [InlineData(3600, "1 hour ago")]
    [InlineData(86_399, "23 hours ago")]
    [InlineData(86_400, "1 day ago")]
    [InlineData(864_000, "10 days ago")]
    public void How_long_ago_reads_naturally(int seconds, string expected) =>
        Assert.Equal(expected, HistoryEndpoints.HowLongAgo(TimeSpan.FromSeconds(seconds)));
}
