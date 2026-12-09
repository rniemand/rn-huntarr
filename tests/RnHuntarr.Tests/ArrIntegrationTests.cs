using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Logging.Abstractions;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using RnHuntarr.Engine.Strategies;

namespace RnHuntarr.Tests;

/// <summary>Runs only with RNH_INTEGRATION=1 (CI's integration job): needs Docker and pulls the *arr images.</summary>
public sealed class IntegrationFactAttribute : FactAttribute
{
    public IntegrationFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("RNH_INTEGRATION") != "1") Skip = "Set RNH_INTEGRATION=1 to run against real *arr containers.";
    }
}

/// <summary>
/// OPS-06: our client, hunt step and Swaparr against real Sonarr/Radarr/Lidarr (linuxserver images, empty libraries):
/// the endpoints we call exist and parse, commands run to completion, and a full cycle reports no errors.
/// </summary>
public sealed class ArrIntegrationTests
{
    private static async Task<(IContainer Container, ArrClient Client)> Start(ArrApp app, int port)
    {
        var name = app.ToString().ToLowerInvariant();
        var container = new ContainerBuilder($"lscr.io/linuxserver/{name}:latest")
            .WithEnvironment("PUID", "1000").WithEnvironment("PGID", "1000").WithEnvironment("TZ", "Etc/UTC")
            .WithPortBinding(port, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort((ushort)port).ForPath("/ping")))
            .Build();
        await container.StartAsync();

        string key = "";
        for (var i = 0; i < 30 && key.Length == 0; i++)
        {
            var r = await container.ExecAsync(["sh", "-c", "grep -o '<ApiKey>[^<]*' /config/config.xml | cut -d'>' -f2"]);
            key = r.Stdout.Trim();
            if (key.Length == 0) await Task.Delay(1000);
        }
        Assert.NotEmpty(key);
        var url = $"http://{container.Hostname}:{container.GetMappedPublicPort(port)}";
        return (container, new ArrClient(new HttpClient(), app, url, key, TimeSpan.FromSeconds(30), TimeProvider.System));
    }

    [IntegrationFact] public Task Sonarr() => Run(ArrApp.Sonarr, 8989, "RefreshMonitoredDownloads");
    [IntegrationFact] public Task Radarr() => Run(ArrApp.Radarr, 7878, "RefreshMonitoredDownloads");
    [IntegrationFact] public Task Lidarr() => Run(ArrApp.Lidarr, 8686, "RefreshMonitoredDownloads");

    private static async Task Run(ArrApp app, int port, string command)
    {
        var (container, client) = await Start(app, port);
        await using var _ = container;
        using var h = new HuntHarness(app);

        var status = await client.GetSystemStatus(default); // HUNT-04
        Assert.False(string.IsNullOrEmpty(status.Version));
        Assert.Equal(0, await client.GetQueueSize(default)); // HUNT-06
        Assert.Empty(await Swaparr.FetchQueue(client, app, default)); // SWAP-01

        var id = await client.PostCommand(new { name = command }, default); // HUNT-23/24
        Assert.Equal(CommandOutcome.Completed, await client.WaitForCommand(id, 1, 30, default));

        // A whole cycle: both hunt modes plus Swaparr, through the real strategies.
        h.Instance.UpgradeCount = 1;
        h.Instance.SwaparrEnabled = true;
        var db = h.Db();
        db.SwaparrSettings.Single().Enabled = true;
        db.SaveChanges();
        IHuntStrategy[] strategies =
            [new SonarrStrategy(NullLogger<SonarrStrategy>.Instance), new RadarrStrategy(NullLogger<RadarrStrategy>.Instance), new LidarrStrategy()];
        var step = new HuntStep(h.Scopes, strategies, h.Clock, new Random(1), new ListLogger<HuntStep>(h.Log));
        var result = await step.RunAsync(h.Instance, h.General, client, default);
        Assert.Equal("Nothing to search", result);
        Assert.DoesNotContain(h.Log.Lines, l => l.StartsWith("Error") || l.StartsWith("Warning"));
    }
}
