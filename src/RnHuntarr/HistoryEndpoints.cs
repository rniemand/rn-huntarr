using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr;

public sealed record HistoryEntryDto(
    long Id, DateTime Timestamp, string DisplayName, string EntityKey, Guid InstanceId, string InstanceName, string App,
    string Operation, int ItemsInCommand, string HowLongAgo, string? Link);

public sealed record HistoryPageDto(List<HistoryEntryDto> Entries, int TotalEntries, int TotalPages, int CurrentPage);

/// <summary>§10: HIST-02 list, HIST-03 clear.</summary>
public static class HistoryEndpoints
{
    public static readonly int[] PageSizes = [10, 20, 30, 50, 100, 250, 1000];
    public const int DefaultPageSize = 20;

    public static void MapHistoryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/history", (HuntarrDb db, TimeProvider clock, string? app, [FromQuery(Name = "instance_id")] Guid? instanceId, string? search, int? page,
            [FromQuery(Name = "page_size")] int? pageSize) =>
        {
            if (Filter(db, app, instanceId) is not { } query) return Results.ValidationProblem(UnknownApp);

            // CFG-05/07: names are joined at read time, so renames show up and deleted instances are marked.
            var instances = db.Instances.AsNoTracking().Select(i => new { i.Id, i.Name, i.DeletedAt, i.ApiUrl }).ToList();
            var names = instances.ToDictionary(i => i.Id, i => i.DeletedAt is null ? i.Name : $"{i.Name} (deleted)");
            // HIST-07: the stored path on the instance's current URL, so a changed URL still links.
            var urls = instances.Where(i => i.DeletedAt is null && i.ApiUrl.Length > 0).ToDictionary(i => i.Id, i => i.ApiUrl);
            if (search?.Trim().ToLowerInvariant() is { Length: > 0 } s)
            {
                var byName = names.Where(n => n.Value.Contains(s, StringComparison.OrdinalIgnoreCase)).Select(n => n.Key).ToList();
                // shortcut: SQLite lower() folds ASCII only, so "É" won't match "é" in names; fine until someone asks.
                query = query.Where(h => h.DisplayName.ToLower().Contains(s) || h.EntityKey.ToLower().Contains(s) || byName.Contains(h.InstanceId));
            }

            var size = ClampPageSize(pageSize);
            var total = query.Count();
            var pages = Math.Max(1, (total + size - 1) / size);
            var current = Math.Clamp(page ?? 1, 1, pages);
            var now = clock.GetUtcNow().UtcDateTime;
            var entries = query.OrderByDescending(h => h.Timestamp).ThenByDescending(h => h.Id)
                .Skip((current - 1) * size).Take(size).AsEnumerable()
                .Select(h => new HistoryEntryDto(h.Id, h.Timestamp, h.DisplayName, h.EntityKey, h.InstanceId,
                    names.GetValueOrDefault(h.InstanceId, "(unknown)"), h.App, h.Operation, h.ItemsInCommand, HowLongAgo(now - h.Timestamp),
                    h.LinkPath is { Length: > 0 } path && urls.TryGetValue(h.InstanceId, out var url) ? url + path : null))
                .ToList();
            return Results.Ok(new HistoryPageDto(entries, total, pages, current));
        });

        app.MapDelete("/api/history", async (HuntarrDb db, string? app, [FromQuery(Name = "instance_id")] Guid? instanceId) =>
            Filter(db, app, instanceId) is { } query
                ? Results.Ok(new { deleted = await query.ExecuteDeleteAsync() })
                : Results.ValidationProblem(UnknownApp));
    }

    private static readonly Dictionary<string, string[]> UnknownApp = new() { ["app"] = ["Unknown app."] };

    /// <summary>No app = all; otherwise a supported app. Null when the app is unknown.</summary>
    private static IQueryable<HistoryEntry>? Filter(HuntarrDb db, string? app, Guid? instanceId)
    {
        var query = db.History.AsNoTracking();
        if (!string.IsNullOrEmpty(app))
        {
            var name = app.ToLowerInvariant();
            if (SettingsEndpoints.ParseApp(name) is null) return null;
            query = query.Where(h => h.App == name);
        }
        return instanceId is { } id ? query.Where(h => h.InstanceId == id) : query;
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
