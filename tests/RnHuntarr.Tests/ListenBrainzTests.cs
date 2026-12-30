using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>PLAY-54: what an account plays goes to its ListenBrainz.</summary>
public sealed class ListenBrainzTests
{
    [Fact]
    public async Task Plays_are_sent_for_who_connected_and_tried_again_while_it_is_away()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        await using var app = new TestApp(clock: clock);
        var answer = HttpStatusCode.ServiceUnavailable;
        app.Arr.Respond = (path, _) => Task.FromResult(path.Contains("validate-token") ? Json(app.Arr.Requests[^1].Headers.GetValueOrDefault("Authorization") == "Token good" ? """{"valid": true, "user_name": "ann"}""" : """{"valid": false}""")
            : path.Contains("submit-listens") ? Json("{}", answer) : Status(HttpStatusCode.NotFound));
        var api = app.Api();
        using var made = await api.PostAsJsonAsync("/api/apps/lidarr/instances", new { api_url = "http://lidarr:1", api_key = "0123456789abcdef0123456789abcdef" });
        var id = (await made.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.Songs.Add(new() { InstanceId = id, TrackId = 1, ArtistId = 1, AlbumId = 1, Title = "Roads", Artist = "Portishead", Album = "Dummy", DurationMs = 300_000 });
            await db.SaveChangesAsync();
        }
        List<FakeArr.Request> Sent() => [.. app.Arr.Requests.Where(r => r.Url.EndsWith("submit-listens"))];
        async Task Until(Func<bool> met) { for (var i = 0; i < 400 && !met(); i++) await Task.Delay(10); Assert.True(met()); }
        async Task Play() { using var r = await api.PostAsync($"/api/instances/{id}/plays/1", null); r.EnsureSuccessStatusCode(); }
        async Task<HttpStatusCode> Connect(string token) { using var r = await api.PutAsJsonAsync("/api/user/listenbrainz", new { token }); return r.StatusCode; }

        await Play(); // not connected
        Assert.Equal(HttpStatusCode.BadRequest, await Connect("bad"));
        Assert.Equal(HttpStatusCode.BadRequest, await Connect("a b"));
        Assert.Equal(HttpStatusCode.OK, await Connect("good"));
        Assert.DoesNotContain("good", await api.GetStringAsync("/api/user/listenbrainz"));

        await Play();
        await Until(() => Sent().Count == 1);
        answer = HttpStatusCode.OK;
        await Task.Delay(50); // its wait has begun
        clock.Advance(TimeSpan.FromMinutes(1));
        await Until(() => Sent().Count == 2);
        var listen = JsonNode.Parse(Sent()[1].Body!)!;
        Assert.Equal("single", listen["listen_type"]!.GetValue<string>());
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 11, 59, 30, TimeSpan.Zero).ToUnixTimeSeconds(), listen["payload"]![0]!["listened_at"]!.GetValue<long>()); // when it began
        var track = listen["payload"]![0]!["track_metadata"]!;
        Assert.Equal(("Portishead", "Roads", "Dummy"), (track["artist_name"]!.GetValue<string>(), track["track_name"]!.GetValue<string>(), track["release_name"]!.GetValue<string>()));

        answer = HttpStatusCode.Unauthorized;
        await Play();
        var listens = app.Services.GetRequiredService<ListenBrainzPlays>();
        await Until(() => listens.Problem(User.FirstId) is not null);
        Assert.Equal(3, Sent().Count); // not tried again

        using (var gone = await api.DeleteAsync("/api/user/listenbrainz")) Assert.Equal(HttpStatusCode.NoContent, gone.StatusCode);
        await Play();
        await Task.Delay(100);
        Assert.Equal(3, Sent().Count);
        Assert.False((await api.GetFromJsonAsync<JsonNode>("/api/user/listenbrainz"))!["connected"]!.GetValue<bool>());
    }

    [Fact]
    public async Task What_was_not_sent_yet_is_sent_after_a_restart()
    {
        string dir;
        await using (var app = new TestApp { KeepConfigDir = true })
        {
            dir = app.ConfigDir;
            app.Arr.Respond = (path, _) => Task.FromResult(path.Contains("validate-token") ? Json("""{"valid": true, "user_name": "me"}""") : Status(HttpStatusCode.ServiceUnavailable));
            var api = app.Api();
            using var made = await api.PostAsJsonAsync("/api/apps/lidarr/instances", new { api_url = "http://lidarr:1", api_key = "0123456789abcdef0123456789abcdef" });
            var id = (await made.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
                for (var i = 1; i <= 2; i++) db.Songs.Add(new() { InstanceId = id, TrackId = i, ArtistId = 1, AlbumId = 1, Title = $"Song {i}", Artist = "Portishead", Album = "Dummy", DurationMs = 300_000 });
                await db.SaveChangesAsync();
            }
            using (var connected = await api.PutAsJsonAsync("/api/user/listenbrainz", new { token = "good" })) connected.EnsureSuccessStatusCode();
            for (var i = 1; i <= 2; i++) { using var played = await api.PostAsync($"/api/instances/{id}/plays/{i}", null); played.EnsureSuccessStatusCode(); }
        }
        await using var again = new TestApp(configDir: dir);
        var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
        again.Arr.Respond = (path, _) => { if (path.Contains("submit-listens")) sent.Enqueue(again.Arr.Requests[^1].Body!); return Task.FromResult(Json("{}")); };
        _ = again.Services;
        int Waiting() { using var scope = again.Services.CreateScope(); return scope.ServiceProvider.GetRequiredService<HuntarrDb>().WaitingListens.Count(); }
        for (var i = 0; i < 400 && Waiting() > 0; i++) await Task.Delay(10);
        Assert.Equal(0, Waiting());
        Assert.Equal(["Song 1", "Song 2"], sent.Select(s => (string)JsonNode.Parse(s)!["payload"]![0]!["track_metadata"]!["track_name"]!));
    }
}
