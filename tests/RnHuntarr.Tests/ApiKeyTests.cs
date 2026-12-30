using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>AUTH-17: keys for scripts. What each may call is in <see cref="UserAccountTests"/>.</summary>
public sealed class ApiKeyTests : IAsyncLifetime
{
    private readonly TestApp _app = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _app.DisposeAsync().AsTask();

    private static async Task<(string Key, int Id)> Make(HttpClient admin, string name, bool control = false)
    {
        var made = (await (await admin.PostAsJsonAsync("/api/keys", new { name, can_control = control })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonNode>())!;
        return ((string)made["key"]!, (int)made["made"]!["id"]!);
    }

    private async Task<HttpStatusCode> Call(string key, string path = "/api/status", HttpMethod? method = null, HttpClient? with = null)
    {
        using var req = new HttpRequestMessage(method ?? HttpMethod.Get, path);
        req.Headers.Add("X-Api-Key", key);
        using var res = await (with ?? _app.CreateClient()).SendAsync(req);
        return res.StatusCode;
    }

    private async Task Db(Func<HuntarrDb, Task> use)
    {
        using var scope = _app.Services.CreateScope();
        await use(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }

    [Fact]
    public async Task A_key_is_shown_once_works_without_a_session_and_ends_when_removed()
    {
        var admin = _app.Api();
        var (key, id) = await Make(admin, " Home Assistant ", control: true);
        var row = (await admin.GetFromJsonAsync<JsonArray>("/api/keys"))!.Single()!;
        Assert.Equal(("Home Assistant", true, null), ((string)row["name"]!, (bool)row["can_control"]!, (string?)row["last_used_at"]));
        Assert.DoesNotContain(key, await admin.GetStringAsync("/api/keys"));

        Assert.Equal(HttpStatusCode.OK, await Call(key));
        Assert.Equal(HttpStatusCode.OK, await Call(key, "/api/summary")); // SUM-02, too
        Assert.Equal(HttpStatusCode.NoContent, await Call(key, "/api/hunting/pause", HttpMethod.Post)); // no CSRF token
        Assert.NotNull((string?)(await admin.GetFromJsonAsync<JsonArray>("/api/keys"))!.Single()!["last_used_at"]);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/keys/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await Call(key));
    }

    [Fact]
    public async Task With_a_key_a_session_or_a_bypass_adds_nothing()
    {
        var admin = _app.Api();
        var (key, _) = await Make(admin, "reader");
        Assert.Equal(HttpStatusCode.Forbidden, await Call(key, "/api/settings/general", with: admin));
        Assert.Equal(HttpStatusCode.Forbidden, await Call(key, "/api/hunting/pause", HttpMethod.Post, admin));
        Assert.Equal(HttpStatusCode.Unauthorized, await Call("wrong", with: admin));

        await Db(db => db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.AuthMode, "no_login")));
        Assert.Equal(HttpStatusCode.Forbidden, await Call(key, "/api/settings/general"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Call("wrong"));
        Assert.Equal(HttpStatusCode.OK, (await _app.CreateClient().GetAsync("/api/settings/general")).StatusCode);
        // without a key, a write still needs the CSRF token
        Assert.Equal(HttpStatusCode.BadRequest, (await _app.CreateClient().PostAsync("/api/hunting/pause", null)).StatusCode);
    }

    [Fact]
    public async Task A_key_works_only_while_its_maker_is_an_admin()
    {
        var (key, _) = await Make(_app.Api(), "mine");
        await Db(db => db.Users.ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, UserRole.User)));
        Assert.Equal(HttpStatusCode.Unauthorized, await Call(key));
    }

    [Fact]
    public async Task Guessing_is_limited_and_names_are_checked()
    {
        var admin = _app.Api();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/keys", new { name = " " })).StatusCode);
        for (var i = 0; i < ApiKeys.Most; i++) await Make(admin, $"key {i}");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/keys", new { name = "one more" })).StatusCode);

        for (var i = 0; i < ApiKeys.WrongPerMinute; i++) Assert.Equal(HttpStatusCode.Unauthorized, await Call($"wrong {i}"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Call("wrong again"));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/status")).StatusCode); // who signs in isn't held up
    }
}
