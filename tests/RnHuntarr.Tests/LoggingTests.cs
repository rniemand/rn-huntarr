using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Extensions.Logging;

namespace RnHuntarr.Tests;

public sealed class LoggingTests : IDisposable
{
    private const string Key = "0123456789abcdef0123456789ABCDEF";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", Guid.NewGuid().ToString("N"));
    private readonly LoggingLevelSwitch _level = new();
    private readonly Logger _serilog;
    private readonly Microsoft.Extensions.Logging.ILogger _log;

    public LoggingTests()
    {
        _serilog = Logging.Configure(new LoggerConfiguration(), _dir, _level, console: false).CreateLogger();
        _log = new SerilogLoggerFactory(_serilog).CreateLogger("RnHuntarr.Hunt");
    }

    private string[] Lines(string file)
    {
        _serilog.Dispose(); // flush and release the files
        var path = Path.Combine(_dir, file);
        return File.Exists(path) ? File.ReadAllLines(path) : [];
    }

    [Theory]
    [InlineData($"GET http://sonarr:8989/api/v3/series?apikey={Key}", "GET http://sonarr:8989/api/v3/series?apikey=[REDACTED]")]
    [InlineData("X-Api-Key: abc-not-hex", "X-Api-Key: [REDACTED]")]
    [InlineData("""{"api_key":"hunter2","name":"x"}""", """{"api_key":"[REDACTED]","name":"x"}""")]
    [InlineData($"key {Key} used", "key [REDACTED] used")]
    [InlineData("instance 3f2504e0-4f89-11d3-9a0c-0305e82c3301 ok", "instance 3f2504e0-4f89-11d3-9a0c-0305e82c3301 ok")]
    [InlineData("hash 0123456789abcdef0123456789abcdef01234567", "hash 0123456789abcdef0123456789abcdef01234567")]
    public void Redact_masks_api_keys_only(string input, string expected) =>
        Assert.Equal(expected, Logging.Redact(input));

    [Fact]
    public void Keys_are_redacted_in_messages_properties_and_exceptions()
    {
        using (_log.BeginAppScope("sonarr", "Sonarr 1"))
            _log.LogError(new HttpRequestException($"failed http://x/api?apikey={Key}"), "Request {Url} failed", $"http://x/api?apikey={Key}");

        var text = string.Join('\n', Lines("sonarr.log"));
        Assert.DoesNotContain(Key, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, CountOf(text, "apikey=[REDACTED]"));
    }

    [Fact]
    public void App_events_go_to_their_file_with_instance_name_and_LOG01_format()
    {
        using (_log.BeginAppScope("radarr", "Radarr 4K"))
            _log.LogWarning("Hourly cap reached {Count} of {Limit}", 20, 20);
        _log.LogInformation("System event");

        var radarr = Assert.Single(Lines("radarr.log"));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} - radarr - WARNING - \[Radarr 4K\] Hourly cap reached 20 of 20$", radarr);
        var system = Assert.Single(File.ReadAllLines(Path.Combine(_dir, "rn-huntarr.log")));
        Assert.Matches(@" - RnHuntarr\.Hunt - INFO - System event$", system);
        Assert.False(File.Exists(Path.Combine(_dir, "sonarr.log")));
    }

    [Fact]
    public void A_nested_swaparr_scope_wins_over_the_instance_loop_scope()
    {
        using (_log.BeginAppScope("sonarr", "Sonarr 1"))
        {
            _log.LogInformation("hunting");
            using (_log.BeginAppScope("swaparr", "Sonarr 1"))
                _log.LogInformation("Strike 1 of 3");
        }
        Assert.EndsWith("- swaparr - INFO - [Sonarr 1] Strike 1 of 3", Assert.Single(Lines("swaparr.log")));
        Assert.EndsWith("hunting", Assert.Single(Lines("sonarr.log")));
    }

    [Fact]
    public void Strings_are_not_quoted()
    {
        using (_log.BeginAppScope("swaparr"))
            _log.LogInformation("Removed {Name}", "Some.Movie.2024");
        Assert.EndsWith("- swaparr - INFO - Removed Some.Movie.2024", Assert.Single(Lines("swaparr.log")));
    }

    [Fact]
    public void Debug_mode_toggles_level_without_restart()
    {
        _log.LogDebug("hidden");
        _level.ApplyDebugMode(true);
        _log.LogDebug("shown");
        _level.ApplyDebugMode(false);
        _log.LogDebug("hidden again");

        Assert.EndsWith("- DEBUG - shown", Assert.Single(Lines("rn-huntarr.log")));
    }

    private static int CountOf(string text, string value) => (text.Length - text.Replace(value, "").Length) / value.Length;

    public void Dispose()
    {
        _serilog.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }
}
