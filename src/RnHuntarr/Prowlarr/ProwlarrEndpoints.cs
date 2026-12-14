using System.Text.Json;
using System.Text.Json.Nodes;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using Json = Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>;

namespace RnHuntarr.Prowlarr;

/// <summary>The Prowlarr connection: settings, test-connection and status (<c>GET /api/v1/system/status</c>, <c>X-Api-Key</c>).</summary>
public static class ProwlarrEndpoints
{
    public sealed record TestRequest(string? ApiUrl, string? ApiKey);

    /// <summary><paramref name="Version"/> is null when Prowlarr couldn't be read; <paramref name="Error"/> says why.</summary>
    public sealed record StatusResult(bool Configured, bool Online, string? Error, string? Version, string? ApiUrl = null,
        int? Indexers = null, int? EnabledIndexers = null);

    public static void MapProwlarrEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/prowlarr");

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
                var version = await GetVersion(http, url, key, db.GeneralSettings.Single(), clock, ct);
                return Results.Ok(new SettingsEndpoints.TestConnectionResult(true, $"Connected to Prowlarr {version}".TrimEnd() + ".", version));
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
                var general = db.GeneralSettings.Single();
                var version = GetVersion(http, s.ApiUrl, s.ApiKey, general, clock, ct);
                var indexers = KeyedApi.GetJson(http, $"{s.ApiUrl}/api/v1/indexer", s.ApiKey, general, clock, ct, JsonValueKind.Array);
                await Task.WhenAll(version, indexers);
                var list = indexers.Result.EnumerateArray().ToList();
                var enabled = list.Count(i => i.ValueKind == JsonValueKind.Object && i.TryGetProperty("enable", out var e) && e.ValueKind == JsonValueKind.True);
                return new StatusResult(true, true, null, version.Result, s.ApiUrl, list.Count, enabled);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return new StatusResult(true, false, Describe(e), null, s.ApiUrl);
            }
        });
    }

    private static ProwlarrSettings Settings(HuntarrDb db) => db.ProwlarrSettings.Single(); // seeded by Initialize

    /// <summary>Prowlarr's system/status needs a valid key, so one call checks reachability, the key and that it is Prowlarr.</summary>
    private static async Task<string?> GetVersion(IHttpClientFactory http, string apiUrl, string apiKey, GeneralSettings general, TimeProvider clock, CancellationToken ct)
    {
        var json = await KeyedApi.GetJson(http, $"{apiUrl}/api/v1/system/status", apiKey, general, clock, ct);
        string? Str(string name) => json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (Str("appName") is { } name && !string.Equals(name, "Prowlarr", StringComparison.OrdinalIgnoreCase))
            throw new WrongAppException($"This server is {name}, not Prowlarr.");
        return Str("version");
    }

    private sealed class WrongAppException(string message) : Exception(message);

    /// <summary>A friendly, key-free message for the UI (SEC-09).</summary>
    private static string Describe(Exception e) => e is WrongAppException ? e.Message : ArrErrors.Describe(e, "Prowlarr");
}
