using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Engine;
using RnHuntarr.Sabnzbd;
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>SAB-27: slower while someone watches. SCHED-18: limits on a schedule.</summary>
public sealed class SabnzbdLimitsTests : IAsyncLifetime
{
    private const int Mb = 1024;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 10, 15, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private int _limit, _calls; // what the fake SABnzbd has, in KB/s
    private bool _down;
    private string _id = "";

    public SabnzbdLimitsTests()
    {
        _app = new(clock: _clock);
        _http = _app.Api();
        _app.Arr.Respond = (url, _) =>
        {
            _calls++;
            if (_down) return Task.FromResult(Status(HttpStatusCode.InternalServerError));
            if (Regex.Match(url, @"name=speedlimit&value=(\d+)K?&") is { Success: true } m) _limit = int.Parse(m.Groups[1].Value);
            return Task.FromResult(Json(url.Contains("mode=queue") ? $$"""{"queue": {"status": "Idle", "speedlimit_abs": "{{_limit * 1024}}", "slots": []} }""" : """{"status": true}"""));
        };
    }

    public async Task InitializeAsync()
    {
        using var made = await _http.PostAsJsonAsync("/api/sabnzbd/instances", new { api_url = "http://sab:8080", api_key = "0123456789abcdef0123456789abcdef", watching_limit_kb = 5 * Mb });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        _id = (await made.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<string>();
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private Task Tick() => _app.Services.GetServices<IHostedService>().OfType<SabnzbdLimits>().Single().Tick();
    private void Watch() => _app.Services.GetRequiredService<WatchSessions>().Opened(1, Guid.Empty, 1, "Heat");
    private async Task Stopped()
    {
        _clock.Advance(WatchSessions.Silent + SabnzbdLimits.Linger + TimeSpan.FromSeconds(1));
        await Tick();
    }
    private async Task<bool> Slowed() => JsonNode.Parse(await _http.GetStringAsync("/api/sabnzbd/instances"))![0]!["slowed"]!.GetValue<bool>();

    [Theory]
    [InlineData(0)]
    [InlineData(50 * Mb)]
    public async Task It_is_slower_while_someone_watches_and_as_before_a_little_after(int before)
    {
        _limit = before;
        Watch();
        await Tick();
        Assert.Equal((5 * Mb, true), (_limit, await Slowed()));

        _clock.Advance(WatchSessions.Silent + TimeSpan.FromSeconds(1)); // paused
        await Tick();
        Assert.Equal(5 * Mb, _limit);

        await Stopped();
        Assert.Equal((before, false), (_limit, await Slowed()));
        var calls = _calls;
        await Tick();
        Assert.Equal(calls, _calls); // nothing is asked while nobody watches
    }

    [Fact]
    public async Task A_lower_limit_and_one_chosen_meanwhile_stay()
    {
        _limit = 2 * Mb;
        Watch();
        await Tick();
        Assert.Equal((2 * Mb, false), (_limit, await Slowed()));

        _limit = 0;
        await Tick();
        Assert.Equal(5 * Mb, _limit);
        _limit = 20 * Mb; // by hand
        await Tick();
        await Stopped();
        Assert.Equal((20 * Mb, false), (_limit, await Slowed()));
    }

    [Fact]
    public async Task Another_choice_applies_at_once_and_off_lifts_it()
    {
        Watch();
        await Tick();
        async Task Choose(int kb)
        {
            (await _http.PutAsJsonAsync($"/api/sabnzbd/instances/{_id}", new { watching_limit_kb = kb })).EnsureSuccessStatusCode();
            await Tick();
        }
        await Choose(1 * Mb);
        Assert.Equal((1 * Mb, true), (_limit, await Slowed()));
        await Choose(0);
        Assert.Equal((0, false), (_limit, await Slowed()));
        using var wrong = await _http.PutAsJsonAsync($"/api/sabnzbd/instances/{_id}", new { watching_limit_kb = 50 });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
    }

    [Fact] // PLEX-19
    public async Task Who_watches_on_Plex_counts_too_but_not_music_or_a_pause()
    {
        (await _http.PutAsJsonAsync("/api/plex/settings", new { api_url = "http://plex:32400", api_key = "owner-token" })).EnsureSuccessStatusCode();
        var (streams, asked, usual) = ("", 0, _app.Arr.Respond);
        _app.Arr.Respond = (path, ct) =>
        {
            if (path != "/status/sessions") return usual(path, ct);
            asked++;
            return Task.FromResult(Json($$"""{"MediaContainer": {"Metadata": [{{streams}}] } }"""));
        };
        string Stream(string type, string state) => $$"""{"sessionKey": "1", "type": "{{type}}", "title": "Heat", "Player": {"state": "{{state}}"} }""";
        async Task Look()
        {
            _clock.Advance(SabnzbdLimits.Interval);
            await _app.Services.GetServices<IHostedService>().OfType<RnHuntarr.Plex.PlexWatcher>().Single().Tick();
            await Tick();
        }
        await Stopped(); // the start counts as watching for a moment
        streams = $"{Stream("track", "playing")}, {Stream("movie", "paused")}";
        await Look();
        Assert.Equal((0, 1), (_limit, asked));
        streams = Stream("movie", "playing");
        await Look();
        Assert.Equal((5 * Mb, true), (_limit, await Slowed()));
        Assert.True(_app.Services.GetRequiredService<RnHuntarr.Transcode.Encoder>().HeldForViewers(new())); // ENC-47

        streams = "";
        await Look();
        Assert.Equal(5 * Mb, _limit); // not at once
        await Stopped();
        Assert.Equal((0, false), (_limit, await Slowed()));
        Assert.False(_app.Services.GetRequiredService<RnHuntarr.Transcode.Encoder>().HeldForViewers(new()));

        (await _http.PutAsJsonAsync($"/api/sabnzbd/instances/{_id}", new { watching_limit_kb = 0 })).EnsureSuccessStatusCode();
        asked = 0;
        await Look();
        Assert.Equal(0, asked); // nothing makes way for them
        (await _http.PutAsJsonAsync("/api/settings/general", new { encoding_enabled = true })).EnsureSuccessStatusCode();
        await Look();
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task It_is_tried_again_when_SABnzbd_does_not_answer()
    {
        _down = true;
        Watch();
        await Tick();
        Assert.False(await Slowed());
        _down = false;
        await Tick();
        Assert.Equal(5 * Mb, _limit);

        _down = true;
        await Stopped();
        Assert.Equal((5 * Mb, true), (_limit, await Slowed()));
        _down = false;
        await Tick();
        Assert.Equal((0, false), (_limit, await Slowed()));
    }

    private async Task<(string Status, string Message)> Run(string action)
    {
        using var made = await _http.PostAsJsonAsync("/api/schedules", new { hour = 1, minute = 0, action, target = "global" });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        var id = (await made.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<string>();
        using var ran = await _http.PostAsync($"/api/schedules/{id}/run", null);
        var run = (await ran.Content.ReadFromJsonAsync<JsonObject>())!;
        return (run["status"]!.GetValue<string>(), run["message"]!.GetValue<string>());
    }

    [Fact] // SCHED-18
    public async Task A_schedule_sets_the_limit_and_lifts_it()
    {
        Assert.Equal(("success", "SABnzbd 1: 10 MB/s."), await Run($"sab-limit-{10 * Mb}"));
        Assert.Equal(10 * Mb, _limit);
        Assert.Equal(("success", "SABnzbd 1: no limit."), await Run("sab-limit-0"));
        Assert.Equal(0, _limit);

        _down = true;
        Assert.Equal("error", (await Run("sab-limit-0")).Status);
        (await _http.DeleteAsync($"/api/sabnzbd/instances/{_id}")).EnsureSuccessStatusCode();
        Assert.Equal(("skipped", "There is no SABnzbd to limit."), await Run("sab-limit-0"));
    }

    [Fact] // SCHED-18
    public async Task A_schedule_waits_with_a_higher_limit_until_nobody_watches()
    {
        Watch();
        await Tick();
        Assert.Equal(("success", "SABnzbd 1: 20 MB/s once nobody watches any more."), await Run($"sab-limit-{20 * Mb}"));
        Assert.Equal(5 * Mb, _limit);
        await Stopped();
        Assert.Equal(20 * Mb, _limit);

        Watch();
        await Tick();
        await Run($"sab-limit-{1 * Mb}"); // slower still: at once
        Assert.Equal(1 * Mb, _limit);
        await Stopped();
        Assert.Equal(1 * Mb, _limit);
    }
}
