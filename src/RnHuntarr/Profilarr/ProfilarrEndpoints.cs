using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using Json = Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>;

namespace RnHuntarr.Profilarr;

/// <summary>The Profilarr v2 connection: settings, test-connection and status (<c>GET /api/v1/status</c>, <c>X-Api-Key</c>).</summary>
public static class ProfilarrEndpoints
{
    public sealed record TestRequest(string? ApiUrl, string? ApiKey);

    /// <summary><paramref name="Version"/> is null when Profilarr couldn't be read; <paramref name="Error"/> says why.</summary>
    public sealed record StatusResult(bool Configured, bool Online, string? Error, string? Version, string? ApiUrl = null,
        List<ProfilarrDatabase>? Databases = null, List<ProfilarrArr>? Arrs = null);

    /// <summary>A Profilarr database and how many quality profiles it holds (v1 API has counts only, no profile list).</summary>
    public sealed record ProfilarrDatabase(string Name, bool Enabled, int QualityProfiles);

    /// <summary>An *arr Profilarr syncs to: how many quality profiles it syncs and the sync state (idle, pending, in_progress, failed).</summary>
    public sealed record ProfilarrArr(string Name, string Type, bool Enabled, int QualityProfiles, string SyncStatus,
        DateTimeOffset? QualityProfilesSyncedAt, ProfilarrSync DelayProfiles, ProfilarrSync MediaManagement);

    /// <summary>One synced section of an *arr: whether Profilarr manages it, its sync state and when it last synced.</summary>
    public sealed record ProfilarrSync(bool Configured, string Status, DateTimeOffset? LastSyncedAt);

    internal sealed record ProfilarrStatus(string? Version, List<ProfilarrDatabase> Databases, List<ProfilarrArr> Arrs);

    public static void MapProfilarrEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/profilarr");

        g.MapGet("/settings", (HuntarrDb db) => Settings(db));

        g.MapPut("/settings", (JsonObject body, HuntarrDb db, Json json) =>
        {
            var current = Settings(db);
            if (SettingsEndpoints.Merge(current, body, json, out var merged, m => m.Id = 1) is { Count: > 0 } errors)
                return Results.ValidationProblem(errors);
            db.Entry(current).CurrentValues.SetValues(merged);
            db.SaveChanges();
            return Results.Ok(current);
        });

        g.MapPost("/test-connection", async (TestRequest req, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            var url = Instance.NormalizeUrl(req.ApiUrl ?? "");
            if (!Instance.IsHttpUrl(url)) errors["api_url"] = ["Must be an http:// or https:// URL."];
            var key = req.ApiKey ?? "";
            // As for the *arrs: the stored key is only sent to the saved URL (SEC-09).
            var stored = Settings(db);
            if (key.Length == 0 && string.Equals(stored.ApiUrl, url, StringComparison.OrdinalIgnoreCase)) key = stored.ApiKey;
            if (key.Length == 0) errors["api_key"] = ["Enter the API key (a saved key is only reused for the saved URL)."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            try
            {
                var version = (await GetStatus(http, url, key, db.GeneralSettings.Single(), clock, ct)).Version;
                return Results.Ok(new SettingsEndpoints.TestConnectionResult(true, $"Connected to Profilarr {version}".TrimEnd() + ".", version));
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return Results.Ok(new SettingsEndpoints.TestConnectionResult(false, Describe(e)));
            }
        });

        g.MapGet("/status", async (HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var s = Settings(db);
            if (!s.Enabled || s.ApiUrl.Length == 0 || !s.HasApiKey) return new StatusResult(false, false, null, null);
            try
            {
                var status = await GetStatus(http, s.ApiUrl, s.ApiKey, db.GeneralSettings.Single(), clock, ct);
                return new StatusResult(true, true, null, status.Version, s.ApiUrl, status.Databases, status.Arrs);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return new StatusResult(true, false, Describe(e), null, s.ApiUrl);
            }
        });
    }

    private static ProfilarrSettings Settings(HuntarrDb db) => db.ProfilarrSettings.Single(); // seeded by Initialize

    /// <summary>One call checks reachability and the key: <c>/api/v1/status</c> needs a key with System read access.</summary>
    internal static async Task<ProfilarrStatus> GetStatus(IHttpClientFactory factory, string apiUrl, string apiKey, GeneralSettings general, TimeProvider clock, CancellationToken ct)
    {
        var http = factory.CreateClient(general.SslVerify ? ArrClientFactory.Verified : ArrClientFactory.Unverified);
        var timeout = TimeSpan.FromSeconds(general.ApiTimeout);
        using var timeoutCts = new CancellationTokenSource(timeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{apiUrl}/api/v1/status");
        req.Headers.Add("X-Api-Key", apiKey);
        try
        {
            using var response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(linked.Token);
            if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("version", out var v)) throw new JsonException("No version.");
            return new(v.ValueKind == JsonValueKind.String ? v.GetString() : null,
                Items(json, "databases").Select(d => new ProfilarrDatabase(Str(d, "name"), Bool(d, "enabled"),
                    Int(d.TryGetProperty("counts", out var c) ? c : default, "qualityProfiles"))).ToList(),
                Items(json, "arrs").Select(a =>
                {
                    var sync = a.TryGetProperty("sync", out var x) && x.ValueKind == JsonValueKind.Object ? x : default;
                    JsonElement Section(string name) => sync.ValueKind == JsonValueKind.Object && sync.TryGetProperty(name, out var e) ? e : default;
                    ProfilarrSync Sync(JsonElement e) => new(Bool(e, "configured"), Str(e, "status"), Date(e, "lastSyncedAt"));
                    var qp = Section("qualityProfiles");
                    return new ProfilarrArr(Str(a, "name"), Str(a, "type"), Bool(a, "enabled"), Int(qp, "count"), Str(qp, "status"),
                        Date(qp, "lastSyncedAt"), Sync(Section("delayProfiles")), Sync(Section("mediaManagement")));
                }).ToList());
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {timeout.TotalSeconds:0} s.");
        }
    }

    // Tolerant reads: a missing or odd field becomes empty/0 rather than failing the whole status.
    private static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object) : [];

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        DateTimeOffset.TryParse(Str(e, name), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    private static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    /// <summary>A friendly, key-free message for the UI (SEC-09).</summary>
    private static string Describe(Exception e) => e is HttpRequestException { StatusCode: HttpStatusCode.Forbidden }
        ? "Forbidden (403): the API key needs read access to System (Profilarr → Settings → Security)."
        : ArrErrors.Describe(e, "Profilarr");
}
