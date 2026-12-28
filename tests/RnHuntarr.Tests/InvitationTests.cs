using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>USERS-39: one-time links to make an account with.</summary>
public sealed class InvitationTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _admin;
    private int _address;

    public InvitationTests()
    {
        _app = new(s => s.AddSingleton<IStartupFilter, TestSocket>(), _clock);
        _admin = _app.Api();
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _app.DisposeAsync();

    /// <summary>Someone else's browser, at an address of its own (SEC-08).</summary>
    private HttpClient Guest()
    {
        var client = _app.Api(signIn: false);
        client.DefaultRequestHeaders.Add(TestSocket.Header, $"203.0.113.{++_address}");
        return client;
    }

    private static async Task<(HttpStatusCode Status, JsonNode? Body)> Send(HttpClient client, string method, string url, object? body = null)
    {
        using var res = await client.SendAsync(new(new(method), url) { Content = body is null ? null : JsonContent.Create(body) });
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    private async Task<string> Invite(object? body = null)
    {
        var (status, made) = await Send(_admin, "POST", "/api/users/invitations", body ?? new { });
        Assert.Equal(HttpStatusCode.OK, status);
        return (string)made!["token"]!;
    }

    private async Task<HttpStatusCode> Look(string token) => (await Send(Guest(), "POST", "/api/auth/invitation", new { token })).Status;
    private static Task<(HttpStatusCode Status, JsonNode? Body)> Accept(HttpClient who, string token, string username, string password = "my-own-password") =>
        Send(who, "POST", "/api/auth/invitation/accept", new { token, username, password });
    private async Task<JsonArray> Open() => (await Send(_admin, "GET", "/api/users/invitations")).Body!.AsArray();

    private async Task<T> Db<T>(Func<HuntarrDb, Task<T>> use)
    {
        using var scope = _app.Services.CreateScope();
        return await use(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }

    [Fact]
    public async Task Someone_with_the_link_makes_an_account_once_with_a_password_of_their_own()
    {
        var token = await Invite(new { name = " anna ", max_age = 12 });
        Assert.True(token.Length >= 43); // 256 bits
        var open = Assert.Single(await Open())!;
        Assert.Equal(("anna", 12, "tester", "2026-12-31T18:00:00Z"), ((string)open["name"]!, (int)open["max_age"]!, (string)open["by"]!, (string)open["expires_at"]!));
        Assert.DoesNotContain(token, open.ToJsonString());
        Assert.NotEqual(token, await Db(db => db.Invitations.Select(i => i.TokenHash).SingleAsync()));

        var guest = Guest();
        Assert.Equal("anna", (string)(await Send(guest, "POST", "/api/auth/invitation", new { token })).Body!["name"]!);
        var (status, wrong) = await Accept(guest, token, "TESTER", "short");
        Assert.Equal((HttpStatusCode.BadRequest, true, true), (status, wrong!["errors"]!["username"] is not null, wrong["errors"]!["password"] is not null)); // and it still works
        Assert.Equal(HttpStatusCode.OK, (await Accept(guest, token, "Anna B")).Status);

        var mode = (await Send(guest, "GET", "/api/auth/mode")).Body!;
        Assert.Equal(("Anna B", "user", false), ((string)mode["username"]!, (string)mode["role"]!, (bool)mode["must_change_password"]!));
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(guest, "GET", "/api/users")).Status);
        Assert.Equal(12, await Db(db => db.Users.Where(u => u.Username == "Anna B").Select(u => u.MaxAge).SingleAsync()));

        Assert.Empty(await Open());
        Assert.Equal(HttpStatusCode.NotFound, await Look(token));
        Assert.Equal(HttpStatusCode.NotFound, (await Accept(Guest(), token, "another")).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(Guest(), "POST", "/api/auth/login", new { username = "anna b", password = "my-own-password" })).Status);
    }

    [Fact]
    public async Task Two_at_once_with_the_same_link_make_one_account()
    {
        var token = await Invite();
        var (one, two) = (Guest(), Guest());
        await Task.WhenAll(one.GetAsync("/api/auth/mode"), two.GetAsync("/api/auth/mode"));
        var both = await Task.WhenAll(Accept(one, token, "first"), Accept(two, token, "second"));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.NotFound], both.Select(b => b.Status).Order());
        Assert.Equal(2, await Db(db => db.Users.CountAsync()));
    }

    [Fact]
    public async Task A_link_ends_when_it_runs_out_is_withdrawn_or_its_admin_is_no_longer_one()
    {
        var (day, week) = (await Invite(new { days = 1 }), await Invite());
        var id = (int)(await Open())[1]!["id"]!; // the soonest to run out first
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.NotFound, HttpStatusCode.NotFound), (await Look(day), await Look(week), await Look("made-up"), await Look("")));
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.OK), (await Look(day), await Look(week)));
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), ((await Send(_admin, "DELETE", $"/api/users/invitations/{id}")).Status, (await Send(_admin, "DELETE", $"/api/users/invitations/{id}")).Status));
        Assert.Equal(HttpStatusCode.NotFound, await Look(week));

        // made by another admin, who then becomes a user, and one who is removed
        foreach (var (name, end) in new[] { ("boss", ("PUT", "/role", (object?)new { role = "user" })), ("chief", ("DELETE", "", null)) })
        {
            var user = await Db(async db =>
            {
                var added = db.Users.Add(new() { Username = name, Role = UserRole.Admin, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = _clock.GetUtcNow().UtcDateTime }).Entity;
                await db.SaveChangesAsync();
                return added.Id;
            });
            var other = Guest();
            await Send(other, "POST", "/api/auth/login", new { username = name, password = TestApp.Password });
            var token = (string)(await Send(other, "POST", "/api/users/invitations", new { })).Body!["token"]!;
            Assert.Equal(HttpStatusCode.OK, await Look(token));
            Assert.Equal(HttpStatusCode.NoContent, (await Send(_admin, end.Item1, $"/api/users/{user}{end.Item2}", end.Item3)).Status);
            Assert.Equal(HttpStatusCode.NotFound, await Look(token));
        }
    }

    [Fact]
    public async Task Invitations_are_checked_and_only_an_admin_makes_them_in_login_mode()
    {
        var (status, wrong) = await Send(_admin, "POST", "/api/users/invitations", new { name = "tester", max_age = 99, days = 31 });
        Assert.Equal((HttpStatusCode.BadRequest, 3), (status, wrong!["errors"]!.AsObject().Count));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(Guest(), "POST", "/api/users/invitations", new { })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Accept(_admin, await Invite(), "someone")).Status); // signed in already

        for (var i = 1; i < Invitations.Most; i++) await Invite();
        Assert.Equal(HttpStatusCode.Conflict, (await Send(_admin, "POST", "/api/users/invitations", new { })).Status);

        var guest = Guest();
        var tries = new List<HttpStatusCode>();
        for (var i = 0; i < 6; i++) tries.Add((await Send(guest, "POST", "/api/auth/invitation", new { token = "guess" })).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, tries[^1]); // SEC-08

        await Db(db => db.Invitations.ExecuteDeleteAsync());
        var token = await Invite();
        await Db(db => db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.AuthMode, "local_bypass")));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.Conflict), (await Look(token), (await Send(_admin, "POST", "/api/users/invitations", new { })).Status)); // USERS-06
    }

    private static Task<(HttpStatusCode Status, JsonNode? Body)> Choose(HttpClient who, string token, string password = "another-password") => Send(who, "POST", "/api/auth/password-link/accept", new { token, password });
    private static async Task<HttpStatusCode> SignIn(HttpClient who, string password) => (await Send(who, "POST", "/api/auth/login", new { username = "anna", password })).Status;

    [Fact] // AUTH-13
    public async Task Whoever_forgot_their_password_chooses_a_new_one_with_a_link_that_works_once()
    {
        var anna = Guest();
        await Accept(anna, await Invite(), "anna");
        var id = await Db(db => db.Users.Where(u => u.Username == "anna").Select(u => u.Id).SingleAsync());
        async Task<string> Link() => (string)(await Send(_admin, "POST", $"/api/users/{id}/password-link")).Body!["token"]!;
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(anna, "POST", $"/api/users/{id}/password-link")).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(_admin, "POST", "/api/users/1/password-link")).Status); // the first account

        var (old, token) = (await Link(), await Link());
        Assert.Empty(await Open()); // it is no invitation
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (await Look(token), (await Accept(Guest(), token, "eve")).Status));
        Assert.Equal(HttpStatusCode.NotFound, (await Choose(Guest(), await Invite())).Status); // nor the other way round
        Assert.Equal(HttpStatusCode.NotFound, (await Choose(Guest(), old)).Status); // replaced
        Assert.Equal("anna", (string)(await Send(Guest(), "POST", "/api/auth/password-link", new { token })).Body!["name"]!);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), ((await Send(anna, "GET", "/api/messages")).Status, await SignIn(Guest(), "my-own-password"))); // nothing changed yet
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.BadRequest), ((await Choose(anna, token)).Status, (await Choose(Guest(), token, "short")).Status));

        var phone = Guest();
        Assert.True((bool)(await Choose(phone, token)).Body!["signed_in"]!);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Unauthorized), ((await Send(phone, "GET", "/api/messages")).Status, (await Send(anna, "GET", "/api/messages")).Status)); // signed out everywhere else
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.OK), (await SignIn(Guest(), "my-own-password"), await SignIn(Guest(), "another-password")));
        Assert.Equal(HttpStatusCode.NotFound, (await Choose(Guest(), token)).Status);

        var late = await Link();
        await Db(db => db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.TotpSecret, "x")));
        Assert.False((bool)(await Choose(Guest(), late)).Body!["signed_in"]!); // the second factor is still asked for
        late = await Link();
        _clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(HttpStatusCode.NotFound, (await Choose(Guest(), late)).Status);
    }

    [Fact] // AUTH-14
    public async Task An_account_hears_of_a_sign_in_on_a_browser_it_did_not_use_before()
    {
        var anna = Guest();
        await Accept(anna, await Invite(), "anna");
        Task<List<string>> Told() => Db(db => db.InboxMessages.Where(m => m.Kind == "sign_ins").Select(m => m.Title + " " + m.Body).ToListAsync());
        await Send(anna, "GET", "/api/messages");
        await Send(anna, "POST", "/api/auth/logout");
        Assert.Equal(HttpStatusCode.OK, await SignIn(anna, "my-own-password")); // the same browser, after signing out
        var other = Guest();
        Assert.Equal(HttpStatusCode.Unauthorized, await SignIn(other, "wrong"));
        await Task.Delay(100);
        Assert.Empty(await Told());
        Assert.Equal(HttpStatusCode.OK, await SignIn(other, "my-own-password"));
        for (var n = 0; (await Told()).Count == 0; n++) { Assert.True(n < 400, "It took too long."); await Task.Delay(10); }
        Assert.StartsWith("New sign-in: ", Assert.Single(await Told()));
        Assert.Contains("From 203.0.113.", (await Told())[0]);
    }
}
