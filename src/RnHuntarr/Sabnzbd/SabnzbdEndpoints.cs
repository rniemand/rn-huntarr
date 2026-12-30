using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using Json = Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>;

namespace RnHuntarr.Sabnzbd;

/// <summary>SABnzbd instances, queue and pause/resume (SAB-01..06, S29/S30).</summary>
public static class SabnzbdEndpoints
{
    public const int MaxInstances = SettingsEndpoints.MaxInstancesPerApp;

    public sealed record TestRequest(string? ApiUrl, string? ApiKey, Guid? InstanceId);

    /// <summary><paramref name="Queue"/> is null when SABnzbd couldn't be read; <paramref name="Error"/> says why. <paramref name="Speeds"/>: SAB-15, oldest first.</summary>
    public sealed record QueueResult(bool Online, string? Error, SabnzbdQueue? Queue, IReadOnlyList<SabnzbdSpeedSample> Speeds);

    /// <summary><paramref name="Labels"/>: each label in the whole queue once; null when SABnzbd couldn't be read.</summary>
    public sealed record QueueLabelsResult(bool Online, string? Error, List<string>? Labels);

    /// <summary>SAB-28: how far a download is now. Id: the *arr's download id; TimeLeft as the *arrs write it, "d.hh:mm:ss".</summary>
    public sealed record DownloadProgress(string Id, string Status, int Percentage, string TimeLeft);

    /// <summary><paramref name="Remaining"/>: bytes, paused downloads included; null when SABnzbd couldn't be read.</summary>
    public sealed record QueueSizeResult(bool Online, string? Error, long? Remaining);

    public sealed record StatsResult(bool Online, string? Error, SabnzbdStats? Stats);

    public sealed record HistoryResult(bool Online, string? Error, SabnzbdHistoryPage? History);

    public sealed record CategoriesResult(bool Online, string? Error, List<string>? Categories);

    public sealed record CategoryConfigResult(bool Online, string? Error, List<SabnzbdCategory>? Categories);

    public sealed record CategoryFoldersResult(bool Online, string? Error, List<SabnzbdCategoryFolder>? Categories);

    /// <summary>SAB-11: the settings a category can be saved with; the name is in the path.</summary>
    public sealed record QueueItemsRequest(List<string>? Ids);
    public sealed record CategoryRequest(string? Dir, string? Pp, int? Priority);

    private static readonly string[] Pps = ["", "0", "1", "2", "3"];
    private static readonly int[] Priorities = [-100, -2, -1, 0, 1, 2];

    public static void MapSabnzbdEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/sabnzbd");

        g.MapGet("/instances", (HuntarrDb db) => db.SabnzbdInstances.OrderBy(i => i.Name).ToList());

        g.MapPost("/instances", (JsonObject body, HuntarrDb db, Json json, Health.HealthMonitor health) =>
        {
            var existing = db.SabnzbdInstances.ToList();
            if (existing.Count >= MaxInstances)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["instances"] = [$"At most {MaxInstances} SABnzbd instances."] });
            var names = existing.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var fresh = new SabnzbdInstance { Name = Enumerable.Range(1, MaxInstances + 1).Select(n => $"SABnzbd {n}").First(n => !names.Contains(n)) };
            var errors = SettingsEndpoints.Merge(fresh, body, json, out var instance, m => (m.Id, m.Primary) = (fresh.Id, existing.Count == 0)); // the first one is primary
            if (errors.Count == 0) errors = CheckUnique(instance, existing);
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            db.SabnzbdInstances.Add(instance);
            db.SaveChanges();
            health.Wake(); // HEALTH-01
            return Results.Created($"/api/sabnzbd/instances/{instance.Id}", instance);
        });

        g.MapPut("/instances/{id:guid}", (Guid id, JsonObject body, HuntarrDb db, Json json, Health.HealthMonitor health) =>
        {
            if (db.SabnzbdInstances.Find(id) is not { } current) return Results.NotFound();
            var errors = SettingsEndpoints.Merge(current, body, json, out var merged, m => (m.Id, m.Primary, m.SlowedToKb, m.SlowedFromKb) = (id, current.Primary, current.SlowedToKb, current.SlowedFromKb));
            if (errors.Count == 0) errors = CheckUnique(merged, db.SabnzbdInstances.Where(i => i.Id != id).ToList());
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            db.Entry(current).CurrentValues.SetValues(merged);
            db.SaveChanges();
            health.Wake(); // HEALTH-01
            return Results.Ok(current);
        });

        g.MapDelete("/instances/{id:guid}", (Guid id, HuntarrDb db, Health.HealthMonitor health) =>
        {
            if (db.SabnzbdInstances.Find(id) is not { } current) return Results.NotFound();
            db.SabnzbdInstances.Remove(current); // nothing else refers to it, so no soft delete
            // Keep one primary while any instance is left (SAB-06).
            if (current.Primary && db.SabnzbdInstances.Where(i => i.Id != id).OrderBy(i => i.Name).FirstOrDefault() is { } next)
                next.Primary = true;
            db.SaveChanges();
            health.Wake(); // HEALTH-01: its result goes
            return Results.NoContent();
        });

        g.MapPost("/instances/{id:guid}/primary", (Guid id, HuntarrDb db) =>
        {
            if (db.SabnzbdInstances.Find(id) is null) return Results.NotFound();
            foreach (var i in db.SabnzbdInstances) i.Primary = i.Id == id;
            db.SaveChanges();
            return Results.NoContent();
        });

        g.MapPost("/test-connection", async (TestRequest req, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            var url = Instance.NormalizeUrl(req.ApiUrl ?? "");
            if (!Instance.IsHttpUrl(url)) errors["api_url"] = ["Must be an http:// or https:// URL."];
            var key = req.ApiKey ?? "";
            // As for the *arrs: the stored key is only sent to the instance's saved URL (SEC-09).
            if (key.Length == 0 && req.InstanceId is { } id && db.SabnzbdInstances.Find(id) is { } stored
                && string.Equals(stored.ApiUrl, url, StringComparison.OrdinalIgnoreCase))
                key = stored.ApiKey;
            if (key.Length == 0) errors["api_key"] = ["Enter the API key (a saved key is only reused for the saved URL)."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            try
            {
                // The queue call needs a valid key (mode=version doesn't), so it checks both reachability and the key.
                var queue = await SabnzbdClient.Create(http, url, key, db.GeneralSettings.Single(), clock).GetQueue(1, 1, ct);
                return Results.Ok(new SettingsEndpoints.TestConnectionResult(true, $"Connected to SABnzbd {queue.Version}".TrimEnd() + ".", queue.Version));
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return Results.Ok(new SettingsEndpoints.TestConnectionResult(false, SabnzbdClient.Describe(e)));
            }
        });

        g.MapGet("/instances/{id:guid}/queue", async (Guid id, int? page, [FromQuery(Name = "page_size")] int? pageSize, string? search, HuntarrDb db, IHttpClientFactory http, TimeProvider clock,
            SabnzbdSpeedHistory speeds, CancellationToken ct) =>
        {
            if (search?.Length > 200) return Results.ValidationProblem(new Dictionary<string, string[]> { ["search"] = ["Too long."] }); // SAB-21
            var (found, online, error, value) = await Read(id, db, http, clock, c => c.GetQueue(page ?? 1, HistoryEndpoints.ClampPageSize(pageSize), ct, search), ct);
            if (!found) return Results.NotFound();
            return Results.Ok(new QueueResult(online, error, value, speeds.Viewed(id, value, db.GeneralSettings.Single().SabnzbdQueueRefresh)));
        });

        // HOME-05: the labels (SAB-12) anywhere in the queue, not only on the page shown. Not a view of the card, so SAB-15 isn't told.
        g.MapGet("/instances/{id:guid}/queue-labels", async (Guid id, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var (found, online, error, value) = await Read(id, db, http, clock, c => c.GetQueue(1, 0, ct), ct); // limit 0: all of it
            return found ? Results.Ok(new QueueLabelsResult(online, error, value?.Items.SelectMany(i => i.Labels).Distinct().ToList())) : Results.NotFound();
        });

        // SAB-28: the *arrs look at SABnzbd once a minute or so; this is what it says itself. One that doesn't answer is left out: the *arr's numbers stay.
        g.MapGet("/progress", async (HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var ids = await db.SabnzbdInstances.Where(i => i.Enabled && i.ApiUrl != "" && i.ApiKey != "").Select(i => i.Id).ToListAsync(ct);
            var found = new List<DownloadProgress>();
            foreach (var id in ids) // one by one: they share the database context
                if ((await Read(id, db, http, clock, c => c.GetQueue(1, 0, ct), ct)).Value is { } queue) // limit 0: all of it
                    found.AddRange(queue.Items.Select(i => new DownloadProgress(i.Id, i.Status, i.Percentage, i.TimeLeft.Split(':') is { Length: 4 } t ? $"{t[0]}.{t[1]}:{t[2]}:{t[3]}" : i.TimeLeft)));
            return found;
        });

        // SAB-22
        g.MapGet("/instances/{id:guid}/queue-size", async (Guid id, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var (found, online, error, value) = await Read(id, db, http, clock, async c => new QueueSizeResult(true, null, await c.GetRemaining(ct)), ct);
            return found ? Results.Ok(value ?? new QueueSizeResult(online, error, null)) : Results.NotFound();
        });

        g.MapGet("/instances/{id:guid}/stats", async (Guid id, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var (found, online, error, value) = await Read(id, db, http, clock, c => c.GetStats(ct), ct);
            return found ? Results.Ok(new StatsResult(online, error, value)) : Results.NotFound();
        });

        // PSRCH-03: the categories a Prowlarr search result can be sent to.
        g.MapGet("/instances/{id:guid}/categories", async (Guid id, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var (found, online, error, value) = await Read(id, db, http, clock, c => c.GetCategories(ct), ct);
            return found ? Results.Ok(new CategoriesResult(online, error, value)) : Results.NotFound();
        });

        // SAB-11: manage SABnzbd's categories from its Home card.
        g.MapGet("/instances/{id:guid}/category-settings", async (Guid id, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var (found, online, error, value) = await Read(id, db, http, clock, c => c.GetCategoryConfig(ct), ct);
            return found ? Results.Ok(new CategoryConfigResult(online, error, value)) : Results.NotFound();
        });

        // IMPORT-04: the folders an *arr's import folder can be picked from.
        g.MapGet("/instances/{id:guid}/category-folders", async (Guid id, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var (found, online, error, value) = await Read(id, db, http, clock, c => c.GetCategoryFolders(ct), ct);
            return found ? Results.Ok(new CategoryFoldersResult(online, error, value)) : Results.NotFound();
        });

        g.MapPut("/instances/{id:guid}/category-settings/{name}", async (Guid id, string name, CategoryRequest req, HuntarrDb db, IHttpClientFactory http,
            TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
        {
            name = name.Trim().ToLowerInvariant();
            var dir = req.Dir?.Trim() ?? "";
            var errors = new Dictionary<string, string[]>();
            if (name.Length is 0 or > 100 || name.Contains(',')) errors["name"] = ["Use 1 to 100 characters, without commas."];
            if (dir.Length > 255) errors["dir"] = ["Use at most 255 characters."];
            if (!Pps.Contains(req.Pp ?? "")) errors["pp"] = ["Unknown processing option."];
            if (!Priorities.Contains(req.Priority ?? -100)) errors["priority"] = ["Unknown priority."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            return await Act(id, db, http, clock, logs, (c, ct) => c.SaveCategory(name, dir, req.Pp ?? "", req.Priority ?? -100, ct),
                $"saved category {name}", ct);
        });

        g.MapDelete("/instances/{id:guid}/category-settings/{name}", async (Guid id, string name, HuntarrDb db, IHttpClientFactory http,
            TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            name == "*"
                ? Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["The default category can't be removed."] })
                : await Act(id, db, http, clock, logs, (c, ct) => c.DeleteCategory(name, ct), $"removed category {name}", ct));

        // LIMIT-03: today's downloads against the daily limit, for Home and the Settings page.
        g.MapGet("/daily-limit", (HuntarrDb db, RnHuntarr.Engine.DailyDownloadLimit limit, CancellationToken ct) =>
            limit.Read(db.GeneralSettings.Single(), ct, live: true));

        // SAB-08: page sizes as for rn-huntarr's own history (HIST-02).
        g.MapGet("/instances/{id:guid}/history", async (Guid id, int? page, [FromQuery(Name = "page_size")] int? pageSize, string? search, string? category,
            [FromQuery(Name = "failed_only")] bool? failedOnly, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var size = HistoryEndpoints.ClampPageSize(pageSize);
            search = search?.Trim();
            if (search?.Length > 200 || category?.Length > 100)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["search"] = ["Too long."] });
            var (found, online, error, value) = await Read(id, db, http, clock,
                c => c.GetHistory(page ?? 1, size, ct, search, category, failedOnly == true), ct);
            return found ? Results.Ok(new HistoryResult(online, error, value)) : Results.NotFound();
        });

        // SAB-09
        g.MapDelete("/instances/{id:guid}/history/{itemId}", (Guid id, string itemId, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            Act(id, db, http, clock, logs, (c, ct) => c.DeleteHistory(itemId, ct), $"deleted history entry {itemId}", ct));

        // SAB-23
        g.MapPost("/instances/{id:guid}/history/{itemId}/retry", (Guid id, string itemId, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            Act(id, db, http, clock, logs, (c, ct) => c.RetryHistory(itemId, ct), $"retried history entry {itemId}", ct));

        // SAB-12
        g.MapDelete("/instances/{id:guid}/queue/{itemId}", (Guid id, string itemId, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            Act(id, db, http, clock, logs, (c, ct) => c.DeleteQueueItem(itemId, ct), $"deleted queue item {itemId}", ct));

        // SAB-14: drag a job to another place in the queue, or sort the whole queue
        g.MapPost("/instances/{id:guid}/queue/{itemId}/move", (Guid id, string itemId, int? position, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            position is not >= 0
                ? Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["position"] = ["Give a position of 0 (the top) or more."] }))
                : Act(id, db, http, clock, logs, (c, ct) => c.MoveQueueItem(itemId, position.Value, ct), $"moved queue item {itemId} to {position}", ct));
        g.MapPost("/instances/{id:guid}/queue/sort", (Guid id, string? by, string? dir, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            by is not ("avg_age" or "name" or "size" or "remaining") || dir is not (null or "asc" or "desc")
                ? Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["by"] = ["Sort by avg_age, name, size or remaining; dir is asc or desc."] }))
                : Act(id, db, http, clock, logs, (c, ct) => c.SortQueue(by, dir == "desc", ct), $"sorted the queue by {by} {dir ?? "asc"}", ct));

        // SAB-26
        g.MapPost("/instances/{id:guid}/speed-limit", (Guid id, int? kb, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            kb is null || !SabnzbdInstance.IsLimit(kb.Value)
                ? Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["kb"] = ["From 100 KB/s, or 0 for no limit."] }))
                : Act(id, db, http, clock, logs, (c, ct) => c.SetSpeedLimit(kb.Value, ct), kb == 0 ? "lifted the speed limit" : $"limited the speed to {kb} KB/s", ct));

        // SAB-04: the whole queue, or one item.
        g.MapPost("/instances/{id:guid}/pause", (Guid id, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            SetPaused(id, true, null, db, http, clock, logs, ct));
        g.MapPost("/instances/{id:guid}/resume", (Guid id, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            SetPaused(id, false, null, db, http, clock, logs, ct));
        g.MapPost("/instances/{id:guid}/queue/{itemId}/pause", (Guid id, string itemId, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            SetPaused(id, true, itemId, db, http, clock, logs, ct));
        g.MapPost("/instances/{id:guid}/queue/{itemId}/resume", (Guid id, string itemId, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            SetPaused(id, false, itemId, db, http, clock, logs, ct));

        // SAB-20: every download in the queue, each by itself
        g.MapPost("/instances/{id:guid}/queue/pause", (Guid id, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            Act(id, db, http, clock, logs, (c, ct) => c.SetEachPaused(true, null, ct), "paused every download in the queue", ct));
        g.MapPost("/instances/{id:guid}/queue/resume", (Guid id, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            Act(id, db, http, clock, logs, (c, ct) => c.SetEachPaused(false, null, ct), "resumed every download in the queue", ct));

        // SAB-18: the ticked downloads
        g.MapPost("/instances/{id:guid}/queue-items/pause", (Guid id, QueueItemsRequest req, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            Chosen(id, req, db, http, clock, logs, (c, ids, ct) => c.SetEachPaused(true, ids, ct), "paused", ct));
        g.MapPost("/instances/{id:guid}/queue-items/resume", (Guid id, QueueItemsRequest req, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            Chosen(id, req, db, http, clock, logs, (c, ids, ct) => c.SetEachPaused(false, ids, ct), "resumed", ct));
        g.MapPost("/instances/{id:guid}/queue-items/delete", (Guid id, QueueItemsRequest req, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            Chosen(id, req, db, http, clock, logs, (c, ids, ct) => c.DeleteQueueItems(ids, ct), "deleted", ct));
    }

    private static async Task<IResult> Chosen(Guid id, QueueItemsRequest req, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs,
        Func<SabnzbdClient, HashSet<string>, CancellationToken, Task> action, string done, CancellationToken ct)
    {
        if (req.Ids is not { Count: > 0 and <= 10_000 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["ids"] = ["Give 1 to 10,000 downloads."] });
        var ids = req.Ids.ToHashSet();
        return await Act(id, db, http, clock, logs, (c, ct) => action(c, ids, ct), $"{done} {ids.Count} chosen queue items", ct);
    }

    /// <summary>One read from a saved instance; failures become a message instead of an error response.</summary>
    private static async Task<(bool Found, bool Online, string? Error, T? Value)> Read<T>(Guid id, HuntarrDb db, IHttpClientFactory http,
        TimeProvider clock, Func<SabnzbdClient, Task<T>> read, CancellationToken ct) where T : class
    {
        if (db.SabnzbdInstances.Find(id) is not { } i) return (false, false, null, null);
        if (!i.Enabled) return (true, false, "Disabled.", null);
        if (i.ApiUrl.Length == 0 || !i.HasApiKey) return (true, false, "Add the URL and API key first.", null);
        try
        {
            return (true, true, null, await read(SabnzbdClient.Create(http, i, db.GeneralSettings.Single(), clock)));
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return (true, false, SabnzbdClient.Describe(e), null);
        }
    }

    private static Task<IResult> SetPaused(Guid id, bool paused, string? itemId, HuntarrDb db, IHttpClientFactory http,
        TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
        Act(id, db, http, clock, logs, (c, ct) => c.SetPaused(paused, itemId, ct),
            $"{(paused ? "paused" : "resumed")} {(itemId is null ? "the queue" : $"item {itemId}")}", ct);

    /// <summary>One change on a saved instance: 409 when it can't be used, 502 with a message when SABnzbd fails.</summary>
    private static async Task<IResult> Act(Guid id, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs,
        Func<SabnzbdClient, CancellationToken, Task> action, string done, CancellationToken ct)
    {
        if (db.SabnzbdInstances.Find(id) is not { } i) return Results.NotFound();
        if (!i.Enabled || i.ApiUrl.Length == 0 || !i.HasApiKey)
            return Results.Json(new { error = "This SABnzbd instance is disabled or not configured." }, statusCode: StatusCodes.Status409Conflict);
        try
        {
            await action(SabnzbdClient.Create(http, i, db.GeneralSettings.Single(), clock), ct);
            logs.CreateLogger("RnHuntarr.Sabnzbd").LogInformation("SABnzbd {Name}: {Done}", i.Name, done);
            return Results.NoContent();
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return Results.Json(new { error = SabnzbdClient.Describe(e) }, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private static Dictionary<string, string[]> CheckUnique(SabnzbdInstance instance, List<SabnzbdInstance> others)
    {
        var errors = new Dictionary<string, string[]>();
        others = others.Where(o => o.Id != instance.Id).ToList();
        if (others.Any(o => string.Equals(o.Name, instance.Name, StringComparison.OrdinalIgnoreCase)))
            errors["name"] = ["Another SABnzbd instance already has this name."];
        if (instance.ApiUrl.Length > 0 && others.Any(o => string.Equals(o.ApiUrl, instance.ApiUrl, StringComparison.OrdinalIgnoreCase)))
            errors["api_url"] = ["Another SABnzbd instance already uses this URL."];
        return errors;
    }
}
