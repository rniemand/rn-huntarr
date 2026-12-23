using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using RnHuntarr.Engine.Strategies;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>
/// S11 Sonarr <c>shows</c> missing mode (HUNT-SN-3), against fixtures recorded from Sonarr 4.0.20: Firefly (series 1,
/// S01E01 has a file) and Sherlock (series 2). Specials are unmonitored. Clock: 2026-12-09.
/// </summary>
public sealed class SonarrShowsTests : IDisposable
{
    private readonly HuntHarness _h = new(ArrApp.Sonarr);
    private readonly SonarrStrategy _sonarr = new(NullLogger<SonarrStrategy>.Instance);
    private JsonArray _series = JsonNode.Parse(Fixture("sonarr/series.json"))!.AsArray();
    private readonly Dictionary<int, JsonArray> _episodes = new()
    {
        [1] = JsonNode.Parse(Fixture("sonarr/episode-series1.json"))!.AsArray(),
        [2] = JsonNode.Parse(Fixture("sonarr/episode-series2.json"))!.AsArray(),
    };

    public SonarrShowsTests()
    {
        (_h.Instance.MissingMode, _h.Instance.MissingCount, _h.Instance.HourlyCap) = ("shows", 10, 100);
        _h.Route = path =>
            path == "series" ? Json(_series.ToJsonString())
            : path.StartsWith("episode?seriesId=") ? Json(_episodes.GetValueOrDefault(int.Parse(path[17..]))?.ToJsonString() ?? "[]")
            : null;
    }

    private async Task Missing()
    {
        async Task<bool> Go() { await _sonarr.HuntMissing(_h.Hunt(), default); return true; }
        await Drive(_h.Clock, Go());
    }

    private int ExpectedMissing(int series, bool skipFuture = true) => _episodes[series].Count(e =>
        !e!["hasFile"]!.GetValue<bool>() && e["monitored"]!.GetValue<bool>()
        && (!skipFuture || e["airDateUtc"] is { } d && DateTimeOffset.Parse(d.GetValue<string>()) <= _h.Clock.GetUtcNow()));

    /// <summary>Series id → episodes in its latest EpisodeSearch.</summary>
    private Dictionary<int, int> SearchedSeries => _h.Commands
        .GroupBy(c => _episodes.Single(kv => kv.Value.Any(e => e!["id"]!.GetValue<int>() == c["episodeIds"]![0]!.GetValue<int>())).Key)
        .ToDictionary(g => g.Key, g => g.Last()["episodeIds"]!.AsArray().Count);

    private int EpisodeCalls => _h.Gets.Count(g => g.StartsWith("episode?"));

    [Fact]
    public async Task Searches_every_missing_aired_episode_of_each_series_and_records_the_series()
    {
        await Missing();

        Assert.Equal(new Dictionary<int, int> { [1] = 13, [2] = ExpectedMissing(2) }, SearchedSeries);
        Assert.All(_h.Commands, c => Assert.Equal("EpisodeSearch", c["name"]!.GetValue<string>()));
        Assert.Equal(2, _h.Gets.Count(g => g.StartsWith("command/"))); // waited (HUNT-24)

        var db = _h.Db();
        var total = 13 + ExpectedMissing(2);
        Assert.Contains(db.History, h => h.DisplayName == "Firefly - Complete Series (13 episodes)" && h.EntityKey == "series:1" && h.LinkPath == "/series/firefly");
        Assert.Contains(db.History, h => h.DisplayName == "Firefly - S01E02 - Bushwhacked" && h.ItemsInCommand == 13);
        Assert.Equal(total + 2, db.History.Count()); // per episode + one per series
        Assert.Equal(total, db.Stats.Single().Hunted);
        Assert.Equal((2, total), (db.HourlyCaps.Single().Commands, db.HourlyCaps.Single().Items));
        Assert.Contains(db.SearchedEntities, s => s.EntityType == "series" && s.EntityKey == "1");
        Assert.Equal(total + 2, db.SearchedEntities.Count());
    }

    [Fact] // HUNT-29
    public async Task Only_shows_the_tag_settings_allow_are_looked_at()
    {
        _series[0]!["tags"] = new JsonArray(5);
        _series[1]!["tags"] = new JsonArray();
        _h.Instance.SkipTagId = 5;
        await Missing();
        Assert.Equal([2], SearchedSeries.Keys);
        Assert.Equal(1, EpisodeCalls);
    }

    [Theory] // HUNT-30
    [InlineData("2026-12-01", "2026-11-01", 1)]
    [InlineData("2026-11-01", "2026-12-01", 2)]
    public async Task Newest_first_starts_with_the_show_whose_missing_episode_aired_last(string first, string second, int searched)
    {
        // 60 shows with nothing missing, more than a cycle inspects, must not get in the way.
        for (var id = 100; id < 160; id++)
        {
            var show = _series[0]!.DeepClone();
            show["id"] = id;
            _series.Add(show);
        }
        var serve = _h.Route;
        _h.Route = path => !path.StartsWith("wanted/missing") ? serve!(path) : Json($$"""
            {"page":1,"pageSize":1000,"totalRecords":2,"records":[
              {"id":9001,"seriesId":1,"seasonNumber":1,"episodeNumber":1,"monitored":true,"airDateUtc":"{{first}}T00:00:00Z"},
              {"id":9002,"seriesId":2,"seasonNumber":1,"episodeNumber":1,"monitored":true,"airDateUtc":"{{second}}T00:00:00Z"}]}
            """);
        (_h.Instance.NewestFirst, _h.Instance.MissingCount) = (true, 1);
        await Missing();
        Assert.Equal([searched], SearchedSeries.Keys);
        Assert.Equal(1, EpisodeCalls);
    }

    [Fact] // STATE-11
    public async Task A_skipped_episode_is_left_out_of_its_shows_search()
    {
        var skip = _episodes[1].First(e => !e!["hasFile"]!.GetValue<bool>() && e["monitored"]!.GetValue<bool>())!["id"]!.GetValue<int>();
        _h.Skip("episode", skip);
        await Missing();
        Assert.Equal(12, SearchedSeries[1]);
        Assert.DoesNotContain(skip, _h.Commands.SelectMany(c => c["episodeIds"]!.AsArray()).Select(i => i!.GetValue<int>()));
    }

    [Fact]
    public async Task Stops_inspecting_once_missing_count_series_are_found()
    {
        _h.Instance.MissingCount = 1;
        await Missing();
        Assert.Single(_h.Commands);
        Assert.Equal(1, EpisodeCalls);
    }

    [Fact]
    public async Task Skips_series_with_nothing_missing_and_tries_the_next()
    {
        _h.Instance.MissingCount = 1;
        foreach (var e in _episodes[1]) e!["hasFile"] = true;
        await Missing();
        Assert.Equal([2], SearchedSeries.Keys);
    }

    [Fact]
    public async Task Inspects_at_most_fifty_series_per_cycle()
    {
        _series = new JsonArray(Enumerable.Range(100, 60)
            .Select(i => (JsonNode)new JsonObject { ["id"] = i, ["title"] = $"Show {i}", ["monitored"] = true }).ToArray());
        await Missing(); // none of them have episodes

        Assert.Equal(SonarrStrategy.MaxShowsInspected, EpisodeCalls);
        Assert.Empty(_h.Commands);
    }

    [Fact]
    public async Task A_recently_searched_series_is_not_inspected()
    {
        _h.Hunt().RecordCommand(HuntOperation.Missing, 1, ["series:1"], []);
        await Missing();

        Assert.DoesNotContain("episode?seriesId=1", _h.Gets);
        Assert.Equal([2], SearchedSeries.Keys);

        _h.Clock.Advance(TimeSpan.FromHours(_h.General.ResearchAfterHours));
        await Missing();
        Assert.Contains(1, SearchedSeries.Keys); // cooldown over
    }

    [Fact] // STATE-09
    public async Task A_series_whose_missing_episodes_all_still_wait_is_skipped()
    {
        await Missing();
        _h.Clock.Advance(TimeSpan.FromHours(_h.General.ResearchAfterHours));
        await Missing(); // the second search: they wait twice as long now
        var searches = _h.Commands.Count;
        _h.Clock.Advance(TimeSpan.FromHours(_h.General.ResearchAfterHours));
        await Missing();
        Assert.Equal(searches, _h.Commands.Count);

        var db = _h.Db();
        db.SearchedEntities.Remove(db.SearchedEntities.First(s => s.EntityType == "episode")); // as if it had just aired
        db.SaveChanges();
        await Missing();
        Assert.Equal(searches + 1, _h.Commands.Count);
    }

    [Fact]
    public async Task Unmonitored_series_are_skipped_when_monitored_only()
    {
        _series[0]!["monitored"] = false;
        await Missing();
        Assert.Equal([2], SearchedSeries.Keys);
        Assert.DoesNotContain("episode?seriesId=1", _h.Gets);
    }

    [Fact]
    public async Task Without_monitored_only_unmonitored_series_and_episodes_are_searched()
    {
        (_series[0]!["monitored"], _h.Instance.MonitoredOnly) = (false, false);
        await Missing();
        var specials = _episodes[1].Count(e => !e!["hasFile"]!.GetValue<bool>() && !e["monitored"]!.GetValue<bool>());
        Assert.Equal(13 + specials, SearchedSeries[1]);
    }

    [Fact]
    public async Task Future_and_undated_episodes_wait_unless_skip_future_is_off()
    {
        _episodes[1][^1]!["airDateUtc"] = "2027-03-01T00:00:00Z";
        _episodes[1][^2]!.AsObject().Remove("airDateUtc");
        await Missing();
        Assert.Equal(ExpectedMissing(1), SearchedSeries[1]);
        Assert.True(ExpectedMissing(1) < 13);

        var off = new HuntHarness(ArrApp.Sonarr) { Route = _h.Route };
        (off.Instance.MissingMode, off.Instance.MissingCount, off.Instance.SkipFuture) = ("shows", 10, false);
        async Task<bool> Go() { await _sonarr.HuntMissing(off.Hunt(), default); return true; }
        await Drive(off.Clock, Go());
        Assert.Contains(off.Commands, c => c["episodeIds"]!.AsArray().Count == ExpectedMissing(1, skipFuture: false));
        off.Dispose();
    }

    [Fact]
    public async Task Stops_at_the_cap()
    {
        _h.Instance.HourlyCap = 1;
        await Missing();
        Assert.Single(_h.Commands);
    }

    public void Dispose() => _h.Dispose();
}
