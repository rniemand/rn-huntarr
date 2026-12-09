using RnHuntarr.Data;

namespace RnHuntarr.Tests;

public class SettingsValidationTests
{
    private static Dictionary<string, string[]> With(object settings, string property, object? value)
    {
        settings.GetType().GetProperty(property)!.SetValue(settings, value);
        return SettingsValidator.Validate(settings);
    }

    private static Instance NewInstance(ArrApp app = ArrApp.Sonarr) => AppDefaults.BuiltIn(app).NewInstance("Test");

    [Fact]
    public void Built_in_defaults_are_valid()
    {
        Assert.Empty(SettingsValidator.Validate(new GeneralSettings()));
        Assert.Empty(SettingsValidator.Validate(new SwaparrSettings()));
        foreach (var app in Enum.GetValues<ArrApp>())
        {
            Assert.Empty(SettingsValidator.Validate(AppDefaults.BuiltIn(app)));
            Assert.Empty(SettingsValidator.Validate(NewInstance(app)));
        }
    }

    // Every range in spec §5.1–5.3: (property, lowest valid, highest valid). null bound = unbounded.
    [Theory]
    [InlineData("general", nameof(GeneralSettings.ResearchAfterHours), "research_after_hours", 1, 8760)]
    [InlineData("general", nameof(GeneralSettings.ApiTimeout), "api_timeout", 10, 600)]
    [InlineData("general", nameof(GeneralSettings.CommandWaitDelay), "command_wait_delay", 1, null)]
    [InlineData("general", nameof(GeneralSettings.CommandWaitAttempts), "command_wait_attempts", 1, null)]
    [InlineData("general", nameof(GeneralSettings.MaxDownloadQueueSize), "max_download_queue_size", -1, null)]
    [InlineData("general", nameof(GeneralSettings.HistoryRetentionDays), "history_retention_days", 1, 3650)]
    [InlineData("swaparr", nameof(SwaparrSettings.MaxStrikes), "max_strikes", 1, 10)]
    [InlineData("instance", nameof(Instance.SleepDuration), "sleep_duration", 60, 604800)]
    [InlineData("instance", nameof(Instance.HourlyCap), "hourly_cap", 1, 500)]
    [InlineData("instance", nameof(Instance.MissingCount), "missing_count", 0, 100)]
    [InlineData("instance", nameof(Instance.UpgradeCount), "upgrade_count", 0, 100)]
    [InlineData("instance", nameof(Instance.MaxDownloadQueueSize), "max_download_queue_size", -1, null)]
    [InlineData("instance", nameof(Instance.CapOverride), "cap_override", 1, 500)]
    [InlineData("defaults", nameof(AppDefaults.SleepDuration), "sleep_duration", 60, 604800)]
    [InlineData("defaults", nameof(AppDefaults.HourlyCap), "hourly_cap", 1, 500)]
    [InlineData("defaults", nameof(AppDefaults.MissingCount), "missing_count", 0, 100)]
    [InlineData("defaults", nameof(AppDefaults.UpgradeCount), "upgrade_count", 0, 100)]
    public void Ranges_accept_bounds_and_reject_outside(string kind, string property, string field, int min, int? max)
    {
        object Make() => kind switch
        {
            "general" => new GeneralSettings(),
            "swaparr" => new SwaparrSettings(),
            "instance" => NewInstance(),
            _ => AppDefaults.BuiltIn(ArrApp.Sonarr),
        };

        Assert.Empty(With(Make(), property, min));
        Assert.Contains(field, With(Make(), property, min - 1).Keys);
        if (max is int m)
        {
            Assert.Empty(With(Make(), property, m));
            Assert.Contains(field, With(Make(), property, m + 1).Keys);
        }
    }

    [Theory]
    [InlineData(nameof(GeneralSettings.AuthMode), "local_bypass", true)]
    [InlineData(nameof(GeneralSettings.AuthMode), "no_login", true)]
    [InlineData(nameof(GeneralSettings.AuthMode), "sso", false)]
    public void Auth_mode_values(string property, string value, bool valid) =>
        Assert.Equal(valid, With(new GeneralSettings(), property, value).Count == 0);

    [Theory]
    [InlineData("192.168.1.10", true)]
    [InlineData("10.0.0.0/8", true)]
    [InlineData("fd00::/8", true)]
    [InlineData("not-an-ip", false)]
    [InlineData("10.0.0.0/33", false)]
    public void Trusted_proxies_must_be_ips_or_cidrs(string proxy, bool valid)
    {
        var errors = SettingsValidator.Validate(new GeneralSettings { TrustedProxies = ["127.0.0.1", proxy] });
        Assert.Equal(valid, !errors.ContainsKey("trusted_proxies"));
    }

    [Theory]
    [InlineData(nameof(SwaparrSettings.MaxDownloadTime), "30m", true)]
    [InlineData(nameof(SwaparrSettings.MaxDownloadTime), "1d", true)]
    [InlineData(nameof(SwaparrSettings.MaxDownloadTime), "0h", false)]
    [InlineData(nameof(SwaparrSettings.MaxDownloadTime), "2 hours", false)]
    [InlineData(nameof(SwaparrSettings.IgnoreAboveSize), "1.5TB", true)]
    [InlineData(nameof(SwaparrSettings.IgnoreAboveSize), "500mb", true)]
    [InlineData(nameof(SwaparrSettings.IgnoreAboveSize), "25 GiB", false)]
    public void Swaparr_formats(string property, string value, bool valid) =>
        Assert.Equal(valid, With(new SwaparrSettings(), property, value).Count == 0);

    [Theory]
    [InlineData(ArrApp.Sonarr, nameof(Instance.MissingMode), "shows", true)]
    [InlineData(ArrApp.Sonarr, nameof(Instance.MissingMode), "album", false)]
    [InlineData(ArrApp.Sonarr, nameof(Instance.MissingMode), null, false)]
    [InlineData(ArrApp.Sonarr, nameof(Instance.UpgradeMode), "season_packs", true)]
    [InlineData(ArrApp.Sonarr, nameof(Instance.UpgradeMode), "shows", false)]
    [InlineData(ArrApp.Sonarr, nameof(Instance.ReleaseType), "digital", false)]
    [InlineData(ArrApp.Radarr, nameof(Instance.ReleaseType), "cinema", true)]
    [InlineData(ArrApp.Radarr, nameof(Instance.ReleaseType), "bluray", false)]
    [InlineData(ArrApp.Radarr, nameof(Instance.MissingMode), "episodes", false)]
    [InlineData(ArrApp.Lidarr, nameof(Instance.MissingMode), "album", true)]
    [InlineData(ArrApp.Lidarr, nameof(Instance.UpgradeMode), "album", false)]
    [InlineData(ArrApp.Readarr, nameof(Instance.MissingMode), "author", false)]
    public void App_specific_modes(ArrApp app, string property, string? value, bool valid) =>
        Assert.Equal(valid, With(NewInstance(app), property, value).Count == 0);

    [Fact]
    public void Built_in_app_modes_match_spec()
    {
        var sonarr = AppDefaults.BuiltIn(ArrApp.Sonarr);
        Assert.Equal(("episodes", "episodes", (string?)null), (sonarr.MissingMode, sonarr.UpgradeMode, sonarr.ReleaseType));
        Assert.Equal("physical", AppDefaults.BuiltIn(ArrApp.Radarr).ReleaseType);
        Assert.Equal("artist", AppDefaults.BuiltIn(ArrApp.Lidarr).MissingMode);
        var readarr = AppDefaults.BuiltIn(ArrApp.Readarr);
        Assert.Equal(((string?)null, (string?)null, (string?)null), (readarr.MissingMode, readarr.UpgradeMode, readarr.ReleaseType));
    }

    [Theory]
    [InlineData("  http://sonarr:8989/ ", "http://sonarr:8989", true)]
    [InlineData("https://host/sonarr\\", "https://host/sonarr", true)]
    [InlineData("", "", true)]
    [InlineData("ftp://host", "ftp://host", false)]
    [InlineData("sonarr:8989", "sonarr:8989", false)]
    public void Api_url_is_normalised_and_must_be_http(string input, string stored, bool valid)
    {
        var i = NewInstance();
        i.ApiUrl = input;
        Assert.Equal(stored, i.ApiUrl);
        Assert.Equal(valid, !SettingsValidator.Validate(i).ContainsKey("api_url"));
    }

    [Fact]
    public void Name_is_required()
    {
        Assert.Contains("name", With(NewInstance(), nameof(Instance.Name), "").Keys);
        Assert.Contains("name", With(NewInstance(), nameof(Instance.Name), new string('x', 101)).Keys);
    }

    [Fact]
    public void Mode_errors_are_reported_alongside_range_errors()
    {
        var i = NewInstance();
        i.HourlyCap = 0;
        i.MissingMode = "bogus";
        var errors = SettingsValidator.Validate(i);
        Assert.Contains("hourly_cap", errors.Keys);
        Assert.Contains("missing_mode", errors.Keys);
    }

    [Fact]
    public void A_leftover_readarr_instance_is_never_runnable() // D-20
    {
        var readarr = AppDefaults.BuiltIn(ArrApp.Readarr).NewInstance("Readarr 1");
        (readarr.ApiUrl, readarr.ApiKey) = ("http://readarr:8787", "key");
        Assert.False(Engine.InstanceLoop.IsRunnable(readarr));
        var lidarr = AppDefaults.BuiltIn(ArrApp.Lidarr).NewInstance("Lidarr 1");
        (lidarr.ApiUrl, lidarr.ApiKey) = ("http://lidarr:8686", "key");
        Assert.True(Engine.InstanceLoop.IsRunnable(lidarr));
    }
}
