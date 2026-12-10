using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

public sealed record InstanceStatusDto(
    Guid InstanceId, ArrApp App, string Name, string ApiUrl, bool Enabled, bool Paused, bool? Online, LoopState State,
    string? Version, string? LastResult, DateTimeOffset? LastCycleAt, DateTimeOffset? NextCycleAt);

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
                        s.Version, s.LastResult, s.LastCycleAt, s.NextCycleAt);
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

        app.MapPost("/api/instances/{id:guid}/pause", (Guid id, HuntarrDb db, SettingsChanged changed) => SetPaused(id, true, db, changed));
        app.MapPost("/api/instances/{id:guid}/resume", (Guid id, HuntarrDb db, SettingsChanged changed) => SetPaused(id, false, db, changed));
    }

    private static IQueryable<Instance> Live(HuntarrDb db) => db.Instances.Where(i => i.DeletedAt == null);

    /// <summary>HUNT-13: a paused instance is rejected; one mid-cycle reports already_running.</summary>
    private static RunNowDto RunNow(Instance instance, Supervisor supervisor) =>
        new(instance.Id, instance.Paused ? "paused" : supervisor.RunNow(instance.Id) switch
        {
            RunNowResult.Started => "started",
            RunNowResult.AlreadyRunning => "already_running",
            _ => "not_running",
        });

    private static IResult SetPaused(Guid id, bool paused, HuntarrDb db, SettingsChanged changed)
    {
        if (Live(db).SingleOrDefault(i => i.Id == id) is not { } instance) return Results.NotFound();
        instance.Paused = paused;
        db.SaveChanges();
        changed.Publish(id);
        return Results.NoContent();
    }
}
