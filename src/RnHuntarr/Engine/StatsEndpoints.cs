using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

public sealed record CountsDto(long Hunted, long Upgraded);

public sealed record AppStatsDto(long Hunted, long Upgraded, Dictionary<Guid, CountsDto> Instances);

public sealed record StatsDto(Dictionary<string, AppStatsDto> Apps, Dictionary<Guid, SearchResultsDto> Results); // STAT-07

public sealed record StatsResetRequest(string? App, Guid? InstanceId);

/// <summary>STAT-05: counts read live from the *arr; a count is null when it couldn't be read or this version has no endpoint for it.
/// <paramref name="QueueProblem"/> (HOME-05): "error", "warning" or null.</summary>
public sealed record LibraryCountsDto(int? Missing, int? CutoffUnmet, int? Upcoming, int UpcomingDays, int? Queue, string? QueueProblem);

public sealed record LibraryStatsDto(Guid InstanceId, bool Online, string? Error, LibraryCountsDto? Counts);

public sealed record HourlyCapDto(Guid InstanceId, ArrApp App, int CommandsThisHour, int ItemsThisHour, int Limit, int HourlyCap, int? CapOverride,
    int UpgradeCommandsThisHour, int UpgradeItemsThisHour);

/// <summary>STAT-02 lifetime counters and their reset; CAP-04 this hour's cap usage per instance.</summary>
public static class StatsEndpoints
{
    public static void MapStatsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/stats", (HuntarrDb db, TimeProvider clock) =>
        {
            var instances = db.Instances.AsNoTracking().Where(i => i.DeletedAt == null).Select(i => new { i.Id, i.App }).ToList();
            var stats = db.Stats.AsNoTracking().ToDictionary(s => s.InstanceId);
            var apps = ArrApps.Supported.ToDictionary(a => a.ToString().ToLowerInvariant(), a =>
            {
                var counts = instances.Where(i => i.App == a).ToDictionary(i => i.Id,
                    i => stats.TryGetValue(i.Id, out var s) ? new CountsDto(s.Hunted, s.Upgraded) : new CountsDto(0, 0));
                return new AppStatsDto(counts.Values.Sum(c => c.Hunted), counts.Values.Sum(c => c.Upgraded), counts);
            });
            return new StatsDto(apps, SearchResults.Rates(db, clock.GetUtcNow().UtcDateTime));
        });

        // STAT-02: an instance, an app, or everything (no body fields).
        app.MapPost("/api/stats/reset", async (HttpRequest request, HuntarrDb db) =>
        {
            var (error, ids) = await ReadResetScope(request, db);
            if (error is not null) return error;
            var query = db.Stats.AsQueryable();
            if (ids is not null) query = query.Where(s => ids.Contains(s.InstanceId));
            await query.ExecuteDeleteAsync();
            return Results.NoContent();
        });

        // STAT-05: one entry per live instance, read in parallel.
        app.MapGet("/api/library-stats", async (HuntarrDb db, ArrClientFactory arr, TimeProvider clock, CancellationToken ct) =>
        {
            var general = db.GeneralSettings.AsNoTracking().Single();
            var instances = db.Instances.AsNoTracking().Where(i => i.DeletedAt == null).AsEnumerable().OrderBy(i => i.App).ThenBy(i => i.Name);
            return await Task.WhenAll(instances.Select(i => LibraryStats(i, arr, general, clock, ct)));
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
                    return new HourlyCapDto(i.Id, i.App, cap?.Commands ?? 0, cap?.Items ?? 0, i.CapOverride ?? i.HourlyCap, i.HourlyCap, i.CapOverride,
                        cap?.UpgradeCommands ?? 0, cap?.UpgradeItems ?? 0);
                });
        });
    }

    internal static async Task<LibraryStatsDto> LibraryStats(Instance i, ArrClientFactory arr, GeneralSettings general,
        TimeProvider clock, CancellationToken ct)
    {
        if (!i.Enabled) return new(i.Id, false, "Disabled.", null);
        if (i.ApiUrl.Length == 0 || i.ApiKey.Length == 0) return new(i.Id, false, "Add the URL and API key first.", null);
        var client = arr.Create(i, general);
        var days = i.App == ArrApp.Sonarr ? 7 : 30; // films and albums come out far less often than episodes
        var now = clock.GetUtcNow().UtcDateTime;
        var failures = new ConcurrentQueue<Exception>();
        var missing = Read(Total(client, "wanted/missing", ct));
        var cutoff = Read(Total(client, "wanted/cutoff", ct));
        var upcoming = Read(Count(client, $"calendar?start={now:yyyy-MM-ddTHH:mm:ssZ}&end={now.AddDays(days):yyyy-MM-ddTHH:mm:ssZ}", ct));
        var queue = Read(QueueSize());
        var problem = Read(QueueProblem(client, ct));
        await Task.WhenAll(missing, cutoff, upcoming, queue, problem);
        var error = failures.TryPeek(out var first) ? ArrErrors.Describe(first, i.App) : null;
        return failures.Count == 5 ? new(i.Id, false, error, null)
            : new(i.Id, true, error, new(missing.Result, cutoff.Result, upcoming.Result, days, queue.Result, problem.Result));

        async Task<int?> QueueSize() => await client.GetQueueSize(ct);

        // One that fails leaves the others standing.
        async Task<T?> Read<T>(Task<T?> count)
        {
            try
            {
                return await count;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                failures.Enqueue(e);
                return default;
            }
        }
    }

    /// <summary>HOME-05: the worst state in the whole queue. Items the *arr can't match to its library (unknownErrors, unknownWarnings)
    /// are left out, as its queue list leaves them out too.</summary>
    private static async Task<string?> QueueProblem(ArrClient client, CancellationToken ct)
    {
        try
        {
            var status = await client.Get<JsonElement>("queue/status", ct);
            bool Is(string name) => status.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            return Is("errors") ? "error" : Is("warnings") ? "warning" : null;
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    // Monitored only, as the *arr's own Wanted pages show; null when the endpoint doesn't exist (an old Radarr).
    private static Task<int?> Total(ArrClient client, string path, CancellationToken ct) =>
        Count(client, $"{path}?page=1&pageSize=1&monitored=true", ct, page => page.GetProperty("totalRecords").GetInt32());

    private static async Task<int?> Count(ArrClient client, string path, CancellationToken ct, Func<JsonElement, int>? count = null)
    {
        try
        {
            var json = await client.Get<JsonElement>(path, ct);
            return count is null ? json.GetArrayLength() : count(json);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>
    /// The scope of a reset (STAT-02, STATE-05): body <c>{instance_id}</c>, <c>{app}</c>, or none for everything (ids null).
    /// The body is optional, so it is read by hand: a JSON parameter would not match a request without one.
    /// </summary>
    internal static async Task<(IResult? Error, List<Guid>? Ids)> ReadResetScope(HttpRequest request, HuntarrDb db)
    {
        StatsResetRequest? body;
        try
        {
            body = request.HasJsonContentType() ? await request.ReadFromJsonAsync<StatsResetRequest>() : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return (Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["Not valid JSON."] }), null);
        }
        if (body?.InstanceId is { } id) return (null, [id]);
        if (body?.App is not { } name) return (null, null);
        if (SettingsEndpoints.ParseApp(name) is not { } a)
            return (Results.ValidationProblem(new Dictionary<string, string[]> { ["app"] = ["Unknown app."] }), null);
        return (null, db.Instances.Where(i => i.App == a).Select(i => i.Id).ToList());
    }
}
