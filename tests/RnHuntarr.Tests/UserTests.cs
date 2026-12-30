using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace RnHuntarr.Tests;

/// <summary>S23: RFC 6238 TOTP.</summary>
public sealed class TotpTests
{
    // RFC 6238 appendix B, SHA-1 seed "12345678901234567890"; 8-digit results cut to 6.
    private static readonly string Seed = Totp.Base32(Encoding.ASCII.GetBytes("12345678901234567890"));

    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1111111111, "050471")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    [InlineData(20000000000, "353130")]
    public void Matches_the_rfc_test_vectors(long unixSeconds, string expected) =>
        Assert.Equal(expected, Totp.Code(Seed, Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(unixSeconds))));

    [Fact]
    public void Base32_round_trips_and_matches_the_rfc_encoding()
    {
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Seed);
        var bytes = Enumerable.Range(0, 37).Select(i => (byte)(i * 7)).ToArray();
        Assert.Equal(bytes, Totp.FromBase32(Totp.Base32(bytes)));
        Assert.Equal(32, Totp.NewSecret().Length); // 160 bits
    }

    [Theory]
    [InlineData(-46, false)] // two steps back
    [InlineData(-45, true)]  // start of the previous step
    [InlineData(0, true)]
    [InlineData(44, true)]   // end of the next step
    [InlineData(45, false)]  // two steps ahead
    public void Verify_accepts_one_step_of_clock_drift(int offsetSeconds, bool ok)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_015); // 15 s into a step
        Assert.Equal(15, now.ToUnixTimeSeconds() % Totp.StepSeconds);
        var code = Totp.Code(Seed, Totp.StepAt(now.AddSeconds(offsetSeconds)));
        Assert.Equal(ok, Totp.Verify(Seed, code, now, 0) is not null);
    }

    [Fact]
    public void Verify_rejects_replays_and_junk()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_015);
        var code = Totp.Code(Seed, Totp.StepAt(now));
        var step = Totp.Verify(Seed, code, now, 0);
        Assert.NotNull(step);
        Assert.Null(Totp.Verify(Seed, code, now, step!.Value)); // same code again
        Assert.Equal(step, Totp.Verify(Seed, code[..3] + " " + code[3..], now, 0)); // spaces are fine
        Assert.Null(Totp.Verify(Seed, "12345", now, 0));
        Assert.Null(Totp.Verify(Seed, "abcdef", now, 0));
        Assert.Null(Totp.Verify(Seed, null, now, 0));
    }
}

/// <summary>S23: /api/user (AUTH-04) and the 2FA step at login (AUTH-03).</summary>
public sealed class UserApiTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 12, 0, 10, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _http;

    public UserApiTests()
    {
        _app = new TestApp(s => s.AddSingleton<IStartupFilter, TestSocket>(), clock: _clock, jitterMs: () => 30_000);
        _http = Client(signIn: true);
    }

    private int _nextIp;

    /// <summary>Each client gets its own address, so the shared 5-per-minute limit (SEC-08) is per client, as in real use.</summary>
    private HttpClient Client(bool signIn = false)
    {
        var client = _app.Api(signIn);
        client.DefaultRequestHeaders.Add(TestSocket.Header, $"203.0.113.{++_nextIp}");
        return client;
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private static async Task<JsonElement> Body(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<string> EnableTwoFactor()
    {
        var setup = await Body(await _http.PostAsync("/api/user/2fa/setup", null));
        var secret = setup.GetProperty("secret").GetString()!;
        Assert.StartsWith("otpauth://totp/RnHuntarr%3Atester?secret=" + secret, setup.GetProperty("otpauth_uri").GetString());
        Assert.StartsWith("data:image/png;base64,", setup.GetProperty("qr_code").GetString());
        var verify = await _http.PostAsJsonAsync("/api/user/2fa/verify", new { code = Code(secret) });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        _clock.Advance(TimeSpan.FromSeconds(30)); // the next code is a new step
        return secret;
    }

    private string Code(string secret) => Totp.Code(secret, Totp.StepAt(_clock.GetUtcNow()));

    private async Task<HttpResponseMessage> Login(HttpClient client, string password = TestApp.Password, string? code = null) =>
        await client.PostAsJsonAsync("/api/auth/login", new { username = TestApp.Username, password, code });

    [Fact]
    public async Task Get_returns_the_account()
    {
        var user = await _http.GetFromJsonAsync<JsonElement>("/api/user");
        Assert.Equal((TestApp.Username, false), (user.GetProperty("username").GetString(), user.GetProperty("two_factor_enabled").GetBoolean()));
    }

    [Fact]
    public async Task Login_asks_for_the_code_once_two_factor_is_on()
    {
        var secret = await EnableTwoFactor();
        Assert.True((await _http.GetFromJsonAsync<JsonElement>("/api/user")).GetProperty("two_factor_enabled").GetBoolean());
        using var client = Client();

        var bad = await Login(client, "wrong-password", Code(secret));
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        Assert.False((await Body(bad)).TryGetProperty("two_factor_required", out _)); // no hint before the password is right

        var noCode = await Login(client);
        Assert.Equal(HttpStatusCode.Unauthorized, noCode.StatusCode);
        Assert.True((await Body(noCode)).GetProperty("two_factor_required").GetBoolean());

        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, code: "000000")).StatusCode);
        var code = Code(secret);
        Assert.Equal(HttpStatusCode.OK, (await Login(client, code: code)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/status")).StatusCode);

        using var other = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(other, code: code)).StatusCode); // replay of a used code
    }

    [Fact]
    public async Task Verify_needs_a_pending_setup_and_a_valid_code()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/user/2fa/verify", new { code = "123456" })).StatusCode);
        await _http.PostAsync("/api/user/2fa/setup", null);
        var wrong = await _http.PostAsJsonAsync("/api/user/2fa/verify", new { code = "000000" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.False((await _http.GetFromJsonAsync<JsonElement>("/api/user")).GetProperty("two_factor_enabled").GetBoolean());
    }

    [Fact]
    public async Task Disable_needs_both_the_password_and_a_current_code()
    {
        var secret = await EnableTwoFactor();

        async Task<HttpResponseMessage> Disable(string password, string code) =>
            await _http.PostAsJsonAsync("/api/user/2fa/disable", new { password, code });

        var r = await Disable("wrong-password", Code(secret));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(["password"], (await Body(r)).GetProperty("errors").EnumerateObject().Select(p => p.Name));
        r = await Disable(TestApp.Password, "000000");
        Assert.Equal(["code"], (await Body(r)).GetProperty("errors").EnumerateObject().Select(p => p.Name));
        Assert.Equal(HttpStatusCode.OK, (await Disable(TestApp.Password, Code(secret))).StatusCode);

        using var client = Client();
        Assert.Equal(HttpStatusCode.OK, (await Login(client)).StatusCode); // no code needed any more
    }

    [Fact] // AUTH-16
    public async Task A_recovery_code_stands_in_for_the_app_once()
    {
        async Task<List<string>> Codes(HttpResponseMessage r) => [.. (await Body(r)).GetProperty("recovery_codes").EnumerateArray().Select(c => c.GetString()!)];
        async Task<int> Left() => (await _http.GetFromJsonAsync<JsonElement>("/api/user")).GetProperty("recovery_codes_left").GetInt32();
        var secret = (await Body(await _http.PostAsync("/api/user/2fa/setup", null))).GetProperty("secret").GetString()!;
        var codes = await Codes(await _http.PostAsJsonAsync("/api/user/2fa/verify", new { code = Code(secret) }));
        Assert.Equal((10, 10), (codes.Distinct().Count(), await Left()));
        _clock.Advance(TimeSpan.FromSeconds(30));

        using var client = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, "wrong-password", codes[0])).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(client, code: codes[0].ToLowerInvariant().Replace('-', ' '))).StatusCode);
        Assert.Equal((HttpStatusCode.Unauthorized, 9), ((await Login(client, code: codes[0])).StatusCode, await Left()));

        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/user/2fa/recovery-codes", new { password = TestApp.Password, code = codes[0] })).StatusCode);
        var more = await Codes(await _http.PostAsJsonAsync("/api/user/2fa/recovery-codes", new { password = TestApp.Password, code = Code(secret) }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, code: codes[1])).StatusCode); // the old ones are gone
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/api/user/2fa/disable", new { password = TestApp.Password, code = more[0] })).StatusCode);
        Assert.Equal(0, await Left());
    }

    [Fact]
    public async Task Changing_the_password_needs_the_current_one_and_ends_other_sessions()
    {
        using var other = Client(signIn: true); // a second signed-in browser
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/status")).StatusCode);

        var wrong = await _http.PutAsJsonAsync("/api/user/password", new { current_password = "nope", new_password = "another-password-1" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var shortPw = await _http.PutAsJsonAsync("/api/user/password", new { current_password = TestApp.Password, new_password = "short" });
        Assert.Equal(["new_password"], (await Body(shortPw)).GetProperty("errors").EnumerateObject().Select(p => p.Name));

        Assert.Equal(HttpStatusCode.NoContent,
            (await _http.PutAsJsonAsync("/api/user/password", new { current_password = TestApp.Password, new_password = "another-password-1" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/status")).StatusCode);       // this session goes on
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/api/status")).StatusCode); // the other one ended
        using var fresh = Client();
        Assert.Equal(HttpStatusCode.OK, (await Login(fresh, "another-password-1")).StatusCode);
    }

    [Fact]
    public async Task Changing_the_username_needs_the_password()
    {
        var wrong = await _http.PutAsJsonAsync("/api/user/username", new { username = "admin", password = "nope" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var ok = await _http.PutAsJsonAsync("/api/user/username", new { username = "admin", password = TestApp.Password });
        Assert.Equal("admin", (await Body(ok)).GetProperty("username").GetString());
        Assert.Equal("admin", (await _http.GetFromJsonAsync<JsonElement>("/api/auth/mode")).GetProperty("username").GetString());
    }

    [Fact]
    public async Task A_bypassed_request_cannot_touch_the_account()
    {
        using var anonymous = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/user")).StatusCode);
        (await _http.PutAsJsonAsync("/api/settings/general", new { auth_mode = "no_login" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync("/api/user")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.PostAsync("/api/user/2fa/setup", null)).StatusCode);
    }
}
