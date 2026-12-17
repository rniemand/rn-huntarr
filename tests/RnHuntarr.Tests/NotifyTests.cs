using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;
using RnHuntarr.Notify;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>NOTIFY-01..03, 06..09, 11 (phase N1): targets, the four senders, retries and Send test.</summary>
public sealed class NotifyTests : IAsyncLifetime
{
    private const string Discord = "https://discord.com/api/webhooks/123/s3cr3t-T0ken";
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private readonly Queue<HttpStatusCode> _answers = new();

    public NotifyTests()
    {
        _app = new TestApp(clock: _clock);
        _http = _app.Api();
        _app.Arr.Respond = (_, _) => Task.FromResult(Status(_answers.TryDequeue(out var s) ? s : HttpStatusCode.NoContent));
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private static NotifyMessage Message(NotifyLevel level = NotifyLevel.Error, string? link = "https://rn.example/encoder") =>
        new(NotifyEvents.EncodeFailed, level, "1 file failed to encode", "Album.flac: ffmpeg exited with 1", link,
            new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "lidarr", "Music"), new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));

    private async Task<JsonNode> Add(object body)
    {
        using var res = await _http.PostAsJsonAsync("/api/notifications/targets", body);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created, text);
        return JsonNode.Parse(text)!;
    }

    [Fact] // NOTIFY-02, 06, 08
    public async Task Each_kind_sends_its_own_request()
    {
        var m = Message();
        using (var discord = NotifySenders.Request(new() { Kind = NotifyKind.Discord, Url = Discord }, m))
        {
            var embed = JsonNode.Parse(await discord.Content!.ReadAsStringAsync())!["embeds"]![0]!;
            Assert.Equal("1 file failed to encode", embed["title"]!.GetValue<string>());
            Assert.Equal(0xE5484D, embed["color"]!.GetValue<int>());
            Assert.Equal("https://rn.example/encoder", embed["url"]!.GetValue<string>());
        }
        using (var none = NotifySenders.Request(new() { Kind = NotifyKind.Discord, Url = Discord }, Message(NotifyLevel.Info, null)))
            Assert.Null(JsonNode.Parse(await none.Content!.ReadAsStringAsync())!["embeds"]![0]!["url"]); // no link without a public URL

        using (var ntfy = NotifySenders.Request(new() { Kind = NotifyKind.Ntfy, Url = "https://ntfy.sh/topic", Token = "tk" }, Message(NotifyLevel.Warning)))
        {
            Assert.Equal("Album.flac: ffmpeg exited with 1", await ntfy.Content!.ReadAsStringAsync());
            Assert.Equal("4", ntfy.Headers.GetValues("Priority").Single());
            Assert.Equal("warning", ntfy.Headers.GetValues("Tags").Single());
            Assert.Equal("https://rn.example/encoder", ntfy.Headers.GetValues("Click").Single());
            Assert.Equal("Bearer tk", ntfy.Headers.Authorization!.ToString());
        }

        using (var apprise = NotifySenders.Request(new() { Kind = NotifyKind.Apprise, Url = "http://apprise:8000/notify/home" }, m))
        {
            var body = JsonNode.Parse(await apprise.Content!.ReadAsStringAsync())!;
            Assert.Equal("failure", body["type"]!.GetValue<string>());
            Assert.Null(body["urls"]);
        }
        using (var urls = NotifySenders.Request(new() { Kind = NotifyKind.Apprise, Url = "http://apprise:8000/notify", Token = "tgram://bot/chat" }, Message(NotifyLevel.Info)))
        {
            var body = JsonNode.Parse(await urls.Content!.ReadAsStringAsync())!;
            Assert.Equal(("info", "tgram://bot/chat"), (body["type"]!.GetValue<string>(), body["urls"]!.GetValue<string>()));
        }

        using var hook = NotifySenders.Request(new() { Kind = NotifyKind.Webhook, Url = "https://hooks.example/in", Token = "b" }, m);
        var json = JsonNode.Parse(await hook.Content!.ReadAsStringAsync())!;
        Assert.Equal("encode_failed", json["event"]!.GetValue<string>());
        Assert.Equal("error", json["level"]!.GetValue<string>());
        Assert.Equal("lidarr", json["instance"]!["app"]!.GetValue<string>());
        Assert.Equal("2026-12-16T10:00:00Z", json["at"]!.GetValue<string>());
        Assert.Equal("Bearer b", hook.Headers.Authorization!.ToString());
    }

    [Fact] // NOTIFY-01, 03
    public async Task Targets_keep_their_url_and_token_write_only()
    {
        var t = await Add(new { name = "Discord", kind = "discord", url = Discord });
        var text = t.ToJsonString();
        Assert.DoesNotContain("s3cr3t", text);
        Assert.True(t["has_url"]!.GetValue<bool>());
        Assert.False(t["has_token"]!.GetValue<bool>());
        Assert.DoesNotContain("hunt_command_failed", t["events"]!.AsArray().Select(e => e!.GetValue<string>())); // NOTIFY-04 default
        var id = t["id"]!.GetValue<string>();

        // a save without url keeps it
        using (var put = await _http.PutAsJsonAsync($"/api/notifications/targets/{id}", new { name = "Chat", events = new[] { "health_issue" } }))
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.DoesNotContain("s3cr3t", await _http.GetStringAsync("/api/notifications/targets"));
        using (var test = await _http.PostAsync($"/api/notifications/targets/{id}/test", null))
            Assert.True(JsonNode.Parse(await test.Content.ReadAsStringAsync())!["ok"]!.GetValue<bool>());
        Assert.Equal(Discord, _app.Arr.Requests.Last().Url);

        // validation
        foreach (var bad in new object[] { new { name = "x", kind = "ntfy", url = "ftp://x" }, new { name = "y", kind = "ntfy" },
                     new { name = "chat", kind = "ntfy", url = "https://ntfy.sh/a" }, new { name = "z", kind = "ntfy", url = "https://ntfy.sh/a", events = new[] { "nope" } } })
        {
            using var res = await _http.PostAsJsonAsync("/api/notifications/targets", bad);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }
        for (var n = 2; n <= NotifyEndpoints.MaxTargets; n++) await Add(new { name = $"T{n}", kind = "webhook", url = "https://hooks.example/in" });
        using (var sixth = await _http.PostAsJsonAsync("/api/notifications/targets", new { name = "T6", kind = "webhook", url = "https://hooks.example/in" }))
            Assert.Equal(HttpStatusCode.BadRequest, sixth.StatusCode);

        Assert.Equal("POST https://discord.com/api/webhooks/123/[REDACTED]", RnHuntarr.Logging.Redact($"POST {Discord}"));
    }

    [Fact] // NOTIFY-09, 03
    public async Task Send_test_returns_a_sanitised_error()
    {
        var id = (await Add(new { name = "ntfy", kind = "ntfy", url = "https://ntfy.sh/s3cr3t-topic", token = "s3cr3t" }))["id"]!.GetValue<string>();
        _answers.Enqueue(HttpStatusCode.Unauthorized);
        using var res = await _http.PostAsync($"/api/notifications/targets/{id}/test", null);
        var text = await res.Content.ReadAsStringAsync();
        Assert.Equal("Unauthorized (401): check the token.", JsonNode.Parse(text)!["error"]!.GetValue<string>());
        Assert.Equal("Bearer s3cr3t", _app.Arr.Requests.Last().Headers["Authorization"]);
        var recent = JsonNode.Parse(await _http.GetStringAsync("/api/notifications/recent"))!.AsArray();
        Assert.False(recent.Single()!["ok"]!.GetValue<bool>());
        Assert.DoesNotContain("s3cr3t", recent.ToJsonString());
    }

    [Fact] // NOTIFY-04, 07
    public async Task Raised_events_go_to_the_targets_that_take_them_with_retries()
    {
        var hook = (await Add(new { name = "Hook", kind = "webhook", url = "https://hooks.example/in" }))["id"]!.GetValue<string>();
        await Add(new { name = "Quiet", kind = "webhook", url = "https://hooks.example/quiet", events = new[] { "download_limit" } });
        await Add(new { name = "Off", kind = "webhook", url = "https://hooks.example/off", enabled = false });
        var notifier = _app.Services.GetRequiredService<Notifier>();
        int Sent() => _app.Arr.Requests.Count(r => r.Url.StartsWith("https://hooks.example"));
        async Task Until(Func<bool> done)
        {
            for (var i = 0; i < 2000 && !done(); i++) { _clock.Advance(TimeSpan.FromSeconds(5)); await Task.Delay(1); }
            Assert.True(done());
        }
        string? LastError() => JsonNode.Parse(_http.GetStringAsync("/api/notifications/targets").Result)!.AsArray()
            .Single(t => t!["id"]!.GetValue<string>() == hook)!["last_error"]?.GetValue<string>();

        // fail, fail, succeed: one message, no error left
        _answers.Enqueue(HttpStatusCode.BadGateway);
        _answers.Enqueue(HttpStatusCode.BadGateway);
        notifier.Raise(Message());
        await Until(() => Sent() == 3);
        Assert.All(_app.Arr.Requests, r => Assert.Equal("https://hooks.example/in", r.Url));
        await Until(() => notifier.Recent.Count(r => r.Ok) == 1);
        Assert.Null(LastError());

        // four failures: given up, the error kept on the target
        for (var i = 0; i < 4; i++) _answers.Enqueue(HttpStatusCode.InternalServerError);
        notifier.Raise(Message());
        await Until(() => Sent() == 7);
        await Until(() => LastError() is not null);
        Assert.Equal("Webhook returned a server error (500).", LastError());
        _clock.Advance(TimeSpan.FromHours(1));
        await Task.Delay(50);
        Assert.Equal(7, Sent()); // no fifth try, and no notification about the failure
    }

    [Fact] // NOTIFY-10
    public async Task Quiet_hours_hold_all_but_errors_and_send_one_summary_when_they_end()
    {
        // the fake clock's local zone is UTC and it is 10:00
        var t = await Add(new { name = "Quiet", kind = "webhook", url = "https://hooks.example/in", quiet_start = "09:30:00", quiet_end = "11:00:00" });
        Assert.Equal("09:30:00", t["quiet_start"]!.GetValue<string>());
        using (var bad = await _http.PostAsJsonAsync("/api/notifications/targets", new { name = "Half", kind = "webhook", url = "https://hooks.example/in", quiet_start = "09:30:00" }))
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var notifier = _app.Services.GetRequiredService<Notifier>();
        List<JsonNode> Sent() => [.. _app.Arr.Requests.Select(r => JsonNode.Parse(r.Body!)!)];

        notifier.Raise(Message(NotifyLevel.Warning) with { Title = "First" });
        notifier.Raise(Message(NotifyLevel.Info) with { Title = "Second" });
        notifier.Raise(Message(NotifyLevel.Error) with { Title = "Urgent" });
        for (var i = 0; i < 100 && Sent().Count == 0; i++) await Task.Delay(10);
        await Task.Delay(100);
        Assert.Equal("Urgent", Assert.Single(Sent())["title"]!.GetValue<string>());

        for (var i = 0; i < 70 && Sent().Count < 2; i++) { _clock.Advance(TimeSpan.FromMinutes(1)); await Task.Delay(20); }
        var summary = Sent()[1];
        Assert.Equal(("quiet_summary", "warning", "2 notifications during quiet hours"),
            (summary["event"]!.GetValue<string>(), summary["level"]!.GetValue<string>(), summary["title"]!.GetValue<string>()));
        Assert.Equal(["10:00 First", "10:00 Second"], summary["body"]!.GetValue<string>().Split('\n').Order());
        Assert.True(_clock.GetUtcNow() >= new DateTimeOffset(2026, 12, 16, 11, 0, 0, TimeSpan.Zero));

        // a window across midnight
        var night = new NotificationTarget { QuietStart = new(22, 0), QuietEnd = new(7, 0) };
        Assert.Equal(TimeSpan.FromHours(8), night.QuietLeft(new DateTime(2026, 12, 16, 23, 0, 0)));
        Assert.Equal(TimeSpan.FromHours(1), night.QuietLeft(new DateTime(2026, 12, 16, 6, 0, 0)));
        Assert.Null(night.QuietLeft(new DateTime(2026, 12, 16, 7, 0, 0)));
    }
}
