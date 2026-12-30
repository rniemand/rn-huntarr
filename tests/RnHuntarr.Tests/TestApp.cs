using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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
    /// <summary>The app makes its own data-protection key, as in production, instead of getting the run's shared one.</summary>
    public bool MakesOwnKey { get; init; }
    public FakeArr Arr { get; } = new(clock);

    /// <summary>
    /// DB-13: with RNH_TEST_DB=mariadb (and RNH_MARIADB=1) every TestApp runs on MariaDB, in a database named after its
    /// CONFIG_DIR so a restart on the same directory finds its data. A test that sets DB_ENGINE itself keeps its choice.
    /// </summary>
    public static bool OnMariaDb => Environment.GetEnvironmentVariable("RNH_TEST_DB") == "mariadb";

    private string Database => "rnh_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ConfigDir)))[..16].ToLowerInvariant();
    private bool UsesMariaDb => OnMariaDb && settings?.ContainsKey("DB_ENGINE") != true;
    public FakeHttpClientFactory Clients => field ??= new(Arr);

    /// <summary>
    /// An rn-huntarr.db with every migration applied, made once per test run. Applying the ~40 migrations (each its own
    /// transaction, flushed to disk) was most of an app's startup, and hundreds of apps start in a run.
    /// </summary>
    private static readonly Lazy<string> MigratedSqlite = new(() =>
    {
        var path = Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", $"migrated-{Guid.NewGuid():N}.db");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var db = new RnHuntarr.Data.HuntarrDb(new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<RnHuntarr.Data.HuntarrDb>()
            .UseSqlite($"Data Source={path};Pooling=False").Options))
            Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.Migrate(db.Database);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => File.Delete(path);
        return path;
    });

    /// <summary>Fills an in-memory database with the migrated one.</summary>
    public static void CopyMigrated(SqliteConnection memory)
    {
        using var source = new SqliteConnection($"Data Source={new Uri(MigratedSqlite.Value)}?immutable=1;Pooling=False"); // no locks: many tests copy it at once
        source.Open();
        source.BackupDatabase(memory);
    }

    /// <summary>One data-protection key for the whole run: each app would otherwise make its own as it starts.</summary>
    private static readonly Lazy<(string Name, byte[] Xml)> Key = new(() =>
    {
        var dir = Directory.CreateTempSubdirectory("rnh-key-");
        var services = new ServiceCollection();
        services.AddDataProtection().PersistKeysToFileSystem(dir);
        using (var provider = services.BuildServiceProvider()) provider.GetRequiredService<IDataProtectionProvider>().CreateProtector("tests").Protect([1]);
        var file = dir.GetFiles().Single();
        var key = (file.Name, File.ReadAllBytes(file.FullName));
        dir.Delete(recursive: true);
        return key;
    });

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("CONFIG_DIR", ConfigDir);
        var file = Path.Combine(ConfigDir, "rn-huntarr.db");
        if (!UsesMariaDb && settings?.GetValueOrDefault("DB_ENGINE") is null or "" or "sqlite" && !File.Exists(file))
        {
            Directory.CreateDirectory(ConfigDir);
            File.Copy(MigratedSqlite.Value, file); // startup then has no migration to apply
        }
        var keys = Directory.CreateDirectory(Path.Combine(ConfigDir, "data-protection"));
        if (!MakesOwnKey && keys.GetFiles().Length == 0) File.WriteAllBytes(Path.Combine(keys.FullName, Key.Value.Name), Key.Value.Xml);
        builder.UseSetting("HEALTH_BACKGROUND", "false"); // the health loop's calls would land among each test's own requests
        builder.UseSetting("SABNZBD_SPEED_BACKGROUND", "false"); // likewise
        builder.UseSetting("SONGS_BACKGROUND", "false"); // likewise
        builder.UseSetting("LYRICS_BACKGROUND", "false"); // likewise
        builder.UseSetting("LIBRARY_BACKGROUND", "false"); // likewise
        builder.UseSetting("PLEX_BACKGROUND", "false"); // likewise
        builder.UseSetting("INTROS_BACKGROUND", "false"); // likewise
        builder.UseSetting("LINES_BACKGROUND", "false"); // likewise
        builder.UseSetting("SEEK_PICTURES_BACKGROUND", "false");
        builder.UseSetting("MEDIA_SCAN_BACKGROUND", "false"); // likewise
        foreach (var (key, value) in settings ?? []) builder.UseSetting(key, value);
        if (UsesMariaDb)
        {
            builder.UseSetting("DB_ENGINE", "mariadb");
            MariaDb.Clone(Database).GetAwaiter().GetResult(); // startup then has no migration to apply
            builder.UseSetting("DB_CONNECTION_STRING", MariaDb.ConnectionString(Database, maxPool: 10).GetAwaiter().GetResult());
        }
        builder.ConfigureServices((ctx, s) =>
        {
            // Minimal hosting fixes the web root when the builder is created, so a "webroot" setting is ignored; set it here.
            if (settings?.GetValueOrDefault("webroot") is { } webRoot)
                (ctx.HostingEnvironment.WebRootPath, ctx.HostingEnvironment.WebRootFileProvider) = (webRoot, new PhysicalFileProvider(webRoot));
            s.Replace(ServiceDescriptor.Singleton<IHttpClientFactory>(Clients));
            s.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock is null ? new ShortSecond() : new SkipsMissedTicks(clock)));
            // on real time, a new instance's loop starts as late as it may: its calls would land among the test's own requests
            if ((jitterMs ?? (clock is null ? () => 30_000 : null)) is { } jitter) s.Replace(ServiceDescriptor.Singleton<Random>(new TestRandom(jitter)));
            configureServices?.Invoke(s);
        });
    }

    /// <summary>
    /// A client that keeps cookies and sends the CSRF header like the UI does. With <paramref name="signIn"/> its first
    /// request runs setup (or login, if the account exists) as <see cref="Username"/>. The app starts with that request, not here:
    /// many a class makes a client for each of its tests, also for those that never use it.
    /// </summary>
    public HttpClient Api(bool signIn = true, CookieContainer? jar = null)
    {
        jar ??= new CookieContainer();
        return new(new CsrfHandler(jar, signIn) { InnerHandler = new FakeTimeCookies(jar) { InnerHandler = new StartsWhenAsked(this) } }) { BaseAddress = ClientOptions.BaseAddress };
    }

    private sealed class StartsWhenAsked(TestApp app) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (this) InnerHandler ??= app.Server.CreateHandler();
            return base.SendAsync(request, ct);
        }
    }

    /// <summary>Stops one of the app's background loops, so that only the test runs its work.</summary>
    public async Task<T> Stopped<T>() where T : Microsoft.Extensions.Hosting.BackgroundService
    {
        var loop = Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<T>().Single();
        try { await loop.StopAsync(CancellationToken.None); }
        catch (AggregateException e) when (LostKill(e)) { }
        return loop;
    }

    /// <summary>
    /// Stopping cancels running queries, and the MySQL connector cancels one by connecting again to KILL it; under a
    /// full parallel run Docker's port forwarding sometimes drops that connection. The app or loop has stopped either way.
    /// </summary>
    private bool LostKill(AggregateException e) =>
        UsesMariaDb && e.Flatten().InnerExceptions.All(x => x is IOException || x.Message.StartsWith("Authentication to host", StringComparison.Ordinal));

    /// <remarks>Test classes dispose their app from <c>IAsyncLifetime</c>: xUnit 2 never calls a test class's <c>IAsyncDisposable</c>.</remarks>
    public override async ValueTask DisposeAsync()
    {
        try { await base.DisposeAsync(); }
        catch (AggregateException e) when (LostKill(e)) { }
        // Pooled connections keep the db file open on Windows. Only this app's pool: clearing them all made every running
        // app reopen its file.
        SqliteConnection.ClearPool(new SqliteConnection($"Data Source={Path.Combine(ConfigDir, "rn-huntarr.db")}"));
        try { if (!KeepConfigDir && Directory.Exists(ConfigDir)) Directory.Delete(ConfigDir, recursive: true); }
        catch (IOException) { } // a file still open after a failed stop: a temp folder is left behind
        if (!KeepConfigDir && UsesMariaDb) await MariaDb.Drop(Database);
    }
}

/// <summary>
/// Real time, except that a wait of exactly one second takes 10 ms: that is how long the app waits before asking an *arr whether
/// its command has finished, which every test that starts a search would otherwise sit through. Repeating timers keep their pace.
/// </summary>
public sealed class ShortSecond : TimeProvider
{
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, dueTime == TimeSpan.FromSeconds(1) && period == Timeout.InfiniteTimeSpan ? TimeSpan.FromMilliseconds(10) : dueTime, period);
}

/// <summary>
/// The fake clock, except that a repeating timer fires once per <c>Advance</c>, however many of its ticks that passes, and keeps to
/// its schedule. The fake one fires each missed tick: a day is 86,400 of them for each of the app's one-second timers, which was
/// most of the test run. A <see cref="PeriodicTimer"/>, the app's only kind, drops ticks it is too late for anyway.
/// </summary>
public sealed class SkipsMissedTicks(FakeTimeProvider clock) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();
    public override long GetTimestamp() => clock.GetTimestamp();
    public override long TimestampFrequency => clock.TimestampFrequency;
    public override TimeZoneInfo LocalTimeZone => clock.LocalTimeZone;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        period > TimeSpan.Zero ? new Repeating(clock, callback, state, dueTime, period) : clock.CreateTimer(callback, state, dueTime, period);

    private sealed class Repeating : ITimer
    {
        private readonly FakeTimeProvider _clock;
        private readonly ITimer _once;
        private DateTimeOffset _due;
        private TimeSpan _period;

        public Repeating(FakeTimeProvider clock, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _clock = clock;
            _once = clock.CreateTimer(_ =>
            {
                if (_period > TimeSpan.Zero)
                {
                    var now = _clock.GetUtcNow();
                    _due += _period * (Math.Floor((now - _due) / _period) + 1); // the first tick still to come
                    _once!.Change(_due - now, Timeout.InfiniteTimeSpan);
                }
                callback(state);
            }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            Change(dueTime, period);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            (_due, _period) = (_clock.GetUtcNow() + dueTime, period);
            return _once.Change(dueTime, Timeout.InfiniteTimeSpan);
        }

        public void Dispose() => _once.Dispose();
        public ValueTask DisposeAsync() => _once.DisposeAsync();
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

/// <summary>
/// A cookie jar handler like <see cref="CookieContainerHandler"/>, except that it drops a cookie's expiry date before storing
/// it: the app dates cookies by its (often fake, days-old) clock, which a real-time jar would see as expired. A deletion
/// (an expiry before 2000, as ASP.NET sends) still deletes. The response's Set-Cookie headers are left as sent.
/// </summary>
public sealed partial class FakeTimeCookies(CookieContainer jar) : DelegatingHandler
{
    [GeneratedRegex(@";\s*(?:expires|max-age)=[^;]*", RegexOptions.IgnoreCase)]
    private static partial Regex Expiry();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        if (jar.GetCookieHeader(uri) is { Length: > 0 } cookies) request.Headers.Add("Cookie", cookies);
        var response = await base.SendAsync(request, ct);
        if (response.Headers.TryGetValues("Set-Cookie", out var headers))
            foreach (var header in headers)
            {
                jar.SetCookies(uri, header);
                var stored = jar.GetCookies(uri).FirstOrDefault(c => header.StartsWith(c.Name + "=", StringComparison.Ordinal));
                if (stored is null && !IsDeletion(header)) jar.SetCookies(uri, Expiry().Replace(header, ""));
            }
        return response;
    }

    private static bool IsDeletion(string header) =>
        Regex.Match(header, @"expires=([^;]+)", RegexOptions.IgnoreCase) is { Success: true } m
        && DateTimeOffset.TryParse(m.Groups[1].Value, out var at) && at.Year < 2000;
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
