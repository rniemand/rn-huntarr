using System.Reflection;

namespace RnHuntarr;

public sealed record AppPaths(string ConfigDir);

public sealed record StartupInfo(DateTimeOffset StartedAt);

public sealed record SystemInfo(string Version, DateTimeOffset ServerTime, string Timezone, long UptimeSeconds);

public static class SystemEndpoints
{
    public static readonly string Version =
        typeof(SystemEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    public static void MapSystemEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/ping", () => new { Status = "OK" }).AllowAnonymous();

        app.MapGet("/api/system/info", (TimeProvider clock, StartupInfo startup) =>
        {
            var now = clock.GetUtcNow();
            var tz = clock.LocalTimeZone;
            return new SystemInfo(
                Version,
                TimeZoneInfo.ConvertTime(now, tz),
                tz.Id,
                (long)(now - startup.StartedAt).TotalSeconds);
        });

        app.MapGet("/api/system/load", (SystemLoad load) => load.Read()); // SYS-01
    }
}
