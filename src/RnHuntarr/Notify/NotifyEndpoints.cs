using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using Json = Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>;

namespace RnHuntarr.Notify;

/// <summary>NOTIFY-01..03, 09, 11: notification targets (URL and token write-only), Send test, and the recent sends.</summary>
public static class NotifyEndpoints
{
    public const int MaxTargets = 5;

    public sealed record TestResult(bool Ok, string? Error);

    public static void MapNotifyEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/notifications");

        g.MapGet("/targets", (HuntarrDb db) => db.NotificationTargets.AsNoTracking().OrderBy(t => t.Name).ToList());

        g.MapPost("/targets", (JsonObject body, HuntarrDb db, Json json) =>
        {
            var existing = db.NotificationTargets.AsNoTracking().ToList();
            if (existing.Count >= MaxTargets)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["targets"] = [$"At most {MaxTargets} notification targets."] });
            var fresh = new NotificationTarget();
            var errors = SettingsEndpoints.Merge(fresh, body, json, out var target, m => Protect(m, fresh, body));
            if (errors.Count == 0) errors = CheckUnique(target, existing);
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            db.NotificationTargets.Add(target);
            db.SaveChanges();
            return Results.Created($"/api/notifications/targets/{target.Id}", target);
        });

        g.MapPut("/targets/{id:guid}", (Guid id, JsonObject body, HuntarrDb db, Json json) =>
        {
            if (db.NotificationTargets.Find(id) is not { } current) return Results.NotFound();
            var errors = SettingsEndpoints.Merge(current, body, json, out var merged, m => Protect(m, current, body));
            if (errors.Count == 0) errors = CheckUnique(merged, db.NotificationTargets.AsNoTracking().Where(t => t.Id != id).ToList());
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            db.Entry(current).CurrentValues.SetValues(merged);
            db.SaveChanges();
            return Results.Ok(current);
        });

        g.MapDelete("/targets/{id:guid}", (Guid id, HuntarrDb db) =>
            db.NotificationTargets.Where(t => t.Id == id).ExecuteDelete() == 0 ? Results.NotFound() : Results.NoContent());

        // NOTIFY-09: one attempt, no retries, the result on screen
        g.MapPost("/targets/{id:guid}/test", async (Guid id, HuntarrDb db, Notifier notifier, TimeProvider clock, CancellationToken ct) =>
        {
            if (await db.NotificationTargets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) is not { } target) return Results.NotFound();
            var error = await notifier.Send(target, new(NotifyEvents.Test, NotifyLevel.Info, "RnHuntarr test",
                $"Notifications from RnHuntarr reach {target.Name}.", null, null, clock.GetUtcNow()), ct);
            return Results.Ok(new TestResult(error is null, error));
        });

        g.MapGet("/recent", (Notifier notifier) => notifier.Recent);
    }

    /// <summary>NOTIFY-03: <c>url</c> and <c>token</c> are write-only: absent or null keeps the stored value; <c>""</c> clears the token.</summary>
    private static void Protect(NotificationTarget merged, NotificationTarget current, JsonObject body)
    {
        merged.Id = current.Id;
        (merged.LastError, merged.LastErrorAt) = (current.LastError, current.LastErrorAt);
        merged.Url = Secret(body, "url") ?? current.Url;
        merged.Token = Secret(body, "token") ?? current.Token;
        merged.Events = [.. merged.Events.Distinct()];
    }

    private static string? Secret(JsonObject body, string key) =>
        body[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null;

    private static Dictionary<string, string[]> CheckUnique(NotificationTarget target, List<NotificationTarget> others) =>
        others.Any(o => string.Equals(o.Name, target.Name, StringComparison.OrdinalIgnoreCase))
            ? new() { ["name"] = ["Another target already has this name."] }
            : [];
}
