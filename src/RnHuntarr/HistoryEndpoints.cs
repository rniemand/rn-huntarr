using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Engine;

namespace RnHuntarr;

public sealed record HistoryEntryDto(
    long Id, DateTime Timestamp, string DisplayName, string EntityKey, Guid InstanceId, string InstanceName, string App,
    string Operation, int ItemsInCommand, string HowLongAgo, string? Link, string? Library = null,
    string? Result = null, DateTime? ResultAt = null); // HIST-10

public sealed record HistoryPageDto(List<HistoryEntryDto> Entries, int TotalEntries, int TotalPages, int CurrentPage);

/// <summary>§10: HIST-02 list, HIST-03 clear.</summary>
public static class HistoryEndpoints
{
    public static readonly int[] PageSizes = [10, 20, 30, 50, 100, 250, 1000];
    public const int DefaultPageSize = 20;

    public static void MapHistoryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/history", (HuntarrDb db, TimeProvider clock, string? app, [FromQuery(Name = "instance_id")] Guid? instanceId, string? search, int? page,
            [FromQuery(Name = "page_size")] int? pageSize, string? operation, DateTimeOffset? since, string? result) =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var instances = db.Instances.AsNoTracking().ToList();
            var names = Names(instances);
            if (Filter(db, names, now, app, instanceId, search, operation, since, result) is not { } query) return Results.ValidationProblem(UnknownApp);

            // HIST-07: the stored path on the instance's current URL, so a changed URL still links.
            var urls = instances.Where(i => i.DeletedAt is null && i.ApiUrl.Length > 0).ToDictionary(i => i.Id, i => i.ApiUrl);
            var live = instances.Where(i => i.DeletedAt is null).Select(i => i.Id).ToHashSet();

            var size = ClampPageSize(pageSize);
            var total = query.Count();
            var pages = Math.Max(1, (total + size - 1) / size);
            var current = Math.Clamp(page ?? 1, 1, pages);
            var entries = query.OrderByDescending(h => h.Timestamp).ThenByDescending(h => h.Id)
                .Skip((current - 1) * size).Take(size).AsEnumerable()
                .Select(h => new HistoryEntryDto(h.Id, h.Timestamp, h.DisplayName, h.EntityKey, h.InstanceId,
                    names.GetValueOrDefault(h.InstanceId, "(unknown)"), h.App, h.Operation, h.ItemsInCommand, HowLongAgo(now - h.Timestamp),
                    h.LinkPath is { Length: > 0 } path && urls.TryGetValue(h.InstanceId, out var url) ? url + path : null,
                    live.Contains(h.InstanceId) && LibraryPath(h) is { } library ? $"/{h.App}/{h.InstanceId}{library}" : null,
                    SearchResults.Of(h, now), h.ImportedAt ?? h.FailedAt ?? h.GrabbedAt))
                .ToList();
            return Results.Ok(new HistoryPageDto(entries, total, pages, current));
        });

        app.MapDelete("/api/history", async (HuntarrDb db, TimeProvider clock, string? app, [FromQuery(Name = "instance_id")] Guid? instanceId,
                string? search, string? operation, DateTimeOffset? since, string? result) =>
            Filter(db, Names(db.Instances.AsNoTracking()), clock.GetUtcNow().UtcDateTime, app, instanceId, search, operation, since, result) is { } query
                ? Results.Ok(new { deleted = await query.ExecuteDeleteAsync() })
                : Results.ValidationProblem(UnknownApp));
    }

    /// <summary>
    /// LIB-23: the item's page in the library browser, after /{app}/{instance}: the stored path (episodes, albums), else
    /// what the key gives. Null for apps with no library browser and for older episode and album rows.
    /// </summary>
    public static string? LibraryPath(HistoryEntry h) =>
        h.App is not ("sonarr" or "radarr" or "lidarr") ? null
        : h.LibraryPath is { Length: > 0 } stored ? stored
        : h.EntityKey.Split(':') is [var type, var id] ? type switch
        {
            "series" or "movie" or "artist" => $"/{id}",
            "season" => "/" + id.Replace('_', '/'),
            _ => null,
        }
        : null;

    private static readonly Dictionary<string, string[]> UnknownApp = new() { ["app"] = ["Unknown app."] };

    /// <summary>CFG-05/07: names are joined at read time, so renames show up and deleted instances are marked.</summary>
    private static Dictionary<Guid, string> Names(IEnumerable<Instance> instances) =>
        instances.ToDictionary(i => i.Id, i => i.DeletedAt is null ? i.Name : $"{i.Name} (deleted)");

    /// <summary>
    /// The entries that match every filter given, for the list and for Clear alike (HIST-12), so what is cleared is what was listed.
    /// No app = all; otherwise a supported app. Null when the app is unknown.
    /// </summary>
    private static IQueryable<HistoryEntry>? Filter(HuntarrDb db, Dictionary<Guid, string> names, DateTime now, string? app, Guid? instanceId,
        string? search, string? operation, DateTimeOffset? since, string? result)
    {
        var query = db.History.AsNoTracking();
        if (!string.IsNullOrEmpty(app))
        {
            var name = app.ToLowerInvariant();
            if (SettingsEndpoints.ParseApp(name) is null) return null;
            query = query.Where(h => h.App == name);
        }
        if (instanceId is { } id) query = query.Where(h => h.InstanceId == id);
        if (!string.IsNullOrEmpty(operation)) query = query.Where(h => h.Operation == operation); // HIST-09
        if (since?.UtcDateTime is { } from) query = query.Where(h => h.Timestamp >= from);
        if (!string.IsNullOrEmpty(result)) query = SearchResults.Where(query, result, now); // HIST-10
        if (search?.Trim().ToLowerInvariant() is { Length: > 0 } s)
        {
            var byName = names.Where(n => n.Value.Contains(s, StringComparison.OrdinalIgnoreCase)).Select(n => n.Key).ToList();
            // shortcut: SQLite lower() folds ASCII only, so "É" won't match "é" in names; fine until someone asks.
            query = query.Where(h => h.DisplayName.ToLower().Contains(s) || h.EntityKey.ToLower().Contains(s) || byName.Contains(h.InstanceId));
        }
        return query;
    }

    /// <summary>HIST-02: the largest allowed size not above the request (at least 10); default 20.</summary>
    public static int ClampPageSize(int? requested) =>
        requested is { } r ? PageSizes.LastOrDefault(p => p <= r, PageSizes[0]) : DefaultPageSize;

    public static string HowLongAgo(TimeSpan age)
    {
        static string Unit(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")} ago";
        return age.TotalMinutes switch
        {
            < 1 => "just now",
            < 60 => Unit((int)age.TotalMinutes, "minute"),
            < 60 * 24 => Unit((int)age.TotalHours, "hour"),
            _ => Unit((int)age.TotalDays, "day"),
        };
    }
}
