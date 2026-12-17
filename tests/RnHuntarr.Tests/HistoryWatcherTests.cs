using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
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
