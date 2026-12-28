using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using RnHuntarr.Notify;

namespace RnHuntarr.Tests;

/// <summary>REQ-11: messages to a user's browsers.</summary>
public sealed class WebPushTests
{
    private static byte[] B(string text) => WebEncoders.Base64UrlDecode(text);

    [Fact] // the example of RFC 8291, appendix A
    public void Encrypts_as_browsers_read_it()
    {
        var sender = B("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        using var own = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = B("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"), Q = new() { X = sender[1..33], Y = sender[33..] } });
        var sent = WebPush.Encrypt(Encoding.UTF8.GetBytes("When I grow up, I want to be a watermelon"), B("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4"),
            B("BTBZMqHH6r4Tts7J_aSIgg"), own, B("DGv6ra1nlYgDCS1FRnbzlw"));
        Assert.Equal("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN",
            WebEncoders.Base64UrlEncode(sent));
    }

    [Theory] // the server would send to whatever a user names
    [InlineData("https://fcm.googleapis.com/fcm/send/x", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/x", true)]
    [InlineData("https://web.push.apple.com/x", true)]
    [InlineData("http://fcm.googleapis.com/x", false)]
    [InlineData("https://fcm.googleapis.com:8443/x", false)]
    [InlineData("https://fcm.googleapis.com@10.0.0.1/x", false)]
    [InlineData("https://evilpush.apple.com/x", false)]
    [InlineData("https://192.168.1.1/x", false)]
    [InlineData("nonsense", false)]
    [InlineData(null, false)]
    public void Only_browser_makers_services_are_sent_to(string? endpoint, bool known) => Assert.Equal(known, WebPush.Known(endpoint));

    [Fact] // NOTIFY-21, NOTIFY-22
    public async Task An_account_chooses_what_it_hears_of_and_when()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 22, 30, 0, TimeSpan.Zero));
        await using var app = new TestApp(clock: clock);
        var http = app.Api();
        app.Arr.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created));
        (await http.PostAsJsonAsync("/api/push", new { endpoint = "https://fcm.googleapis.com/x", p256dh = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4", auth = "BTBZMqHH6r4Tts7J_aSIgg" })).EnsureSuccessStatusCode();
        async Task<HttpStatusCode> Choose(string[] muted, string? from = null, string? until = null) { using var res = await http.PutAsJsonAsync("/api/push/choices", new { muted, quiet_start = from, quiet_end = until }); return res.StatusCode; }
        async Task<int> Held() { using var scope = app.Services.CreateScope(); return await scope.ServiceProvider.GetRequiredService<HuntarrDb>().HeldPushes.CountAsync(); }
        async Task Until(Func<Task<bool>> done) { for (var i = 0; !await done(); i++) { Assert.True(i < 400, "It took too long."); await Task.Delay(10); } }
        int Sent() => app.Arr.Requests.Count;
        var push = app.Services.GetRequiredService<WebPush>();
        int me;
        using (var scope = app.Services.CreateScope()) me = scope.ServiceProvider.GetRequiredService<HuntarrDb>().Users.Single().Id;

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (await Choose(["nonsense"]), await Choose([], "22:00:00"), await Choose([], "22:00:00", "22:00:00")));
        Assert.Equal(HttpStatusCode.NoContent, await Choose(["follows"], "22:00:00", "07:00:00"));
        var choices = (await http.GetFromJsonAsync<JsonNode>("/api/push/choices"))!;
        Assert.Equal((11, "follows", "22:00:00"), (choices["kinds"]!.AsArray().Count, (string)Assert.Single(choices["muted"]!.AsArray())!, (string)choices["quiet_start"]!));

        push.Send(PushKinds.Follows, me, "Not wanted", "", "/media");
        push.Send(PushKinds.Requests, me, "Dune is ready", "", "/media");
        await Until(async () => await Held() == 1);
        async Task<int> Unread() => (int)(await http.GetFromJsonAsync<JsonNode>("/api/messages/count"))!["unread"]!;
        await Until(async () => await Unread() == 2);
        await push.SendHeld(default);
        Assert.Equal((0, 1), (Sent(), await Held())); // still quiet
        clock.Advance(TimeSpan.FromHours(9));
        await push.SendHeld(default);
        await Until(() => Task.FromResult(Sent() == 1));
        Assert.Equal(0, await Held());
        var message = Read(app.Arr.Requests[0].Raw!);
        Assert.Equal(("Dune is ready", 2), ((string)message["title"]!, (int)message["unread"]!)); // NOTIFY-24: as the bell says

        clock.Advance(TimeSpan.FromHours(16)); // the next night: more than a few come as one
        for (var i = 1; i <= WebPush.HeldEach + 1; i++)
        {
            push.Send(PushKinds.Requests, me, $"Film {i}", "", "/media");
            await Until(async () => await Held() == i);
        }
        clock.Advance(TimeSpan.FromHours(9));
        await Task.WhenAll(push.SendHeld(default), push.SendHeld(default)); // never twice
        await Until(() => Task.FromResult(Sent() >= 2));
        await Task.Delay(100);
        Assert.Equal(2, Sent());
    }

    /// <summary>What the browser of the RFC's example reads.</summary>
    private static JsonNode Read(byte[] sent)
    {
        var mine = B("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4");
        using var own = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = B("q1dXpw3UpT5VOmu_cf_v6ih07Aems3njxI-JWgLcM94"), Q = new() { X = mine[1..33], Y = mine[33..] } });
        var (salt, theirs, text) = (sent[..16], sent[21..86], sent[86..]);
        using var other = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = theirs[1..33], Y = theirs[33..] } });
        var shared = HKDF.DeriveKey(HashAlgorithmName.SHA256, own.DeriveRawSecretAgreement(other.PublicKey), 32, B("BTBZMqHH6r4Tts7J_aSIgg"), [.. "WebPush: info\0"u8, .. mine, .. theirs]);
        var plain = new byte[text.Length - 16];
        using var aes = new AesGcm(HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray()), 16);
        aes.Decrypt(HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 12, salt, "Content-Encoding: nonce\0"u8.ToArray()), text[..^16], text[^16..], plain);
        return JsonNode.Parse(plain[..^1])!;
    }

    [Fact]
    public async Task A_browser_is_signed_up_tried_and_forgotten_once_it_is_gone()
    {
        await using var app = new TestApp();
        var http = app.Api();
        var answer = HttpStatusCode.Created;
        app.Arr.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(answer));
        const string endpoint = "https://fcm.googleapis.com/fcm/send/abc";
        async Task<HttpStatusCode> Send(string path, object body) { using var res = await http.PostAsJsonAsync($"/api/push{path}", body); return res.StatusCode; }
        var browser = new { endpoint, p256dh = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4", auth = "BTBZMqHH6r4Tts7J_aSIgg" };

        var key = (string)(await http.GetFromJsonAsync<JsonNode>("/api/push"))!["key"]!;
        Assert.Equal(key, (string)(await http.GetFromJsonAsync<JsonNode>("/api/push"))!["key"]!); // kept
        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (await Send("", browser with { endpoint = "https://10.0.0.1/x" }), await Send("", browser with { p256dh = "abc" })));
        Assert.Equal(HttpStatusCode.NotFound, await Send("/test", new { endpoint }));
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent, HttpStatusCode.NoContent), (await Send("", browser), await Send("", browser), await Send("/test", new { endpoint })));

        var sent = Assert.Single(app.Arr.Requests);
        var parts = sent.Headers["Authorization"].Split(["vapid t=", ", k="], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal((endpoint, key), (sent.Url, parts[1]));
        var token = parts[0].Split('.');
        Assert.Equal("https://fcm.googleapis.com", (string)JsonNode.Parse(B(token[1]))!["aud"]!);
        using var check = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = B(key)[1..33], Y = B(key)[33..] } });
        Assert.True(check.VerifyData(Encoding.ASCII.GetBytes($"{token[0]}.{token[1]}"), B(token[2]), HashAlgorithmName.SHA256));

        answer = HttpStatusCode.InternalServerError;
        Assert.Equal(HttpStatusCode.BadGateway, await Send("/test", new { endpoint }));
        answer = HttpStatusCode.Gone;
        Assert.Equal(HttpStatusCode.BadGateway, await Send("/test", new { endpoint }));
        using var scope = app.Services.CreateScope();
        Assert.Empty(scope.ServiceProvider.GetRequiredService<HuntarrDb>().PushSubscriptions);
        Assert.DoesNotContain("push_key", await http.GetStringAsync("/api/settings/general"));
    }
}
