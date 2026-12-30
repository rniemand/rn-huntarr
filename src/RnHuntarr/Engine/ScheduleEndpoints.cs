using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

public sealed record ScheduleRequest(int? Hour, int? Minute, List<string>? Days, string? Action, string? Target, bool? Enabled);

public sealed record ScheduleRunDto(DateTime Timestamp, Guid? Id, string Action, string Target, string Status, string Message);

/// <summary>SCHED-07 CRUD, SCHED-06 history, and clearing a cap override (SCHED-02).</summary>
public static class ScheduleEndpoints
{
    public static void MapScheduleEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/schedules", (HuntarrDb db) =>
            db.Schedules.AsNoTracking().OrderBy(s => s.Hour).ThenBy(s => s.Minute).ThenBy(s => s.CreatedAt).ToList());

        app.MapPost("/api/schedules", (ScheduleRequest body, HuntarrDb db, TimeProvider clock) =>
        {
            var schedule = new Schedule { CreatedAt = clock.GetUtcNow().UtcDateTime };
            if (Apply(schedule, body, db, creating: true) is { Count: > 0 } errors) return Results.ValidationProblem(errors);
            db.Schedules.Add(schedule);
            db.SaveChanges();
            return Results.Created($"/api/schedules/{schedule.Id}", schedule);
        });

        // Fields left out keep their value, so the UI can toggle `enabled` alone.
        app.MapPut("/api/schedules/{id:guid}", (Guid id, ScheduleRequest body, HuntarrDb db) =>
        {
            if (db.Schedules.Find(id) is not { } schedule) return Results.NotFound();
            if (Apply(schedule, body, db, creating: false) is { Count: > 0 } errors) return Results.ValidationProblem(errors);
            db.SaveChanges();
            return Results.Ok(schedule);
        });

        app.MapDelete("/api/schedules/{id:guid}", (Guid id, HuntarrDb db) =>
            db.Schedules.Where(s => s.Id == id).ExecuteDelete() > 0 ? Results.NoContent() : Results.NotFound());

        // SCHED-17
        app.MapPost("/api/schedules/{id:guid}/run", async (Guid id, Scheduler scheduler, CancellationToken ct) =>
            await scheduler.RunNow(id, ct) is { } r ? Results.Ok(new ScheduleRunDto(r.Timestamp, r.ScheduleId, r.Action, r.Target, r.Status, r.Message)) : Results.NotFound());

        app.MapGet("/api/schedules/history", (HuntarrDb db) =>
            db.ScheduleRuns.AsNoTracking().OrderByDescending(r => r.Id).Take(Scheduler.KeepRuns)
                .Select(r => new ScheduleRunDto(r.Timestamp, r.ScheduleId, r.Action, r.Target, r.Status, r.Message)).ToList());

        app.MapDelete("/api/instances/{id:guid}/cap-override", (Guid id, HuntarrDb db, SettingsChanged changed) =>
        {
            if (db.Instances.SingleOrDefault(i => i.Id == id && i.DeletedAt == null) is not { } instance) return Results.NotFound();
            instance.CapOverride = null;
            db.SaveChanges();
            changed.Publish(id);
            return Results.NoContent();
        });
    }

    /// <summary>Validates <paramref name="body"/> and copies it onto <paramref name="s"/> only when everything is valid.</summary>
    private static Dictionary<string, string[]> Apply(Schedule s, ScheduleRequest body, HuntarrDb db, bool creating)
    {
        var errors = new Dictionary<string, string[]>();
        void Need(string field, bool present) { if (creating && !present) errors[field] = ["Required."]; }
        Need("hour", body.Hour is not null);
        Need("minute", body.Minute is not null);
        Need("action", body.Action is not null);
        Need("target", body.Target is not null);

        if (body.Hour is < 0 or > 23) errors["hour"] = ["Must be between 0 and 23."];
        if (body.Minute is < 0 or > 59) errors["minute"] = ["Must be between 0 and 59."];
        var days = body.Days?.Select(d => d.Trim().ToLowerInvariant()).Distinct().ToList();
        if (days?.FirstOrDefault(d => !Scheduler.WeekDays.Contains(d)) is { } bad) errors["days"] = [$"'{bad}' is not a weekday name."];
        if (body.Action is { } action && action is not ("pause" or "resume" or "restore-cap" or "backup") && Scheduler.ParseApiLimit(action) is null
            && Scheduler.ParseSpeedLimit(action) is null)
            errors["action"] = ["Use pause, resume, restore-cap, backup, api-N (N from 1 to 500) or sab-limit-N (N in KB/s from 100, or 0 for none)."];
        if (body.Target is { } target && TargetError(target, db) is { } targetError) errors["target"] = [targetError];
        else if ((body.Action ?? s.Action) == "backup" && (body.Target ?? s.Target) != "global") errors["target"] = ["A backup is of everything: use global."];
        else if (Scheduler.ParseSpeedLimit(body.Action ?? s.Action) is not null && (body.Target ?? s.Target) != "global") errors["target"] = ["A speed limit is for every SABnzbd: use global."];
        if (errors.Count > 0) return errors;

        s.Hour = body.Hour ?? s.Hour;
        s.Minute = body.Minute ?? s.Minute;
        if (days is not null) s.Days = Scheduler.WeekDays.Where(days.Contains).ToList(); // Monday-first order
        s.Action = body.Action ?? s.Action;
        s.Target = body.Target ?? s.Target;
        s.Enabled = body.Enabled ?? s.Enabled;
        if (body.Hour is not null || body.Minute is not null) s.LastFiredOn = null; // a new time may fire today
        return errors;
    }

    private static string? TargetError(string target, HuntarrDb db)
    {
        if (target == "global") return null;
        if (target.StartsWith("app:")) return SettingsEndpoints.ParseApp(target[4..]) is null ? $"Unknown app '{target[4..]}'." : null;
        if (target.StartsWith("instance:") && Guid.TryParse(target[9..], out var id))
            return db.Instances.Any(i => i.Id == id && i.DeletedAt == null) ? null : "That instance doesn't exist.";
        return "Use global, app:<sonarr|radarr|lidarr> or instance:<id>.";
    }
}
