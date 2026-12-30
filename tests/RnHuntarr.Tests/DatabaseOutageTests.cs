using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using MySql.Data.MySqlClient;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using Serilog;
using Serilog.Core;
using Serilog.Extensions.Logging;

namespace RnHuntarr.Tests;

/// <summary>DB-14: MariaDB goes away while RnHuntarr runs. Needs no server: the errors come from the real connector.</summary>
public sealed class DatabaseOutageTests
{
    private static async Task<Exception> ConnectTo(int port) => await Assert.ThrowsAnyAsync<Exception>(async () =>
    {
        await using var c = new MySqlConnection($"Server=127.0.0.1;Port={port};Database=x;User=u;Password=p;Pooling=false;ConnectionTimeout=5");
        await c.OpenAsync();
    });

    /// <summary>As Docker's port forwarding while the server restarts: it accepts, then hangs up.</summary>
    private static async Task<Exception> HangUp()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accept = Task.Run(async () => { while (true) (await listener.AcceptTcpClientAsync()).Dispose(); });
        var e = await ConnectTo(((IPEndPoint)listener.LocalEndpoint).Port);
        listener.Stop();
        await Assert.ThrowsAnyAsync<Exception>(() => accept);
        return e;
    }

    private sealed class Outage : DbConnectionInterceptor
    {
        public volatile Exception? Now;
        public volatile int Hits;
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection c, ConnectionEventData d, InterceptionResult r, CancellationToken ct = default) =>
            Now is { } e ? throw Hit(e) : ValueTask.FromResult(r);
        private Exception Hit(Exception e) { Hits++; return e; }
    }

    [Fact]
    public async Task Knows_an_outage_from_another_error()
    {
        Assert.True(DatabaseOutage.Is(await HangUp()));
        Assert.True(DatabaseOutage.Is(new InvalidOperationException("x", await ConnectTo(1)))); // nobody listens; wrapped, as EF does
        Assert.False(DatabaseOutage.Is(new IOException("a file")));
        Assert.False(DatabaseOutage.Is(new DbUpdateException("a duplicate")));
        Assert.False(DatabaseOutage.Is(null));
    }

    [Fact]
    public async Task Requests_say_so_and_work_again_afterwards()
    {
        var outage = new Outage();
        await using var app = new TestApp(s => s.ConfigureDbContext<HuntarrDb>(o => o.AddInterceptors(outage)), settings: new() { ["DB_ENGINE"] = "" });
        var api = app.Api();
        (await api.GetAsync("/api/system/info")).EnsureSuccessStatusCode();

        outage.Now = await HangUp();
        var res = await api.GetAsync("/api/system/info");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Equal("true", res.Headers.GetValues(DatabaseOutage.Header).Single());
        Assert.Contains("can't reach its database", await res.Content.ReadAsStringAsync());
        Assert.True(res.Headers.Contains("Content-Security-Policy"));
        var page = await api.GetAsync("/");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "text/html"), (page.StatusCode, page.Content.Headers.ContentType?.MediaType));

        outage.Now = null;
        (await api.GetAsync("/api/system/info")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task The_scanner_of_changed_files_outlives_it()
    {
        var (outage, clock) = (new Outage(), new FakeTimeProvider(DateTimeOffset.UtcNow));
        await using var app = new TestApp(s => s.ConfigureDbContext<HuntarrDb>(o => o.AddInterceptors(outage)), clock,
            settings: new() { ["DB_ENGINE"] = "", ["MEDIA_SCAN_BACKGROUND"] = "true" });
        var (scanner, cache) = (app.Services.GetRequiredService<MediaScanner>(), app.Services.GetRequiredService<ArrCache>());
        for (var i = 0; scanner.Status.FinishedAt is null && i < 200; i++) // its first pass, which finds nothing
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(20);
        }
        Assert.NotNull(scanner.Status.FinishedAt);

        outage.Now = await HangUp();
        cache.FileChanged(Guid.NewGuid(), 1);
        for (var i = 0; outage.Hits == 0 && i < 200; i++) await Task.Delay(20);
        Assert.NotEqual(0, outage.Hits);
        await Task.WhenAny(scanner.ExecuteTask!, Task.Delay(300));
        Assert.False(scanner.ExecuteTask!.IsCompleted); // a loop that ends with an error stops the whole app
    }

    [Theory] // NOTIFY-27: the offline delay is 10 minutes
    [InlineData(12, true)]
    [InlineData(4, false)]
    public async Task An_outage_is_told_once_it_is_over_if_it_was_long(int minutes, bool told)
    {
        var (outage, clock) = (new Outage(), new FakeTimeProvider(DateTimeOffset.UtcNow));
        await using var app = new TestApp(s => s.ConfigureDbContext<HuntarrDb>(o => o.AddInterceptors(outage)), clock, settings: new() { ["DB_ENGINE"] = "" });
        var api = app.Api();
        using (var added = await api.PostAsJsonAsync("/api/notifications/targets", new { name = "Hook", kind = "webhook", url = "https://hooks.example/in" })) added.EnsureSuccessStatusCode();
        var jobs = app.Services.GetRequiredService<BackgroundJobs>();
        async Task Minutes(int count)
        {
            for (var i = 0; i < count; i++)
            {
                clock.Advance(TimeSpan.FromMinutes(1));
                var now = clock.GetUtcNow();
                for (var n = 0; n < 200 && jobs.Of("schedules").FinishedAt != now; n++) await Task.Delay(10);
                Assert.Equal(now, jobs.Of("schedules").FinishedAt);
                await Task.Delay(30); // its next wait has begun
            }
        }
        for (var n = 0; n < 200 && jobs.Of("schedules").FinishedAt is null; n++) await Task.Delay(10);
        await Task.Delay(30);
        outage.Now = await HangUp();
        await Minutes(minutes);
        outage.Now = null;
        await Minutes(1);

        List<string> Sent() => [.. app.Arr.Requests.Where(r => r.Url == "https://hooks.example/in").Select(r => r.Body!)];
        for (var n = 0; n < (told ? 300 : 20) && Sent().Count == 0; n++) await Task.Delay(20);
        if (!told) { Assert.Empty(Sent()); return; }
        var message = Assert.Single(Sent());
        Assert.Contains("database_back", message);
        Assert.Contains($"about {minutes} minutes", message);
    }

    [Fact]
    public async Task The_log_has_one_line_without_a_stack_trace()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", Guid.NewGuid().ToString("N"));
        var e = await HangUp();
        using (var serilog = Logging.Configure(new LoggerConfiguration(), dir, new LoggingLevelSwitch(), console: false).CreateLogger())
        using (var factory = new SerilogLoggerFactory(serilog))
        {
            factory.CreateLogger("Microsoft.EntityFrameworkCore.Query").LogError(e, "An exception occurred");
            factory.CreateLogger("RnHuntarr.X").LogError(e, "Schedule check failed");
        }
        Assert.EndsWith("RnHuntarr.X - ERROR - Schedule check failed: RnHuntarr can't reach its database.",
            Assert.Single(File.ReadAllLines(Path.Combine(dir, "rn-huntarr.log"))));
        Directory.Delete(dir, recursive: true);
    }
}
