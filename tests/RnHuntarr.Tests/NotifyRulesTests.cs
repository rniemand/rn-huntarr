using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Health;
using RnHuntarr.Notify;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>NOTIFY-04/05 (phase N2): grouping and debounce, on a fake clock, seen as webhook posts.</summary>
public sealed class NotifyRulesTests : IAsyncLifetime
{
    private const string Hook = "https://hooks.example/in";
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private string _health = "[]";

    public NotifyRulesTests()
    {
        _app = new TestApp(clock: _clock);
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path == "health" ? _health == "down" ? Status(HttpStatusCode.ServiceUnavailable) : Json(_health) : Status(HttpStatusCode.NoContent));
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private NotifyRules Rules => _app.Services.GetRequiredService<NotifyRules>();

    private async Task Setup()
    {
        using (var res = await _http.PostAsJsonAsync("/api/notifications/targets", new { name = "Hook", kind = "webhook", url = Hook }))
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        using (var res = await _http.PutAsJsonAsync("/api/settings/general", new { public_url = "https://rn.example/" }))
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    private List<JsonNode> Sent() => [.. _app.Arr.Requests.Where(r => r.Url == Hook).Select(r => JsonNode.Parse(r.Body!)!)];

    /// <summary>The messages, once there are <paramref name="count"/>: sending reads the database, which is slow on a busy machine.</summary>
    private async Task<List<JsonNode>> Sent(int count)
    {
        for (var until = DateTime.UtcNow.AddSeconds(10); Sent().Count < count && DateTime.UtcNow < until;) await Task.Delay(20);
        var sent = Sent();
        Assert.Equal(count, sent.Count);
        return sent;
    }

    private static readonly TimeSpan Step = TimeSpan.FromMinutes(1);

    /// <summary>Lets queued work start its timers, then moves the fake clock.</summary>
    private async Task Pass(TimeSpan time)
    {
        for (var left = time; left > TimeSpan.Zero; left -= Step)
        {
            await Task.Delay(20);
            _clock.Advance(left < Step ? left : Step);
        }
        await Task.Delay(100);
    }

    private async Task Check()
    {
        await Pass(HealthMonitor.CheckNowEvery);
        using var res = await _http.PostAsync("/api/health/check", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        await Task.Delay(100);
    }

    [Fact]
    public async Task Encode_failures_within_two_minutes_are_one_message()
    {
        await Setup();
        for (var i = 1; i <= 7; i++) Rules.EncodeFailed($"/music/Artist/Album/{i:00} Track.flac", "ffmpeg exited with 1.");
        await Pass(TimeSpan.FromMinutes(1));
        Assert.Empty(Sent());
        await Pass(TimeSpan.FromMinutes(1.5));
        var m = (await Sent(1))[0];
        Assert.Equal("7 files failed to encode", m["title"]!.GetValue<string>());
        var body = m["body"]!.GetValue<string>();
        Assert.StartsWith("01 Track.flac: ffmpeg exited with 1.", body);
        Assert.DoesNotContain("/music", body); // file names only
        Assert.EndsWith("and 2 more", body);
        Assert.Equal("https://rn.example/encoder", m["link"]!.GetValue<string>());
        Assert.Equal("error", m["level"]!.GetValue<string>());
    }

    [Fact]
    public async Task Sign_in_failures_notify_at_the_fifth_then_once_an_hour()
    {
        await Setup();
        for (var i = 0; i < 4; i++) Rules.SignInFailed("203.0.113.9");
        Rules.SignInFailed("198.51.100.1");
        await Pass(TimeSpan.FromSeconds(10));
        Assert.Empty(Sent());
        Rules.SignInFailed("203.0.113.9");
        for (var i = 0; i < 5; i++) Rules.SignInFailed("203.0.113.9");
        await Pass(TimeSpan.FromSeconds(10));
        Assert.Contains("5 failed sign-ins from 203.0.113.9", (await Sent(1))[0]["body"]!.GetValue<string>());
        await Pass(TimeSpan.FromMinutes(61));
        for (var i = 0; i < 4; i++) Rules.SignInFailed("203.0.113.9"); // the old ones are out of the 15-minute window
        await Pass(TimeSpan.FromSeconds(10));
        Assert.Single(Sent());
        Rules.SignInFailed("203.0.113.9");
        await Pass(TimeSpan.FromSeconds(10));
        await Sent(2);
    }

    private async Task Sonarr()
    {
        using var res = await _http.PostAsJsonAsync("/api/apps/sonarr/instances", new { name = "TV", api_url = "http://sonarr:8989", api_key = "0123456789abcdef0123456789abcdef" });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        await Check(); // the first result after start-up is no change (HEALTH-10)
    }

    [Fact]
    public async Task An_outage_is_sent_once_it_has_lasted_and_its_end_only_then()
    {
        await Setup();
        await Sonarr();
        _health = "down";
        await Check();
        _health = "[]";
        await Pass(TimeSpan.FromMinutes(5));
        await Check(); // back within 10 minutes: nothing
        await Pass(TimeSpan.FromMinutes(10));
        Assert.Empty(Sent());

        _health = "down";
        await Check();
        await Pass(TimeSpan.FromMinutes(9));
        Assert.Empty(Sent());
        await Pass(TimeSpan.FromMinutes(1.5));
        var off = (await Sent(1))[0];
        Assert.Equal(("app_offline", "TV is unreachable"), (off["event"]!.GetValue<string>(), off["title"]!.GetValue<string>()));
        Assert.Equal("sonarr", off["instance"]!["app"]!.GetValue<string>());
        _health = "[]";
        await Check();
        await Pass(TimeSpan.FromSeconds(10));
        Assert.Equal("app_online", (await Sent(2))[1]["event"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_health_issue_is_sent_when_the_next_check_still_sees_it_and_a_blip_is_not()
    {
        await Setup();
        await Sonarr();
        const string issue = """[{"source": "IndexerStatusCheck", "type": "warning", "message": "Indexers unavailable: NZBgeek"}]""";
        const string notice = """[{"source": "UpdateCheck", "type": "notice", "message": "New update"}]""";

        // a blip: gone at the next check
        _health = issue;
        await Check();
        _health = "[]";
        await Pass(TimeSpan.FromMinutes(4));
        await Check();
        await Pass(NotifyRules.IssueWait);
        Assert.Empty(Sent());

        // still there at the next check
        _health = issue;
        await Check();
        await Pass(TimeSpan.FromMinutes(4));
        await Check();
        await Pass(NotifyRules.IssueWait);
        var m = (await Sent(1))[0];
        Assert.Equal(("health_issue", "warning", "Indexers unavailable: NZBgeek"),
            (m["event"]!.GetValue<string>(), m["level"]!.GetValue<string>(), m["body"]!.GetValue<string>()));

        // its clearing is sent; a notice never is
        _health = notice;
        await Check();
        await Pass(TimeSpan.FromMinutes(4));
        await Check();
        await Pass(NotifyRules.IssueWait);
        await Sent(2);
        Assert.Equal("TV: resolved", (await Sent(2))[1]["title"]!.GetValue<string>());
    }
}
