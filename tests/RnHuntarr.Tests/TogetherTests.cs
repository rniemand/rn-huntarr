using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>WATCH-45</summary>
public sealed class TogetherTests
{
    private static readonly Guid I = Guid.NewGuid();

    [Fact]
    public void The_clock_runs_while_nobody_paused_and_nobody_loads()
    {
        var clock = new FakeTimeProvider();
        var rooms = new Together(clock);
        var room = rooms.Start(new("radarr", I, 1, "Dune"), 100, false)!;
        void Pass(double seconds) => clock.Advance(TimeSpan.FromSeconds(seconds));
        (bool, double) Now() { var s = room.Now(); return (s.Running, s.Position); }
        Pass(5);
        Assert.Equal((false, 100), Now()); // nobody is there
        var (anna, ben) = (room.Join("anna")!.Value, room.Join("ben")!.Value);
        room.Change(anna, I, 1, null, null, false);
        Pass(5);
        Assert.Equal((false, 100), Now()); // ben loads
        room.Change(ben, I, 1, null, null, false);
        Pass(5);
        Assert.Equal((true, 105), Now());
        room.Change(ben, I, 1, true, null, null);
        Pass(5);
        Assert.Equal((false, 105), Now());
        room.Change(anna, I, 1, false, 300, null); // not only who paused it goes on
        Pass(1);
        Assert.Equal((true, 301), Now());

        room.Change(ben, I, 1, null, null, true);
        var version = room.Now().Version;
        Pass(31); // long enough
        Assert.Equal((true, 301), Now());
        Assert.NotEqual(version, room.Now().Version); // so the players hear of it

        room.Move(new("sonarr", I, 2, "Next"), 0);
        room.Move(new("sonarr", I, 2, "Next"), 50); // the other player, at the same end
        room.Change(anna, I, 1, true, 900, false); // about the last one
        Assert.Equal((false, 0), Now());
        Assert.All(room.Now().Members, m => Assert.True(m.Waiting));

        room.Leave(anna);
        Assert.Single(rooms.Open());
        room.Leave(ben);
        Assert.Empty(rooms.Open());
        Pass(599);
        Assert.NotNull(rooms.Find(room.Code));
        Pass(2);
        Assert.Null(rooms.Find(room.Code));
    }

    [Fact]
    public async Task Players_hear_what_the_others_do()
    {
        await using var app = new TestApp();
        app.Arr.Respond = (_, _) => Task.FromResult(Json("[]"));
        var admin = app.Api();
        using var made = await admin.PostAsJsonAsync("/api/apps/radarr/instances", new { api_url = "http://radarr:1", api_key = "0123456789abcdef0123456789abcdef" });
        var radarr = (await made.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            foreach (var name in new[] { "anna", "kid" })
                db.Users.Add(new() { Username = name, Role = UserRole.User, MaxAge = name == "kid" ? 10 : null, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        async Task<HttpClient> SignIn(string username)
        {
            var client = app.Api(signIn: false);
            (await client.PostAsJsonAsync("/api/auth/login", new { username, password = TestApp.Password })).EnsureSuccessStatusCode();
            return client;
        }
        var (anna, kid) = (await SignIn("anna"), await SignIn("kid"));
        var start = new { instance_id = radarr, item_id = 1, position = 100, paused = true };
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/watch-together", start)).StatusCode); // it isn't playing here
        app.Services.GetRequiredService<WatchSessions>().Opened(User.FirstId, radarr, 1, "Dune");
        using var started = await admin.PostAsJsonAsync("/api/watch-together", start);
        var code = (string)(await started.Content.ReadFromJsonAsync<JsonNode>())!["code"]!;

        async Task<(StreamReader, HttpResponseMessage)> Listen(HttpClient client)
        {
            var res = await client.GetAsync($"/api/watch-together/{code}/events", HttpCompletionOption.ResponseHeadersRead);
            res.EnsureSuccessStatusCode();
            return (new(await res.Content.ReadAsStreamAsync()), res);
        }
        async Task<JsonNode> Until(StreamReader from, Func<JsonNode, bool> what)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (true)
                if ((await from.ReadLineAsync(limit.Token))?.Split("data: ") is ["", var json] && JsonNode.Parse(json)! is var e && what(e["state"]!)) return e;
        }
        var (hers, annas) = await Listen(anna);
        var (mine, _) = await Listen(admin);
        var me = (Guid)(await Until(mine, s => s["members"]!.AsArray().Count == 2))["member"]!;
        await Until(hers, s => (string?)s["title"] == "Dune" && (string?)s["app"] == "radarr" && (bool)s["paused"]!);
        (await admin.PostAsJsonAsync($"/api/watch-together/{code}", new { member = me, instance_id = radarr, item_id = 1, position = 200, paused = false })).EnsureSuccessStatusCode();
        await Until(hers, s => (double)s["position"]! == 200 && !(bool)s["paused"]! && !(bool)s["running"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync($"/api/watch-together/{code}", new { member = Guid.NewGuid(), instance_id = radarr, item_id = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/watch-together/nothing/events")).StatusCode);

        Assert.Single(JsonNode.Parse(await anna.GetStringAsync("/api/watch-together"))!.AsArray());
        Assert.Empty(JsonNode.Parse(await kid.GetStringAsync("/api/watch-together"))!.AsArray());
        annas.Dispose(); // she closes the player
        await Until(mine, s => s["members"]!.AsArray().Count == 1);
    }
}
