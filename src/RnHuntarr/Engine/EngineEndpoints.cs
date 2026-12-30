using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

public sealed record InstanceStatusDto(
    Guid InstanceId, ArrApp App, string Name, string ApiUrl, bool Enabled, bool Paused, bool? Online, LoopState State,
    string? Version, string? LastResult, DateTimeOffset? LastCycleAt, DateTimeOffset? NextCycleAt, string? ImportPath, bool Primary,
    int? QualityProfileId, DateTimeOffset? PausedUntil);

public sealed record RunNowDto(Guid InstanceId, string Result);

/// <summary>§16 status, run-now (RESET-01, HUNT-13) and pause/resume (SCHED-05) endpoints.</summary>
public static class EngineEndpoints
{
    public static void MapEngineEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/status", (HuntarrDb db, Supervisor supervisor) =>
            db.Instances.AsNoTracking().Where(i => i.DeletedAt == null).AsEnumerable()
                .OrderBy(i => i.App).ThenBy(i => i.Name)
                .Select(i =>
                {
                    var s = supervisor.StatusOf(i.Id) ?? new InstanceStatus(LoopState.Stopped);
                    return new InstanceStatusDto(i.Id, i.App, i.Name, i.ApiUrl, i.Enabled, i.Paused, s.Online, s.State,
                        s.Version, s.LastResult, s.LastCycleAt, s.NextCycleAt, i.ImportPath, i.Primary, i.QualityProfileId, i.PausedUntil is { } until ? Media.MediaPlan.Utc(until) : null);
                }));

        app.MapPost("/api/run-now/instance/{id:guid}", (Guid id, HuntarrDb db, Supervisor supervisor) =>
        {
            if (Live(db).SingleOrDefault(i => i.Id == id) is not { } instance) return Results.NotFound();
            var result = RunNow(instance, supervisor);
            return result.Result is "started" or "already_running" ? Results.Ok(result) : Results.Conflict(result);
        });

        app.MapPost("/api/run-now/{app}", (string app, HuntarrDb db, Supervisor supervisor) =>
            SettingsEndpoints.ParseApp(app) is { } a
                ? Results.Ok(Live(db).Where(i => i.App == a && i.Enabled).AsEnumerable().OrderBy(i => i.Name)
                    .Select(i => RunNow(i, supervisor)).ToList())
                : Results.NotFound());

        app.MapPost("/api/instances/{id:guid}/import", Import);

        app.MapPost("/api/instances/{id:guid}/pause", (Guid id, int? hours, HuntarrDb db, SettingsChanged changed, TimeProvider clock) =>
            hours is < 1 or > 168 ? BadHours : SetPaused(id, true, db, changed, hours is { } h ? clock.GetUtcNow().UtcDateTime.AddHours(h) : null)); // HOME-30
        app.MapPost("/api/instances/{id:guid}/resume", (Guid id, HuntarrDb db, SettingsChanged changed) => SetPaused(id, false, db, changed));

        // HOME-16: every instance, disabled ones too, as a schedule for everything does
        app.MapPost("/api/hunting/pause", (int? hours, HuntarrDb db, SettingsChanged changed, TimeProvider clock) =>
        {
            if (hours is null) return SetAllPaused(true, db, changed);
            if (hours is < 1 or > 168) return BadHours;
            // HOME-25: one paused by hand stays paused
            DateTime? until = clock.GetUtcNow().UtcDateTime.AddHours(hours.Value);
            Live(db).Where(i => !i.Paused || i.PausedUntil != null).ExecuteUpdate(s => s.SetProperty(i => i.Paused, true).SetProperty(i => i.PausedUntil, until));
            changed.Publish();
            return Results.NoContent();
        });
        app.MapPost("/api/hunting/resume", (HuntarrDb db, SettingsChanged changed) => SetAllPaused(false, db, changed));
    }

    private static IResult BadHours => Results.ValidationProblem(new Dictionary<string, string[]> { ["hours"] = ["From 1 to 168."] });

    private static IQueryable<Instance> Live(HuntarrDb db) => db.Instances.Where(i => i.DeletedAt == null);

    /// <summary>HUNT-13: a paused instance is rejected; one mid-cycle reports already_running.</summary>
    private static RunNowDto RunNow(Instance instance, Supervisor supervisor) =>
        new(instance.Id, instance.Paused ? "paused" : supervisor.RunNow(instance.Id) switch
        {
            RunNowResult.Started => "started",
            RunNowResult.AlreadyRunning => "already_running",
            _ => "not_running",
        });

    /// <summary>IMPORT-02: asks the *arr to scan the instance's import folder and import what it finds.</summary>
    private static async Task<IResult> Import(Guid id, HuntarrDb db, ArrClientFactory arr, ILoggerFactory logs, CancellationToken ct)
    {
        if (Live(db).SingleOrDefault(i => i.Id == id) is not { } i) return Results.NotFound();
        if (!Instance.ImportCommands.TryGetValue(i.App, out var name) || i.ImportPath is null || i.ApiUrl.Length == 0 || !i.HasApiKey)
            return Results.Json(new { error = "This instance has no import folder or connection set." }, statusCode: StatusCodes.Status409Conflict);
        try
        {
            var command = await arr.Create(i, db.GeneralSettings.Single())
                .PostCommand(new { name, path = i.ImportPath }, ct);
            logs.CreateLogger("RnHuntarr.Import").LogInformation("{Name}: automatic import of {Path} started (command {Id})", i.Name, i.ImportPath, command);
            return Results.Ok(new { command_id = command });
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return Results.Json(new { error = ArrErrors.Describe(e, i.App) }, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private static IResult SetAllPaused(bool paused, HuntarrDb db, SettingsChanged changed)
    {
        Live(db).ExecuteUpdate(s => s.SetProperty(i => i.Paused, paused).SetProperty(i => i.PausedUntil, (DateTime?)null));
        changed.Publish();
        return Results.NoContent();
    }

    private static IResult SetPaused(Guid id, bool paused, HuntarrDb db, SettingsChanged changed, DateTime? until = null)
    {
        if (Live(db).SingleOrDefault(i => i.Id == id) is not { } instance) return Results.NotFound();
        (instance.Paused, instance.PausedUntil) = (paused, until);
        db.SaveChanges();
        changed.Publish(id);
        return Results.NoContent();
    }
}
