using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

public sealed class DatabaseTests : IAsyncLifetime
{
    private readonly TestApp _factory = new();

    private HuntarrDb Db() => _factory.Services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>();

    [Fact]
    public void Fresh_start_creates_db_and_seeds_built_in_defaults()
    {
        var db = Db();
        Assert.Equal(!TestApp.OnMariaDb, File.Exists(Path.Combine(_factory.ConfigDir, "rn-huntarr.db")));
        Assert.Empty(db.Database.GetPendingMigrations());

        Assert.Equivalent(new GeneralSettings(), db.GeneralSettings.Single());
        foreach (var app in Enum.GetValues<ArrApp>())
            Assert.Equivalent(AppDefaults.BuiltIn(app), db.AppDefaults.Single(d => d.App == app));
        Assert.Empty(db.Instances);
    }

    [Fact]
    public void Initialize_restores_missing_rows_without_touching_existing_ones()
    {
        var db = Db();
        db.AppDefaults.Single(d => d.App == ArrApp.Radarr).HourlyCap = 7;
        db.AppDefaults.Remove(db.AppDefaults.Single(d => d.App == ArrApp.Sonarr));
        db.GeneralSettings.RemoveRange(db.GeneralSettings);
        db.SaveChanges();

        var fresh = Db();
        fresh.Initialize();

        Assert.Equal(7, fresh.AppDefaults.Single(d => d.App == ArrApp.Radarr).HourlyCap);
        Assert.Equivalent(AppDefaults.BuiltIn(ArrApp.Sonarr), fresh.AppDefaults.Single(d => d.App == ArrApp.Sonarr));
        Assert.Equivalent(new GeneralSettings(), fresh.GeneralSettings.Single());
    }

    [Fact]
    public void New_instance_takes_app_defaults_not_built_ins()
    {
        var db = Db();
        var defaults = db.AppDefaults.Single(d => d.App == ArrApp.Sonarr);
        defaults.SleepDuration = 3600;
        defaults.MissingMode = "season_packs";
        defaults.MaxDownloadQueueSize = 5;
        db.SaveChanges();

        var instance = Db().AppDefaults.Single(d => d.App == ArrApp.Sonarr).NewInstance("Sonarr 1");

        Assert.Equal((ArrApp.Sonarr, 3600, "season_packs", 5), (instance.App, instance.SleepDuration, instance.MissingMode, instance.MaxDownloadQueueSize));
        Assert.Equal(20, instance.HourlyCap); // untouched app default = built-in
        Assert.True(instance.Enabled);
        Assert.False(instance.Paused);
        Assert.Null(instance.CapOverride);
    }

    [Fact]
    public void Instances_and_lists_round_trip()
    {
        var db = Db();
        var instance = AppDefaults.BuiltIn(ArrApp.Lidarr).NewInstance("Lidarr 1");
        instance.ApiUrl = "http://lidarr:8686/";
        instance.ApiKey = "secret";
        instance.CapOverride = 5;
        db.Instances.Add(instance);
        db.GeneralSettings.Single().TrustedProxies = ["10.0.0.1", "192.168.0.0/16"];
        db.SaveChanges();

        var read = Db();
        Assert.Equivalent(instance, read.Instances.Single());
        Assert.Equal(["10.0.0.1", "192.168.0.0/16"], read.GeneralSettings.Single().TrustedProxies);
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public Task DisposeAsync() => _factory.DisposeAsync().AsTask();
}
