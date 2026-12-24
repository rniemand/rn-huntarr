using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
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
