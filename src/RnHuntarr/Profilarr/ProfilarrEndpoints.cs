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
    public sealed record StatusResult(bool Configured, bool Online, string? Error, string? Version, string? ApiUrl = null);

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
                var version = await GetVersion(http, url, key, db.GeneralSettings.Single(), clock, ct);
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
                return new StatusResult(true, true, null, await GetVersion(http, s.ApiUrl, s.ApiKey, db.GeneralSettings.Single(), clock, ct), s.ApiUrl);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return new StatusResult(true, false, Describe(e), null, s.ApiUrl);
            }
        });
    }

    private static ProfilarrSettings Settings(HuntarrDb db) => db.ProfilarrSettings.Single(); // seeded by Initialize

    /// <summary>One call checks reachability and the key: <c>/api/v1/status</c> needs a key with System read access.</summary>
    internal static async Task<string?> GetVersion(IHttpClientFactory factory, string apiUrl, string apiKey, GeneralSettings general, TimeProvider clock, CancellationToken ct)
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
            return v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {timeout.TotalSeconds:0} s.");
        }
    }

    /// <summary>A friendly, key-free message for the UI (SEC-09).</summary>
    private static string Describe(Exception e) => e is HttpRequestException { StatusCode: HttpStatusCode.Forbidden }
        ? "Forbidden (403): the API key needs read access to System (Profilarr → Settings → Security)."
        : ArrErrors.Describe(e, "Profilarr");
}
