using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace RnHuntarr.Tests;

public sealed class SystemEndpointsTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
    private readonly TestApp _factory;

    public SystemEndpointsTests() =>
        _factory = new TestApp(s => s.Replace(ServiceDescriptor.Singleton<TimeProvider>(_clock)));

    [Fact]
    public async Task Ping_returns_ok()
    {
        var body = await _factory.Api().GetStringAsync("/ping");
        Assert.Equal("""{"status":"OK"}""", body);
    }

    [Fact]
    public void Config_dir_is_created_from_CONFIG_DIR()
    {
        _ = _factory.Server; // start the host
        Assert.True(Directory.Exists(_factory.ConfigDir));
        Assert.Equal(_factory.ConfigDir, _factory.Services.GetRequiredService<AppPaths>().ConfigDir);
    }

    [Fact]
    public async Task System_info_reports_version_time_tz_and_uptime()
    {
        var client = _factory.Api();
        _ = _factory.Server; // it starts now, not with the first request
        _clock.Advance(TimeSpan.FromSeconds(90));

        using var doc = JsonDocument.Parse(await client.GetStringAsync("/api/system/info"));
        var root = doc.RootElement;

        // The <Version> in Directory.Build.props, which this test project is built with too, so a version bump needs no edit here.
        Assert.StartsWith(typeof(SystemEndpointsTests).Assembly.GetName().Version!.ToString(3), root.GetProperty("version").GetString());
        Assert.Equal(90, root.GetProperty("uptime_seconds").GetInt64());
        Assert.Equal(_clock.GetUtcNow(), root.GetProperty("server_time").GetDateTimeOffset());
        Assert.Equal(_clock.LocalTimeZone.Id, root.GetProperty("timezone").GetString());
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public Task DisposeAsync() => _factory.DisposeAsync().AsTask();
}
