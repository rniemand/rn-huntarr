using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace RnHuntarr.Tests;

/// <summary>The real host on a throw-away CONFIG_DIR.</summary>
public sealed class TestApp(Action<IServiceCollection>? configureServices = null) : WebApplicationFactory<Program>
{
    public string ConfigDir { get; } = Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("CONFIG_DIR", ConfigDir);
        if (configureServices is not null) builder.ConfigureServices(configureServices);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        SqliteConnection.ClearAllPools(); // pooled connections keep the db file open on Windows
        if (Directory.Exists(ConfigDir)) Directory.Delete(ConfigDir, recursive: true);
    }
}
