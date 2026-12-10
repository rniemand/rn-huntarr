using System.Net;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using RnHuntarr.Engine.Strategies;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>HIST-08: looking up links for older history rows, per app, and the backfill in the hunt step.</summary>
public sealed class HistoryLinkTests : IDisposable
{
    private HuntHarness _h = new();

    public void Dispose() => _h.Dispose();

    private static string Ids(string path, string name) =>
        string.Join(",", path.Split('?', '&').Where(p => p.StartsWith(name + "=")).Select(p => p[(name.Length + 1)..]));

    private void Sonarr()
    {
        _h.Route = path => path switch
        {
            "series" => Json("""[{"id":1,"title":"Firefly","monitored":true,"titleSlug":"firefly"},{"id":2,"title":"No Slug","monitored":true}]"""),
            // every asked-for episode except 99 (deleted since) belongs to series 1
            _ when path.StartsWith("episode?") => Json("[" + string.Join(",", Ids(path, "episodeIds").Split(',').Where(i => i != "99")
                .Select(i => $$"""{"id":{{i}},"seriesId":1,"seasonNumber":1,"episodeNumber":1,"monitored":true}""")) + "]"),
            _ => null,
        };
    }

    [Fact]
    public async Task Sonarr_resolves_series_seasons_and_episodes_to_the_series_page()
    {
        Sonarr();
        var links = await new SonarrStrategy(new ListLogger<SonarrStrategy>(_h.Log))
            .Links(_h.Client(), ["episode:5", "episode:99", "season:1_2", "season:2_1", "series:1", "series:7"], default);

        Assert.Equal(new Dictionary<string, string>
        {
            ["episode:5"] = "/series/firefly", ["season:1_2"] = "/series/firefly", ["series:1"] = "/series/firefly",
        }, links); // 99 is gone, series 2 has no slug, series 7 doesn't exist
    }

    [Fact]
    public async Task Sonarr_asks_for_episodes_in_batches()
    {
        Sonarr();
        var keys = Enumerable.Range(1, 150).Select(i => $"episode:{i}").ToList();
        var links = await new SonarrStrategy(new ListLogger<SonarrStrategy>(_h.Log)).Links(_h.Client(), keys, default);

        Assert.Equal(149, links.Count); // all but 99, which the fake says is gone
        Assert.Equal([100, 50], _h.Gets.Where(g => g.StartsWith("episode?")).Select(g => Ids(g, "episodeIds").Split(',').Length));
    }

    [Fact]
    public async Task Radarr_resolves_movies()
    {
        _h.Dispose();
        _h = new HuntHarness(ArrApp.Radarr);
        _h.Route = path => path == "movie" ? Json(Fixture("radarr/movie.json")) : null;

        var links = await new RadarrStrategy(new ListLogger<RadarrStrategy>(_h.Log)).Links(_h.Client(), ["movie:1", "movie:3", "movie:404"], default);

        Assert.Equal(new Dictionary<string, string> { ["movie:1"] = "/movie/603" }, links); // Inception (3) has no slug in the fixture
    }

    [Fact]
    public async Task Lidarr_resolves_artists_and_albums_to_the_artist_page()
    {
        _h.Dispose();
        _h = new HuntHarness(ArrApp.Lidarr);
        _h.Route = path => path switch
        {
            "artist" => Json("""[{"id":2,"artistName":"Massive Attack","monitored":true,"foreignArtistId":"ma-id"},{"id":1,"artistName":"Portishead","monitored":true}]"""),
            _ when path.StartsWith("album?") => Json("""[{"id":5,"title":"Heligoland","artistId":2,"monitored":true}]"""),
            _ => null,
        };

        var links = await new LidarrStrategy().Links(_h.Client(), ["artist:2", "artist:1", "album:5"], default);

        Assert.Equal(new Dictionary<string, string> { ["artist:2"] = "/artist/ma-id", ["album:5"] = "/artist/ma-id" }, links);
        Assert.Contains("album?albumIds=5", _h.Gets);
    }

    private long AddRow(string key, string? link = null)
    {
        using var db = _h.Db();
        var row = new HistoryEntry
        {
            Timestamp = _h.Clock.GetUtcNow().UtcDateTime, DisplayName = key, EntityKey = key, InstanceId = _h.Instance.Id,
            App = "sonarr", Operation = "upgrade", ItemsInCommand = 1, LinkPath = link,
        };
        db.History.Add(row);
        db.SaveChanges();
        return row.Id;
    }

    private Task<string?> Step()
    {
        (_h.Instance.MissingCount, _h.Instance.UpgradeCount) = (0, 0);
        return new HuntStep(_h.Scopes, [new SonarrStrategy(new ListLogger<SonarrStrategy>(_h.Log))], _h.Clock, new Random(1),
            new ListLogger<HuntStep>(_h.Log)).RunAsync(_h.Instance, _h.General, _h.Client(), default);
    }

    private Dictionary<string, string?> Links() => _h.Db().History.ToDictionary(h => h.EntityKey, h => h.LinkPath);

    [Fact]
    public async Task Hunt_step_fills_in_missing_links_once()
    {
        Sonarr();
        AddRow("episode:5");
        AddRow("episode:99");
        AddRow("series:1", "/series/kept");

        await Step();
        Assert.Equal(new Dictionary<string, string?> { ["episode:5"] = "/series/firefly", ["episode:99"] = "", ["series:1"] = "/series/kept" }, Links());

        int Lookups() => _h.Gets.Count(g => g.StartsWith("episode") || g == "series");
        var before = Lookups();
        await Step();
        Assert.Equal(before, Lookups()); // nothing left to look up
    }

    [Fact]
    public async Task A_failed_lookup_leaves_rows_for_next_cycle_and_still_hunts()
    {
        _h.Route = path => path.StartsWith("episode?") ? Status(HttpStatusCode.InternalServerError) : null;
        AddRow("episode:5");

        Assert.Equal("Nothing to search", await Step());
        Assert.Null(Links()["episode:5"]);
        Assert.Contains(_h.Log.Lines, l => l.StartsWith("Warning: Could not look up history links"));
    }
}
