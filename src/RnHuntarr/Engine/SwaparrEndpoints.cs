using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

public sealed record SwaparrStatisticsDto(int TotalTracked, int CurrentlyStriked, long Removed);

public sealed record SwaparrItemDto(long QueueId, string Name, string Status, int Strikes, DateTime? LastStrikeAt);

public sealed record SwaparrInstanceDto(Guid InstanceId, ArrApp App, string Name, bool SwaparrEnabled, bool Paused, List<SwaparrItemDto> Items);

public sealed record SwaparrStatusDto(
    bool Enabled, SwaparrSettings Settings, Dictionary<Guid, SwaparrStatisticsDto> Statistics, List<SwaparrInstanceDto> Instances);

/// <summary>SWAP-07: status for the Swaparr page and resetting strikes. Settings are under /api/settings/swaparr.</summary>
public static class SwaparrEndpoints
{
    public static void MapSwaparrEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/swaparr/status", (HuntarrDb db) =>
        {
            var settings = db.SwaparrSettings.AsNoTracking().Single();
            var strikes = db.SwaparrStrikes.AsNoTracking().AsEnumerable().ToLookup(s => s.InstanceId);
            var removed = db.Stats.AsNoTracking().ToDictionary(s => s.InstanceId, s => s.SwaparrRemoved);
            var instances = db.Instances.AsNoTracking().Where(i => i.DeletedAt == null).AsEnumerable()
                .Where(i => ArrApps.Supported.Contains(i.App)).OrderBy(i => i.App).ThenBy(i => i.Name)
                .Select(i => new SwaparrInstanceDto(i.Id, i.App, i.Name, i.SwaparrEnabled, i.Paused, strikes[i.Id]
                    .OrderByDescending(s => s.Strikes).ThenByDescending(s => s.LastStrikeAt).ThenBy(s => s.Name)
                    .Select(s => new SwaparrItemDto(s.QueueId, s.Name, s.Status, s.Strikes, s.LastStrikeAt)).ToList()))
                .ToList();
            var statistics = instances.ToDictionary(i => i.InstanceId, i => new SwaparrStatisticsDto(
                i.Items.Count, i.Items.Count(s => s.Strikes > 0), removed.GetValueOrDefault(i.InstanceId)));
            return new SwaparrStatusDto(settings.Enabled, settings, statistics, instances);
        });

        // SWAP-07: one instance ({instance_id}) or all. Removed-items records stay, so a removed release that
        // comes back is still caught (D-24). The UI confirms first (UI-06).
        app.MapPost("/api/swaparr/reset", async (HttpRequest request, HuntarrDb db) =>
        {
            var (error, ids) = await StatsEndpoints.ReadResetScope(request, db);
            if (error is not null) return error;
            var query = db.SwaparrStrikes.AsQueryable();
            if (ids is not null) query = query.Where(s => ids.Contains(s.InstanceId));
            return Results.Ok(new { deleted = await query.ExecuteDeleteAsync() });
        });
    }
}
