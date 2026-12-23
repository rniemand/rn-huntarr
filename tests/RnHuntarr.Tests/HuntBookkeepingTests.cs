using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>S07: state, hourly cap, history/stats writes, candidate selection and the hunt step gates.</summary>
public sealed class HuntBookkeepingTests : IDisposable
{
    private readonly HuntHarness _h = new();
    private FakeTimeProvider _clock => _h.Clock;
    private FakeArr _arr => _h.Arr;
    private ListLogger _log => _h.Log;
    private Instance _instance => _h.Instance;
    private GeneralSettings _general => _h.General;

    public HuntBookkeepingTests()
    {
        _instance.HourlyCap = 5;
        _h.Route = path => path.StartsWith("queue") ? Json("""{"totalRecords":3,"records":[]}""") : null;
    }

    private HuntarrDb Db() => _h.Db();

    private ArrClient Client() => _h.Client();

    private HuntContext Hunt(Random? random = null) => _h.Hunt(random);

    private int Posts => _arr.Requests.Count(r => r.Method == HttpMethod.Post);

    private static Task<bool> SearchEpisode(HuntContext hunt, int id, HuntOperation op = HuntOperation.Missing) =>
        hunt.Search(op, new { name = "EpisodeSearch", episodeIds = new[] { id } }, 1, [$"episode:{id}"],
            [new HistoryItem($"Show - S01E{id:00}", $"episode:{id}")], wait: false, default);

    // --- HUNT-23 recording -----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_command_records_state_history_stats_and_cap_together()
    {
        var hunt = Hunt();
        Assert.True(await hunt.Search(HuntOperation.Missing, new { name = "SeasonSearch", seriesId = 12, seasonNumber = 1 }, 3,
            ["season:12_1", "episode:345", "episode:346", "episode:347"],
            [new HistoryItem("Show - Season 1 (contains 3 missing episodes)", "season:12_1")], wait: false, default));

        var db = Db();
        Assert.Equal(["episode:345", "episode:346", "episode:347", "season:12_1"],
            db.SearchedEntities.AsEnumerable().Select(s => $"{s.EntityType}:{s.EntityKey}").Order());
        var history = Assert.Single(db.History);
        Assert.Equal(("Show - Season 1 (contains 3 missing episodes)", "season:12_1", "sonarr", "missing", 3, _instance.Id),
            (history.DisplayName, history.EntityKey, history.App, history.Operation, history.ItemsInCommand, history.InstanceId));
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, history.Timestamp);
        Assert.Equal(DateTimeKind.Utc, history.Timestamp.Kind);
        Assert.Equal((3L, 0L), (db.Stats.Single().Hunted, db.Stats.Single().Upgraded));
        var cap = db.HourlyCaps.Single();
        Assert.Equal((1, 3, new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc)), (cap.Commands, cap.Items, cap.HourStart));
        Assert.Equal((3, 0, 1), (hunt.MissingItems, hunt.UpgradeItems, hunt.Commands));
    }

    [Fact]
    public async Task Researching_updates_the_timestamp_and_count_and_upgrades_count_separately()
    {
        await SearchEpisode(Hunt(), 1);
        _clock.Advance(TimeSpan.FromHours(200));
        await SearchEpisode(Hunt(), 1, HuntOperation.Upgrade);

        var db = Db();
        var row = db.SearchedEntities.Single();
        Assert.Equal((2, _clock.GetUtcNow().UtcDateTime), (row.SearchCount, row.LastSearchedAt)); // STATE-03
        Assert.Equal((1L, 1L), (db.Stats.Single().Hunted, db.Stats.Single().Upgraded));
        Assert.Equal(["missing", "upgrade"], db.History.OrderBy(h => h.Id).Select(h => h.Operation));
    }

    [Fact]
    public async Task The_hourly_bucket_counts_upgrades_separately() // CAP-06
    {
        await SearchEpisode(Hunt(), 1);
        await SearchEpisode(Hunt(), 2, HuntOperation.Upgrade);
        await SearchEpisode(Hunt(), 3, HuntOperation.Upgrade);

        var cap = Db().HourlyCaps.Single();
        Assert.Equal((3, 3, 2, 2), (cap.Commands, cap.Items, cap.UpgradeCommands, cap.UpgradeItems));
    }

    [Fact]
    public void Keys_must_have_a_type()
    {
        Assert.Throws<ArgumentException>(() => Hunt().RecordCommand(HuntOperation.Missing, 1, ["123"], []));
    }

    // --- hourly cap (CAP-00..05) -----------------------------------------------------------------------------------

    [Fact]
    public async Task Cap_stops_a_batch_midway_and_counts_commands_not_items()
    {
        var hunt = Hunt();
        var sent = 0;
        for (var id = 1; id <= 8; id++)
        {
            if (!await SearchEpisode(hunt, id)) break;
            sent++;
        }
        Assert.Equal(5, sent); // hourly_cap 5 (CAP-02)
        Assert.Equal(5, Posts);
        Assert.False(hunt.CanSendCommand());
        Assert.Single(_log.Lines, l => l.Contains("the rest waits for the next cycle"));
    }

    [Fact]
    public async Task Cap_override_takes_precedence_over_hourly_cap()
    {
        _instance.CapOverride = 2;
        var hunt = Hunt();
        Assert.Equal(2, hunt.CapLimit); // CAP-05
        Assert.True(await SearchEpisode(hunt, 1));
        Assert.True(await SearchEpisode(hunt, 2));
        Assert.False(await SearchEpisode(hunt, 3));

        _instance.CapOverride = null;
        Assert.Equal(5, Hunt().CapLimit);
        Assert.True(Hunt().CanSendCommand());
    }

    [Fact]
    public async Task Cap_rolls_over_at_the_top_of_the_hour()
    {
        _clock.SetUtcNow(new DateTimeOffset(2026, 12, 9, 10, 59, 30, TimeSpan.Zero));
        for (var id = 1; id <= 5; id++) await SearchEpisode(Hunt(), id);
        Assert.False(Hunt().CanSendCommand());

        _clock.Advance(TimeSpan.FromSeconds(29));
        Assert.False(Hunt().CanSendCommand()); // 10:59:59
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(Hunt().CanSendCommand()); // 11:00:00 (CAP-01)
        Assert.Equal(0, Hunt().CommandsThisHour());
    }

    [Fact]
    public async Task Cap_hour_follows_local_time_in_half_hour_zones()
    {
        _clock.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")); // UTC+5:30
        _clock.SetUtcNow(new DateTimeOffset(2026, 12, 9, 10, 15, 0, TimeSpan.Zero)); // 15:45 local
        await SearchEpisode(Hunt(), 1);
        Assert.Equal(new DateTime(2026, 12, 9, 9, 30, 0, DateTimeKind.Utc), Db().HourlyCaps.Single().HourStart);

        _clock.SetUtcNow(new DateTimeOffset(2026, 12, 9, 10, 29, 59, TimeSpan.Zero)); // 15:59:59 local
        Assert.Equal(1, Hunt().CommandsThisHour());
        _clock.SetUtcNow(new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.Zero)); // 16:00 local
        Assert.Equal(0, Hunt().CommandsThisHour());
    }

    [Fact]
    public async Task Cap_warns_at_80_percent_and_when_reached()
    {
        _instance.HourlyCap = 10;
        var hunt = Hunt();
        for (var id = 1; id <= 10; id++) await SearchEpisode(hunt, id);

        var warnings = _log.Lines.Where(l => l.StartsWith("Warning")).ToList();
        Assert.Equal(2, warnings.Count); // CAP-03: once each
        Assert.Contains("used 8 of 10", warnings[0]);
        Assert.Contains("hourly cap reached 10 of 10", warnings[1]);
    }

    // --- state and selection (STATE-02, HUNT-20/21/22/28) -----------------------------------------------------------

    private sealed record Item(int Id, bool Monitored = true, bool ParentMonitored = true, DateTimeOffset? Aired = null);

    private List<Item> Select(HuntContext hunt, IEnumerable<Item> items, int count, bool? skipFuture = null) =>
        hunt.Select(items, count, i => $"episode:{i.Id}", i => i.Monitored && i.ParentMonitored, i => i.Aired, skipFuture);

    private DateTimeOffset Past => _clock.GetUtcNow().AddDays(-30);

    [Fact]
    public async Task Item_is_eligible_again_after_research_after_hours()
    {
        _general.ResearchAfterHours = 24;
        await SearchEpisode(Hunt(), 7);

        _clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        Assert.True(Hunt().IsRecent("episode:7"));
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(Hunt().IsRecent("episode:7")); // STATE-02: now − last < N is recent

        _general.ResearchAfterHours = 48; // STATE-04: applies straight away
        Assert.True(Hunt().IsRecent("episode:7"));
    }

    [Fact] // STATE-09
    public async Task The_wait_doubles_with_each_search_up_to_eight_times_but_not_for_groups()
    {
        _general.ResearchAfterHours = 24;
        foreach (var factor in new[] { 1, 2, 4, 8, 8 })
        {
            Hunt().RecordCommand(HuntOperation.Missing, 1, ["episode:7", "season:1_1"], []);
            _clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
            Assert.True(Hunt().IsRecent("season:1_1"));
            _clock.Advance(TimeSpan.FromHours(24 * (factor - 1)));
            Assert.Equal(factor == 1, Hunt().IsRecent("season:1_1")); // a group waits once
            Assert.True(Hunt().IsRecent("episode:7"));
            _clock.Advance(TimeSpan.FromSeconds(1));
            Assert.False(Hunt().IsRecent("episode:7"));
        }
    }

    [Fact]
    public async Task Items_searched_this_cycle_are_recent_for_the_rest_of_it()
    {
        var hunt = Hunt();
        Assert.False(hunt.IsRecent("episode:9"));
        await SearchEpisode(hunt, 9);
        Assert.True(hunt.IsRecent("episode:9"));
    }

    [Fact]
    public async Task Selection_filters_before_sampling_so_the_count_is_met()
    {
        var items = Enumerable.Range(1, 100).Select(i => new Item(i, Monitored: i % 20 == 0, Aired: Past)).ToList(); // 5 monitored
        await SearchEpisode(Hunt(), 20); // one of them recently searched

        var picked = Select(Hunt(), items, 4);
        Assert.Equal([40, 60, 80, 100], picked.Select(i => i.Id).Order()); // HUNT-28: all four eligible, none missed
        Assert.Equal(4, Select(Hunt(), items, 10).Count); // fewer eligible than asked: all of them
    }

    [Fact]
    public void Selection_drops_unmonitored_item_or_parent_only_when_monitored_only()
    {
        Item[] items = [new(1, Monitored: false, Aired: Past), new(2, ParentMonitored: false, Aired: Past), new(3, Aired: Past)];
        Assert.Equal([3], Select(Hunt(), items, 10).Select(i => i.Id)); // HUNT-21

        _instance.MonitoredOnly = false;
        Assert.Equal([1, 2, 3], Select(Hunt(), items, 10).Select(i => i.Id).Order());
    }

    [Fact]
    public void Selection_drops_future_and_undated_items_when_skip_future()
    {
        var now = _clock.GetUtcNow();
        Item[] items = [new(1, Aired: now.AddDays(1)), new(2, Aired: null), new(3, Aired: now), new(4, Aired: Past)];
        Assert.Equal([3, 4], Select(Hunt(), items, 10).Select(i => i.Id).Order()); // HUNT-22, D-6

        _instance.SkipFuture = false;
        Assert.Equal([1, 2, 3, 4], Select(Hunt(), items, 10).Select(i => i.Id).Order());
        Assert.Equal([3, 4], Select(Hunt(), items, 10, skipFuture: true).Select(i => i.Id).Order()); // e.g. HUNT-SN-4
    }

    [Fact]
    public void Selection_is_random_among_eligible()
    {
        var items = Enumerable.Range(1, 50).Select(i => new Item(i, Aired: Past)).ToList();
        var first = Select(Hunt(new Random(1)), items, 5).Select(i => i.Id).ToList();
        var second = Select(Hunt(new Random(2)), items, 5).Select(i => i.Id).ToList();
        Assert.NotEqual(first, second);
        Assert.Equal(first, Select(Hunt(new Random(1)), items, 5).Select(i => i.Id)); // reproducible with a seeded Random
        Assert.Empty(Select(Hunt(), items, 0));
    }

    // --- hunt step gates (HUNT-05..08) -----------------------------------------------------------------------------

    private sealed class FakeStrategy : IHuntStrategy
    {
        public ArrApp App => ArrApp.Sonarr;
        public List<string> Calls { get; } = [];
        public Exception? MissingThrows { get; set; }
        public int MissingEpisodes { get; set; } = 1;

        public async Task HuntMissing(HuntContext hunt, CancellationToken ct)
        {
            Calls.Add("missing");
            if (MissingThrows is { } e) throw e;
            for (var i = 0; i < MissingEpisodes; i++)
                if (!await SearchEpisode(hunt, 100 + i)) return;
        }

        public async Task HuntUpgrade(HuntContext hunt, CancellationToken ct)
        {
            Calls.Add("upgrade");
            await SearchEpisode(hunt, 200, HuntOperation.Upgrade);
        }
    }

    private async Task<(string? Result, FakeStrategy Strategy)> RunStep(Action<FakeStrategy>? setup = null)
    {
        var strategy = new FakeStrategy();
        setup?.Invoke(strategy);
        var step = new HuntStep(_h.Scopes, [strategy], _clock, new Random(1),
            new ListLogger<HuntStep>(_log));
        return (await step.RunAsync(_instance, _general, Client(), default), strategy);
    }

    [Theory]
    [InlineData(3L, true)]
    [InlineData(1L, false)]
    public async Task Step_stops_once_the_daily_download_limit_is_reached(long downloadedGb, bool stops)
    {
        using (var db = Db())
        {
            db.SabnzbdInstances.Add(new SabnzbdInstance { Name = "SABnzbd", ApiUrl = "http://sab:8080", ApiKey = "k", Enabled = true, Primary = true });
            db.SaveChanges();
        }
        var route = _h.Route;
        _h.Route = path => path.Contains("mode=server_stats")
            ? Json($$"""{"day": {{downloadedGb * DailyDownloadLimit.BytesPerGb}}, "week": 0, "month": 0, "total": 0}""")
            : route(path);
        _general.DailyDownloadLimitGb = 2;
        var limit = new DailyDownloadLimit(_h.Scopes, new FakeHttpClientFactory(_arr), _clock, new ListLogger<DailyDownloadLimit>(_log));
        var strategy = new FakeStrategy();
        var result = await new HuntStep(_h.Scopes, [strategy], _clock, new Random(1), new ListLogger<HuntStep>(_log), limit)
            .RunAsync(_instance, _general, Client(), default);

        if (stops)
        {
            Assert.Equal("Daily download limit reached (3.0 of 2 GB); hunting resumes at midnight", result);
            Assert.Empty(strategy.Calls);
            Assert.Equal(0, Posts);
        }
        else Assert.Equal(["missing"], strategy.Calls);
    }

    [Fact]
    public async Task Step_runs_missing_then_upgrade_and_summarises()
    {
        _instance.UpgradeCount = 1;
        var (result, strategy) = await RunStep();
        Assert.Equal(["missing", "upgrade"], strategy.Calls);
        Assert.Equal("Searched 1 missing, 1 upgrades (2 commands)", result);
    }

    [Fact]
    public async Task Step_skips_strategies_whose_count_is_zero()
    {
        (_instance.MissingCount, _instance.UpgradeCount) = (0, 0);
        var (result, strategy) = await RunStep();
        Assert.Empty(strategy.Calls);
        Assert.Equal("Nothing to search", result);
    }

    [Fact]
    public async Task Step_does_not_hunt_when_the_cap_is_already_used_up()
    {
        for (var id = 1; id <= 5; id++) await SearchEpisode(Hunt(), id);
        var (result, strategy) = await RunStep();
        Assert.Empty(strategy.Calls); // HUNT-05
        Assert.Equal("Hourly cap reached (5 of 5)", result);
    }

    [Fact]
    public async Task Step_stops_midway_when_the_cap_runs_out()
    {
        _instance.UpgradeCount = 1;
        var (result, _) = await RunStep(s => s.MissingEpisodes = 8);
        Assert.Equal(5, Posts);
        Assert.Equal("Searched 5 missing, 0 upgrades (5 commands)", result);
    }

    [Theory]
    [InlineData(null, -1, true)]  // disabled in general, no override
    [InlineData(null, 3, false)]  // queue 3 >= general 3
    [InlineData(null, 4, true)]   // queue 3 < 4
    [InlineData(10, 3, true)]     // instance override wins
    [InlineData(2, -1, false)]    // instance override applies even when general is disabled
    [InlineData(-1, 3, true)]     // instance -1 disables the check
    public async Task Step_queue_gate_uses_instance_value_else_general(int? instanceMax, int generalMax, bool hunts)
    {
        (_instance.MaxDownloadQueueSize, _general.MaxDownloadQueueSize) = (instanceMax, generalMax);
        var (result, strategy) = await RunStep();
        Assert.Equal(hunts, strategy.Calls.Count > 0); // HUNT-06
        if (!hunts) Assert.StartsWith("Queue full (3 of", result);
        Assert.Equal(instanceMax is >= 0 || instanceMax is null && generalMax >= 0, _arr.Requests.Any(r => r.Url.Contains("/queue")));
    }

    [Fact]
    public async Task Step_hunts_anyway_when_the_queue_cannot_be_read()
    {
        _general.MaxDownloadQueueSize = 1;
        var respond = _arr.Respond;
        _arr.Respond = (path, ct) => path.StartsWith("queue") ? Task.FromResult(Status(HttpStatusCode.InternalServerError)) : respond(path, ct);
        var (_, strategy) = await RunStep();
        Assert.Equal(["missing"], strategy.Calls);
        Assert.Contains(_log.Lines, l => l.Contains("hunting anyway"));
    }

    [Fact]
    public async Task Step_error_in_missing_still_runs_upgrade()
    {
        _instance.UpgradeCount = 1;
        var (result, strategy) = await RunStep(s => s.MissingThrows = new HttpRequestException("x", null, HttpStatusCode.BadGateway));
        Assert.Equal(["missing", "upgrade"], strategy.Calls);
        Assert.Equal("Searched 0 missing, 1 upgrades (1 commands); missing hunt failed: Sonarr returned a server error (502).", result);
    }

    [Fact]
    public async Task Search_waits_for_the_command_when_asked()
    {
        var hunt = Hunt();
        var search = hunt.Search(HuntOperation.Missing, new { name = "EpisodeSearch" }, 1, ["episode:1"], [], wait: true, default);
        await Drive(_clock, search);
        Assert.Contains(_arr.Requests, r => r.Url.EndsWith("/command/1"));
        Assert.Single(Db().HourlyCaps); // recorded before waiting (HUNT-23)
    }

    public void Dispose() => _h.Dispose();
}

/// <summary>Collects formatted log lines as "Level: message".</summary>
public class ListLogger : ILogger
{
    private readonly List<string> _lines;
    public ListLogger() => _lines = [];
    protected ListLogger(ListLogger shared) => _lines = shared._lines;

    public IReadOnlyList<string> Lines { get { lock (_lines) return _lines.ToArray(); } }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_lines) _lines.Add($"{logLevel}: {formatter(state, exception)}");
    }
}

public sealed class ListLogger<T>(ListLogger shared) : ListLogger(shared), ILogger<T>;
