using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using Serilog.Core;
using Json = Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>;

namespace RnHuntarr;

/// <summary>In-process "settings changed" signal (ARCH-05). <c>null</c> = general/app-level change, else the instance id.</summary>
public sealed class SettingsChanged
{
    public event Action<Guid?>? Changed;
    public void Publish(Guid? instanceId = null) => Changed?.Invoke(instanceId);
}

/// <summary>§16 settings, app defaults and instance endpoints (S04).</summary>
public static class SettingsEndpoints
{
    public const int MaxInstancesPerApp = 9; // CFG-04

    private static readonly Dictionary<string, ArrApp> AppsByName =
        ArrApps.Supported.ToDictionary(a => a.ToString().ToLowerInvariant());

    public static void MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        MapTestConnection(app);
        app.MapGet("/api/settings/general", (HuntarrDb db) => db.GeneralSettings.Single());
        app.MapPut("/api/settings/general", (JsonObject body, HuntarrDb db, Json json, LoggingLevelSwitch level, SettingsChanged changed, AppPaths paths, Transcode.Encoder encoder) =>
        {
            var current = db.GeneralSettings.Single();
            // SDISC-01, SUBS-02: these are write-only like api_key: absent or null keeps one, "" clears it.
            string Secret(string name, string saved) => body[name] is JsonValue v && v.TryGetValue<string>(out var given) ? given : saved;
            if (Merge(current, body, json, out var merged, m =>
                {
                    m.WeeklySummaryAt = current.WeeklySummaryAt; // NOTIFY-13: not a setting
                    m.CalendarKey = current.CalendarKey; // CAL-01: nor is this
                    m.SummaryKeyHash = current.SummaryKeyHash; // SUM-01: nor this
                    m.PushKey = current.PushKey; // REQ-11: nor this; without it no browser that subscribed gets another message
                    m.EncodingPaused = current.EncodingPaused; // ENC-07: nor this
                    m.CastIds = current.CastIds; // CAST-09: nor this
                    m.CastShared = current.CastShared; // CAST-13: nor this
                    m.CastRules = current.CastRules; // CAST-14: nor this
                    m.TmdbApiKey = Secret("tmdb_api_key", current.TmdbApiKey).Trim();
                    m.OpenSubtitlesApiKey = Secret("open_subtitles_api_key", current.OpenSubtitlesApiKey).Trim();
                    m.OpenSubtitlesPassword = Secret("open_subtitles_password", current.OpenSubtitlesPassword);
                }) is { Count: > 0 } errors) return Results.ValidationProblem(errors);
            if (merged.AuthMode != "login" && db.Users.Any(u => u.Id != User.FirstId)) // USERS-06
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["auth_mode"] = ["There are other accounts, so everyone has to sign in. Remove them first."] });
            if (merged.BackupFolder.Length > 0 && merged.BackupFolder != current.BackupFolder && Backup.FolderProblem(merged.BackupFolder, paths) is { } problem) // OPS-16
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["backup_folder"] = [problem] });
            db.Entry(current).CurrentValues.SetValues(merged);
            db.SaveChanges();
            level.ApplyDebugMode(current.DebugMode); // CFG-10
            changed.Publish();
            encoder.Wake(); // ENC-15: more at once starts now
            return Results.Ok(current);
        });

        app.MapGet("/api/apps/{app}/defaults", (string app, HuntarrDb db) =>
            ParseApp(app) is { } a ? Results.Ok(db.AppDefaults.Single(d => d.App == a)) : Results.NotFound());
        app.MapPut("/api/apps/{app}/defaults", (string app, JsonObject body, HuntarrDb db, Json json, SettingsChanged changed) =>
        {
            if (ParseApp(app) is not { } a) return Results.NotFound();
            var current = db.AppDefaults.Single(d => d.App == a);
            if (Merge(current, body, json, out var merged, m => m.App = a) is { Count: > 0 } errors) return Results.ValidationProblem(errors);
            db.Entry(current).CurrentValues.SetValues(merged);
            db.SaveChanges();
            changed.Publish();
            return Results.Ok(current);
        });

        app.MapGet("/api/apps/{app}/instances", (string app, HuntarrDb db) =>
            ParseApp(app) is { } a ? Results.Ok(Live(db, a).OrderBy(i => i.Name).ToList()) : Results.NotFound());
        app.MapPost("/api/apps/{app}/instances", (string app, JsonObject body, HuntarrDb db, Json json, SettingsChanged changed) =>
        {
            if (ParseApp(app) is not { } a) return Results.NotFound();
            // shortcut: count-then-insert isn't atomic across concurrent requests; fine for a single-user UI.
            var existing = Live(db, a).ToList();
            if (existing.Count >= MaxInstancesPerApp)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["instances"] = [$"An app can have at most {MaxInstancesPerApp} instances."] });

            var names = existing.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var name = Enumerable.Range(1, MaxInstancesPerApp + 1).Select(n => $"{a} {n}").First(n => !names.Contains(n));
            var fresh = db.AppDefaults.Single(d => d.App == a).NewInstance(name); // CFG-02: missing fields come from app defaults
            fresh.Primary = existing.Count == 0; // HOME-01: the first one is primary
            var errors = Merge(fresh, body, json, out var instance, m => Protect(m, fresh));
            if (errors.Count == 0) errors = CheckUnique(instance, existing);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            db.Instances.Add(instance);
            db.SaveChanges();
            changed.Publish(instance.Id);
            return Results.Created($"/api/instances/{instance.Id}", instance);
        });

        app.MapGet("/api/instances/{id:guid}", (Guid id, HuntarrDb db) =>
            Find(db, id) is { } i ? Results.Ok(i) : Results.NotFound());
        app.MapPut("/api/instances/{id:guid}", async (Guid id, JsonObject body, HuntarrDb db, Json json, SettingsChanged changed, Arr.ArrCache cache) =>
        {
            if (Find(db, id) is not { } current) return Results.NotFound();
            var errors = Merge(current, body, json, out var merged, m => Protect(m, current));
            if (errors.Count == 0) errors = CheckUnique(merged, Live(db, current.App).Where(i => i.Id != id).ToList());
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var other = merged.ApiUrl != current.ApiUrl || merged.ApiKey != current.ApiKey; // CACHE-08: maybe another *arr now
            db.Entry(current).CurrentValues.SetValues(merged); // CFG-05: same id, so history/state/stats follow a rename
            db.SaveChanges();
            if (other) await cache.Drop(id);
            changed.Publish(id);
            return Results.Ok(current);
        });
        app.MapDelete("/api/instances/{id:guid}", async (Guid id, HuntarrDb db, TimeProvider clock, SettingsChanged changed, Arr.ArrCache cache) =>
        {
            if (Find(db, id) is not { } current) return Results.NotFound();
            // CFG-07 / STATE-08: soft delete keeps the row (and history) for history names; state, stats and caps go.
            db.SearchedEntities.Where(s => s.InstanceId == id).ExecuteDelete();
            db.HuntSkips.Where(s => s.InstanceId == id).ExecuteDelete();
            db.Stats.Where(s => s.InstanceId == id).ExecuteDelete();
            db.HourlyCaps.Where(c => c.InstanceId == id).ExecuteDelete();
            current.DeletedAt = clock.GetUtcNow();
            current.ApiKey = ""; // nothing needs the key any more
            // HOME-01: keep one primary while the app has any instance left.
            if (current.Primary)
            {
                current.Primary = false;
                if (Live(db, current.App).Where(i => i.Id != id).OrderBy(i => i.Name).FirstOrDefault() is { } next) next.Primary = true;
            }
            db.SaveChanges();
            await cache.Drop(id); // CACHE-08
            changed.Publish(id);
            return Results.NoContent();
        });
        app.MapPost("/api/instances/{id:guid}/primary", (Guid id, HuntarrDb db) =>
        {
            if (Find(db, id) is not { } chosen) return Results.NotFound();
            foreach (var i in Live(db, chosen.App)) i.Primary = i.Id == id;
            db.SaveChanges();
            return Results.NoContent();
        });
    }

    public sealed record TestConnectionRequest(string? App, string? ApiUrl, string? ApiKey, Guid? InstanceId);

    public sealed record TestConnectionResult(bool Success, string Message, string? Version = null);

    /// <summary>§16 test-connection: probes system/status with the given (or stored) key (SEC-09).</summary>
    private static void MapTestConnection(IEndpointRouteBuilder app) =>
        app.MapPost("/api/instances/test-connection", async (TestConnectionRequest req, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            var type = ParseApp(req.App ?? "");
            if (type is null) errors["app"] = ["Unknown app."];
            var url = Instance.NormalizeUrl(req.ApiUrl ?? "");
            if (!Instance.IsHttpUrl(url)) errors["api_url"] = ["Must be an http:// or https:// URL."];

            var key = req.ApiKey ?? "";
            // The stored key is only sent to the instance's saved URL, so it can't be pointed at another host.
            if (key.Length == 0 && req.InstanceId is { } id && Find(db, id) is { } stored
                && stored.App == type && string.Equals(stored.ApiUrl, url, StringComparison.OrdinalIgnoreCase))
                key = stored.ApiKey;
            if (key.Length == 0) errors["api_key"] = ["Enter the API key (a saved key is only reused for the saved URL)."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            try
            {
                var status = await arr.Create(type!.Value, url, key, db.GeneralSettings.Single()).GetSystemStatus(ct);
                if (status.AppName is { } name && !string.Equals(name, type.ToString(), StringComparison.OrdinalIgnoreCase))
                    return Results.Ok(new TestConnectionResult(false, $"This server is {name}, not {type}.", status.Version));
                return Results.Ok(new TestConnectionResult(true, $"Connected to {type} {status.Version}.", status.Version));
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return Results.Ok(new TestConnectionResult(false, ArrErrors.Describe(e, type!.Value)));
            }
        });

    internal static ArrApp? ParseApp(string app) => AppsByName.TryGetValue(app, out var a) ? a : null;

    private static IQueryable<Instance> Live(HuntarrDb db, ArrApp app) => db.Instances.Where(i => i.App == app && i.DeletedAt == null);

    private static Instance? Find(HuntarrDb db, Guid id) => db.Instances.SingleOrDefault(i => i.Id == id && i.DeletedAt == null);

    /// <summary>Fields the instance PUT/POST body may not set: identity, and flags owned by pause/scheduler endpoints.</summary>
    private static void Protect(Instance merged, Instance from)
    {
        (merged.Id, merged.App, merged.Paused, merged.PausedUntil, merged.CapOverride, merged.DeletedAt, merged.Primary) =
            (from.Id, from.App, from.Paused, from.PausedUntil, from.CapOverride, from.DeletedAt, from.Primary);
    }

    /// <summary>HUNT-12 and unique names within the app.</summary>
    private static Dictionary<string, string[]> CheckUnique(Instance instance, List<Instance> others)
    {
        var errors = new Dictionary<string, string[]>();
        if (others.Any(o => string.Equals(o.Name, instance.Name, StringComparison.OrdinalIgnoreCase)))
            errors["name"] = ["Another instance of this app already has this name."];
        if (instance.ApiUrl.Length > 0 && others.Any(o => string.Equals(o.ApiUrl, instance.ApiUrl, StringComparison.OrdinalIgnoreCase)))
            errors["api_url"] = ["Another instance of this app already uses this URL."];
        return errors;
    }

    /// <summary>
    /// Overlays the request's fields onto <paramref name="current"/> (partial update), then validates (CFG-01).
    /// Unknown and read-only fields are ignored. <c>api_key</c> is write-only: absent or null keeps the stored key.
    /// Returns the field errors; <paramref name="merged"/> is only usable when there are none.
    /// </summary>
    internal static Dictionary<string, string[]> Merge<T>(T current, JsonObject body, Json json, out T merged, Action<T>? protect = null)
        where T : class
    {
        var node = JsonSerializer.SerializeToNode(current, json.Value.SerializerOptions)!.AsObject();
        foreach (var (key, value) in body)
            if (key != "api_key") node[key] = value?.DeepClone();

        try
        {
            merged = node.Deserialize<T>(json.Value.SerializerOptions)!;
        }
        catch (JsonException e)
        {
            merged = null!;
            var field = e.Path?.TrimStart('$', '.') is { Length: > 0 } p ? p : "body";
            return new() { [field] = ["Invalid value."] };
        }

        if (merged is IHasApiKey mi && current is IHasApiKey ci)
            mi.ApiKey = body["api_key"] is JsonValue v && v.TryGetValue<string>(out var key) ? key : ci.ApiKey;
        protect?.Invoke(merged);

        return SettingsValidator.Validate(merged);
    }
}
