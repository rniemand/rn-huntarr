using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Time.Testing;

namespace RnHuntarr.Tests;

/// <summary>
/// The real host on a throw-away CONFIG_DIR. *arr calls go to <see cref="Arr"/> (never the network). With a
/// <paramref name="clock"/>, the engine runs on fake time and start-up jitter comes from <paramref name="jitterMs"/>.
/// </summary>
public sealed class TestApp(Action<IServiceCollection>? configureServices = null, FakeTimeProvider? clock = null, Func<int>? jitterMs = null,
    Dictionary<string, string>? settings = null, string? configDir = null)
    : WebApplicationFactory<Program>
{
    public const string Username = "tester";
    public const string Password = "test-password-123";

    public string ConfigDir { get; } = configDir ?? Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", Guid.NewGuid().ToString("N"));

    /// <summary>Leave CONFIG_DIR on disposal, so a second TestApp can start on it (a restart).</summary>
    public bool KeepConfigDir { get; set; }
    public FakeArr Arr { get; } = new(clock);
    public FakeHttpClientFactory Clients => field ??= new(Arr);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("CONFIG_DIR", ConfigDir);
        foreach (var (key, value) in settings ?? []) builder.UseSetting(key, value);
        builder.ConfigureServices((ctx, s) =>
        {
            // Minimal hosting fixes the web root when the builder is created, so a "webroot" setting is ignored; set it here.
            if (settings?.GetValueOrDefault("webroot") is { } webRoot)
                (ctx.HostingEnvironment.WebRootPath, ctx.HostingEnvironment.WebRootFileProvider) = (webRoot, new PhysicalFileProvider(webRoot));
            s.Replace(ServiceDescriptor.Singleton<IHttpClientFactory>(Clients));
            if (clock is not null) s.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
            if (jitterMs is not null) s.Replace(ServiceDescriptor.Singleton<Random>(new TestRandom(jitterMs)));
            configureServices?.Invoke(s);
        });
    }

    /// <summary>
    /// A client that keeps cookies and sends the CSRF header like the UI does. With <paramref name="signIn"/> its first
    /// request runs setup (or login, if the account exists) as <see cref="Username"/>.
    /// </summary>
    public HttpClient Api(bool signIn = true, CookieContainer? jar = null)
    {
        jar ??= new CookieContainer();
        return CreateDefaultClient(new CsrfHandler(jar, signIn), new CookieContainerHandler(jar));
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        SqliteConnection.ClearAllPools(); // pooled connections keep the db file open on Windows
        if (!KeepConfigDir && Directory.Exists(ConfigDir)) Directory.Delete(ConfigDir, recursive: true);
    }
}

/// <summary>A Random whose <c>Next(min, max)</c> comes from a function (which may throw), clamped to the range.</summary>
public sealed class TestRandom(Func<int> next) : Random
{
    public override int Next(int minValue, int maxValue) => maxValue > minValue ? Math.Clamp(next(), minValue, maxValue - 1) : minValue;
}

/// <summary>Echoes the XSRF-TOKEN cookie in X-CSRF-Token (fetching one first if needed); optionally signs in first.</summary>
public sealed class CsrfHandler(CookieContainer jar, bool signIn) : DelegatingHandler
{
    private bool _ready = !signIn;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var root = new Uri(request.RequestUri!.GetLeftPart(UriPartial.Authority));
        if (!_ready)
        {
            _ready = true;
            var credentials = JsonContent.Create(new { username = TestApp.Username, password = TestApp.Password });
            var setup = await SendAsync(new HttpRequestMessage(HttpMethod.Post, new Uri(root, "/api/auth/setup")) { Content = credentials }, ct);
            if (setup.StatusCode == HttpStatusCode.Conflict)
                setup = await SendAsync(new HttpRequestMessage(HttpMethod.Post, new Uri(root, "/api/auth/login"))
                {
                    Content = JsonContent.Create(new { username = TestApp.Username, password = TestApp.Password }),
                }, ct);
            setup.EnsureSuccessStatusCode();
        }
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
        {
            if (Token(root) is null) await base.SendAsync(new HttpRequestMessage(HttpMethod.Get, new Uri(root, "/api/auth/mode")), ct);
            request.Headers.Remove("X-CSRF-Token");
            if (Token(root) is { } token) request.Headers.Add("X-CSRF-Token", token);
        }
        return await base.SendAsync(request, ct);
    }

    private string? Token(Uri root) => jar.GetCookies(root)["XSRF-TOKEN"]?.Value;
}

/// <summary>Sets the socket address from the <see cref="Header"/> request header (test hosts have none), for per-client IPs.</summary>
public sealed class TestSocket : IStartupFilter
{
    public const string Header = "X-Test-Socket";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((HttpContext ctx, Func<Task> n) =>
        {
            if (ctx.Request.Headers[Header].ToString() is { Length: > 0 } ip) ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            return n();
        });
        next(app);
    };
}
