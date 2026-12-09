using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

public sealed record CountsDto(long Hunted, long Upgraded);

public sealed record AppStatsDto(long Hunted, long Upgraded, Dictionary<Guid, CountsDto> Instances);

public sealed record StatsDto(Dictionary<string, AppStatsDto> Apps);

public sealed record StatsResetRequest(string? App, Guid? InstanceId);

public sealed record HourlyCapDto(Guid InstanceId, ArrApp App, int CommandsThisHour, int ItemsThisHour, int Limit, int HourlyCap, int? CapOverride);

/// <summary>STAT-02 lifetime counters and their reset; CAP-04 this hour's cap usage per instance.</summary>
public static class StatsEndpoints
{
    public static void MapStatsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/stats", (HuntarrDb db) =>
        {
            var instances = db.Instances.AsNoTracking().Where(i => i.DeletedAt == null).Select(i => new { i.Id, i.App }).ToList();
            var stats = db.Stats.AsNoTracking().ToDictionary(s => s.InstanceId);
            var apps = Enum.GetValues<ArrApp>().ToDictionary(a => a.ToString().ToLowerInvariant(), a =>
            {
                var counts = instances.Where(i => i.App == a).ToDictionary(i => i.Id,
                    i => stats.TryGetValue(i.Id, out var s) ? new CountsDto(s.Hunted, s.Upgraded) : new CountsDto(0, 0));
                return new AppStatsDto(counts.Values.Sum(c => c.Hunted), counts.Values.Sum(c => c.Upgraded), counts);
            });
            return new StatsDto(apps);
        });

        // STAT-02: an instance, an app, or everything (no body fields).
        app.MapPost("/api/stats/reset", async (HttpRequest request, HuntarrDb db) =>
        {
            // The body is optional, so it is read by hand: a JSON parameter would not match a request without one.
            StatsResetRequest? body;
            try
            {
                body = request.HasJsonContentType() ? await request.ReadFromJsonAsync<StatsResetRequest>() : null;
            }
            catch (System.Text.Json.JsonException)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["Not valid JSON."] });
            }
            var query = db.Stats.AsQueryable();
            if (body?.InstanceId is { } id)
            {
                query = query.Where(s => s.InstanceId == id);
            }
            else if (body?.App is { } name)
            {
                if (SettingsEndpoints.ParseApp(name) is not { } a)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["app"] = ["Unknown app."] });
                var ids = db.Instances.Where(i => i.App == a).Select(i => i.Id).ToList();
                query = query.Where(s => ids.Contains(s.InstanceId));
            }
            await query.ExecuteDeleteAsync();
            return Results.NoContent();
        });

        app.MapGet("/api/hourly-caps", (HuntarrDb db, TimeProvider clock) =>
        {
            var hour = HuntContext.HourStartOf(clock);
            var used = db.HourlyCaps.AsNoTracking().Where(c => c.HourStart == hour).ToDictionary(c => c.InstanceId);
            return db.Instances.AsNoTracking().Where(i => i.DeletedAt == null).AsEnumerable()
                .OrderBy(i => i.App).ThenBy(i => i.Name)
                .Select(i =>
                {
                    var cap = used.GetValueOrDefault(i.Id);
                    return new HourlyCapDto(i.Id, i.App, cap?.Commands ?? 0, cap?.Items ?? 0, i.CapOverride ?? i.HourlyCap, i.HourlyCap, i.CapOverride);
                });
        });
    }
}
