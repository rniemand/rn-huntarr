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
            var tracked = db.SearchedEntities.GroupBy(s => s.InstanceId).Select(g => new { g.Key, Count = g.Count() }).ToDictionary(g => g.Key, g => g.Count);
            // Rows of one type and counts wait equally long, so the oldest of each is the next one due.
            var waiting = SearchWait.Waiting(db.SearchedEntities, hours, clock.GetUtcNow().UtcDateTime)
                .GroupBy(s => new { s.InstanceId, s.EntityType, s.SearchCount, s.FailedCount })
                .Select(g => new { g.Key, Count = g.Count(), Oldest = g.Min(s => s.LastSearchedAt) }).AsEnumerable()
                .ToLookup(g => g.Key.InstanceId, g => (g.Count,
                    Due: DateTime.SpecifyKind(g.Oldest, DateTimeKind.Utc) + SearchWait.Of(g.Key.EntityType, g.Key.SearchCount, g.Key.FailedCount, hours)));
            var instances = db.Instances.AsNoTracking().Where(i => i.DeletedAt == null).AsEnumerable()
                .Where(i => ArrApps.Supported.Contains(i.App)).OrderBy(i => i.App).ThenBy(i => i.Name)
                .Select(i => new StateInstanceDto(i.Id, i.App, i.Name, tracked.GetValueOrDefault(i.Id),
                    waiting[i.Id].Sum(w => w.Count), waiting[i.Id].Min(w => (DateTime?)w.Due)))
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
