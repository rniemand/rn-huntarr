using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>SUM-01/02: a few numbers for another dashboard, with a key that opens nothing else.</summary>
public sealed class SummaryTests
{
    [Fact]
    public async Task The_key_opens_the_summary_and_nothing_else_until_it_is_replaced()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = new TestApp(clock: clock);
        app.Arr.Respond = (path, _) => Task.FromResult(app.Arr.Requests[^1].Url.StartsWith("http://away") ? Status(HttpStatusCode.ServiceUnavailable)
            : path.StartsWith("wanted/missing") ? Json("""{"totalRecords": 12}""") : path.StartsWith("queue?") ? Json("""{"totalRecords": 3}""") : Status(HttpStatusCode.NotFound));
        var (admin, outside) = (app.Api(), app.Api(signIn: false));
        async Task Add(string name, string url) => (await admin.PostAsJsonAsync($"/api/apps/{name}/instances", new { name = "Secret name", api_url = url, api_key = "0123456789abcdef0123456789abcdef" })).EnsureSuccessStatusCode();
        await Add("sonarr", "http://sonarr:1");
        await Add("radarr", "http://away:1");
        async Task<(HttpStatusCode Status, string Body)> Read(string? key, string path = "/api/summary")
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, path);
            if (key is not null) req.Headers.Add("X-Api-Key", key);
            using var res = await outside.SendAsync(req);
            return (res.StatusCode, await res.Content.ReadAsStringAsync());
        }
        async Task<string> Make() => (string)(await (await admin.PostAsync("/api/summary-key", null)).Content.ReadFromJsonAsync<JsonNode>())!["key"]!;

        foreach (var none in new[] { null, "", "x" }) Assert.Equal(HttpStatusCode.Unauthorized, (await Read(none)).Status); // there is no key
        var key = await Make();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Read(null)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Read(null, $"/api/summary?key={key}")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Read(key, "/api/stats")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Read(key, "/api/summary-key")).Status);

        var (status, body) = await Read(key);
        Assert.Equal(HttpStatusCode.OK, status);
        var summary = JsonNode.Parse(body)!;
        Assert.Equal((12, 3, 1, false), ((int)summary["missing"]!, (int)summary["queue"]!, (int)summary["offline"]!, (bool)summary["healthy"]!));
        Assert.Equal((true, 12), ((bool)summary["apps"]!["sonarr"]!["online"]!, (int)summary["apps"]!["sonarr"]!["missing"]!));
        Assert.Equal((false, null), ((bool)summary["apps"]!["radarr"]!["online"]!, (int?)summary["apps"]!["radarr"]!["missing"]));
        Assert.DoesNotContain("Secret name", body);
        Assert.DoesNotContain("http", body);

        var asked = app.Arr.Requests.Count;
        await Read(key);
        Assert.Equal(asked, app.Arr.Requests.Count); // kept for a minute
        clock.Advance(TimeSpan.FromMinutes(1));
        await Read(key);
        Assert.True(app.Arr.Requests.Count > asked);

        Assert.DoesNotContain(key, await admin.GetStringAsync("/api/summary-key"));
        (await admin.PutAsJsonAsync("/api/settings/general", new { debug_mode = false })).EnsureSuccessStatusCode(); // a save keeps it
        Assert.Equal(HttpStatusCode.OK, (await Read(key)).Status);
        var next = await Make();
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.OK), ((await Read(key)).Status, (await Read(next)).Status));
        (await admin.DeleteAsync("/api/summary-key")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Read(next)).Status);
    }
}
