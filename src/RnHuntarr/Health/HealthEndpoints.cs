using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Health;

/// <param name="HiddenIssues">HEALTH-07: the issues the user hid, for "Show hidden issues"; not in <c>Issues</c>.</param>
public sealed record InstanceHealthDto(Guid InstanceId, string App, string Name, string Url, bool Online, DateTimeOffset CheckedAt, string? Error,
    List<HealthIssue> Issues, int Hidden, List<HealthIssue> HiddenIssues, List<DiskFolder> Disks)
{
    /// <summary>HEALTH-06: notices are left out unless the setting is on. HEALTH-07: hidden issues are moved aside.</summary>
    public static InstanceHealthDto From(InstanceHealth h, bool notices, ISet<string> hidden)
    {
        var shown = h.Issues.Where(i => notices || i.Level != HealthLevel.Notice).ToLookup(i => hidden.Contains(HealthMonitor.Key(i.Source, i.Message)));
        return new(h.InstanceId, h.App, h.Name, h.Url, h.Online, h.CheckedAt, h.Error, [.. shown[false]], shown[true].Count(), [.. shown[true]], h.Disks);
    }
}

public sealed record HideIssue(Guid InstanceId, string Source, string Message);

/// <summary>HEALTH-03: every instance's last health check, and "Check now". HEALTH-07: hide and show issues.</summary>
public static class HealthEndpoints
{
    public static void MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/health", async (HealthMonitor health, HuntarrDb db, CancellationToken ct) =>
            await Dto(db, health.Current, ct));
        app.MapPost("/api/health/check", async (HealthMonitor health, HuntarrDb db, CancellationToken ct) =>
            await Dto(db, await health.CheckNow(ct), ct));
        app.MapPost("/api/health/hide", async (HideIssue body, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var key = HealthMonitor.Key(body.Source, body.Message);
            if (!await db.HealthHidden.AnyAsync(h => h.InstanceId == body.InstanceId && h.Key == key, ct))
            {
                db.HealthHidden.Add(new() { InstanceId = body.InstanceId, Key = key, HiddenAt = clock.GetUtcNow().UtcDateTime });
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        });
        app.MapDelete("/api/health/hide", async ([Microsoft.AspNetCore.Mvc.FromBody] HideIssue body, HuntarrDb db, CancellationToken ct) =>
        {
            var key = HealthMonitor.Key(body.Source, body.Message);
            await db.HealthHidden.Where(h => h.InstanceId == body.InstanceId && h.Key == key).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
    }

    internal static async Task<List<InstanceHealthDto>> Dto(HuntarrDb db, IReadOnlyCollection<InstanceHealth> results, CancellationToken ct)
    {
        var notices = (await db.GeneralSettings.AsNoTracking().SingleAsync(ct)).HealthNotices;
        var hidden = (await db.HealthHidden.AsNoTracking().ToListAsync(ct)).ToLookup(h => h.InstanceId, h => h.Key);
        return [.. results.Select(h => InstanceHealthDto.From(h, notices, hidden[h.InstanceId].ToHashSet()))];
    }
}
