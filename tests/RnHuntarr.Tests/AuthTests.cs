using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>S12: setup, login, sessions, 401 vs redirect, CSRF, rate limit, headers, RESET_AUTH.</summary>
public sealed class AuthTests : IAsyncLifetime
{
    private TestApp _app = new();

    private static JsonContent Body(string? username, string? password) => JsonContent.Create(new { username, password });

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private async Task<JsonElement> Mode(HttpClient client) => await Json(await client.GetAsync("/api/auth/mode"));

    [Fact]
    public async Task Fresh_start_asks_for_setup()
    {
        var mode = await Mode(_app.Api(signIn: false));
        Assert.Equal("login", mode.GetProperty("mode").GetString());
        Assert.True(mode.GetProperty("setup_required").GetBoolean()); // OPS-03
        Assert.False(mode.GetProperty("authenticated").GetBoolean());
    }

    [Fact]
    public async Task Setup_creates_the_account_once_and_signs_in()
    {
        var first = _app.Api(signIn: false);
        var created = await first.PostAsync("/api/auth/setup", Body(" admin ", "correct horse"));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/settings/general")).StatusCode);
        var mode = await Mode(first);
        Assert.Equal((true, false, "admin"),
            (mode.GetProperty("authenticated").GetBoolean(), mode.GetProperty("setup_required").GetBoolean(), mode.GetProperty("username").GetString()));

        var second = await _app.Api(signIn: false).PostAsync("/api/auth/setup", Body("intruder", "another password"));
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode); // AUTH-02: only while no account exists

        using var scope = _app.Services.CreateScope();
        var user = scope.ServiceProvider.GetRequiredService<HuntarrDb>().Users.Single();
        Assert.Equal("admin", user.Username); // SEC-02: name in clear
        Assert.StartsWith("$2", user.PasswordHash); // bcrypt
        Assert.DoesNotContain("correct horse", user.PasswordHash);
    }

    [Theory]
    [InlineData("ab", "long enough", "username")]
    [InlineData("admin", "short", "password")]
    [InlineData("admin", null, "password")]
    [InlineData(null, "long enough", "username")]
    public async Task Setup_validates_username_and_password(string? username, string? password, string field)
    {
        var response = await _app.Api(signIn: false).PostAsync("/api/auth/setup", Body(username, password));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await Json(response)).GetProperty("errors").TryGetProperty(field, out _));
    }

    [Fact]
    public async Task Login_accepts_the_account_and_rejects_others_with_one_message()
    {
        await _app.Api().GetAsync("/api/status"); // runs setup

        var client = _app.Api(signIn: false);
        var wrongPassword = await client.PostAsync("/api/auth/login", Body(TestApp.Username, "wrong password"));
        var wrongUser = await client.PostAsync("/api/auth/login", Body("nobody", TestApp.Password));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongUser.StatusCode);
        Assert.Equal(await wrongPassword.Content.ReadAsStringAsync(), await wrongUser.Content.ReadAsStringAsync()); // SEC-08
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/status")).StatusCode);

        var ok = await client.PostAsync("/api/auth/login", Body(TestApp.Username.ToUpperInvariant(), TestApp.Password));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/status")).StatusCode);
    }

    [Fact]
    public async Task Session_cookie_is_http_only_and_lax()
    {
        var response = await _app.Api(signIn: false).PostAsync("/api/auth/setup", Body(TestApp.Username, TestApp.Password));
        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("rnh-session="));
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=lax", cookie);
        Assert.Contains("expires=", cookie); // persistent, survives a browser restart
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        var client = _app.Api();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/status")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/status")).StatusCode);
    }

    [Fact]
    public async Task Api_answers_401_json_and_pages_redirect_to_login()
    {
        var client = _app.CreateClient(new() { AllowAutoRedirect = false });

        var api = await client.GetAsync("/api/settings/general");
        Assert.Equal(HttpStatusCode.Unauthorized, api.StatusCode);
        Assert.True((await Json(api)).TryGetProperty("error", out _));

        var page = await client.GetAsync("/instances");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Equal("/login", page.Headers.Location!.OriginalString);

        foreach (var open in new[] { "/login", "/setup", "/ping", "/api/auth/mode" })
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(open)).StatusCode);
    }

    [Fact]
    public async Task State_changing_requests_need_a_valid_csrf_header()
    {
        var plain = await _app.CreateClient().PostAsync("/api/auth/login", Body(TestApp.Username, TestApp.Password));
        Assert.Equal(HttpStatusCode.BadRequest, plain.StatusCode); // SEC-05: login too

        var jar = new System.Net.CookieContainer();
        var ui = _app.Api(jar: jar);
        await ui.GetAsync("/api/status"); // signed in; jar holds the session and a token for this user
        var sameSession = _app.CreateDefaultClient(new Microsoft.AspNetCore.Mvc.Testing.Handlers.CookieContainerHandler(jar));
        var anonymousToken = await AnonymousToken();

        foreach (var token in new[] { null, "garbage", anonymousToken })
        {
            var put = new HttpRequestMessage(HttpMethod.Put, "/api/settings/general") { Content = JsonContent.Create(new { api_timeout = 30 }) };
            if (token is not null) put.Headers.Add("X-CSRF-Token", token);
            Assert.Equal(HttpStatusCode.BadRequest, (await sameSession.SendAsync(put)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await ui.PutAsync("/api/settings/general", JsonContent.Create(new { api_timeout = 30 }))).StatusCode);
    }

    [Fact]
    public async Task Without_a_session_authorization_answers_before_csrf()
    {
        var put = new HttpRequestMessage(HttpMethod.Put, "/api/settings/general") { Content = JsonContent.Create(new { api_timeout = 30 }) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await _app.CreateClient().SendAsync(put)).StatusCode);
    }

    private async Task<string> AnonymousToken()
    {
        var response = await _app.CreateClient().GetAsync("/api/auth/mode");
        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("XSRF-TOKEN="));
        return cookie.Split(';')[0]["XSRF-TOKEN=".Length..];
    }

    [Fact]
    public async Task Sessions_survive_a_restart_because_the_key_ring_is_persisted()
    {
        var jar = new CookieContainer();
        string dir;
        await using (var first = new TestApp { KeepConfigDir = true, MakesOwnKey = true })
        {
            dir = first.ConfigDir;
            Assert.Equal(HttpStatusCode.OK, (await first.Api(jar: jar).GetAsync("/api/status")).StatusCode);
        }
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(dir, "data-protection"), "key-*.xml")); // SEC-01: generated and kept

        await using var second = new TestApp(configDir: dir) { MakesOwnKey = true }; // same CONFIG_DIR, a new process' worth of services
        Assert.Equal(HttpStatusCode.OK, (await second.Api(signIn: false, jar: jar).GetAsync("/api/status")).StatusCode); // SEC-03
    }

    [Fact]
    public async Task Login_is_rate_limited()
    {
        var client = _app.Api(signIn: false);
        var codes = new List<HttpStatusCode>();
        HttpResponseMessage last = null!;
        for (var i = 0; i <= RnHuntarr.Auth.LoginPermitsPerMinute; i++)
            codes.Add((last = await client.PostAsync("/api/auth/login", Body("nobody", "wrong password"))).StatusCode);
        Assert.All(codes[..^1], c => Assert.Equal(HttpStatusCode.Unauthorized, c));
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]); // SEC-08
        var wait = last.Headers.RetryAfter!.Delta!.Value.TotalSeconds; // API-01
        Assert.InRange(wait, 1, 60);
        Assert.Contains($"Try again in {wait} s", await last.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Responses_carry_security_headers()
    {
        var response = await _app.CreateClient().GetAsync("/ping");
        Assert.Contains("default-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin")); // SEC-05: no CORS
    }

    [Fact]
    public async Task Session_slides_for_seven_days_but_ends_after_thirty()
    {
        await _app.DisposeAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        _app = new TestApp(clock: clock, jitterMs: () => 0);
        var client = _app.Api();
        await client.GetAsync("/api/status");

        for (var day = 6; day <= 24; day += 6)
        {
            clock.Advance(TimeSpan.FromDays(6));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/status")).StatusCode); // sliding renewal
        }
        clock.Advance(TimeSpan.FromDays(6) + TimeSpan.FromMinutes(1)); // just past 30 days since sign-in
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/status")).StatusCode); // SEC-03 absolute
    }

    [Fact]
    public async Task Session_ends_after_seven_idle_days()
    {
        await _app.DisposeAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        _app = new TestApp(clock: clock, jitterMs: () => 0);
        var client = _app.Api();
        await client.GetAsync("/api/status");

        clock.Advance(TimeSpan.FromDays(7) + TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/status")).StatusCode);
    }

    [Fact]
    public async Task Reset_auth_deletes_the_account_and_keeps_other_settings()
    {
        await _app.DisposeAsync();
        string dir;
        await using (var before = new TestApp { KeepConfigDir = true })
        {
            dir = before.ConfigDir;
            using var scope = before.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.Users.Add(new User { Id = User.FirstId, Username = "old", PasswordHash = RnHuntarr.Auth.HashPassword("old password") });
            var general = db.GeneralSettings.Single();
            (general.AuthMode, general.ResearchAfterHours) = ("no_login", 7);
            db.SaveChanges();
        }
        _app = new TestApp(settings: new() { ["RESET_AUTH"] = "true" }, configDir: dir);

        var mode = await Mode(_app.Api(signIn: false)); // starts the app
        Assert.True(mode.GetProperty("setup_required").GetBoolean()); // AUTH-06
        Assert.Equal("login", mode.GetProperty("mode").GetString());

        var client = _app.Api(); // setup works again
        var settings = await Json(await client.GetAsync("/api/settings/general"));
        Assert.Equal(7, settings.GetProperty("research_after_hours").GetInt32());
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();
}
