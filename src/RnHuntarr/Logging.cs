using System.Text;
using System.Text.RegularExpressions;
using RnHuntarr.Data;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Filters;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace RnHuntarr;

/// <summary>§13: one log file per app plus rn-huntarr.log, rotated, redacted, level switchable at runtime.</summary>
public static partial class Logging
{
    /// <summary>Log apps with their own file (LOG-01). Events without one of these go to rn-huntarr.log.</summary>
    public static readonly string[] Apps = ["sonarr", "radarr", "lidarr", Plex];
    public const string Plex = "plex"; // PLEX-13
    public const string SystemLog = "rn-huntarr";
    public const string AppProperty = "App";
    public const string InstanceProperty = "Instance";

    public static LoggerConfiguration Configure(LoggerConfiguration lc, string logDir, LoggingLevelSwitch level, bool console = true)
    {
        var formatter = new LineFormatter();
        lc.MinimumLevel.ControlledBy(level)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning) // one line per *arr request otherwise
            .Enrich.FromLogContext()
            // DB-14: whoever asked logs it too
            .Filter.ByExcluding(e => Matching.FromSource("Microsoft.EntityFrameworkCore")(e) && DatabaseOutage.Is(e.Exception));
        if (console) lc.WriteTo.Console(formatter);

        foreach (var app in Apps)
            lc.WriteTo.Logger(sub => sub.Filter.ByIncludingOnly(Matching.WithProperty<string>(AppProperty, a => a == app))
                .WriteTo.File(formatter, Path.Combine(logDir, $"{app}.log"), fileSizeLimitBytes: 10 * 1024 * 1024,
                    rollOnFileSizeLimit: true, retainedFileCountLimit: 5)); // LOG-02
        return lc.WriteTo.Logger(sub => sub.Filter.ByExcluding(e => AppOf(e) is not null)
            .WriteTo.File(formatter, Path.Combine(logDir, $"{SystemLog}.log"), fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true, retainedFileCountLimit: 5));
    }

    /// <summary>CFG-10: applied at startup and whenever general settings are saved.</summary>
    public static void ApplyDebugMode(this LoggingLevelSwitch level, bool debug) =>
        level.MinimumLevel = debug ? LogEventLevel.Debug : LogEventLevel.Information;

    /// <summary>Routes everything logged inside the scope to the app's file, tagged with the instance name.</summary>
    public static IDisposable? BeginAppScope(this Microsoft.Extensions.Logging.ILogger logger, string app, string? instance = null) =>
        logger.BeginScope(new Dictionary<string, object?> { [AppProperty] = app, [InstanceProperty] = instance });

    private static string? AppOf(LogEvent e) =>
        e.Properties.TryGetValue(AppProperty, out var v) && v is ScalarValue { Value: string s } && Apps.Contains(s) ? s : null;

    /// <summary>
    /// LOG-05: masks *arr API keys (32 hex chars), any api_key=/X-Api-Key: value, Plex tokens (PLEX-13), Discord webhook tokens (NOTIFY-03) and
    /// connection-string passwords (DB-11).
    /// </summary>
    public static string Redact(string text) =>
        Password().Replace(DiscordToken().Replace(HexKey().Replace(KeyValue().Replace(text, "$1[REDACTED]"), "[REDACTED]"), "$1[REDACTED]"), "$1[REDACTED]");

    private const int BodyShown = 500;
    /// <summary>PLEX-13, LOG-11: on one line, so an answer can't pass for log lines of its own.</summary>
    internal static string Short(string text) => Blank().Replace(text.Length > BodyShown ? text[..BodyShown] + "…" : text, " ").Trim();

    /// <summary>The first part of an error's answer; empty when it can't be read, the status says enough then.</summary>
    internal static async Task<string> Start(HttpContent content, CancellationToken ct)
    {
        try
        {
            await using var stream = await content.ReadAsStreamAsync(ct);
            var buffer = new byte[BodyShown * 4];
            return Encoding.UTF8.GetString(buffer, 0, await stream.ReadAtLeastAsync(buffer, buffer.Length, false, ct));
        }
        catch (Exception e) when (e is IOException or HttpRequestException) { return ""; }
    }

    [GeneratedRegex(@"[\s\p{C}]+")]
    private static partial Regex Blank();

    [GeneratedRegex(@"(?i)\b((?:password|pwd)\s*=\s*)[^;\s""']+")]
    private static partial Regex Password();

    [GeneratedRegex(@"(/api/webhooks/\d+/)[\w-]+")]
    private static partial Regex DiscordToken();

    [GeneratedRegex(@"(?i)((?:api[_-]?key|x-plex-token|access_?token)[""']?\s*[:=]\s*[""']?)[^\s""'&,;}]+")]
    private static partial Regex KeyValue();

    [GeneratedRegex(@"\b[0-9a-fA-F]{32}\b")]
    private static partial Regex HexKey();

    /// <summary>LOG-01 line: <c>YYYY-MM-DD HH:MM:SS - logger - LEVEL - [instance] message</c>, redacted.</summary>
    private sealed class LineFormatter : ITextFormatter
    {
        private readonly MessageTemplateTextFormatter _body = new("{Message:lj}{NewLine}{Exception}");
        private readonly MessageTemplateTextFormatter _outage = new("{Message:lj}: " + DatabaseOutage.Message + "{NewLine}"); // DB-14: a stack trace says no more

        public void Format(LogEvent e, TextWriter output)
        {
            var logger = AppOf(e)
                ?? (e.Properties.TryGetValue("SourceContext", out var sc) && sc is ScalarValue { Value: string s } ? s : SystemLog);
            var instance = e.Properties.TryGetValue(InstanceProperty, out var i) && i is ScalarValue { Value: string n } ? $"[{n}] " : "";
            var level = e.Level switch
            {
                LogEventLevel.Verbose or LogEventLevel.Debug => "DEBUG",
                LogEventLevel.Information => "INFO",
                LogEventLevel.Warning => "WARNING",
                LogEventLevel.Error => "ERROR",
                _ => "CRITICAL",
            };
            var body = new StringWriter();
            (DatabaseOutage.Is(e.Exception) ? _outage : _body).Format(e, body);
            output.Write(Redact($"{e.Timestamp:yyyy-MM-dd HH:mm:ss} - {logger} - {level} - {instance}{body}"));
        }
    }
}
