using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>S22: SEC-04 client address and the AUTH-01 local-network check, table-driven.</summary>
public sealed class ClientAddressTests
{
    private static readonly string[] Docker = ["172.18.0.0/16"];
    private static readonly string[] OneProxy = ["172.18.0.2"];
    private static readonly string[] None = [];

    public static TheoryData<string, string?, string?, string[], string, bool> Cases => new()
    {
        // socket,             Forwarded,                    X-Forwarded-For,               trusted,  client,           local
        { "192.168.1.5",       null,                         null,                          None,     "192.168.1.5",    true },
        { "10.1.2.3",          null,                         null,                          None,     "10.1.2.3",       true },
        { "127.0.0.1",         null,                         null,                          None,     "127.0.0.1",      true },
        { "172.16.0.1",        null,                         null,                          None,     "172.16.0.1",     true },
        { "172.31.255.255",    null,                         null,                          None,     "172.31.255.255", true },
        { "172.15.255.255",    null,                         null,                          None,     "172.15.255.255", false },
        { "172.32.0.1",        null,                         null,                          None,     "172.32.0.1",     false },
        { "8.8.8.8",           null,                         null,                          None,     "8.8.8.8",        false },
        { "::1",               null,                         null,                          None,     "::1",            true },
        { "::ffff:192.168.1.5", null,                        null,                          None,     "192.168.1.5",    true },
        { "fd12:3456::1",      null,                         null,                          None,     "fd12:3456::1",   true },
        { "fe80::1",           null,                         null,                          None,     "fe80::1",        true },
        { "2001:db8::1",       null,                         null,                          None,     "2001:db8::1",    false },
        // Forwarding headers from a peer that is not a trusted proxy: never local, even if they claim a LAN address.
        { "192.168.1.10",      null,                         "8.8.8.8",                     None,     "192.168.1.10",   false },
        { "192.168.1.10",      null,                         "192.168.1.20",                None,     "192.168.1.10",   false },
        { "192.168.1.10",      "for=192.168.1.20",           null,                          Docker,   "192.168.1.10",   false },
        // A trusted proxy: the forwarded client decides.
        { "172.18.0.2",        null,                         "8.8.8.8",                     OneProxy, "8.8.8.8",        false },
        { "172.18.0.2",        null,                         "192.168.1.20",                Docker,   "192.168.1.20",   true },
        { "172.18.0.2",        null,                         "8.8.8.8, 172.18.0.3",         Docker,   "8.8.8.8",        false }, // two proxies of ours
        { "172.18.0.2",        null,                         "192.168.1.20, 8.8.8.8",       Docker,   "8.8.8.8",        false }, // spoofed left hop ignored
        { "172.18.0.2",        null,                         "unknown",                     Docker,   "172.18.0.2",     false },
        { "172.18.0.2",        "for=192.0.2.60;proto=http",  null,                          Docker,   "192.0.2.60",     false },
        { "172.18.0.2",        "for=\"[fd00::5]:4711\"",     null,                          Docker,   "fd00::5",        true },
        { "172.18.0.2",        "for=10.0.0.7:8080",          "8.8.8.8",                     Docker,   "10.0.0.7",       true },  // Forwarded wins
        { "172.18.0.2",        "for=_hidden",                null,                          Docker,   "172.18.0.2",     false },
        { "172.18.0.2",        null,                         null,                          Docker,   "172.18.0.2",     true },  // the proxy itself, no headers
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Resolves_the_client_and_whether_it_is_local(string socket, string? forwarded, string? xff, string[] trusted, string client, bool local)
    {
        var (address, mayBeLocal) = ClientAddress.Resolve(IPAddress.Parse(socket), forwarded, xff, trusted);
        Assert.Equal(IPAddress.Parse(client), address);
        Assert.Equal(local, mayBeLocal && ClientAddress.IsLocal(address));
    }

    [Fact]
    public void No_socket_address_is_not_local() => Assert.False(ClientAddress.IsLocal(null));
}

/// <summary>S22: the modes end to end (AUTH-01, AUTH-02, AUTH-05). The socket address comes from a test header.</summary>
public sealed class AuthModeTests : IAsyncDisposable
{
    private const string TestIp = "X-Test-Socket";
    private readonly TestApp _app = new(s => s.AddSingleton<IStartupFilter, SocketFromHeader>());

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private sealed class SocketFromHeader : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext ctx, Func<Task> n) =>
            {
                if (ctx.Request.Headers[TestIp].ToString() is { Length: > 0 } ip) ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip);
                return n();
            });
            next(app);
        };
    }

    private void Settings(string mode, params string[] trusted)
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var g = db.GeneralSettings.Single();
        (g.AuthMode, g.TrustedProxies) = (mode, trusted.ToList());
        db.SaveChanges();
    }

    private HttpClient Client(string ip, string? xff = null)
    {
        var client = _app.Api(signIn: false);
        client.DefaultRequestHeaders.Add(TestIp, ip);
        if (xff is not null) client.DefaultRequestHeaders.Add("X-Forwarded-For", xff);
        return client;
    }

    private static async Task<HttpStatusCode> Status(HttpClient client) => (await client.GetAsync("/api/status")).StatusCode;

    private static async Task<JsonElement> Mode(HttpClient client) => await client.GetFromJsonAsync<JsonElement>("/api/auth/mode");

    private async Task CreateAccount() => (await _app.Api().GetAsync("/api/status")).EnsureSuccessStatusCode();

    [Fact]
    public async Task Login_mode_needs_a_session_even_on_the_lan()
    {
        await CreateAccount();
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(Client("192.168.1.5")));
    }

    [Theory]
    [InlineData("192.168.1.5", null, new string[0], HttpStatusCode.OK)]
    [InlineData("::1", null, new string[0], HttpStatusCode.OK)]
    [InlineData("8.8.8.8", null, new string[0], HttpStatusCode.Unauthorized)]
    [InlineData("192.168.1.10", "8.8.8.8", new string[0], HttpStatusCode.Unauthorized)]               // untrusted proxy
    [InlineData("192.168.1.10", "192.168.1.20", new string[0], HttpStatusCode.Unauthorized)]          // even claiming LAN
    [InlineData("172.18.0.2", "192.168.1.20", new[] { "172.18.0.0/16" }, HttpStatusCode.OK)]           // trusted proxy, LAN client
    [InlineData("172.18.0.2", "203.0.113.9", new[] { "172.18.0.0/16" }, HttpStatusCode.Unauthorized)]  // trusted proxy, internet client
    public async Task Local_bypass_lets_only_local_clients_in(string socket, string? xff, string[] trusted, HttpStatusCode expected)
    {
        await CreateAccount();
        Settings("local_bypass", trusted);
        using var client = Client(socket, xff);

        Assert.Equal(expected, await Status(client));
        var mode = await Mode(client);
        Assert.Equal(expected == HttpStatusCode.OK, mode.GetProperty("authenticated").GetBoolean());
        Assert.Equal(JsonValueKind.Null, mode.GetProperty("username").ValueKind); // AUTH-05: no user menu
    }

    [Fact]
    public async Task No_login_lets_everyone_in_and_state_changes_still_need_the_csrf_header()
    {
        await CreateAccount();
        Settings("no_login");
        using var client = Client("203.0.113.9");

        Assert.Equal(HttpStatusCode.OK, await Status(client));
        var mode = await Mode(client);
        Assert.Equal(("no_login", true, false), (mode.GetProperty("mode").GetString(), mode.GetProperty("authenticated").GetBoolean(),
            mode.GetProperty("setup_required").GetBoolean()));
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/settings/general", new { debug_mode = true })).StatusCode);

        using var raw = _app.CreateClient(); // no CSRF handler
        raw.DefaultRequestHeaders.Add(TestIp, "203.0.113.9");
        Assert.Equal(HttpStatusCode.BadRequest, (await raw.PutAsJsonAsync("/api/settings/general", new { debug_mode = false })).StatusCode);
    }

    [Fact]
    public async Task A_signed_in_session_keeps_its_username_in_bypass_modes()
    {
        await CreateAccount();
        Settings("local_bypass");
        using var signedIn = _app.Api();
        Assert.Equal(TestApp.Username, (await Mode(signedIn)).GetProperty("username").GetString());
    }

    [Fact]
    public async Task Switching_no_login_back_to_login_without_an_account_reopens_the_wizard()
    {
        Settings("no_login"); // no account was ever made
        using var client = Client("203.0.113.9");
        Assert.False((await Mode(client)).GetProperty("setup_required").GetBoolean());

        (await client.PutAsJsonAsync("/api/settings/general", new { auth_mode = "login" })).EnsureSuccessStatusCode();

        var mode = await Mode(client);
        Assert.Equal((true, false), (mode.GetProperty("setup_required").GetBoolean(), mode.GetProperty("authenticated").GetBoolean()));
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(client));
    }
}
