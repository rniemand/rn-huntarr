using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using RnHuntarr.Engine.Strategies;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>
/// S08 Radarr strategies against fixtures recorded from Radarr 7.0.3: The Matrix (id 1) has an HDTV-720p file below
/// the HD-1080p cutoff; Pulp Fiction (2) and Inception (3) are missing. Clock: 2026-12-09.
/// </summary>
public sealed class RadarrStrategyTests : IDisposable
{
    private readonly HuntHarness _h = new(ArrApp.Radarr);
    private readonly RadarrStrategy _radarr = new(NullLogger<RadarrStrategy>.Instance);
    private readonly Dictionary<string, string> _fixtures = new()
    {
        ["wanted/missing"] = Fixture("radarr/wanted-missing.json"),
        ["wanted/cutoff"] = Fixture("radarr/wanted-cutoff.json"),
        ["movie"] = Fixture("radarr/movie.json"),
        ["qualityprofile"] = Fixture("radarr/qualityprofile.json"),
    };

    public RadarrStrategyTests()
    {
        (_h.Instance.MissingCount, _h.Instance.UpgradeCount) = (10, 10);
        _h.Route = path => _fixtures.TryGetValue(path.Split('?')[0], out var json) ? Json(json) : null;
    }

    private Task Missing() => _radarr.HuntMissing(_h.Hunt(), default);
    private Task Upgrade() => _radarr.HuntUpgrade(_h.Hunt(), default);

    private List<int> SearchedIds => _h.Commands.Select(c =>
    {
        Assert.Equal("MoviesSearch", c["name"]!.GetValue<string>());
        return Assert.Single(c["movieIds"]!.AsArray())!.GetValue<int>(); // one movie per command
    }).Order().ToList();

    /// <summary>Edits a movie in a fixture (paged or list) by id.</summary>
    private void EditMovie(string fixture, int id, Action<JsonObject> edit)
    {
        var root = JsonNode.Parse(_fixtures[fixture])!;
        var movies = root is JsonArray list ? list : root["records"]!.AsArray();
        edit(movies.Single(m => m!["id"]!.GetValue<int>() == id)!.AsObject());
        _fixtures[fixture] = root.ToJsonString();
    }

    private void Remove(string fixture) => _fixtures.Remove(fixture);

    // --- missing (HUNT-RA-1) ---------------------------------------------------------------------------------------

    [Theory] // HUNT-29: Pulp Fiction (2) has tag 5, The Matrix (1, an upgrade) 5 and 6; Inception (3) reports no tags at all
    [InlineData(5, null, new[] { 1, 2 })]
    [InlineData(5, 6, new[] { 2 })]
    [InlineData(null, 6, new[] { 2 })]
    [InlineData(null, null, new[] { 1, 2, 3 })]
    public async Task Hunts_keep_to_the_tag_settings(int? only, int? skip, int[] searched)
    {
        EditMovie("wanted/missing", 2, m => m["tags"] = new JsonArray(5));
        EditMovie("wanted/cutoff", 1, m => m["tags"] = new JsonArray(5, 6));
        (_h.Instance.OnlyTagId, _h.Instance.SkipTagId) = (only, skip);
        await Missing();
        await Upgrade();
        Assert.Equal(searched, SearchedIds);
    }

    [Theory] // HUNT-30
    [InlineData("2001-01-01", "2002-01-01", 3)]
    [InlineData("2002-01-01", "2001-01-01", 2)]
    public async Task Newest_first_searches_the_latest_release(string pulpFiction, string inception, int searched)
    {
        EditMovie("wanted/missing", 2, m => m["physicalRelease"] = pulpFiction + "T00:00:00Z");
        EditMovie("wanted/missing", 3, m => m["physicalRelease"] = inception + "T00:00:00Z");
        (_h.Instance.NewestFirst, _h.Instance.MissingCount) = (true, 1);
        await Missing();
        Assert.Equal([searched], SearchedIds);
    }

    [Theory] // the date orders upgrades, but never leaves one out
    [InlineData(true)]
    [InlineData(false)]
    public async Task Upgrades_without_a_release_date_are_searched(bool newestFirst)
    {
        EditMovie("wanted/cutoff", 1, m => m.Remove("physicalRelease"));
        _h.Instance.NewestFirst = newestFirst;
        await Upgrade();
        Assert.Equal([1], SearchedIds);
    }

    [Fact] // STATE-11
    public async Task Skipped_movies_are_not_searched()
    {
        _h.Skip("movie", 1, 2);
        await Missing();
        await Upgrade();
        Assert.Equal([3], SearchedIds);
    }

    [Fact]
    public async Task Missing_uses_wanted_missing_and_records_each_movie()
    {
        await Missing();

        Assert.Equal(["wanted/missing?monitored=true&page=1&pageSize=1000"], _h.Gets);
        Assert.Equal([2, 3], SearchedIds);
        var db = _h.Db();
        Assert.Equal(["Inception (2010)", "Pulp Fiction (1994)"], db.History.Select(h => h.DisplayName).Order());
        Assert.Equal([null, "/movie/680"], db.History.OrderBy(h => h.DisplayName).Select(h => h.LinkPath)); // HIST-07: Inception has no slug
        Assert.All(db.History, h => Assert.Equal(("radarr", "missing", 1), (h.App, h.Operation, h.ItemsInCommand)));
        Assert.Equal(2, db.Stats.Single().Hunted);
        Assert.Equal(["movie:2", "movie:3"], db.SearchedEntities.AsEnumerable().Select(s => $"{s.EntityType}:{s.EntityKey}").Order());
    }

    [Fact] // LPROF-01
    public async Task Each_movie_on_another_profile_is_moved_to_the_chosen_one_before_its_search()
    {
        _fixtures["qualityprofile"] = """[{"id": 4, "name": "HD"}, {"id": 9, "name": "Small"}]""";
        _fixtures["movie/editor"] = "[]";
        _h.Instance.QualityProfileId = 9;
        EditMovie("wanted/missing", 3, m => m["qualityProfileId"] = 9); // already on it
        await Missing();

        Assert.Equal([2, 3], SearchedIds);
        var sent = _h.Arr.Requests.ToList();
        var move = sent.FindIndex(r => r.Method == HttpMethod.Put);
        Assert.Equal("""{"movieIds":[2],"qualityProfileId":9}""", Assert.Single(sent, r => r.Method == HttpMethod.Put).Body);
        Assert.InRange(move, 0, sent.FindIndex(r => r.Url.EndsWith("/command") && r.Body!.Contains("[2]")) - 1);
    }

    [Fact] // LPROF-01
    public async Task No_movie_is_moved_when_the_hourly_cap_is_used_up()
    {
        _fixtures["movie/editor"] = "[]";
        (_h.Instance.QualityProfileId, _h.Instance.HourlyCap) = (1, 1); // the recorded profiles include 1
        await Missing();
        Assert.Single(_h.Commands);
        Assert.Single(_h.Arr.Requests, r => r.Method == HttpMethod.Put);
    }

    [Fact]
    public async Task Missing_samples_missing_count()
    {
        _h.Instance.MissingCount = 1;
        await Missing();
        Assert.Single(_h.Commands);
    }

    [Theory]
    [InlineData("physical", new[] { 2 })]  // Inception physical in the future
    [InlineData("digital", new[] { 3 })]   // Pulp Fiction has no digital date (undated, D-6)
    [InlineData("cinema", new[] { 2, 3 })]
    public async Task Missing_future_filter_uses_the_release_type_date(string releaseType, int[] expected)
    {
        EditMovie("wanted/missing", 3, m => m["physicalRelease"] = "2027-06-01T00:00:00Z");
        EditMovie("wanted/missing", 2, m => m.Remove("digitalRelease"));
        _h.Instance.ReleaseType = releaseType;

        await Missing();
        Assert.Equal(expected, SearchedIds);
    }

    [Fact]
    public async Task Missing_keeps_future_and_undated_when_skip_future_is_off()
    {
        EditMovie("wanted/missing", 3, m => m["physicalRelease"] = "2027-06-01T00:00:00Z");
        EditMovie("wanted/missing", 2, m => m.Remove("physicalRelease"));
        _h.Instance.SkipFuture = false;

        await Missing();
        Assert.Equal([2, 3], SearchedIds);
    }

    [Fact]
    public async Task Missing_drops_unmonitored_movies_when_monitored_only()
    {
        EditMovie("wanted/missing", 2, m => m["monitored"] = false);
        await Missing();
        Assert.Equal([3], SearchedIds);
    }

    [Fact]
    public async Task Missing_without_monitored_only_asks_for_all_and_keeps_unmonitored()
    {
        EditMovie("wanted/missing", 2, m => m["monitored"] = false);
        _h.Instance.MonitoredOnly = false;
        await Missing();
        Assert.Equal(["wanted/missing?page=1&pageSize=1000"], _h.Gets);
        Assert.Equal([2, 3], SearchedIds);
    }

    [Fact]
    public async Task Missing_falls_back_to_the_movie_list_without_wanted_endpoints()
    {
        Remove("wanted/missing");
        await Missing();

        Assert.Equal(["wanted/missing?monitored=true&page=1&pageSize=1000", "movie"], _h.Gets);
        Assert.Equal([2, 3], SearchedIds); // The Matrix has a file
    }

    [Fact]
    public async Task Missing_skips_recently_searched_movies()
    {
        await Missing();
        _h.Clock.Advance(TimeSpan.FromHours(1));
        await Missing();
        Assert.Equal(2, _h.Commands.Count); // nothing new in the second cycle (STATE-02)
    }

    [Fact]
    public async Task Missing_stops_when_the_cap_runs_out()
    {
        _h.Instance.HourlyCap = 1;
        await Missing();
        Assert.Single(_h.Commands);
    }

    // --- upgrade (HUNT-RA-2) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Upgrade_uses_wanted_cutoff()
    {
        await Upgrade();

        Assert.Equal(["wanted/cutoff?monitored=true&page=1&pageSize=1000"], _h.Gets);
        Assert.Equal([1], SearchedIds);
        var db = _h.Db();
        var entry = db.History.Single();
        Assert.Equal(("The Matrix (1999)", "upgrade", "/movie/603"), (entry.DisplayName, entry.Operation, entry.LinkPath));
        Assert.Equal((0, 1), (db.Stats.Single().Hunted, db.Stats.Single().Upgraded));
    }

    [Fact]
    public async Task Upgrade_falls_back_to_profile_ranks()
    {
        Remove("wanted/cutoff");
        await Upgrade();

        Assert.Equal(["wanted/cutoff?monitored=true&page=1&pageSize=1000", "qualityprofile", "movie"], _h.Gets);
        Assert.Equal([1], SearchedIds); // HDTV-720p ranks below the Bluray-1080p cutoff
        Assert.Equal("/movie/603", _h.Db().History.Single().LinkPath); // HIST-07
    }

    [Theory]
    [InlineData(4, true)]   // HDTV-720p: below the WEB 1080p group
    [InlineData(3, false)]  // WEBDL-1080p: inside the cutoff group, so the cutoff is met
    [InlineData(7, false)]  // Bluray-1080p: above it
    public async Task Upgrade_fallback_handles_a_group_cutoff(int fileQuality, bool upgrade)
    {
        Remove("wanted/cutoff");
        var profiles = JsonNode.Parse(_fixtures["qualityprofile"])!.AsArray();
        profiles.Single(p => p!["id"]!.GetValue<int>() == 4)!["cutoff"] = 1002; // "WEB 1080p" group (DEF-07)
        _fixtures["qualityprofile"] = profiles.ToJsonString();
        EditMovie("movie", 1, m => m["movieFile"]!["quality"]!["quality"]!["id"] = fileQuality);

        await Upgrade();
        Assert.Equal(upgrade ? [1] : [], SearchedIds);
    }

    [Fact]
    public void Ranks_give_group_members_and_the_group_id_one_rank()
    {
        var profile = JsonSerializer.Deserialize<List<RadarrStrategy.QualityProfile>>(_fixtures["qualityprofile"], JsonSerializerOptions.Web)!
            .Single(p => p.Name == "HD-1080p");
        var ranks = RadarrStrategy.Ranks(profile);

        Assert.Equal(ranks[1002], ranks[3]);  // WEB 1080p group = WEBDL-1080p
        Assert.Equal(ranks[1002], ranks[15]); // = WEBRip-1080p
        Assert.True(ranks[4] < ranks[1002]);  // HDTV-720p below
        Assert.True(ranks[1002] < ranks[7]);  // Bluray-1080p above
        Assert.Equal(0, ranks[0]);            // lowest first
    }

    public void Dispose() => _h.Dispose();
}
