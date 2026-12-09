using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace RnHuntarr.Tests;

/// <summary>
/// The real host on a throw-away CONFIG_DIR. *arr calls go to <see cref="Arr"/> (never the network). With a
/// <paramref name="clock"/>, the engine runs on fake time and start-up jitter comes from <paramref name="jitterMs"/>.
/// </summary>
public sealed class TestApp(Action<IServiceCollection>? configureServices = null, FakeTimeProvider? clock = null, Func<int>? jitterMs = null)
    : WebApplicationFactory<Program>
{
    public string ConfigDir { get; } = Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", Guid.NewGuid().ToString("N"));
    public FakeArr Arr { get; } = new(clock);
    public FakeHttpClientFactory Clients => field ??= new(Arr);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("CONFIG_DIR", ConfigDir);
        builder.ConfigureServices(s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IHttpClientFactory>(Clients));
            if (clock is not null) s.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
            if (jitterMs is not null) s.Replace(ServiceDescriptor.Singleton<Random>(new TestRandom(jitterMs)));
            configureServices?.Invoke(s);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        SqliteConnection.ClearAllPools(); // pooled connections keep the db file open on Windows
        if (Directory.Exists(ConfigDir)) Directory.Delete(ConfigDir, recursive: true);
    }
}

/// <summary>A Random whose <c>Next(min, max)</c> comes from a function (which may throw), clamped to the range.</summary>
public sealed class TestRandom(Func<int> next) : Random
{
    public override int Next(int minValue, int maxValue) => maxValue > minValue ? Math.Clamp(next(), minValue, maxValue - 1) : minValue;
}
