using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>CACHE-05 (§7): the history watcher invalidates what changed outside RnHuntarr. CACHE-08: instance edits and
/// deletes drop the instance's entries. CACHE-12: invalidating a list drops global search's snapshot.</summary>
public sealed class HistoryWatcherTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private string _history = "[]";

    public HistoryWatcherTests()
    {
        _app = new TestApp(clock: _clock);
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path.StartsWith("history/since?", StringComparison.Ordinal)
            ? _history == "down" ? Status(HttpStatusCode.ServiceUnavailable) : Json(_history)
            : path == "album/20" ? Json("""{"id": 20, "artistId": 2}""") : Json("{}"));
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<Guid> Create(string app)
    {
        _ = Watcher; // stopped before the clock moves
        using var res = await _http.PostAsync($"/api/apps/{app}/instances", JsonContent.Create(new { api_url = $"http://{app}:1234", api_key = Key }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return Guid.Parse(JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>());
    }

    private HuntarrDb Db() => _app.Services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>();
    private ArrCache Cache => _app.Services.GetRequiredService<ArrCache>();
    private HistoryWatcher Watcher
    {
        get
        {
            var watcher = _app.Services.GetServices<IHostedService>().OfType<HistoryWatcher>().Single();
            if (!_stopped) watcher.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); // advancing the fake clock would wake its loop
            _stopped = true;
            return watcher;
        }
    }
    private bool _stopped;

    private async Task Prime(Guid id, params string[] keys)
    {
        var instance = await Db().Instances.AsNoTracking().SingleAsync(i => i.Id == id);
        foreach (var key in keys) await Cache.Get(instance, key, false, _ => Task.FromResult(0), CancellationToken.None);
    }

    private IEnumerable<string> Invalid() => Db().ArrCache.Where(e => e.Invalid).Select(e => e.Key).AsEnumerable().Order();
    private List<string> HistoryUrls() => [.. _app.Arr.Requests.Select(r => r.Url).Where(u => u.Contains("history/since"))];

    public static TheoryData<string, string, string[]> Events => new()
    {
        { "sonarr", """[{"eventType": "downloadFolderImported", "seriesId": 1, "episodeId": 10}, {"eventType": "grabbed", "seriesId": 2}]""",
            ["series", "series/1", "episodes/1", "calendar/x"] },
        { "radarr", """[{"eventType": "movieFileDeleted", "movieId": 5}, {"eventType": "downloadFailed", "movieId": 6}]""",
            ["movies", "movie/5", "calendar/x"] },
        { "lidarr", """[{"eventType": "trackFileImported", "artistId": 2, "albumId": 20}, {"eventType": "grabbed", "artistId": 3, "albumId": 30}]""",
            ["artists", "artist/2", "albums/2", "tracks/20", "trackfiles/artist/2", "tracks/artist/2", "calendar/x"] },
        { "lidarr", """[{"eventType": "grabbed", "artistId": 2, "albumId": 20}]""", [] },
    };

    [Theory, MemberData(nameof(Events))] // §6, outside RnHuntarr
    public async Task File_events_invalidate_what_they_touched(string app, string history, string[] invalid)
    {
        var id = await Create(app);
        await Prime(id, "series", "series/1", "series/2", "episodes/1", "episodes/2", "movies", "movie/5", "movie/6",
            "artists", "artist/2", "artist/3", "albums/2", "albums/3", "tracks/20", "tracks/30", "trackfiles/artist/2", "tracks/artist/2", "calendar/x", "discover");
        _history = history;
        _clock.Advance(TimeSpan.FromMinutes(5));

        await Watcher.Check(CancellationToken.None); // the first look catches up from the oldest entry

        Assert.Single(HistoryUrls());
        Assert.Contains(Uri.EscapeDataString("2026-12-16T10:00:00.0000000Z"), HistoryUrls()[0]);
        Assert.Equal(invalid.Order(), Invalid());
    }

    [Fact]
    public async Task Without_entries_the_first_look_starts_from_now_and_after_a_day_everything_goes()
    {
        var id = await Create("radarr");
        await Watcher.Check(CancellationToken.None);
        Assert.Empty(HistoryUrls()); // nothing cached: nothing to catch up

        var other = await Create("sonarr");
        await Prime(other, "series", "episodes/1");
        _clock.Advance(HistoryWatcher.CatchUp + TimeSpan.FromMinutes(1));
        await Watcher.Check(CancellationToken.None);

        Assert.Single(HistoryUrls()); // the Radarr instance's second look; the Sonarr instance's gap is too long to catch up
        Assert.Equal(["episodes/1", "series"], Invalid());
        Assert.NotEqual(Guid.Empty, id);
    }

    [Fact]
    public async Task A_failed_look_is_repeated_from_the_same_point()
    {
        await Create("radarr");
        await Watcher.Check(CancellationToken.None); // notes the time
        _clock.Advance(TimeSpan.FromMinutes(1));
        _history = "down";
        await Watcher.Check(CancellationToken.None);
        _clock.Advance(TimeSpan.FromMinutes(1));
        _history = "[]";
        await Watcher.Check(CancellationToken.None);

        var urls = HistoryUrls();
        Assert.Equal(2, urls.Count);
        Assert.Equal(urls[0], urls[1]);
    }

    // ---- HIST-10: what came of a search

    /// <summary>A search this many minutes from the clock's start.</summary>
    private void Searched(Guid id, string app, string key, int minute, string operation = "missing", bool tracked = true)
    {
        var db = Db();
        db.History.Add(new HistoryEntry
        {
            InstanceId = id, App = app, EntityKey = key, DisplayName = $"{key} at {minute}", Operation = operation, ItemsInCommand = 1,
            Timestamp = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc).AddMinutes(minute), ResultTracked = tracked,
        });
        db.SaveChanges();
    }

    private static string Event(string type, int minute, string ids) =>
        $$"""{"eventType": "{{type}}", "date": "{{new DateTime(2026, 12, 16, 10, 0, 0).AddMinutes(minute):s}}Z", {{ids}}}""";

    private async Task Look(int minutes, params string[] events)
    {
        _history = $"[{string.Join(",", events)}]";
        _clock.Advance(TimeSpan.FromMinutes(minutes));
        await Watcher.Check(CancellationToken.None);
    }

    private async Task<Dictionary<string, string?>> Results(string query = "")
    {
        var page = JsonNode.Parse(await _http.GetStringAsync("/api/history" + query))!;
        return page["entries"]!.AsArray().ToDictionary(e => e!["display_name"]!.GetValue<string>(), e => e!["result"]?.GetValue<string>());
    }

    [Theory]
    [InlineData("sonarr", "episode:10", "downloadFolderImported", "\"seriesId\": 1, \"episodeId\": 10, \"episode\": {\"seasonNumber\": 2}")]
    [InlineData("sonarr", "season:1_2", "downloadFolderImported", "\"seriesId\": 1, \"episodeId\": 10, \"episode\": {\"seasonNumber\": 2}")]
    [InlineData("sonarr", "series:1", "downloadFolderImported", "\"seriesId\": 1, \"episodeId\": 10, \"episode\": {\"seasonNumber\": 2}")]
    [InlineData("radarr", "movie:5", "downloadFolderImported", "\"movieId\": 5")]
    [InlineData("lidarr", "album:20", "trackFileImported", "\"artistId\": 2, \"albumId\": 20")]
    [InlineData("lidarr", "artist:2", "trackFileImported", "\"artistId\": 2, \"albumId\": 20")]
    public async Task A_search_goes_from_waiting_to_grabbed_to_imported(string app, string key, string imported, string ids)
    {
        var id = await Create(app);
        await Look(0);
        Searched(id, app, key, 0);
        Assert.Equal("waiting", (await Results()).Values.Single());

        await Look(2, Event("grabbed", 1, ids));
        Assert.Equal("grabbed", (await Results()).Values.Single());

        await Look(180, Event(imported, 170, ids)); // however long the download takes
        Assert.Equal("imported", (await Results()).Values.Single());
    }

    [Fact]
    public async Task Only_a_grab_soon_after_a_search_is_its_result()
    {
        var id = await Create("radarr");
        await Look(0);
        Searched(id, "radarr", "movie:1", 0); // grabbed two hours later, by something else
        Searched(id, "radarr", "movie:2", 0); // imported without a grab: added by hand
        Searched(id, "radarr", "movie:3", 0); // searched twice, found the second time
        Searched(id, "radarr", "movie:3", 100);
        Searched(id, "radarr", "movie:4", 0, tracked: false);

        await Look(200, Event("grabbed", 120, "\"movieId\": 1"), Event("downloadFolderImported", 130, "\"movieId\": 1"),
            Event("downloadFolderImported", 5, "\"movieId\": 2"), Event("downloadFolderImported", 110, "\"movieId\": 3"),
            Event("grabbed", 101, "\"movieId\": 3"), Event("grabbed", 1, "\"movieId\": 4"));

        Assert.Equal(new()
        {
            ["movie:1 at 0"] = "none", ["movie:2 at 0"] = "none", ["movie:3 at 0"] = "none", ["movie:3 at 100"] = "imported", ["movie:4 at 0"] = null,
        }, await Results());
        Assert.Equal(["movie:3 at 100"], (await Results("?result=imported")).Keys);
        Assert.Equal(3, (await Results("?result=none")).Count);
        Assert.Empty(await Results("?result=grabbed"));
        Assert.Empty(await Results("?result=waiting"));
    }

    [Fact]
    public async Task What_happened_while_RnHuntarr_was_down_still_counts()
    {
        var id = await Create("radarr");
        Searched(id, "radarr", "movie:1", 0);
        await Look(120); // the first look since the start: nothing cached, so it only notes the time

        await Look(1, Event("grabbed", 1, "\"movieId\": 1"), Event("downloadFolderImported", 30, "\"movieId\": 1"));

        Assert.Equal("imported", (await Results()).Values.Single());
        Assert.Equal(2, HistoryUrls().Count); // the last day once, then what's new
        await Look(1);
        Assert.Equal(3, HistoryUrls().Count);
    }

    [Fact] // HIST-11
    public async Task A_failed_download_shows_until_another_release_is_grabbed_or_imported()
    {
        var id = await Create("radarr");
        await Look(0);
        foreach (var movie in new[] { 1, 2, 3, 4 }) Searched(id, "radarr", $"movie:{movie}", 0);
        string[] events =
        [
            Event("grabbed", 1, "\"movieId\": 1"), Event("downloadFailed", 90, "\"movieId\": 1"),
            Event("grabbed", 1, "\"movieId\": 2"), Event("downloadFailed", 90, "\"movieId\": 2"), Event("grabbed", 91, "\"movieId\": 2"), // the *arr tries another
            Event("grabbed", 1, "\"movieId\": 3"), Event("downloadFailed", 90, "\"movieId\": 3"), Event("downloadFolderImported", 95, "\"movieId\": 3"),
            Event("downloadFailed", 90, "\"movieId\": 4"), // not this search's download
        ];

        for (var look = 0; look < 2; look++) // the same events again change nothing
        {
            await Look(100, events);
            Assert.Equal(new()
            {
                ["movie:1 at 0"] = "failed", ["movie:2 at 0"] = "grabbed", ["movie:3 at 0"] = "imported", ["movie:4 at 0"] = "none",
            }, await Results());
        }
        Assert.Equal(["movie:1 at 0"], (await Results("?result=failed")).Keys);
        Assert.Equal(["movie:2 at 0"], (await Results("?result=grabbed")).Keys);

        await Look(100, Event("downloadFailed", 250, "\"movieId\": 2")); // and that one fails too
        Assert.Equal("failed", (await Results())["movie:2 at 0"]);
    }

    [Fact] // STATE-09
    public async Task An_import_or_a_failed_download_starts_the_items_wait_over_but_not_one_from_before_the_last_search()
    {
        var id = await Create("sonarr");
        await Look(0);
        var db = Db();
        foreach (var episode in new[] { "1", "2", "3", "4" })
            db.SearchedEntities.Add(new SearchedEntity
            {
                InstanceId = id, EntityType = "episode", EntityKey = episode, SearchCount = 5, LastSearchedAt = new DateTime(2026, 12, 16, 10, 10, 0, DateTimeKind.Utc),
            });
        db.SaveChanges();

        await Look(60, Event("downloadFolderImported", 20, "\"seriesId\": 1, \"episodeId\": 1"),
            Event("downloadFolderImported", 5, "\"seriesId\": 1, \"episodeId\": 2"), Event("grabbed", 20, "\"seriesId\": 1, \"episodeId\": 3"),
            Event("downloadFailed", 20, "\"seriesId\": 1, \"episodeId\": 4"));

        Assert.Equal([0, 5, 5, 0], Db().SearchedEntities.OrderBy(s => s.EntityKey).Select(s => s.SearchCount));
    }

    [Fact] // STATE-10
    public async Task Failed_downloads_in_a_row_are_counted_once_per_search_until_an_import()
    {
        var id = await Create("radarr");
        var at = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var told = new List<FailingItem>(); // NOTIFY-15
        async Task<(int, int)> Look(params (string Type, int Hour)[] events)
        {
            var db = Db();
            told = await SearchResults.Record(db, await db.Instances.SingleAsync(i => i.Id == id),
                events.Select(e => new HistoryEvent(e.Type, new DateTimeOffset(at.AddHours(e.Hour)), MovieId: 7, SourceTitle: "Heat.1995-GRP")), CancellationToken.None);
            var row = await Db().SearchedEntities.SingleAsync();
            return (row.SearchCount, row.FailedCount);
        }
        void Search(int hour)
        {
            var db = Db();
            var row = db.SearchedEntities.SingleOrDefault() ?? db.SearchedEntities.Add(new() { InstanceId = id, EntityType = "movie", EntityKey = "7" }).Entity;
            (row.LastSearchedAt, row.SearchCount) = (at.AddHours(hour), row.SearchCount + 1);
            db.SaveChanges();
        }

        Search(10);
        Assert.Equal((0, 1), await Look(("downloadFailed", 11), ("grabbed", 12), ("downloadFailed", 13))); // two releases of one search
        Assert.Equal((0, 1), await Look(("downloadFailed", 11), ("downloadFailed", 13)));                  // read again
        Search(20);
        Assert.Equal((1, 1), await Look(("downloadFailed", 13)));                                          // from before this search
        Assert.Equal((0, 2), await Look(("downloadFailed", 21)));
        Search(30);
        Assert.Equal((0, 0), await Look(("downloadFailed", 31), ("downloadFolderImported", 32)));
        Assert.Equal((0, 1), await Look(("downloadFolderImported", 32), ("downloadFailed", 33)));

        Search(40);
        Assert.Equal((0, 2), await Look(("downloadFailed", 41)));
        Assert.Empty(told);
        Search(50);
        Assert.Equal((0, 3), await Look(("downloadFailed", 51)));
        Assert.Equal([new("Heat.1995-GRP", false)], told); // the third in a row; no history entry to name it by
        await Look(("downloadFailed", 51));
        Assert.Empty(told);
        Search(60);
        Assert.Equal((0, 4), await Look(("downloadFailed", 61)));
        Assert.Empty(told);
    }

    [Fact] // NOTIFY-15
    public async Task Items_that_keep_failing_are_sent_as_one_message_named_by_their_searches()
    {
        using (var res = await _http.PostAsJsonAsync("/api/notifications/targets", new { name = "Hook", kind = "webhook", url = "https://hooks.example/in" }))
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        using (var res = await _http.PutAsJsonAsync("/api/settings/general", new { public_url = "https://rn.example" }))
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var id = await Create("sonarr");
        await Look(0);
        var db = Db();
        foreach (var episode in new[] { "1", "2", "3" }) // two of one season pack, one searched by itself
            db.SearchedEntities.Add(new() { InstanceId = id, EntityType = "episode", EntityKey = episode, FailedCount = 2, SearchCount = 1, LastSearchedAt = _clock.GetUtcNow().UtcDateTime });
        foreach (var (key, name) in new[] { ("season:9_1", "Firefly - Season 1"), ("episode:3", "Sherlock - S01E01") })
            db.History.Add(new() { InstanceId = id, App = "sonarr", Operation = "upgrade", EntityKey = key, DisplayName = name, Timestamp = _clock.GetUtcNow().UtcDateTime, ResultTracked = true });
        db.SaveChanges();

        string Fields(int episode) => $"\"seriesId\": 9, \"episodeId\": {episode}, \"episode\": {{\"seasonNumber\": 1}}";
        await Look(60, Event("downloadFailed", 20, Fields(1)), Event("downloadFailed", 20, Fields(2)), Event("downloadFailed", 21, Fields(3)));

        List<JsonNode> Sent() => [.. _app.Arr.Requests.Where(r => r.Url == "https://hooks.example/in").Select(r => JsonNode.Parse(r.Body!)!)];
        for (var until = DateTime.UtcNow.AddSeconds(10); Sent().Count == 0 && DateTime.UtcNow < until;) await Task.Delay(20);
        var m = Assert.Single(Sent());
        Assert.Equal(("item_failing", "warning"), (m["event"]!.GetValue<string>(), m["level"]!.GetValue<string>()));
        Assert.EndsWith(": 2 items keep failing to download", m["title"]!.GetValue<string>());
        Assert.StartsWith("Firefly - Season 1\nSherlock - S01E01\nThe last 3 downloads failed.", m["body"]!.GetValue<string>());
        Assert.Equal("https://rn.example/?app=sonarr&sonarr=upgrades", m["link"]!.GetValue<string>());
    }

    [Fact] // STAT-07
    public async Task Stats_tell_how_many_searches_ended_in_an_import()
    {
        var id = await Create("radarr");
        await Look(0);
        foreach (var movie in new[] { 1, 2, 3 }) Searched(id, "radarr", $"movie:{movie}", 0);
        Searched(id, "radarr", "movie:4", 0, "upgrade");
        Searched(id, "radarr", "movie:5", 0, tracked: false);
        Searched(id, "radarr", "movie:6", 85); // too recent to count, though already imported
        Searched(id, "radarr", "movie:7", -60 * 24 * 31);
        await Look(90, Event("grabbed", 1, "\"movieId\": 1"), Event("downloadFolderImported", 9, "\"movieId\": 1"),
            Event("grabbed", 86, "\"movieId\": 6"), Event("downloadFolderImported", 88, "\"movieId\": 6"));

        var r = JsonNode.Parse(await _http.GetStringAsync("/api/stats"))!["results"]![id.ToString()]!;
        Assert.Equal((3, 1, 1, 0), (r["missing"]!.GetValue<int>(), r["missing_imported"]!.GetValue<int>(),
            r["upgrades"]!.GetValue<int>(), r["upgrades_imported"]!.GetValue<int>()));
    }

    [Fact] // CACHE-08
    public async Task Changing_the_url_or_key_or_deleting_the_instance_drops_its_entries()
    {
        var id = await Create("radarr");
        await Prime(id, "movies");

        using (var rename = await _http.PutAsync($"/api/instances/{id}", JsonContent.Create(new { name = "Films" })))
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        Assert.Single(Db().ArrCache);

        using (var move = await _http.PutAsync($"/api/instances/{id}", JsonContent.Create(new { api_url = "http://elsewhere:7878" })))
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        Assert.Empty(Db().ArrCache);

        await Prime(id, "movies");
        using (var delete = await _http.DeleteAsync($"/api/instances/{id}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Empty(Db().ArrCache);
    }

    [Fact] // CACHE-12
    public async Task Invalidating_a_list_drops_the_search_snapshot()
    {
        var id = await Create("radarr");
        var instance = await Db().Instances.AsNoTracking().SingleAsync(i => i.Id == id);
        var general = await Db().GeneralSettings.AsNoTracking().SingleAsync();
        var index = _app.Services.GetRequiredService<SearchIndex>();
        var first = index.For(instance, general, Cache, false);

        await Cache.Invalidate(id, "movie/5");
        Assert.Same(first, index.For(instance, general, Cache, false)); // one movie: the list is unchanged
        await Cache.Invalidate(id, "movies");
        var second = index.For(instance, general, Cache, false);
        Assert.NotSame(first, second);
        await Cache.InvalidatePrefix(id, "movie");
        Assert.NotSame(second, index.For(instance, general, Cache, false));
    }
}
