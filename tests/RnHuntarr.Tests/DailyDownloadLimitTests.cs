using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>LIMIT-01..03: the global daily download limit, read from SABnzbd's server_stats.</summary>
public sealed class DailyDownloadLimitTests : IAsyncLifetime
{
    private const long Gb = DailyDownloadLimit.BytesPerGb;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 20, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private readonly Dictionary<string, long> _today = new() { ["sab-a"] = 0, ["sab-b"] = 0 };

    public DailyDownloadLimitTests()
    {
        _app = new TestApp(clock: _clock);
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Contains("mode=server_stats")
            ? Json($$"""{"day": {{_today[Host(path)]}}, "week": 0, "month": 0, "total": 0}""")
            : Json("""{"status": true}"""));
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    // The fake only passes the path, so each instance gets a distinct key in its api key.
    private static string Host(string path) => path.Contains("apikey=key-a") ? "sab-a" : "sab-b";

    private async Task AddSab(string name, string key, bool enabled = true) =>
        (await _http.PostAsJsonAsync("/api/sabnzbd/instances", new { name, api_url = $"http://{name}:8080", api_key = key, enabled }))
            .EnsureSuccessStatusCode();

    private async Task SetLimit(int gb) =>
        (await _http.PutAsJsonAsync("/api/settings/general", new { daily_download_limit_gb = gb })).EnsureSuccessStatusCode();

    private async Task<JsonObject> Status() => (await _http.GetFromJsonAsync<JsonObject>("/api/sabnzbd/daily-limit"))!;

    private int StatsCalls => _app.Arr.Requests.Count(r => r.Url.Contains("mode=server_stats"));

    private Task<string?> Check()
    {
        using var scope = _app.Services.CreateScope();
        var general = scope.ServiceProvider.GetRequiredService<HuntarrDb>().GeneralSettings.Single();
        return _app.Services.GetRequiredService<DailyDownloadLimit>().Check(general, default);
    }

    [Fact]
    public async Task Off_by_default_and_never_asks_sabnzbd()
    {
        await AddSab("sab-a", "key-a");
        var s = await Status();
        Assert.Equal((0, false), (s["limit_gb"]!.GetValue<int>(), s["reached"]!.GetValue<bool>()));
        Assert.Null(await Check());
        Assert.Equal(0, StatsCalls);
    }

    [Fact]
    public async Task Limit_is_validated()
    {
        var res = await _http.PutAsJsonAsync("/api/settings/general", new { daily_download_limit_gb = -1 });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("daily_download_limit_gb", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Enabled_instances_are_added_up_against_the_limit()
    {
        await AddSab("sab-a", "key-a");
        await AddSab("sab-b", "key-b");
        await SetLimit(5);
        (_today["sab-a"], _today["sab-b"]) = (2 * Gb, 2 * Gb);

        var s = await Status();
        Assert.Equal((4 * Gb, false), (s["downloaded"]!.GetValue<long>(), s["reached"]!.GetValue<bool>()));
        Assert.Null(await Check());

        _today["sab-b"] = 3 * Gb; // 5 GB in all: reached
        Assert.Equal("Daily download limit reached (5.0 of 5 GB); hunting resumes at midnight", await Check());
    }

    [Fact]
    public async Task Disabled_instances_are_left_out()
    {
        await AddSab("sab-a", "key-a");
        await AddSab("sab-b", "key-b", enabled: false);
        await SetLimit(1);
        _today["sab-b"] = 10 * Gb;
        Assert.Null(await Check());
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url.Contains("key-b"));
    }

    [Fact]
    public async Task Once_reached_sabnzbd_is_not_asked_again_until_the_next_day()
    {
        await AddSab("sab-a", "key-a");
        await SetLimit(1);
        _today["sab-a"] = 2 * Gb;
        Assert.NotNull(await Check());
        var calls = StatsCalls;

        _clock.Advance(TimeSpan.FromHours(3)); // 23:00, same day
        Assert.NotNull(await Check());
        Assert.Equal(calls, StatsCalls);
        var s = await Status();
        Assert.True(s["reached"]!.GetValue<bool>());
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero), s["resumes_at"]!.GetValue<DateTimeOffset>());
        calls = StatsCalls;

        _clock.Advance(TimeSpan.FromHours(1.5)); // 00:30, next day: SABnzbd's counter has reset
        _today["sab-a"] = 0;
        Assert.Null(await Check());
        Assert.Equal(calls + 1, StatsCalls);
    }

    [Fact]
    public async Task Once_reached_the_status_still_shows_the_live_total()
    {
        await AddSab("sab-a", "key-a");
        await SetLimit(1);
        _today["sab-a"] = 2 * Gb;
        Assert.NotNull(await Check());
        async Task Shows(long bytes)
        {
            var s = await Status();
            Assert.Equal((bytes, true), (s["downloaded"]!.GetValue<long>(), s["reached"]!.GetValue<bool>()));
        }

        _today["sab-a"] = 3 * Gb; // its queue carried on
        await Shows(3 * Gb);
        _today["sab-a"] = 0; // SABnzbd's day ended before ours: still reached
        await Shows(3 * Gb);
        _app.Arr.Respond = (_, _) => Task.FromResult(Json("API Key Incorrect", HttpStatusCode.Forbidden));
        await Shows(3 * Gb);
        Assert.NotNull(await Check());
    }

    [Fact]
    public async Task Raising_the_limit_after_it_was_reached_asks_sabnzbd_again()
    {
        await AddSab("sab-a", "key-a");
        await SetLimit(1);
        _today["sab-a"] = 2 * Gb;
        Assert.NotNull(await Check());
        await SetLimit(10);
        Assert.Null(await Check());
    }

    [Fact]
    public async Task An_unreadable_sabnzbd_does_not_stop_hunting()
    {
        await AddSab("sab-a", "key-a");
        await SetLimit(1);
        _app.Arr.Respond = (_, _) => Task.FromResult(Json("API Key Incorrect", HttpStatusCode.Forbidden));
        Assert.Null(await Check());
        var s = await Status();
        Assert.False(s["reached"]!.GetValue<bool>());
        Assert.Equal("sab-a: The API key is wrong (SABnzbd refused it).", s["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Without_sabnzbd_the_limit_cannot_apply()
    {
        await SetLimit(1);
        Assert.Null(await Check());
        Assert.Equal("No enabled SABnzbd instance to read.", (await Status())["error"]!.GetValue<string>());
    }
}
