using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>USERS U1: roles, what a user may call, the first account, RESET_AUTH, the bypass modes and the upgrade.</summary>
public sealed class UserAccountTests : IAsyncLifetime
{
    private TestApp _app = new(s => s.AddSingleton<IStartupFilter, TestSocket>());

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _app.DisposeAsync().AsTask();

    private T Db<T>(Func<HuntarrDb, T> use)
    {
        using var scope = _app.Services.CreateScope();
        return use(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }

    /// <summary>The first account signed in, and another account made beside it.</summary>
    private async Task<(HttpClient Admin, int Id)> WithUser(string name = "guest", UserRole role = UserRole.User, bool mustChange = false)
    {
        var admin = _app.Api();
        (await admin.GetAsync("/api/status")).EnsureSuccessStatusCode();
        return (admin, Add(name, role, mustChange));
    }

    private int Add(string name, UserRole role = UserRole.User, bool mustChange = false) => Db(db =>
    {
        var user = new User { Username = name, Role = role, MustChangePassword = mustChange, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = DateTime.UtcNow };
        db.Users.Add(user);
        db.SaveChanges();
        return user.Id;
    });

    private async Task<HttpClient> SignIn(string name, string password = TestApp.Password)
    {
        var client = _app.Api(signIn: false);
        (await client.PostAsJsonAsync("/api/auth/login", new { username = name, password })).EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<HttpStatusCode> Status(HttpClient client, string path = "/api/status") => (await client.GetAsync(path)).StatusCode;
    private static async Task<JsonElement> Mode(HttpClient client) => await client.GetFromJsonAsync<JsonElement>("/api/auth/mode");

    /// <summary>Every route that needs a session, as "GET /api/status" with an address to call it by.</summary>
    private List<(string Name, HttpMethod Method, string Url)> Routes() =>
    [.. _app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
        .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null && e.Metadata.GetMetadata<HttpMethodMetadata>() is not null)
        .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m => (UserAccess.Name(m, e.RoutePattern.RawText), new HttpMethod(m),
            Regex.Replace(e.RoutePattern.RawText!, @"\{\**([^}:]+)(:[a-z]+)?\}", p => p.Groups[2].Value switch
            {
                ":guid" => Guid.NewGuid().ToString(),
                ":int" or ":long" => "987654",
                _ => "x",
            }))))];

    private static async Task<HttpResponseMessage> Call(HttpClient client, HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        if (method != HttpMethod.Get) request.Content = JsonContent.Create(new { });
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    [Fact]
    public async Task A_user_is_refused_every_route_that_is_not_listed()
    {
        await WithUser();
        var user = await SignIn("guest");
        var routes = Routes();
        Assert.True(routes.Count > 200, $"only {routes.Count} routes found");
        Assert.Empty(UserAccess.OpenToUsers.Except(routes.Select(r => r.Name))); // a renamed route would close without a word

        var wrong = new List<string>();
        foreach (var (name, method, url) in routes)
        {
            var status = (await Call(user, method, url)).StatusCode;
            if (status == HttpStatusCode.Unauthorized || status == HttpStatusCode.Forbidden == UserAccess.OpenToUsers.Contains(name)) wrong.Add($"{name}: {(int)status}");
        }
        Assert.Empty(wrong);
        Assert.Equal(HttpStatusCode.NotFound, await Status(user, "/api/no-such-thing"));
    }

    [Theory] // AUTH-17
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_api_key_opens_only_its_own_list(bool control)
    {
        var made = await (await _app.Api().PostAsJsonAsync("/api/keys", new { name = "script", can_control = control })).Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        using var script = _app.CreateClient();
        script.DefaultRequestHeaders.Add("X-Api-Key", (string)made!["key"]!);
        var (routes, open) = (Routes().Where(r => r.Name.Contains(" /api/")).ToList(), control ? ApiKeys.Reads.Union(ApiKeys.Controls).ToHashSet() : ApiKeys.Reads.ToHashSet());
        Assert.Equal(["GET /api/summary"], open.Except(routes.Select(r => r.Name))); // it needs no sign-in, so it isn't among them

        var wrong = new List<string>();
        foreach (var (name, method, url) in routes)
        {
            var status = (await Call(script, method, url)).StatusCode;
            if (status == HttpStatusCode.Unauthorized || status == HttpStatusCode.Forbidden == open.Contains(name)) wrong.Add($"{name}: {(int)status}");
        }
        Assert.Empty(wrong);
        Assert.Equal(HttpStatusCode.NotFound, await Status(script, "/api/no-such-thing"));
        Assert.Equal(HttpStatusCode.Forbidden, await Status(script, "/api/auth/mode")); // nor what is open to everyone
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(script, HttpMethod.Post, "/api/auth/login")).StatusCode);
    }

    [Fact]
    public async Task A_first_password_must_be_changed_before_anything_else()
    {
        await WithUser(mustChange: true, role: UserRole.Admin);
        var user = await SignIn("guest");
        Assert.True((await Mode(user)).GetProperty("must_change_password").GetBoolean());
        foreach (var (name, method, url) in Routes().Where(r => r.Name != UserAccess.ChangePassword))
            Assert.True((await Call(user, method, url)).StatusCode == HttpStatusCode.Forbidden, name);
        Assert.True((await (await user.GetAsync("/api/user")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("must_change_password").GetBoolean());

        async Task<HttpStatusCode> Change(string to) =>
            (await user.PutAsJsonAsync("/api/user/password", new { current_password = TestApp.Password, new_password = to })).StatusCode;
        Assert.Equal(HttpStatusCode.BadRequest, await Change(TestApp.Password)); // USERS-19
        Assert.Equal(HttpStatusCode.NoContent, await Change("my own password"));
        Assert.Equal(HttpStatusCode.OK, await Status(user));
        Assert.False((await Mode(user)).GetProperty("must_change_password").GetBoolean());
    }

    [Fact]
    public async Task The_mode_tells_the_role_and_other_accounts_to_those_who_may_know()
    {
        var admin = _app.Api();
        await admin.GetAsync("/api/status");
        var alone = await Mode(admin);
        Assert.Equal(("admin", false), (alone.GetProperty("role").GetString(), alone.GetProperty("other_accounts").GetBoolean()));

        Add("guest");
        Assert.True((await Mode(admin)).GetProperty("other_accounts").GetBoolean());
        var user = await Mode(await SignIn("GUEST")); // whatever the capitals
        Assert.Equal(("guest", "user", false), (user.GetProperty("username").GetString(), user.GetProperty("role").GetString(), user.GetProperty("other_accounts").GetBoolean()));
        var nobody = await Mode(_app.Api(signIn: false));
        Assert.Equal((JsonValueKind.Null, false), (nobody.GetProperty("role").ValueKind, nobody.GetProperty("other_accounts").GetBoolean()));
    }

    [Fact]
    public async Task A_changed_role_applies_at_the_next_request_and_a_removed_account_is_signed_out()
    {
        var (admin, id) = await WithUser(role: UserRole.Admin);
        var other = await SignIn("guest");
        Assert.Equal(HttpStatusCode.OK, await Status(other));

        Db(db => db.Users.Where(u => u.Id == id).ExecuteUpdate(s => s.SetProperty(u => u.Role, UserRole.User)));
        Assert.Equal(HttpStatusCode.Forbidden, await Status(other));
        Assert.Equal(HttpStatusCode.OK, await Status(other, "/api/likes"));

        Db(db => db.Users.Where(u => u.Id == id).ExecuteDelete());
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(other, "/api/likes"));
        Assert.Equal(HttpStatusCode.OK, await Status(admin));
        Assert.True(Add("next") > id); // USERS-03: an id is never used again
    }

    [Fact]
    public async Task Each_account_manages_only_itself()
    {
        var (admin, _) = await WithUser();
        var user = await SignIn("guest");

        var taken = await user.PutAsJsonAsync("/api/user/username", new { username = TestApp.Username.ToUpperInvariant(), password = TestApp.Password });
        Assert.Equal(HttpStatusCode.BadRequest, taken.StatusCode);
        (await user.PutAsJsonAsync("/api/user/username", new { username = "visitor", password = TestApp.Password })).EnsureSuccessStatusCode();
        Assert.Equal("visitor", (await user.GetFromJsonAsync<JsonElement>("/api/user")).GetProperty("username").GetString());
        Assert.Equal(TestApp.Username, (await admin.GetFromJsonAsync<JsonElement>("/api/user")).GetProperty("username").GetString());

        // two-factor of one, and its used codes, leave the other alone
        var secret = (await (await user.PostAsync("/api/user/2fa/setup", null)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString()!;
        (await user.PostAsJsonAsync("/api/user/2fa/verify", new { code = Totp.Code(secret, Totp.StepAt(DateTimeOffset.UtcNow)) })).EnsureSuccessStatusCode();
        Db(db => db.Users.Where(u => u.Username == "visitor").ExecuteUpdate(s => s.SetProperty(u => u.TotpLastStep, 0)));
        var elsewhere = _app.Api(signIn: false);
        elsewhere.DefaultRequestHeaders.Add(TestSocket.Header, "203.0.113.7"); // SEC-08: five sign-ins and password checks a minute from one address
        var login = await elsewhere.PostAsJsonAsync("/api/auth/login",
            new { username = "visitor", password = TestApp.Password, code = Totp.Code(secret, Totp.StepAt(DateTimeOffset.UtcNow)) });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var first = Db(db => db.Users.AsNoTracking().Single(u => u.Id == User.FirstId));
        Assert.Equal(((string?)null, 0L), (first.TotpSecret, first.TotpLastStep));
        Assert.True(Db(db => db.Users.AsNoTracking().Single(u => u.Username == "visitor")).TotpLastStep > 0);
    }

    [Fact]
    public async Task Bypass_modes_are_refused_while_there_are_other_accounts()
    {
        var (admin, id) = await WithUser();
        foreach (var mode in new[] { "local_bypass", "no_login" })
        {
            var refused = await admin.PutAsJsonAsync("/api/settings/general", new { auth_mode = mode });
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.True((await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("auth_mode", out _));
        }
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/settings/general", new { api_timeout = 30 })).StatusCode);
        Assert.Equal("login", Db(db => db.GeneralSettings.Single().AuthMode));

        Db(db => db.Users.Where(u => u.Id == id).ExecuteDelete());
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/settings/general", new { auth_mode = "no_login" })).StatusCode);
        Assert.Equal("admin", (await Mode(_app.Api(signIn: false))).GetProperty("role").GetString()); // let in as an admin, as before
        Assert.Equal(HttpStatusCode.OK, await Status(_app.Api(signIn: false)));
    }

    [Fact]
    public async Task Reset_auth_makes_room_for_a_new_first_account_and_keeps_the_others()
    {
        var jar = new CookieContainer();
        _app.KeepConfigDir = true;
        var (_, id) = await WithUser();
        var before = _app.Api(signIn: false, jar: jar);
        (await before.PostAsJsonAsync("/api/auth/login", new { username = "guest", password = TestApp.Password })).EnsureSuccessStatusCode();
        var dir = _app.ConfigDir;
        await _app.DisposeAsync();
        _app = new TestApp(settings: new() { ["RESET_AUTH"] = "true" }, configDir: dir);

        var user = _app.Api(signIn: false, jar: jar);
        Assert.Equal(HttpStatusCode.OK, await Status(user, "/api/likes")); // still signed in
        Assert.False((await Mode(user)).GetProperty("setup_required").GetBoolean());
        var visitor = _app.Api(signIn: false);
        var mode = await Mode(visitor);
        Assert.Equal((true, true), (mode.GetProperty("setup_required").GetBoolean(), mode.GetProperty("other_accounts").GetBoolean()));

        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync("/api/auth/setup", new { username = "Guest", password = "a new password" })).StatusCode);
        (await visitor.PostAsJsonAsync("/api/auth/setup", new { username = "owner", password = "a new password" })).EnsureSuccessStatusCode();
        Assert.Equal([(User.FirstId, UserRole.Admin), (id, UserRole.User)], Db(db => db.Users.OrderBy(u => u.Id).AsEnumerable().Select(u => (u.Id, u.Role)).ToList()));
        Assert.Equal(HttpStatusCode.OK, await Status(visitor));
    }

    /// <summary>A signed-in client from its own address: SEC-08's limit is five a minute for each.</summary>
    private HttpClient From(HttpClient client, int address)
    {
        client.DefaultRequestHeaders.Remove(TestSocket.Header);
        client.DefaultRequestHeaders.Add(TestSocket.Header, $"203.0.113.{address}");
        return client;
    }

    private static async Task<List<JsonElement>> Accounts(HttpClient admin) => (await admin.GetFromJsonAsync<List<JsonElement>>("/api/users"))!;

    [Fact]
    public async Task An_admin_adds_people_with_a_first_password()
    {
        var admin = From(_app.Api(), 1);
        var added = await admin.PostAsJsonAsync("/api/users", new { username = " anna ", password = "first password" });
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        Assert.DoesNotContain("password_hash", await added.Content.ReadAsStringAsync());
        (await admin.PostAsJsonAsync("/api/users", new { username = "zed", password = "first password", role = "admin" })).EnsureSuccessStatusCode();
        Assert.Equal([("anna", "user", true), (TestApp.Username, "admin", false), ("zed", "admin", true)], (await Accounts(admin))
            .Select(a => (a.GetProperty("username").GetString()!, a.GetProperty("role").GetString()!, a.GetProperty("must_change_password").GetBoolean())));

        async Task<string[]> Fields(object body)
        {
            var refused = await From(admin, 2).PostAsJsonAsync("/api/users", body);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            return [.. (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").EnumerateObject().Select(p => p.Name)];
        }
        Assert.Equal(["username"], await Fields(new { username = "ANNA", password = "first password" }));
        Assert.Equal(["username", "password", "role"], await Fields(new { username = "ab", password = "short", role = 7 }));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/users", new { username = "bob", password = "first password", role = "owner" })).StatusCode);

        var anna = await SignIn("anna", "first password");
        Assert.True((await Mode(anna)).GetProperty("must_change_password").GetBoolean());
    }

    [Fact]
    public async Task Changing_an_account_ends_its_sessions()
    {
        var (admin, id) = await WithUser();
        var user = await SignIn("guest");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/users/{id}/role", new { role = "admin" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(user, "/api/likes"));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/users/{id}/role", new { })).StatusCode);

        user = await SignIn("guest");
        Assert.Equal(HttpStatusCode.OK, await Status(user));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/users/{id}/password", new { password = "short" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/users/{id}/password", new { password = "a second first one" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(user));

        Db(db => db.Users.Where(u => u.Id == id).ExecuteUpdate(s => s.SetProperty(u => u.TotpSecret, "SECRET").SetProperty(u => u.TotpLastStep, 9)));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/users/{id}/two-factor")).StatusCode);
        user = From(_app.Api(signIn: false), 3);
        (await user.PostAsJsonAsync("/api/auth/login", new { username = "guest", password = "a second first one" })).EnsureSuccessStatusCode();
        Assert.True((await Mode(user)).GetProperty("must_change_password").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/users/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(user));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/users/{id}")).StatusCode);
    }

    [Fact]
    public async Task The_first_account_and_your_own_are_refused()
    {
        var (first, id) = await WithUser(role: UserRole.Admin);
        var second = From(await SignIn("guest"), 4);
        foreach (var (client, target) in new[] { (first, User.FirstId), (second, User.FirstId), (second, id) })
        {
            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/users/{target}/role", new { role = "user" })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/users/{target}/password", new { password = "taken over" })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/users/{target}/two-factor")).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/users/{target}")).StatusCode);
        }
        Assert.Equal([UserRole.Admin, UserRole.Admin], Db(db => db.Users.Select(u => u.Role).ToList()));
        Assert.Equal(HttpStatusCode.OK, await Status(first));
    }

    [Fact]
    public async Task Accounts_need_login_mode_and_a_real_session()
    {
        var admin = _app.Api();
        (await admin.PutAsJsonAsync("/api/settings/general", new { auth_mode = "no_login" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/users", new { username = "anna", password = "first password" })).StatusCode); // USERS-06
        var bypass = _app.Api(signIn: false);
        Assert.Equal(HttpStatusCode.Forbidden, await Status(bypass, "/api/users"));
        Assert.Equal(HttpStatusCode.Forbidden, (await bypass.PostAsJsonAsync("/api/users", new { username = "anna", password = "first password" })).StatusCode);
        Assert.Equal(1, Db(db => db.Users.Count()));
    }

    [Fact]
    public async Task Removing_an_account_deletes_its_rows_in_every_table_and_no_others()
    {
        var (admin, id) = await WithUser();
        var types = Db(db => db.Model.GetEntityTypes().Where(t => t.FindProperty("UserId") is not null).Select(t => t.ClrType).ToList());
        Assert.True(types.Count >= 10, string.Join(", ", types));
        Db(db =>
        {
            foreach (var type in types)
                foreach (var (variant, user) in new[] { (0, id), (1, User.FirstId) })
                {
                    var row = MariaDbTests.Sample(db.Model.FindEntityType(type)!, variant);
                    type.GetProperty("UserId")!.SetValue(row, user);
                    db.Add(row);
                }
            return db.SaveChanges();
        });

        (await admin.DeleteAsync($"/api/users/{id}")).EnsureSuccessStatusCode();

        foreach (var type in types)
            Assert.Equal([User.FirstId], Db(db => MariaDbTests.Query(db, type).Result.Cast<object>().Select(r => (int)type.GetProperty("UserId")!.GetValue(r)!).Distinct().ToList()));
    }

    [Fact]
    public void Upgrading_sqlite_makes_the_account_an_admin()
    {
        var dir = Directory.CreateTempSubdirectory("rnh-upgrade");
        try
        {
            using var db = new HuntarrDb(new DbContextOptionsBuilder<HuntarrDb>().UseSqlite($"Data Source={Path.Combine(dir.FullName, "old.db")};Pooling=False").Options);
            Upgrade(db, '"');
        }
        finally { dir.Delete(true); }
    }

    [MariaDbFact]
    public async Task Upgrading_mariadb_makes_the_account_an_admin()
    {
        await using var db = new MariaDbHuntarrDb(new DbContextOptionsBuilder<MariaDbHuntarrDb>()
            .UseMariaDb(await MariaDb.ConnectionString($"rnh_upgrade_{Guid.NewGuid():N}"[..30])).Options);
        Upgrade(db, '`');
    }

    /// <summary>From 0.2.173's schema, with its account in it.</summary>
    private static void Upgrade(HuntarrDb db, char quote)
    {
        db.GetService<IMigrator>().Migrate(db.Database.GetMigrations().TakeWhile(m => !m.EndsWith("_UserAccounts", StringComparison.Ordinal)).Last());
        db.Database.ExecuteSqlRaw("""
            INSERT INTO "user" (id, username, password_hash, security_stamp, created_at, totp_secret, totp_last_step)
            VALUES (1, 'Owner', 'hash', 'stamp', '2026-12-09 10:00:00', 'SECRET', 7)
            """.Replace('"', quote));
        var lidarr = Guid.NewGuid();
        foreach (var (table, at) in new[] { ("liked_tracks", "liked_at"), ("disliked_tracks", "disliked_at") })
#pragma warning disable EF1002, EF1003 // the names are the two above
            db.Database.ExecuteSqlRaw($"INSERT INTO {table} (instance_id, track_id, artist_id, album_id, title, artist, album, {at}) VALUES ({{0}}, 5, 1, 1, 'Song', 'A', 'B', '2026-12-09 10:00:00')", lidarr);
#pragma warning restore EF1002, EF1003
        db.Database.ExecuteSqlRaw("INSERT INTO saved_queues (name, tracks_json, track_count, created_at, updated_at) VALUES ('Mix', '[]', 0, '2026-12-09 10:00:00', '2026-12-09 10:00:00')");

        db.Database.Migrate();

        // USERS-16: they stay with the first account, and another can like the same song
        Assert.Equal((1, lidarr, "Song"), db.LikedTracks.AsNoTracking().AsEnumerable().Select(l => (l.UserId, l.InstanceId, l.Title)).Single());
        Assert.Equal((1, lidarr, "Song"), db.DislikedTracks.AsNoTracking().AsEnumerable().Select(l => (l.UserId, l.InstanceId, l.Title)).Single());
        Assert.Equal((1, "Mix"), db.SavedQueues.AsNoTracking().AsEnumerable().Select(q => (q.UserId, q.Name)).Single());
        db.LikedTracks.Add(new() { UserId = 2, InstanceId = lidarr, TrackId = 5 });
        db.SaveChanges();

        var owner = db.Users.AsNoTracking().Single();
        Assert.Equal((1, "Owner", "hash", "stamp", "SECRET", 7L, UserRole.Admin, false),
            (owner.Id, owner.Username, owner.PasswordHash, owner.SecurityStamp, owner.TotpSecret, owner.TotpLastStep, owner.Role, owner.MustChangePassword));
        db.Users.Add(new() { Username = "guest" });
        db.SaveChanges();
        Assert.Equal(2, db.Users.Single(u => u.Username == "guest").Id);
        db.Users.Where(u => u.Id == 2).ExecuteDelete();
        db.ChangeTracker.Clear();
        db.Users.Add(new() { Username = "another" });
        db.SaveChanges();
        Assert.Equal(3, db.Users.Single(u => u.Username == "another").Id);
        db.ChangeTracker.Clear();
        db.Users.Add(new() { Username = "another" });
        Assert.Throws<DbUpdateException>(() => db.SaveChanges());
    }
}
