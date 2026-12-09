using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace RnHuntarr.Tests;

public sealed class SystemEndpointsTests : IDisposable
{
    private readonly string _configDir = Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
    private readonly WebApplicationFactory<Program> _factory;

    public SystemEndpointsTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("CONFIG_DIR", _configDir);
            b.ConfigureServices(s => s.Replace(ServiceDescriptor.Singleton<TimeProvider>(_clock)));
        });
    }

    [Fact]
    public async Task Ping_returns_ok()
    {
        var body = await _factory.CreateClient().GetStringAsync("/ping");
        Assert.Equal("""{"status":"OK"}""", body);
    }

    [Fact]
    public void Config_dir_is_created_from_CONFIG_DIR()
    {
        _ = _factory.Server; // start the host
        Assert.True(Directory.Exists(_configDir));
        Assert.Equal(_configDir, _factory.Services.GetRequiredService<AppPaths>().ConfigDir);
    }

    [Fact]
    public async Task System_info_reports_version_time_tz_and_uptime()
    {
        var client = _factory.CreateClient();
        _clock.Advance(TimeSpan.FromSeconds(90));

        using var doc = JsonDocument.Parse(await client.GetStringAsync("/api/system/info"));
        var root = doc.RootElement;

        Assert.StartsWith("0.1.0", root.GetProperty("version").GetString());
        Assert.Equal(90, root.GetProperty("uptime_seconds").GetInt64());
        Assert.Equal(_clock.GetUtcNow(), root.GetProperty("server_time").GetDateTimeOffset());
        Assert.Equal(_clock.LocalTimeZone.Id, root.GetProperty("timezone").GetString());
    }

    public void Dispose()
    {
        _factory.Dispose();
        if (Directory.Exists(_configDir)) Directory.Delete(_configDir, recursive: true);
    }
}
