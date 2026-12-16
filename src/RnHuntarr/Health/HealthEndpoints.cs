namespace RnHuntarr.Health;

public sealed record InstanceHealthDto(Guid InstanceId, string App, string Name, bool Online, DateTimeOffset CheckedAt, string? Error,
    List<HealthIssue> Issues, int Hidden)
{
    // shortcut: Hidden is always 0 until hiding issues lands (H3, HEALTH-07).
    public static InstanceHealthDto From(InstanceHealth h) => new(h.InstanceId, h.App, h.Name, h.Online, h.CheckedAt, h.Error, h.Issues, 0);
}

/// <summary>HEALTH-03: every instance's last health check, and "Check now".</summary>
public static class HealthEndpoints
{
    public static void MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/health", (HealthMonitor health) => health.Current.Select(InstanceHealthDto.From).ToList());
        app.MapPost("/api/health/check", async (HealthMonitor health, CancellationToken ct) =>
            (await health.CheckNow(ct)).Select(InstanceHealthDto.From).ToList());
    }
}
