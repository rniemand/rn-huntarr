using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

public sealed record StateInstanceDto(Guid InstanceId, ArrApp App, string Name, int Tracked, int InCooldown, DateTime? NextEligibleAt);

public sealed record StateSummaryDto(int ResearchAfterHours, List<StateInstanceDto> Instances);

/// <summary>§7: STATE-06 summary and STATE-05 reset of the searched-items table.</summary>
public static class StateEndpoints
{
    public static void MapStateEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/state/summary", (HuntarrDb db, TimeProvider clock) =>
        {
            var hours = db.GeneralSettings.AsNoTracking().Single().ResearchAfterHours;
            var cutoff = (clock.GetUtcNow() - TimeSpan.FromHours(hours)).UtcDateTime;
            var counts = db.SearchedEntities.AsNoTracking().GroupBy(s => s.InstanceId).Select(g => new
            {
                g.Key,
                Tracked = g.Count(),
                InCooldown = g.Count(s => s.LastSearchedAt > cutoff),
                OldestCooling = g.Where(s => s.LastSearchedAt > cutoff).Min(s => (DateTime?)s.LastSearchedAt),
            }).ToDictionary(c => c.Key);
            var instances = db.Instances.AsNoTracking().Where(i => i.DeletedAt == null).AsEnumerable()
                .Where(i => ArrApps.Supported.Contains(i.App)).OrderBy(i => i.App).ThenBy(i => i.Name)
                .Select(i => counts.TryGetValue(i.Id, out var c)
                    ? new StateInstanceDto(i.Id, i.App, i.Name, c.Tracked, c.InCooldown,
                        c.OldestCooling is { } t ? DateTime.SpecifyKind(t, DateTimeKind.Utc).AddHours(hours) : null)
                    : new StateInstanceDto(i.Id, i.App, i.Name, 0, 0, null))
                .ToList();
            return new StateSummaryDto(hours, instances);
        });

        // STATE-05: an instance, an app, or everything; the UI confirms first.
        app.MapPost("/api/state/reset", async (HttpRequest request, HuntarrDb db) =>
        {
            var (error, ids) = await StatsEndpoints.ReadResetScope(request, db);
            if (error is not null) return error;
            var query = db.SearchedEntities.AsQueryable();
            if (ids is not null) query = query.Where(s => ids.Contains(s.InstanceId));
            return Results.Ok(new { deleted = await query.ExecuteDeleteAsync() });
        });
    }
}
