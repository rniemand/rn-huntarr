using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using RnHuntarr.Data;
using RnHuntarr.Engine.Strategies;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>
/// S09 Sonarr <c>episodes</c> mode. Records come from fixtures recorded from Sonarr 4.0.20 (Family Guy, The Big Bang
/// Theory); the fake serves them as real pages, honouring <c>page</c> and <c>pageSize</c>. Clock: 2026-12-09.
/// </summary>
public sealed class SonarrStrategyTests : IDisposable
{
    private readonly HuntHarness _h = new(ArrApp.Sonarr);
    private readonly SonarrStrategy _sonarr = new(NullLogger<SonarrStrategy>.Instance);
    private readonly Dictionary<string, List<JsonObject>> _lists = new()
    {
        ["wanted/missing"] = Records("sonarr/wanted-missing.json"),
        ["wanted/cutoff"] = Records("sonarr/wanted-cutoff.json"),
    };

    public SonarrStrategyTests()
    {
        (_h.Instance.MissingCount, _h.Instance.UpgradeCount, _h.Instance.HourlyCap) = (10, 10, 100);
        _h.Route = Serve;
    }

    private static List<JsonObject> Records(string fixture) =>
        JsonNode.Parse(Fixture(fixture))!["records"]!.AsArray().Select(r => r!.AsObject()).ToList();

    private HttpResponseMessage? Serve(string path)
    {
        var (list, query) = (path.Split('?')[0], System.Web.HttpUtility.ParseQueryString(path.Split('?').ElementAtOrDefault(1) ?? ""));
        if (!_lists.TryGetValue(list, out var records)) return null;
        Assert.Equal("true", query["includeSeries"]);
        var (page, size) = (int.Parse(query["page"]!), int.Parse(query["pageSize"]!));
        var slice = new JsonArray(records.Skip((page - 1) * size).Take(size).Select(r => (JsonNode)r.DeepClone()).ToArray());
        return Json(new JsonObject { ["page"] = page, ["pageSize"] = size, ["totalRecords"] = records.Count, ["records"] = slice }.ToJsonString());
    }

    /// <summary>N copies of the first missing record with ids 1..N; <paramref name="monitored"/> picks which are monitored.</summary>
    private void Generate(int n, Func<int, bool> monitored)
    {
        var template = _lists["wanted/missing"][0];
        _lists["wanted/missing"] = Enumerable.Range(1, n).Select(i =>
        {
            var e = template.DeepClone().AsObject();
            (e["id"], e["episodeNumber"], e["monitored"]) = (i, i, monitored(i));
            return e;
        }).ToList();
    }

    private static void MoveToSeries(JsonObject episode, int id, string title, bool monitored = true)
    {
        episode["seriesId"] = id;
        episode["series"] = new JsonObject { ["id"] = id, ["title"] = title, ["monitored"] = monitored };
    }

    private async Task Run(Func<Engine.HuntContext, CancellationToken, Task> step)
    {
        async Task<bool> Wrapped() { await step(_h.Hunt(), default); return true; }
        await Drive(_h.Clock, Wrapped());
    }

    private Task Missing() => Run(_sonarr.HuntMissing);
    private Task Upgrade() => Run(_sonarr.HuntUpgrade);

    private List<int[]> Searches => _h.Commands.Select(c =>
    {
        Assert.Equal("EpisodeSearch", c["name"]!.GetValue<string>());
        return c["episodeIds"]!.AsArray().Select(i => i!.GetValue<int>()).Order().ToArray();
    }).OrderBy(ids => ids[0]).ToList();

    private int PageFetches(string list) => _h.Gets.Count(g => g.StartsWith(list) && g.Contains($"pageSize={SonarrStrategy.PageSize}"));

    // --- missing (HUNT-SN-1) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Missing_groups_by_series_waits_and_records_each_episode()
    {
        foreach (var e in _lists["wanted/missing"].Skip(4)) MoveToSeries(e, 2, "The Big Bang Theory");
        await Missing();

        var ids = _lists["wanted/missing"].Select(e => e["id"]!.GetValue<int>()).ToArray();
        Assert.Equal([ids[..4].Order().ToArray(), ids[4..].Order().ToArray()], Searches.OrderBy(s => Array.IndexOf(ids, s[0])).ToList());
        Assert.Equal(2, _h.Gets.Count(g => g.StartsWith("command/"))); // waited for each (HUNT-24)

        var db = _h.Db();
        Assert.Equal(7, db.History.Count());
        Assert.Contains(db.History, h => h.DisplayName == "Family Guy - S01E01 - Death Has a Shadow" && h.LinkPath == "/series/family-guy"); // HIST-07
        Assert.All(db.History, h => Assert.Equal(("sonarr", "missing"), (h.App, h.Operation)));
        Assert.Equal(7, db.Stats.Single().Hunted);
        Assert.Equal((2, 7), (db.HourlyCaps.Single().Commands, db.HourlyCaps.Single().Items)); // one cap unit per series command
        Assert.Equal(7, db.SearchedEntities.Count());
    }

    [Theory] // LPROF-01
    [InlineData("episodes")]
    [InlineData("season_packs")]
    [InlineData("shows")]
    public async Task A_show_on_another_profile_is_moved_to_the_chosen_one_before_its_search(string mode)
    {
        var episode = _lists["wanted/missing"][0];
        _lists["wanted/missing"] = [episode];
        MoveToSeries(episode, 5, "Firefly");
        episode["series"]!["qualityProfileId"] = 1;
        _h.Route = path => path switch
        {
            "qualityprofile" => Json("""[{"id": 1, "name": "Any"}, {"id": 7, "name": "Small"}]"""),
            "series/editor" => Json("[]"),
            "series" => Json(new JsonArray(episode["series"]!.DeepClone()).ToJsonString()),
            "episode?seriesId=5" => Json(new JsonArray(episode.DeepClone()).ToJsonString()),
            _ => Serve(path),
        };
        (_h.Instance.MissingMode, _h.Instance.QualityProfileId) = (mode, 7);
        await Missing();

        var sent = _h.Arr.Requests.Where(r => r.Method != HttpMethod.Get).ToList();
        Assert.Equal([HttpMethod.Put, HttpMethod.Post], sent.Select(r => r.Method)); // moved, then searched
        Assert.Equal("""{"seriesIds":[5],"qualityProfileId":7}""", sent[0].Body);
    }

    [Fact]
    public async Task Missing_samples_missing_count_from_the_page()
    {
        _h.Instance.MissingCount = 3;
        await Missing();
        Assert.Equal(3, Searches.Sum(s => s.Length));
    }

    [Fact]
    public async Task Missing_reads_the_total_then_one_random_page_when_it_is_enough()
    {
        Generate(450, _ => true); // 5 pages of 100
        _h.Instance.MissingCount = 5;
        await Missing();

        Assert.Equal("wanted/missing?includeSeries=true&page=1&pageSize=1", _h.Gets[0]);
        Assert.Equal(1, PageFetches("wanted/missing"));
        Assert.Equal(5, Searches.Single().Length);
    }

    [Fact]
    public async Task Missing_tops_up_from_more_random_pages_up_to_three()
    {
        Generate(500, i => i % 100 == 0); // one monitored episode per page
        _h.Instance.MissingCount = 2;
        await Missing();
        Assert.Equal(2, PageFetches("wanted/missing"));
        Assert.Equal(2, Searches.Single().Length);

        var more = new HuntHarness(ArrApp.Sonarr) { Route = _h.Route };
        (more.Instance.MissingCount, more.Instance.HourlyCap) = (5, 100);
        async Task<bool> Go() { await _sonarr.HuntMissing(more.Hunt(), default); return true; }
        await Drive(more.Clock, Go());
        Assert.Equal(3, more.Gets.Count(g => g.Contains($"pageSize={SonarrStrategy.PageSize}"))); // stops at three pages (HUNT-28 top-up)
        Assert.Equal(3, more.Commands.Single()["episodeIds"]!.AsArray().Count);
        more.Dispose();
    }

    [Fact]
    public async Task Missing_with_nothing_wanted_only_reads_the_total()
    {
        _lists["wanted/missing"] = [];
        await Missing();
        Assert.Single(_h.Gets);
        Assert.Empty(_h.Commands);
    }

    [Fact]
    public async Task Missing_drops_episodes_of_unmonitored_series_when_monitored_only()
    {
        foreach (var e in _lists["wanted/missing"].Take(4)) MoveToSeries(e, 9, "Off Air", monitored: false);
        await Missing();
        Assert.Equal(3, Searches.Single().Length); // HUNT-21

        _h.Instance.MonitoredOnly = false;
        _h.Clock.Advance(TimeSpan.FromDays(30));
        await Missing();
        Assert.Equal(3, _h.Commands.Count); // + two series, all seven again after the recency window
    }

    [Fact]
    public async Task Missing_skips_future_episodes_unless_skip_future_is_off()
    {
        _lists["wanted/missing"][0]["airDateUtc"] = "2027-01-01T00:00:00Z";
        await Missing();
        Assert.Equal(6, Searches.Single().Length);

        _h.Instance.SkipFuture = false;
        _h.Clock.Advance(TimeSpan.FromDays(30));
        await Missing();
        Assert.Equal(7, _h.Commands[^1]["episodeIds"]!.AsArray().Count);
    }

    [Fact]
    public async Task Missing_stops_at_the_cap_one_unit_per_series()
    {
        foreach (var e in _lists["wanted/missing"].Skip(4)) MoveToSeries(e, 2, "The Big Bang Theory");
        _h.Instance.HourlyCap = 1;
        await Missing();
        Assert.Single(_h.Commands);
        Assert.Equal(1, _h.Db().HourlyCaps.Single().Commands);
    }

    // --- upgrade (HUNT-SN-4) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Upgrade_searches_cutoff_unmet_episodes()
    {
        await Upgrade();
        Assert.Equal([[518]], Searches);
        var entry = _h.Db().History.Single();
        Assert.Equal(("The Big Bang Theory - S01E01 - Pilot", "upgrade", "/series/the-big-bang-theory"), (entry.DisplayName, entry.Operation, entry.LinkPath));
        Assert.Equal(1, _h.Db().Stats.Single().Upgraded);
    }

    [Fact]
    public async Task Upgrade_drops_unaired_even_when_skip_future_is_off()
    {
        var unaired = _lists["wanted/cutoff"][0].DeepClone().AsObject();
        (unaired["id"], unaired["airDateUtc"]) = (519, "2027-01-01T00:00:00Z");
        var undated = _lists["wanted/cutoff"][0].DeepClone().AsObject();
        undated["id"] = 520;
        undated.Remove("airDateUtc");
        _lists["wanted/cutoff"].AddRange([unaired, undated]);
        _h.Instance.SkipFuture = false;

        await Upgrade();
        Assert.Equal([[518]], Searches);
    }

    // --- season_packs (HUNT-SN-2, HUNT-SN-5) -----------------------------------------------------------------------

    private List<JsonObject> Commands(string name) => _h.Commands.Where(c => c["name"]!.GetValue<string>() == name).ToList();

    private static (int Series, int Season) SeasonOf(JsonObject c) => (c["seriesId"]!.GetValue<int>(), c["seasonNumber"]!.GetValue<int>());

    [Fact]
    public async Task Season_packs_missing_searches_each_season_once_and_records_it()
    {
        _h.Instance.MissingMode = "season_packs";
        await Missing();

        // fixture: Family Guy S01 (4 episodes) and S24 (3 episodes); all pages read at 1000
        Assert.Equal(["wanted/missing?includeSeries=true&page=1&pageSize=1000"], _h.Gets.Where(g => g.StartsWith("wanted")));
        Assert.Equal([(1, 1), (1, 24)], Commands("SeasonSearch").Select(SeasonOf).Order());
        Assert.Equal(2, _h.Gets.Count(g => g.StartsWith("command/"))); // waited (HUNT-24)

        var db = _h.Db();
        Assert.Equal(["Family Guy - Season 1 (contains 4 missing episodes)", "Family Guy - Season 24 (contains 3 missing episodes)"],
            db.History.Select(h => h.DisplayName).Order());
        Assert.Equal(["season:1_1", "season:1_24"], db.History.Select(h => h.EntityKey).Order());
        Assert.Equal(7, db.Stats.Single().Hunted);
        Assert.Equal((2, 7), (db.HourlyCaps.Single().Commands, db.HourlyCaps.Single().Items));
        Assert.Equal(9, db.SearchedEntities.Count()); // two season keys + seven episodes
    }

    [Theory] // HUNT-29: Family Guy has tag 5, The Big Bang Theory has 6; without a tag list nothing is searched
    [InlineData(5, null, "episodes", true, false)]
    [InlineData(null, 5, "episodes", false, true)]
    [InlineData(6, null, "season_packs", false, true)]
    [InlineData(null, 6, "season_packs", true, false)]
    [InlineData(5, 7, "episodes", true, false)]
    [InlineData(9, null, "episodes", false, false)]
    public async Task Hunts_keep_to_the_tag_settings(int? only, int? skip, string mode, bool missing, bool upgrade)
    {
        foreach (var e in _lists["wanted/missing"]) e["series"]!["tags"] = new JsonArray(5);
        foreach (var e in _lists["wanted/cutoff"]) e["series"]!["tags"] = new JsonArray(6);
        (_h.Instance.OnlyTagId, _h.Instance.SkipTagId, _h.Instance.MissingMode, _h.Instance.UpgradeMode) = (only, skip, mode, mode);
        await Missing();
        Assert.Equal(missing, _h.Commands.Count > 0);
        var before = _h.Commands.Count;
        await Upgrade();
        Assert.Equal(upgrade, _h.Commands.Count > before);
    }

    [Fact] // HUNT-29
    public async Task A_rare_tag_is_found_wherever_it_is_in_the_list()
    {
        Generate(1500, _ => true);
        foreach (var e in _lists["wanted/missing"]) e["series"]!["tags"] = new JsonArray();
        _lists["wanted/missing"][1200]["series"]!["tags"] = new JsonArray(5);
        _h.Instance.OnlyTagId = 5;
        await Missing();
        Assert.Equal([[1201]], Searches);
    }

    [Fact] // HUNT-30
    public async Task Newest_first_searches_the_latest_aired_episodes_that_are_due()
    {
        Generate(1500, _ => true);
        var list = _lists["wanted/missing"];
        foreach (var e in list) e["airDateUtc"] = "2020-01-01T00:00:00Z";
        list[1200]["airDateUtc"] = "2026-12-01T00:00:00Z";
        list[700]["airDateUtc"] = "2026-11-01T00:00:00Z";
        list[3]["airDateUtc"] = "2027-01-01T00:00:00Z"; // not aired: after the others, though skip_future is off
        list[4]["airDateUtc"] = null;
        (_h.Instance.NewestFirst, _h.Instance.SkipFuture, _h.Instance.MissingCount) = (true, false, 1);
        await Missing();
        await Missing();
        Assert.Equal([1201, 701], _h.Commands.Select(c => c["episodeIds"]![0]!.GetValue<int>()));
    }

    [Theory] // HUNT-30: a season goes by its latest episode that is due
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public async Task Newest_first_picks_the_season_with_the_latest_due_episode(bool latestSkipped, int season)
    {
        Generate(4, _ => true);
        var list = _lists["wanted/missing"];
        foreach (var (e, number, aired) in new[] { (list[0], 1, "2020-01-01"), (list[1], 1, "2024-01-01"), (list[2], 2, "2019-01-01"), (list[3], 2, "2025-01-01") })
            (e["seasonNumber"], e["airDateUtc"]) = (number, aired + "T00:00:00Z");
        (_h.Instance.NewestFirst, _h.Instance.MissingMode, _h.Instance.MissingCount) = (true, "season_packs", 1);
        if (latestSkipped) _h.Skip("episode", 4);
        _h.Route = path => path.StartsWith("episode?") ? Json("[]") : Serve(path);
        await Missing();
        Assert.Equal(season, Assert.Single(_h.Commands)["seasonNumber"]!.GetValue<int>());
    }

    private static int IdOf(JsonObject e) => e["id"]!.GetValue<int>();

    [Fact] // STATE-11
    public async Task Skipped_episodes_are_not_searched()
    {
        var ids = _lists["wanted/missing"].Select(IdOf).ToList();
        _h.Skip("episode", ids[0], 518);
        await Missing();
        await Upgrade();
        Assert.Equal(ids.Skip(1).Order(), Assert.Single(Searches));
    }

    [Theory] // STATE-11: a SeasonSearch would take the skipped episode along, also one that has a file and so isn't listed
    [InlineData(true)]
    [InlineData(false)]
    public async Task Season_packs_search_a_season_with_a_skipped_episode_one_by_one(bool listed)
    {
        _h.Instance.MissingMode = "season_packs";
        var season1 = _lists["wanted/missing"].Take(4).Select(IdOf).ToList();
        var skip = listed ? season1[0] : 9999;
        _h.Skip("episode", skip);
        _h.Route = path => !path.StartsWith("episode?") ? Serve(path)
            : Json(path.EndsWith("seasonNumber=1") ? $$"""[{"id":{{skip}},"seriesId":1,"seasonNumber":1}]""" : "[]");
        var rest = season1.Where(i => i != skip).Order();

        await Missing();
        await Missing(); // all wait now

        Assert.Equal([(1, 24)], Commands("SeasonSearch").Select(SeasonOf));
        Assert.Equal(rest, Assert.Single(Commands("EpisodeSearch"))["episodeIds"]!.AsArray().Select(i => i!.GetValue<int>()).Order());
    }

    [Fact] // STATE-11
    public async Task Season_packs_upgrade_leaves_a_skipped_episode_out()
    {
        _h.Instance.UpgradeMode = "season_packs";
        _h.Skip("episode", 77);
        _h.Route = path => path.StartsWith("episode?") ? Json("""[{"id":77,"seriesId":2,"seasonNumber":1}]""") : Serve(path);
        await Upgrade();
        Assert.Equal([[518]], Searches);
    }

    [Fact] // STATE-09
    public async Task Season_packs_missing_skips_a_season_until_one_of_its_episodes_is_due()
    {
        _h.Instance.MissingMode = "season_packs";
        await Missing();
        _h.Clock.Advance(TimeSpan.FromHours(_h.General.ResearchAfterHours));
        await Missing(); // the second search: they wait twice as long now
        Assert.Equal(4, Commands("SeasonSearch").Count);
        _h.Clock.Advance(TimeSpan.FromHours(_h.General.ResearchAfterHours));
        await Missing();
        Assert.Equal(4, Commands("SeasonSearch").Count);
        _h.Clock.Advance(TimeSpan.FromHours(_h.General.ResearchAfterHours));
        await Missing();
        Assert.Equal(6, Commands("SeasonSearch").Count);
    }

    [Fact]
    public async Task Season_packs_missing_samples_missing_count_seasons()
    {
        (_h.Instance.MissingMode, _h.Instance.MissingCount) = ("season_packs", 1);
        await Missing();
        Assert.Single(Commands("SeasonSearch"));
    }

    [Fact]
    public async Task Season_packs_missing_leaves_out_a_season_with_only_unaired_episodes()
    {
        _h.Instance.MissingMode = "season_packs";
        foreach (var e in _lists["wanted/missing"].Skip(4)) e["airDateUtc"] = "2027-02-01T00:00:00Z";
        _lists["wanted/missing"][0]["airDateUtc"] = "2027-02-01T00:00:00Z"; // S01 keeps 3 aired
        await Missing();

        Assert.Equal([(1, 1)], Commands("SeasonSearch").Select(SeasonOf)); // DEF-09: S24 excluded
        Assert.Equal(("Family Guy - Season 1 (contains 3 missing episodes)", "/series/family-guy"),
            (_h.Db().History.Single().DisplayName, _h.Db().History.Single().LinkPath));

        _h.Instance.SkipFuture = false;
        _h.Clock.Advance(TimeSpan.FromDays(30));
        await Missing();
        Assert.Contains((1, 24), Commands("SeasonSearch").Select(SeasonOf));
    }

    [Fact]
    public async Task Season_packs_missing_skips_a_recently_searched_season()
    {
        _h.Instance.MissingMode = "season_packs";
        _h.Hunt().RecordCommand(Engine.HuntOperation.Missing, 1, ["season:1_24"], []);
        await Missing();
        Assert.Equal([(1, 1)], Commands("SeasonSearch").Select(SeasonOf));
    }

    [Fact]
    public async Task Season_packs_missing_drops_unmonitored_episodes_and_series()
    {
        _h.Instance.MissingMode = "season_packs";
        foreach (var e in _lists["wanted/missing"].Take(4)) e["monitored"] = false;
        foreach (var e in _lists["wanted/missing"].Skip(4)) MoveToSeries(e, 9, "Off Air", monitored: false);
        await Missing();
        Assert.Empty(_h.Commands);
    }

    [Fact]
    public async Task Season_packs_upgrade_searches_the_season_with_one_history_entry()
    {
        _h.Instance.UpgradeMode = "season_packs";
        await Upgrade();

        Assert.Equal([(2, 1)], Commands("SeasonSearch").Select(SeasonOf));
        var db = _h.Db();
        var entry = db.History.Single();
        Assert.Equal(("The Big Bang Theory - S01 - COMPLETE SEASON PACK", "season:2_1", "upgrade"), (entry.DisplayName, entry.EntityKey, entry.Operation));
        Assert.Equal("/series/the-big-bang-theory", entry.LinkPath); // HIST-07
        Assert.Equal(1, db.Stats.Single().Upgraded);
        Assert.Equal(["episode:518", "season:2_1"], db.SearchedEntities.AsEnumerable().Select(e => $"{e.EntityType}:{e.EntityKey}").Order());
    }

    [Fact]
    public async Task Season_packs_upgrade_skips_a_recently_searched_season()
    {
        _h.Instance.UpgradeMode = "season_packs";
        _h.Hunt().RecordCommand(Engine.HuntOperation.Upgrade, 1, ["season:2_1"], []);
        await Upgrade();
        Assert.Empty(_h.Commands); // DEF-09: upstream would search it again
    }

    [Fact]
    public async Task Season_packs_upgrade_samples_ten_times_upgrade_count_episodes()
    {
        Generate(300, _ => true); // one season (Family Guy S01), 3 pages
        _lists["wanted/cutoff"] = _lists["wanted/missing"];
        (_h.Instance.UpgradeMode, _h.Instance.UpgradeCount) = ("season_packs", 2);
        await Upgrade();

        Assert.Equal(1, PageFetches("wanted/cutoff")); // 20 needed, a page of 100 is enough
        Assert.Equal([(1, 1)], Commands("SeasonSearch").Select(SeasonOf));
        Assert.Equal(20, _h.Db().Stats.Single().Upgraded); // the sampled episodes, not the whole season
    }

    public void Dispose() => _h.Dispose();
}
