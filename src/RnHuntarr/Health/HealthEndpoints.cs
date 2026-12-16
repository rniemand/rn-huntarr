using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Health;

public sealed record InstanceHealthDto(Guid InstanceId, string App, string Name, string Url, bool Online, DateTimeOffset CheckedAt, string? Error,
    List<HealthIssue> Issues, int Hidden)
{
    // shortcut: Hidden is always 0 until hiding issues lands (H3, HEALTH-07).
    /// <summary>HEALTH-06: notices are left out unless the setting is on.</summary>
    public static InstanceHealthDto From(InstanceHealth h, bool notices) =>
        new(h.InstanceId, h.App, h.Name, h.Url, h.Online, h.CheckedAt, h.Error, notices ? h.Issues : [.. h.Issues.Where(i => i.Level != HealthLevel.Notice)], 0);
}

/// <summary>HEALTH-03: every instance's last health check, and "Check now".</summary>
public static class HealthEndpoints
{
    public static void MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/health", async (HealthMonitor health, HuntarrDb db, CancellationToken ct) =>
            Dto(health.Current, await Notices(db, ct)));
        app.MapPost("/api/health/check", async (HealthMonitor health, HuntarrDb db, CancellationToken ct) =>
            Dto(await health.CheckNow(ct), await Notices(db, ct)));
    }

    private static async Task<bool> Notices(HuntarrDb db, CancellationToken ct) =>
        (await db.GeneralSettings.AsNoTracking().SingleAsync(ct)).HealthNotices;

    private static List<InstanceHealthDto> Dto(IEnumerable<InstanceHealth> results, bool notices) =>
        [.. results.Select(h => InstanceHealthDto.From(h, notices))];
}
