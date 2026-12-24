using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>AUTH-08, AUTH-09</summary>
public sealed class PasskeyTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256); // the device's
    private readonly byte[] _id = [1, 2, 3, 4, 5];

    public PasskeyTests()
    {
        _app = new TestApp(clock: _clock);
        _http = _app.Api();
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private static byte[] Client(string type, string challenge, string origin) => JsonSerializer.SerializeToUtf8Bytes(new { type, challenge, origin });
    private static byte[] Data(string host, byte flags, uint counter, params byte[][] more)
    {
        var count = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(count, counter);
        return [.. SHA256.HashData(Encoding.UTF8.GetBytes(host)), flags, .. count, .. more.SelectMany(m => m)];
    }
    private static string B64(byte[] data) => Base64Url.EncodeToString(data);
    private static async Task<string> Challenge(HttpClient who, string url, object? body = null)
    {
        using var res = await who.PostAsJsonAsync(url, body ?? new { });
        return (string)(await res.Content.ReadFromJsonAsync<JsonNode>())!["challenge"]!;
    }

    private async Task<HttpStatusCode> Add(string challenge, string origin = "https://home.example", string host = "home.example")
    {
        var made = Data(host, 0x45, 0, new byte[16], [0, (byte)_id.Length], _id);
        using var res = await _http.PostAsJsonAsync("/api/user/passkeys", new { id = B64(_id), client_data = B64(Client("webauthn.create", challenge, origin)), authenticator_data = B64(made), public_key = B64(_key.ExportSubjectPublicKeyInfo()), name = "My phone" });
        return res.StatusCode;
    }

    private async Task<object> Answer(HttpClient who, uint counter, string origin = "https://home.example", byte flags = 0x05, ECDsa? key = null, string? challenge = null)
    {
        var client = Client("webauthn.get", challenge ?? await Challenge(who, "/api/auth/passkey/challenge"), origin);
        var data = Data(new Uri(origin).Host, flags, counter);
        var signature = (key ?? _key).SignData([.. data, .. SHA256.HashData(client)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return new { id = B64(_id), client_data = B64(client), authenticator_data = B64(data), signature = B64(signature) };
    }

    [Fact]
    public async Task A_passkey_signs_in_and_only_as_it_should()
    {
        using (var wrong = await _http.PostAsJsonAsync("/api/user/passkeys/challenge", new { password = "no" })) Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var challenge = await Challenge(_http, "/api/user/passkeys/challenge", new { password = TestApp.Password });
        Assert.Equal(HttpStatusCode.BadRequest, await Add(challenge, host: "evil.example"));
        Assert.Equal(HttpStatusCode.BadRequest, await Add(await Challenge(_http, "/api/auth/passkey/challenge"))); // one to sign in with adds nothing
        Assert.Equal(HttpStatusCode.OK, await Add(challenge));
        Assert.Equal(HttpStatusCode.BadRequest, await Add(challenge)); // once

        // Straight to the check: the endpoint takes only 5 tries a minute.
        var passkeys = _app.Services.GetRequiredService<Passkeys>();
        async Task<bool> Right(object answer)
        {
            using var scope = _app.Services.CreateScope();
            var given = JsonSerializer.Deserialize<PasskeyAnswer>(JsonSerializer.Serialize(answer), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
            return await passkeys.SignedBy(given!, scope.ServiceProvider.GetRequiredService<HuntarrDb>(), default) is not null;
        }
        using var guest = _app.Api(signIn: false);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.False(await Right(await Answer(guest, 1, key: other)));
        Assert.False(await Right(await Answer(guest, 1, origin: "https://evil.example")));
        Assert.False(await Right(await Answer(guest, 1, flags: 0x01))); // the device didn't ask who it is
        var late = await Answer(guest, 1);
        _clock.Advance(Passkeys.ChallengeFor + TimeSpan.FromSeconds(1));
        Assert.False(await Right(late));
        Assert.False(await Right(new { id = "?", client_data = "e30", authenticator_data = "" }));
        var first = await Answer(guest, 5);
        Assert.True(await Right(first));
        Assert.False(await Right(first)); // the same answer again
        Assert.False(await Right(await Answer(guest, 5))); // a copy of the device counts behind

        using (var res = await guest.PostAsJsonAsync("/api/auth/passkey", await Answer(guest, 6))) Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(TestApp.Username, (string?)(await guest.GetFromJsonAsync<JsonNode>("/api/user"))!["username"]);

        var mine = Assert.Single((await _http.GetFromJsonAsync<JsonArray>("/api/user/passkeys"))!)!;
        Assert.Equal(("My phone", "home.example"), ((string)mine["name"]!, (string)mine["host"]!));
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/user/passkeys/{mine["id"]}")).StatusCode);
        Assert.False(await Right(await Answer(guest, 7)));
    }

    [Fact]
    public async Task A_device_is_listed_and_signed_out_from_another()
    {
        await _http.GetAsync("/api/user");
        async Task<HttpClient> Phone()
        {
            var phone = _app.Api(signIn: false);
            phone.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/130.0 Mobile/15E148 Safari/604.1");
            (await phone.PostAsJsonAsync("/api/auth/login", new { username = TestApp.Username, password = TestApp.Password })).EnsureSuccessStatusCode();
            return phone;
        }
        async Task<List<JsonNode>> Devices() => [.. (await _http.GetFromJsonAsync<JsonArray>("/api/user/sessions"))!.Select(d => d!)];
        using var phone = await Phone();
        var all = await Devices();
        Assert.Equal([true, false], all.Select(d => (bool)d["current"]!));
        Assert.Equal("Chrome on iPhone", (string)all[1]["device"]!);

        Assert.Equal(HttpStatusCode.Conflict, (await _http.DeleteAsync($"/api/user/sessions/{all[0]["id"]}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/user/sessions/{all[1]["id"]}")).StatusCode);
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.OK), ((await phone.GetAsync("/api/user")).StatusCode, (await _http.GetAsync("/api/user")).StatusCode));

        using var again = await Phone();
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync("/api/user/sessions")).StatusCode); // the others
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.OK), ((await again.GetAsync("/api/user")).StatusCode, (await _http.GetAsync("/api/user")).StatusCode));
        Assert.True((bool)Assert.Single(await Devices())["current"]!);

        using var third = await Phone();
        Assert.Equal(HttpStatusCode.NoContent, (await third.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Single(await Devices());
    }

    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36 Edg/130.0.0.0", "Edge on Windows")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15", "Safari on Mac")]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64; rv:130.0) Gecko/20100101 Firefox/130.0", "Firefox on Linux")]
    [InlineData("curl/8", "Unknown browser")]
    public void A_browser_is_told_by_what_it_says(string agent, string name) => Assert.Equal(name, RnHuntarr.Auth.Device(agent));
}
