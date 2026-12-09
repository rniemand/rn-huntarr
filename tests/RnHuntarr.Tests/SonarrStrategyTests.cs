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
        Assert.Contains(db.History, h => h.DisplayName == "Family Guy - S01E01 - Death Has a Shadow");
        Assert.All(db.History, h => Assert.Equal(("sonarr", "missing"), (h.App, h.Operation)));
        Assert.Equal(7, db.Stats.Single().Hunted);
        Assert.Equal((2, 7), (db.HourlyCaps.Single().Commands, db.HourlyCaps.Single().Items)); // one cap unit per series command
        Assert.Equal(7, db.SearchedEntities.Count());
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
        Assert.Equal(("The Big Bang Theory - S01E01 - Pilot", "upgrade"), (entry.DisplayName, entry.Operation));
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

    [Fact]
    public async Task Other_modes_search_nothing_yet()
    {
        (_h.Instance.MissingMode, _h.Instance.UpgradeMode) = ("season_packs", "season_packs");
        await Missing();
        await Upgrade();
        Assert.Empty(_h.Arr.Requests);
    }

    public void Dispose() => _h.Dispose();
}
