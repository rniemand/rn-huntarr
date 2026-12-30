using System.Reflection;

namespace RnHuntarr;

public sealed record AppPaths(string ConfigDir);

public sealed record StartupInfo(DateTimeOffset StartedAt)
{
    /// <summary>OPS-14: why the backup that was to be restored at this start wasn't.</summary>
    public string? RestoreProblem { get; set; }
}

public sealed record SystemInfo(string Version, DateTimeOffset ServerTime, string Timezone, long UptimeSeconds, string Database, string? RestoreProblem);

/// <param name="Done">How far a run is, out of <paramref name="Total"/>, where that is known (the media scan's titles, the songs without lyrics).</param>
public sealed record BackgroundJobInfo(string Id, string Name, string Description, int EverySeconds, string? Setting, bool Enabled, bool Running,
    DateTimeOffset? FinishedAt, double? Seconds, bool Failed, string? Error, DateTimeOffset? ErrorAt, DateTimeOffset? NextAt, int? Done, int? Total);

public static class SystemEndpoints
{
    public static readonly string Version =
        typeof(SystemEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    public static void MapSystemEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/ping", () => Results.Ok(new { Status = "OK" })).AllowAnonymous();

        app.MapGet("/api/system/info", (TimeProvider clock, StartupInfo startup, RnHuntarr.Data.DatabaseConfig database) =>
        {
            var now = clock.GetUtcNow();
            var tz = clock.LocalTimeZone;
            return new SystemInfo(
                Version,
                TimeZoneInfo.ConvertTime(now, tz),
                tz.Id,
                (long)(now - startup.StartedAt).TotalSeconds,
                database.Engine, startup.RestoreProblem); // DB-12
        });

        app.MapGet("/api/system/new-version", (NewVersion check, RnHuntarr.Data.HuntarrDb db, CancellationToken ct) => check.Get(db, ct)); // UPD-01

        app.MapGet("/api/system/backup", Backup.Download); // OPS-08
        app.MapPost("/api/system/restore", (HttpContext ctx, RnHuntarr.Data.DatabaseConfig database, AppPaths paths, TimeProvider clock, IHostApplicationLifetime lifetime,
                ILoggerFactory logs) => Backup.Restore(null, ctx, database, paths, clock, lifetime, logs)) // OPS-10: the zip is the body; a database can be over Kestrel's 30 MB
            .WithMetadata(new Microsoft.AspNetCore.Mvc.DisableRequestSizeLimitAttribute());
        app.MapGet("/api/system/backups", Backup.Saved); // OPS-11
        app.MapGet("/api/system/backups/{name}", Backup.DownloadSaved);
        app.MapPost("/api/system/backups/{name}/restore", Backup.Restore);
        app.MapDelete("/api/system/backups/{name}", Backup.Delete); // OPS-12

        // ENC-28
        app.MapGet("/api/system/jobs", (BackgroundJobs jobs, Media.MediaScanner scanner) => BackgroundJobs.All.Select(j =>
        {
            var run = jobs.Of(j.Id);
            var scanning = j.Id == BackgroundJobs.MediaScan && run.Running;
            return new BackgroundJobInfo(j.Id, j.Name, j.Description, (int)j.Every.TotalSeconds, j.Setting, jobs.Enabled(j),
                run.Running, run.FinishedAt, run.Seconds, run.Failed, run.Error, run.ErrorAt, run.Running ? null : run.FinishedAt + jobs.Pause(j.Id, j.Every),
                scanning ? scanner.Status.Done : run.Done, scanning ? scanner.Status.Total : run.Total);
        }));

        // ENC-46
        app.MapPost("/api/system/jobs/{id}/run", (string id, BackgroundJobs jobs, Health.HealthMonitor health, Plex.PlexSync plex) =>
        {
            if (Array.Find(BackgroundJobs.All, j => j.Id == id && j.CanRunNow) is not { } job) return Results.NotFound(new { error = "There is no such job to run." });
            if (!jobs.Enabled(job)) return Results.Conflict(new { error = $"{job.Name} is turned off with {job.Setting}." });
            if (jobs.Of(id).Running) return Results.Conflict(new { error = $"{job.Name} is running already." });
            if (id == BackgroundJobs.Health) health.Wake(); // these two wait in their own way
            else if (id == BackgroundJobs.Plex) plex.Wake();
            else if (!jobs.RunNow(id)) return Results.Conflict(new { error = $"{job.Name} is running already." });
            return Results.NoContent();
        });

        app.MapGet("/api/system/load", (SystemLoad load, Transcode.Encoder encoder) => load.Read() with { Encodes = encoder.Running }); // SYS-01, ENC-27
    }
}
