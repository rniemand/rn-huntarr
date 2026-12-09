using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>S24: the SWAP-05 decision table, thresholds and queue normalisation (pure).</summary>
public sealed class SwaparrDecisionTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private static readonly SwapLimits Limits = new(3, TimeSpan.FromHours(2), 25L << 30);
    private const long TwoHours = 7200;

    public static TheoryData<string, string, long, long, string?, int, int?, bool, SwapAction, string?> Cases => new()
    {
        // case,                      status,         size,          eta,          error,                 strikes, queued min ago, removed recently → action, reason
        { "removed <7d comes back",   "downloading",  1,             100,          null,                  0, null, true,  SwapAction.ReRemove, "Re-appeared after removal" },
        { "re-remove beats size",     "downloading",  30L << 30,     0,            null,                  0, null, true,  SwapAction.ReRemove, "Re-appeared after removal" },
        { "at the size limit",        "downloading",  25L << 30,     0,            null,                  2, null, false, SwapAction.Ignore,   "Larger than the size limit" },
        { "just under the size limit","downloading",  (25L << 30) - 1, 0,          null,                  0, null, false, SwapAction.Strike,   "No progress" },
        { "delay",                    "delay",        1,             0,            null,                  0, null, false, SwapAction.Ignore,   "Delayed" },
        { "delay with metadata",      "delay",        1,             0,            "metadata",            0, null, false, SwapAction.Ignore,   "Delayed" },
        { "queued, first sight",      "queued",       1,             TwoHours,     null,                  0, null, false, SwapAction.Grace,    null },
        { "queued, 59 min",           "queued",       1,             TwoHours,     null,                  0, 59,   false, SwapAction.Grace,    null },
        { "queued, 60 min, slow",     "queued",       1,             TwoHours,     null,                  0, 60,   false, SwapAction.Strike,   "ETA too long" },
        { "queued, 60 min, no eta",   "queued",       1,             0,            null,                  0, 60,   false, SwapAction.None,     null },
        { "queued with metadata",     "queued",       1,             0,            "Downloading Metadata", 0, null, false, SwapAction.Strike,  "Metadata" },
        { "metadata in status",       "downloadingmetadata", 1,      50,           null,                  0, null, false, SwapAction.Strike,   "Metadata" },
        { "metadata beats eta",       "downloading",  1,             TwoHours * 9, "stuck on metadata",   0, null, false, SwapAction.Strike,   "Metadata" },
        { "eta at the limit",         "downloading",  1,             TwoHours,     null,                  0, null, false, SwapAction.Strike,   "ETA too long" },
        { "eta under the limit",      "downloading",  1,             TwoHours - 1, null,                  0, null, false, SwapAction.None,     null },
        { "no progress",              "downloading",  1,             0,            null,                  0, null, false, SwapAction.Strike,   "No progress" },
        { "paused, no progress",      "paused",       1,             0,            null,                  1, null, false, SwapAction.Strike,   "No progress" },
        { "third strike removes",     "downloading",  1,             0,            null,                  2, null, false, SwapAction.Remove,   "No progress" },
        { "past max still removes",   "warning",      1,             0,            null,                  5, null, false, SwapAction.Remove,   "No progress" },
        { "healthy item",             "downloading",  1,             60,           null,                  2, null, false, SwapAction.None,     null },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Decides(string name, string status, long size, long eta, string? error, int strikes, int? queuedMinutesAgo, bool recent,
        SwapAction action, string? reason)
    {
        _ = name;
        var row = strikes == 0 && queuedMinutesAgo is null ? null
            : new SwaparrStrike { Strikes = strikes, QueuedSince = queuedMinutesAgo is { } m ? Now.AddMinutes(-m) : null };
        Assert.Equal(new SwapDecision(action, reason),
            Swaparr.Decide(new QueueItem(1, "x", size, status, eta, error), row, recent, Limits, Now));
    }

    [Fact]
    public void Max_strikes_of_one_removes_on_the_first_strike() =>
        Assert.Equal(SwapAction.Remove,
            Swaparr.Decide(new QueueItem(1, "x", 1, "downloading", 0, null), null, false, Limits with { MaxStrikes = 1 }, Now).Action);

    [Theory]
    [InlineData("2h", 120)]
    [InlineData("45m", 45)]
    [InlineData("3d", 4320)]
    [InlineData("2H", 120)]
    [InlineData("0h", null)]
    [InlineData("h", null)]
    [InlineData("2x", null)]
    [InlineData("-1h", null)]
    [InlineData("", null)]
    public void Parses_durations(string text, int? minutes) =>
        Assert.Equal(minutes is { } m ? TimeSpan.FromMinutes(m) : null, SwapLimits.ParseDuration(text));

    [Theory]
    [InlineData("25GB", 25L << 30)]
    [InlineData("1.5TB", 3L << 39)]
    [InlineData("512mb", 512L << 20)]
    [InlineData("100KB", 102400L)]
    [InlineData("7B", 7L)]
    [InlineData("25", null)]
    [InlineData("GB", null)]
    [InlineData("25PB", null)]
    [InlineData("-1GB", null)]
    public void Parses_sizes(string text, long? bytes) => Assert.Equal(bytes, SwapLimits.ParseSize(text));

    [Fact]
    public void Invalid_settings_fall_back_to_the_defaults() =>
        Assert.Equal(new SwapLimits(10, TimeSpan.FromHours(2), 25L << 30),
            SwapLimits.From(new SwaparrSettings { MaxStrikes = 99, MaxDownloadTime = "soon", IgnoreAboveSize = "big" }));

    [Theory]
    [InlineData("""{"id":1,"series":{"title":"Show"},"title":"Show.S01E01","size":10,"timeleft":"00:12:31","status":"Downloading"}""", "Show", 751, "downloading")]
    [InlineData("""{"id":1,"movie":{"title":"Film"},"title":"Film.2020","size":10,"timeleft":"1.02:03:04","status":"queued"}""", "Film", 93784, "queued")]
    [InlineData("""{"id":1,"album":{"title":"Album"},"title":"Artist - Album","size":10,"status":"paused"}""", "Album", 0, "paused")]
    [InlineData("""{"id":1,"title":"Release.Name","size":10,"timeleft":"junk"}""", "Release.Name", 0, "")]
    public void Normalises_records(string json, string name, long eta, string status)
    {
        var item = Swaparr.Normalise(JsonDocument.Parse(json).RootElement);
        Assert.Equal(new QueueItem(1, name, 10, status, eta, null), item);
    }

    [Fact]
    public void Normalises_the_recorded_sonarr_record()
    {
        var record = JsonDocument.Parse(Fixture("sonarr/queue-page1-size1.json")).RootElement.GetProperty("records")[0];
        Assert.Equal(new QueueItem(1001, "Example.Show.S01E02.1080p.WEB.h264-GROUP", 1503238553, "downloading", 751, null), Swaparr.Normalise(record));
    }
}

/// <summary>S24: Swaparr runs against a fake *arr with a real SQLite database (SWAP-01, 03, 04, 06, 09; HUNT-09).</summary>
public sealed class SwaparrRunTests : IDisposable
{
    private readonly HuntHarness _h = new();
    private readonly SwaparrSettings _settings = new() { Enabled = true, MaxStrikes = 3 };
    private List<string> _queue = [];
    private HttpStatusCode _deleteStatus = HttpStatusCode.OK;

    public SwaparrRunTests()
    {
        _h.Instance.SwaparrEnabled = true;
        _h.Route = path => path.StartsWith("queue?")
            ? Json($$"""{"page":1,"pageSize":100,"totalRecords":{{_queue.Count}},"records":[{{string.Join(",", _queue)}}]}""")
            : path.StartsWith("queue/") ? Status(_deleteStatus) : null;
    }

    public void Dispose() => _h.Dispose();

    private static string Record(long id, string title, string status = "downloading", string timeleft = "00:00:00", long size = 1000) =>
        $$"""{"id":{{id}},"title":"{{title}}","size":{{size}},"status":"{{status}}","timeleft":"{{timeleft}}"}""";

    private async Task<string?> Run(TimeSpan? after = null)
    {
        _h.Clock.Advance(after ?? TimeSpan.FromMinutes(15));
        return await new Swaparr(_h.Db(), _h.Clock, _h.Log).RunAsync(_h.Instance, _settings, _h.Client(), default);
    }

    private async Task<string?> Step(Action<HuntarrDb>? setup = null)
    {
        var db = _h.Db();
        db.Entry(db.SwaparrSettings.Single()).CurrentValues.SetValues(_settings);
        setup?.Invoke(db);
        db.SaveChanges();
        var step = new HuntStep(_h.Scopes, [], _h.Clock, new Random(1), new ListLogger<HuntStep>(_h.Log));
        return await step.RunAsync(_h.Instance, _h.General, _h.Client(), default);
    }

    [Fact]
    public async Task The_hunt_step_runs_swaparr_even_when_the_hourly_cap_stopped_the_hunt()
    {
        _settings.MaxStrikes = 1;
        _queue = [Record(5, "Stuck.Release")];
        _h.Instance.HourlyCap = 1;
        var hour = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);
        var result = await Step(db => db.HourlyCaps.Add(new HourlyCap { InstanceId = _h.Instance.Id, HourStart = hour, Commands = 1 }));
        Assert.Equal("Hourly cap reached (1 of 1); Swaparr: 0 struck, 1 removed", result);
        Assert.Single(Deletes);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task The_hunt_step_skips_swaparr_unless_on_globally_and_for_the_instance(bool global, bool instance)
    {
        (_settings.Enabled, _h.Instance.SwaparrEnabled, _settings.MaxStrikes) = (global, instance, 1);
        _queue = [Record(5, "Stuck.Release")];
        Assert.Null(await Step()); // "OK": no strategy here, and no Swaparr
        Assert.DoesNotContain(_h.Arr.Requests, r => r.Url.Contains("/queue?page=1&pageSize=100"));
    }

    [Fact]
    public async Task A_swaparr_error_is_reported_after_the_hunt_result()
    {
        _h.Route = _ => Status(HttpStatusCode.Unauthorized);
        _h.General.MaxDownloadQueueSize = -1;
        var result = await Step();
        Assert.StartsWith("OK; Swaparr failed: Unauthorized (401)", result);
    }

    private List<string> Deletes => _h.Arr.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Url[(r.Url.IndexOf("/api/v") + 8)..]).ToList();

    private SwaparrStrike? Strike(long id) => _h.Db().SwaparrStrikes.SingleOrDefault(s => s.QueueId == id);

    [Fact]
    public async Task Strikes_each_cycle_then_removes_blocklists_and_records()
    {
        _queue = [Record(5, "Stuck.Release"), Record(6, "Fine.Release", timeleft: "00:10:00")];

        Assert.Equal("Swaparr: 1 struck, 0 removed", await Run());
        Assert.Equal("Swaparr: 1 struck, 0 removed", await Run());
        Assert.Equal((2, "Stuck.Release"), (Strike(5)!.Strikes, Strike(5)!.Name));
        Assert.Null(Strike(6));
        Assert.Empty(Deletes);

        Assert.Equal("Swaparr: 0 struck, 1 removed", await Run());
        Assert.Equal(["queue/5?removeFromClient=true&blocklist=true"], Deletes);
        Assert.Null(Strike(5));
        var db = _h.Db();
        var removed = db.SwaparrRemoved.Single();
        Assert.Equal(("Stuck.Release", 1000L, "No progress"), (removed.Name, removed.Size, removed.Reason));
        var history = db.History.Single();
        Assert.Equal(("swaparr", "swaparr_removed", "Stuck.Release", "queue:5", 1), (history.App, history.Operation, history.DisplayName, history.EntityKey, history.ItemsInCommand));
        Assert.Equal(1, db.Stats.Single().SwaparrRemoved);
        Assert.Contains(_h.Log.Lines, l => l == "Information: Removed Stuck.Release (No progress); blocklisted");
    }

    [Fact]
    public async Task Remove_from_client_follows_the_setting()
    {
        (_settings.MaxStrikes, _settings.RemoveFromClient) = (1, false);
        _queue = [Record(5, "Stuck.Release")];
        await Run();
        Assert.Equal(["queue/5?removeFromClient=false&blocklist=true"], Deletes);
    }

    [Fact]
    public async Task A_removed_release_that_comes_back_within_7_days_is_removed_at_once()
    {
        _settings.MaxStrikes = 1;
        _queue = [Record(5, "Stuck.Release")];
        await Run();
        _queue = [Record(9, "Stuck.Release", timeleft: "00:05:00")]; // looks healthy, but it's the same release
        Assert.Equal("Swaparr: 0 struck, 1 removed", await Run(TimeSpan.FromDays(6)));
        Assert.Equal(["queue/5?removeFromClient=true&blocklist=true", "queue/9?removeFromClient=true&blocklist=true"], Deletes);
        Assert.Contains(_h.Log.Lines, l => l == "Information: Re-removed Stuck.Release (Re-appeared after removal); blocklisted");
        var db = _h.Db();
        Assert.Equal((2, 2L), (db.History.Count(), db.Stats.Single().SwaparrRemoved));
        Assert.Equal(_h.Clock.GetUtcNow().UtcDateTime, db.SwaparrRemoved.Single().RemovedAt); // the 7 days start again

        _queue = [Record(10, "Stuck.Release", timeleft: "00:05:00")];
        Assert.Null(await Run(TimeSpan.FromDays(7.1))); // past 7 days: judged like anything else
        Assert.Equal(2, Deletes.Count);
    }

    [Fact]
    public async Task Dry_run_logs_and_never_deletes()
    {
        _settings.DryRun = true;
        _queue = [Record(5, "Stuck.Release")];
        for (var i = 0; i < 4; i++) await Run();

        Assert.Empty(Deletes);
        Assert.Equal(2, _h.Log.Lines.Count(l => l == "Information: Would Remove Stuck.Release (No progress); dry run, nothing deleted"));
        var db = _h.Db();
        Assert.Equal(4, db.SwaparrStrikes.Single().Strikes);
        Assert.Empty(db.History);
        Assert.Empty(db.SwaparrRemoved);
    }

    [Fact]
    public async Task Dry_run_reports_re_removals_too()
    {
        _settings.MaxStrikes = 1;
        _queue = [Record(5, "Stuck.Release")];
        await Run();
        _settings.DryRun = true;
        _queue = [Record(9, "Stuck.Release", timeleft: "00:05:00")];
        await Run();
        Assert.Single(Deletes);
        Assert.Contains(_h.Log.Lines, l => l == "Information: Would Re-remove Stuck.Release (Re-appeared after removal); dry run, nothing deleted");
    }

    [Fact]
    public async Task Queued_items_get_an_hour_before_they_are_judged()
    {
        _queue = [Record(5, "Slow.Release", "queued", "03:00:00")];
        Assert.Null(await Run());
        var since = Strike(5)!.QueuedSince;
        Assert.Equal((0, _h.Clock.GetUtcNow().UtcDateTime), (Strike(5)!.Strikes, since));
        Assert.Null(await Run(TimeSpan.FromMinutes(59)));
        Assert.Equal(since, Strike(5)!.QueuedSince); // the timer isn't restarted
        Assert.Equal("Swaparr: 1 struck, 0 removed", await Run(TimeSpan.FromMinutes(1)));
        Assert.Equal(1, Strike(5)!.Strikes);
    }

    [Fact]
    public async Task Forgets_items_that_left_the_queue_and_old_removals()
    {
        _queue = [Record(5, "Stuck.Release"), Record(6, "Other.Release")];
        await Run();
        var db = _h.Db();
        db.SwaparrRemoved.Add(new SwaparrRemoved { InstanceId = _h.Instance.Id, Hash = "old", RemovedAt = _h.Clock.GetUtcNow().UtcDateTime.AddDays(-29.9) });
        db.SaveChanges();

        _queue = [Record(6, "Other.Release")];
        await Run(TimeSpan.FromDays(0.2));
        Assert.Null(Strike(5));
        Assert.Equal(2, Strike(6)!.Strikes);
        Assert.Empty(_h.Db().SwaparrRemoved);
    }

    [Fact]
    public async Task A_failed_delete_keeps_the_strikes_and_writes_nothing()
    {
        (_settings.MaxStrikes, _deleteStatus) = (1, HttpStatusCode.InternalServerError);
        _queue = [Record(5, "Stuck.Release")];
        Assert.Null(await Run());
        Assert.Equal(1, Strike(5)!.Strikes);
        Assert.Empty(_h.Db().History);
        Assert.Contains(_h.Log.Lines, l => l.StartsWith("Error: Could not remove Stuck.Release"));
        _deleteStatus = HttpStatusCode.OK;
        await Run();
        Assert.Single(_h.Db().History); // tried again next cycle
    }

    [Fact]
    public async Task Ignored_items_are_never_tracked()
    {
        _settings.IgnoreAboveSize = "1KB";
        _queue = [Record(5, "Huge.Release", size: 1024), Record(6, "Delayed.Release", "delay")];
        Assert.Null(await Run());
        Assert.Empty(_h.Db().SwaparrStrikes);
    }

    [Fact]
    public async Task Reads_every_page_of_the_queue()
    {
        _h.Route = path => path switch
        {
            _ when path.StartsWith("queue?page=1&pageSize=100&includeSeries=true") =>
                Json($$"""{"totalRecords":101,"records":[{{string.Join(",", Enumerable.Range(1, 100).Select(i => Record(i, $"R{i}", timeleft: "00:01:00")))}}]}"""),
            _ when path.StartsWith("queue?page=2&") => Json($$"""{"totalRecords":101,"records":[{{Record(101, "Last")}}]}"""),
            _ => null,
        };
        Assert.Equal("Swaparr: 1 struck, 0 removed", await Run());
        Assert.Equal(1, Strike(101)!.Strikes);
    }

    [Fact]
    public async Task Reads_the_v1_list_shape()
    {
        using var lidarr = new HuntHarness(ArrApp.Lidarr);
        lidarr.Route = path => path.StartsWith("queue?page=1&pageSize=100&includeAlbum=true") ? Json(Fixture("lidarr/queue-list.json")) : null;
        var queue = await Swaparr.FetchQueue(lidarr.Client(), ArrApp.Lidarr, default);
        Assert.Equal([(2001L, "completed", 0L), (2002L, "downloading", 190L)], queue.Select(q => (q.Id, q.Status, q.EtaSeconds)));
    }
}
