using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Cast;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>A Chromecast on this computer: the real protocol over a real connection, and it "plays" what it is told.</summary>
internal sealed class FakeTv : IDisposable
{
    private static readonly X509Certificate2 Certificate = Make();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentDictionary<SslStream, SemaphoreSlim> _senders = new();
    public readonly ConcurrentQueue<JsonObject> Heard = new();
    public string Address => _listener.LocalEndpoint.ToString()!;
    public string? App; // what runs on it
    public string Url = "", State = "IDLE";
    public int Media;
    public double At, Volume = 0.4;
    /// <summary>What a LOAD of an address comes to; null: it plays.</summary>
    public Func<string, string?> Refuses = _ => null;

    public FakeTv()
    {
        _listener.Start();
        _ = Task.Run(async () => { try { while (true) _ = Serve(await _listener.AcceptTcpClientAsync()); } catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { } });
    }

    private static X509Certificate2 Make()
    {
        using var key = RSA.Create(2048);
        using var made = new CertificateRequest("CN=tv", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null); // Windows wants its key from a file
    }

    private async Task Serve(TcpClient tcp)
    {
        using var stream = new SslStream(tcp.GetStream());
        try
        {
            await stream.AuthenticateAsServerAsync(Certificate);
            _senders[stream] = new(1, 1);
            var length = new byte[4];
            while (true)
            {
                await stream.ReadExactlyAsync(length);
                var body = new byte[length[0] << 24 | length[1] << 16 | length[2] << 8 | length[3]];
                await stream.ReadExactlyAsync(body);
                var m = CastMessage.Decode(body)!;
                var said = JsonNode.Parse(m.Payload)!.AsObject();
                if ((string?)said["type"] is "PING" or "CONNECT") continue;
                if ((string?)said["type"] != "GET_STATUS") Heard.Enqueue(said);
                if ((string?)said["type"] == "LOAD") // as a real one: first that it begins, then what came of it
                    await Send(stream, m.Channel, new() { ["type"] = "MEDIA_STATUS", ["requestId"] = (int)said["requestId"]!, ["status"] = new JsonArray(new JsonObject {
                        ["mediaSessionId"] = Media + 1, ["playerState"] = "IDLE", ["currentTime"] = 0, ["media"] = said["media"]!.DeepClone() }) });
                if (Answer(m.Channel, said) is { } answer)
                {
                    answer["requestId"] = (int)said["requestId"]!;
                    await Send(stream, m.Channel, answer);
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or System.Security.Authentication.AuthenticationException) { }
        finally { _senders.TryRemove(stream, out _); tcp.Dispose(); }
    }

    private JsonObject? Answer(string channel, JsonObject said)
    {
        if (channel == CastLink.Discovery) return new() { ["type"] = "DEVICE_INFO", ["deviceId"] = "tv-1", ["friendlyName"] = "Lounge", ["deviceModel"] = "Fake" };
        if (channel == CastLink.Receiver)
        {
            if ((string?)said["type"] == "LAUNCH") App = (string)said["appId"]!;
            if ((string?)said["type"] == "STOP") App = null;
            if ((double?)said["volume"]?["level"] is { } level) Volume = level;
            return Receiver();
        }
        switch ((string?)said["type"])
        {
            case "LOAD":
                var url = (string)said["media"]!["contentId"]!;
                if (Refuses(url) is { } why)
                {
                    (Url, At) = (url, 0);
                    Media++;
                    _ = Ends("ERROR");
                    return new() { ["type"] = why };
                }
                (Url, State, At) = (url, (bool)said["autoplay"]! ? "PLAYING" : "PAUSED", (double)said["currentTime"]!);
                Media++;
                break;
            case "PAUSE": State = "PAUSED"; break;
            case "PLAY": State = "PLAYING"; break;
            case "SEEK": At = (double)said["currentTime"]!; break;
        }
        return Status();
    }

    private JsonObject Receiver() => new() { ["type"] = "RECEIVER_STATUS", ["status"] = new JsonObject {
        ["applications"] = App is null ? null : new JsonArray(new JsonObject { ["appId"] = App, ["displayName"] = App == Caster.Player ? "Default Media Receiver" : App, ["sessionId"] = $"s-{App}", ["transportId"] = $"t-{App}" }),
        ["volume"] = new JsonObject { ["level"] = Volume, ["muted"] = false, ["controlType"] = "attenuation" } } };

    private JsonObject Status(string? idle = null) => new() { ["type"] = "MEDIA_STATUS", ["status"] = Url.Length == 0 ? new JsonArray() : new JsonArray(new JsonObject {
        ["mediaSessionId"] = Media, ["playerState"] = idle is null ? State : "IDLE", ["idleReason"] = idle, ["currentTime"] = At, ["media"] = new JsonObject { ["contentId"] = Url, ["duration"] = 200 } }) };

    /// <summary>By itself: what plays is over, for a reason.</summary>
    public Task Ends(string why) => Tell(CastLink.Media, Status(why));
    /// <summary>With its own remote, or by another app.</summary>
    public Task Runs(string? app) { App = app; return Tell(CastLink.Receiver, Receiver()); }
    private Task Tell(string channel, JsonObject what) => Task.WhenAll(_senders.Keys.Select(s => Send(s, channel, what)));

    private async Task Send(SslStream to, string channel, JsonObject what)
    {
        if (!_senders.TryGetValue(to, out var one)) return;
        await one.WaitAsync();
        try { await to.WriteAsync(new CastMessage("receiver-0", "*", channel, what.ToJsonString()).Encode()); }
        finally { one.Release(); }
    }

    /// <summary>The connections break; it goes on playing.</summary>
    public void Cut() { foreach (var s in _senders.Keys) s.Dispose(); }
    public void Dispose() { _listener.Dispose(); Cut(); }
}

/// <summary>CAST-01..07: Chromecasts.</summary>
public sealed class CastTests : IDisposable
{
    private sealed class Nobody(FakeTv tv) : ICastFinder
    {
        public Task<List<CastDevice>> Find(CancellationToken ct) => Task.FromResult(new List<CastDevice>());
        public int Asked;
        public Task<List<IPEndPoint>> Listening(IEnumerable<IPAddress> at, CancellationToken ct) { Asked = at.Count(); return Task.FromResult(new List<IPEndPoint> { IPEndPoint.Parse(tv.Address), new(IPAddress.Loopback, 1) }); }
    }

    private readonly FakeTv _tv = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("rnh-cast").FullName;
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private readonly Nobody _network;

    public CastTests()
    {
        _network = new(_tv);
        _app = new(s => s.AddSingleton<ICastFinder>(_network));
        _http = _app.Api();
        foreach (var n in new[] { 1, 2, 3 }) File.WriteAllText(Path.Combine(_dir, $"{n}.mp3"), $"song {n}");
        _app.Arr.Respond = (path, _) => Task.FromResult(new HttpResponseMessage(path == "trackfile/9" ? HttpStatusCode.NotFound : HttpStatusCode.OK)
            { Content = JsonContent.Create(new { id = 1, path = Path.Combine(_dir, $"{path.Split('/')[^1]}.mp3") }) });
        Set(_tv.Address);
    }

    private void Set(string addresses, string ids = "")
    {
        using var db = _app.Services.CreateScope();
        db.ServiceProvider.GetRequiredService<HuntarrDb>().GeneralSettings.ExecuteUpdate(s => s.SetProperty(g => g.CastDevices, addresses).SetProperty(g => g.CastIds, ids));
    }
    private (string, string) Kept()
    {
        using var db = _app.Services.CreateScope();
        var s = db.ServiceProvider.GetRequiredService<HuntarrDb>().GeneralSettings.AsNoTracking().Single();
        return (s.CastDevices, s.CastIds);
    }

    public void Dispose()
    {
        _app.Dispose();
        _tv.Dispose();
        Directory.Delete(_dir, true);
    }

    private static object Song(Guid id, int n) => new { key = $"k{n}", instance_id = id, track_file_id = n, track_id = n, title = $"Song {n}", artist = "A", album = "B" };
    private Task<HttpResponseMessage> Start(Guid id, int[] songs, bool over = false, string repeat = "off") =>
        _http.PostAsJsonAsync("/api/cast", new { device = "tv-1", songs = songs.Select(n => Song(id, n)), repeat, position = 5, over });
    private async Task<JsonNode?> Now() => (await _http.GetFromJsonAsync<JsonArray>("/api/cast"))!.LastOrDefault();
    private async Task<JsonNode> Until(Func<JsonNode, bool> so)
    {
        for (var i = 0; i < 200; i++, await Task.Delay(50)) if (await Now() is { } now && so(now)) return now;
        throw new TimeoutException($"Still: {await Now()}");
    }
    private async Task<Guid> Lidarr()
    {
        var res = await _http.PostAsJsonAsync("/api/apps/lidarr/instances", new { api_url = "http://lidarr:8686", api_key = "0123456789abcdef0123456789abcdef" });
        return Guid.Parse((string)(await res.Content.ReadFromJsonAsync<JsonNode>())!["id"]!);
    }

    [Fact] // CAST-02
    public async Task Devices_in_the_settings_are_asked_for_their_name()
    {
        var found = (await _http.GetFromJsonAsync<JsonNode>("/api/cast/devices"))!["devices"];
        Assert.Equal(("tv-1", "Lounge", "Fake"), ((string)found![0]!["id"]!, (string)found[0]!["name"]!, (string)found[0]!["model"]!));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsJsonAsync("/api/cast", new { device = "127.0.0.1:1", songs = new[] { Song(Guid.NewGuid(), 1) } })).StatusCode); // only one that was found
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/cast", new { device = "tv-1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _app.Api(signIn: false).GetAsync("/api/cast/devices")).StatusCode);
    }

    [Fact] // CAST-08
    public async Task The_home_network_is_searched_and_the_picked_ones_are_saved()
    {
        Set("192.168.1.7");
        var res = await (await _http.PostAsJsonAsync("/api/cast/find", new { near = "192.168.5.20" })).Content.ReadFromJsonAsync<JsonNode>();
        Assert.Equal(("192.168.4.1 – 192.168.5.254", 510), ((string)res!["networks"]![0]!, _network.Asked));
        var tv = Assert.Single(res["devices"]!.AsArray())!; // the other one that listens is no Chromecast
        Assert.Equal((_tv.Address, "Lounge", false), ((string)tv["address"]!, (string)tv["name"]!, (bool)tv["saved"]!));
        Assert.Contains("192.168.0.1 – 192.168.1.254", (await (await _http.PostAsJsonAsync("/api/cast/find", new { })).Content.ReadFromJsonAsync<JsonNode>())!["networks"]!.AsArray().Select(n => (string)n!));
        foreach (var near in new[] { "8.8.8.8", "the lounge", "" }) Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/cast/find", new { near })).StatusCode);

        var pick = new { add = new[] { new { address = _tv.Address, id = "tv-1" } }, remove = new[] { "192.168.1.7" } };
        Assert.Equal(_tv.Address, (string)(await (await _http.PutAsJsonAsync("/api/cast/saved", pick)).Content.ReadFromJsonAsync<JsonNode>())!["cast_devices"]!);
        Assert.Equal((_tv.Address, $"{_tv.Address}=tv-1"), Kept());
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync("/api/cast/saved", new { add = new[] { new { address = "x", id = "1" } }, remove = Array.Empty<string>() })).StatusCode);
        Assert.DoesNotContain("POST /api/cast/find", UserAccess.OpenToUsers);
    }

    [Fact] // CAST-09
    public async Task A_device_that_got_another_address_is_found_again()
    {
        Set("127.0.0.1", "127.0.0.1:8009=tv-1");
        var there = await _http.GetFromJsonAsync<JsonNode>("/api/cast/devices");
        Assert.Equal(("tv-1", 0), ((string)there!["devices"]![0]!["id"]!, there["silent"]!.AsArray().Count));
        Assert.Equal((_tv.Address, $"{_tv.Address}=tv-1"), Kept());

        Set("127.0.0.1", "127.0.0.1:8009=tv-2"); // another one, which isn't there
        there = await _http.GetFromJsonAsync<JsonNode>("/api/cast/devices?again=true");
        Assert.Equal((0, "127.0.0.1"), (there!["devices"]!.AsArray().Count, (string)there["silent"]![0]!));
        Assert.Equal(("127.0.0.1", "127.0.0.1:8009=tv-2"), Kept());
    }

    [Fact] // CAST-09, REQ-11
    public async Task Saving_the_settings_keeps_what_they_dont_show()
    {
        Set(_tv.Address, $"{_tv.Address}=tv-1");
        using (var db = _app.Services.CreateScope()) db.ServiceProvider.GetRequiredService<HuntarrDb>().GeneralSettings.ExecuteUpdate(s => s.SetProperty(g => g.PushKey, "the key"));
        var all = await _http.GetFromJsonAsync<JsonObject>("/api/settings/general");
        Assert.False(all!.ContainsKey("push_key") || all.ContainsKey("cast_ids"));
        (await _http.PutAsJsonAsync("/api/settings/general", all)).EnsureSuccessStatusCode();
        Assert.Equal((_tv.Address, $"{_tv.Address}=tv-1"), Kept());
        using var after = _app.Services.CreateScope();
        Assert.Equal("the key", after.ServiceProvider.GetRequiredService<HuntarrDb>().GeneralSettings.AsNoTracking().Single().PushKey);
    }

    [Fact] // CAST-08
    public void Only_home_networks_are_searched() => Assert.Equal(["192.168.0.0", "10.1.2.0", "172.20.0.0"], CastDevices.Networks(
        new[] { "192.168.1.68", "192.168.0.74", "142.59.83.29", "127.0.0.1", "::1", "::ffff:10.1.3.4", "172.20.1.1", "192.168.9.1" }.Select(IPAddress.Parse)).Select(n => n.ToString()));

    [Fact] // PLAY-45, PLAY-29
    public async Task The_queue_plays_on_a_speaker_without_the_page()
    {
        var id = await Lidarr();
        Assert.Equal(HttpStatusCode.OK, (await Start(id, [1, 2, 3])).StatusCode);
        var now = await Until(n => (string)n["state"]! == "playing");
        Assert.Equal(("k1", 0.4, "Lounge", 200d), ((string)now["song"]!["key"]!, (double)now["volume"]!, (string)now["device"]!, (double)now["duration"]!));
        Assert.True((double)now["position"]! >= 5);
        Assert.Equal("song 1", await _app.Api(signIn: false).GetStringAsync(new Uri(_tv.Url).PathAndQuery));

        await _tv.Ends("FINISHED");
        await Until(n => (string)n["song"]!["key"]! == "k2" && (string)n["state"]! == "playing");

        var cast = (string)now["id"]!;
        async Task<JsonNode> Do(string what, double value = 0) => (await (await _http.PostAsJsonAsync($"/api/cast/{cast}/{what}", new { value })).Content.ReadFromJsonAsync<JsonNode>())!;
        Assert.Equal("paused", (string)(await Do("pause"))["state"]!);
        Assert.InRange((double)(await Do("seek", 90))["position"]!, 90, 95);
        Assert.Equal("playing", (string)(await Do("play"))["state"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsJsonAsync($"/api/cast/{cast}/explode", new { value = 0 })).StatusCode);

        // the queue changed: the same song goes on, another one starts
        var loads = _tv.Heard.Count(h => (string?)h["type"] == "LOAD");
        await _http.PutAsJsonAsync($"/api/cast/{cast}", new { songs = new[] { Song(id, 2), Song(id, 1) } });
        Assert.Equal(loads, _tv.Heard.Count(h => (string?)h["type"] == "LOAD"));
        await _http.PutAsJsonAsync($"/api/cast/{cast}", new { songs = new[] { Song(id, 1) } });
        await Until(n => (string)n["song"]!["key"]! == "k1" && (string)n["state"]! == "playing");
        await _tv.Ends("FINISHED");
        Assert.Equal("finished", (string)(await Until(n => (string)n["state"]! == "ended"))["over"]!);
        for (var i = 0; _tv.App is not null && i < 100; i++) await Task.Delay(20); // it is told right after
        Assert.Null(_tv.App);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsJsonAsync($"/api/cast/{cast}/play", new { value = 0 })).StatusCode);
    }

    [Fact] // CAST-04
    public async Task It_asks_before_it_takes_a_tv_that_is_used_and_notices_when_it_is_taken()
    {
        var id = await Lidarr();
        await _tv.Runs("YouTube");
        var res = await Start(id, [1]);
        Assert.Equal((HttpStatusCode.Conflict, "YouTube"), (res.StatusCode, (string)(await res.Content.ReadFromJsonAsync<JsonNode>())!["busy"]!));
        Assert.Equal("YouTube", _tv.App);
        Assert.Equal(HttpStatusCode.OK, (await Start(id, [1], over: true)).StatusCode);
        await Until(n => (string)n["state"]! == "playing");
        await _tv.Runs("YouTube");
        Assert.Equal("stopped", (string)(await Until(n => (string)n["state"]! == "ended"))["over"]!);
        Assert.Equal("YouTube", _tv.App); // not stopped by us
    }

    [Fact] // CAST-05
    public async Task It_says_when_the_tv_cant_reach_it_and_skips_what_it_cant_play()
    {
        var id = await Lidarr();
        _tv.Refuses = _ => "LOAD_FAILED";
        await Start(id, [1, 2]);
        Assert.Contains("can't reach RnHuntarr at http://", (string)(await Until(n => (string)n["state"]! == "ended"))["error"]!);

        var http = _app.Api(signIn: false);
        var tries = 0;
        _tv.Refuses = url => { http.GetAsync(new Uri(url).PathAndQuery).GetAwaiter().GetResult(); return tries++ == 0 ? "LOAD_FAILED" : null; };
        await Start(id, [1, 9, 3]); // one the TV doesn't take, and one that is gone
        await Until(n => (string?)n["song"]?["key"] == "k3" && (string)n["state"]! == "playing");
    }

    [Fact] // CAST-07
    public async Task A_lost_connection_is_made_again()
    {
        var id = await Lidarr();
        await Start(id, [1]);
        var now = await Until(n => (string)n["state"]! == "playing");
        _tv.Cut();
        for (var i = 0; ; i++, await Task.Delay(100))
        {
            var res = await _http.PostAsJsonAsync($"/api/cast/{now["id"]}/pause", new { value = 0 });
            if ((string)(await res.Content.ReadFromJsonAsync<JsonNode>())!["state"]! == "paused") break;
            Assert.True(i < 100);
        }
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync($"/api/cast/{now["id"]}/stop", new { value = 0 })).StatusCode);
        Assert.Null(_tv.App);
    }

    [Fact] // CAST-06
    public async Task Everyone_has_their_own()
    {
        var id = await Lidarr();
        await Start(id, [1]);
        var now = await Until(n => (string)n["state"]! == "playing");
        var caster = _app.Services.GetRequiredService<Caster>();
        Assert.Empty(caster.Of(new(12345)));
        Assert.Null((await caster.Control(new(12345), Guid.Parse((string)now["id"]!), "stop", 0)).Cast);
    }

    [Fact]
    public void Messages_survive_the_way()
    {
        var m = new CastMessage("me", "you", "urn:x", $$"""{"a":"{{new string('é', 200)}}"}""");
        var sent = m.Encode();
        Assert.Equal(sent.Length - 4, sent[2] << 8 | sent[3]);
        Assert.Equal(m, CastMessage.Decode(sent.AsSpan(4)));
        Assert.Null(CastMessage.Decode(sent.AsSpan(4, 60)));
        Assert.Null(CastMessage.Decode([0x12, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01]));
    }

    [Fact] // CAST-02
    public void An_answer_on_the_network_names_each_device_and_its_port()
    {
        byte[] Text(string s) => [(byte)s.Length, .. System.Text.Encoding.UTF8.GetBytes(s)];
        byte[] packet = [0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 2,
            .. Text("_googlecast"), .. Text("_tcp"), .. Text("local"), 0, 0, 12, 0, 1, 0, 0, 0, 120, 0, 5, .. Text("G-1"), 0xC0, 12]; // PTR; the name at 12
        packet[45] = 6; // the PTR's length: 4 + 2
        var name = packet.Length - 6;
        packet = [.. packet, 0xC0, (byte)name, 0, 33, 0, 1, 0, 0, 0, 120, 0, 7, 0, 0, 0, 0, 0x7D, 0xBB, 0,
            0xC0, (byte)name, 0, 16, 0, 1, 0, 0, 0, 120, 0, 24, .. Text("id=ab"), .. Text("fn=Kitchen"), .. Text("md=Hub")];
        var d = Assert.Single(MdnsFinder.Read(packet, IPAddress.Parse("10.0.0.9")));
        Assert.Equal(("ab", "Kitchen", "Hub", "10.0.0.9:32187"), (d.Id, d.Name, d.Model, d.At.ToString()));
        Assert.Empty(MdnsFinder.Read(packet[..60], IPAddress.Loopback));
        Assert.Empty(MdnsFinder.Read([1, 2, 3], IPAddress.Loopback));
    }

    [Theory] // CAST-02, 05
    [InlineData("cast_devices", "192.168.1.20, 192.168.1.21:32187", true)]
    [InlineData("cast_devices", "the tv", false)]
    [InlineData("cast_url", "http://10.0.0.2:9705", true)]
    [InlineData("cast_url", "10.0.0.2", false)]
    public async Task Settings_are_checked(string key, string value, bool fine)
    {
        var all = (await _http.GetFromJsonAsync<JsonObject>("/api/settings/general"))!;
        all[key] = value;
        Assert.Equal(fine ? HttpStatusCode.OK : HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync("/api/settings/general", all)).StatusCode);
    }
}
