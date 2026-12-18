using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Sabnzbd;
using Json = Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>;

namespace RnHuntarr.Prowlarr;

/// <summary>The Prowlarr connection: settings, test-connection and status (<c>GET /api/v1/system/status</c>, <c>X-Api-Key</c>).</summary>
public static class ProwlarrEndpoints
{
    public sealed record TestRequest(string? ApiUrl, string? ApiKey);

    /// <summary><paramref name="Version"/> is null when Prowlarr couldn't be read; <paramref name="Error"/> says why.</summary>
    public sealed record StatusResult(bool Configured, bool Online, string? Error, string? Version, string? ApiUrl = null,
        int? Indexers = null, int? EnabledIndexers = null);

    /// <summary>PSRCH-01: one usenet release. <paramref name="Id"/> stands for its download link, which holds Prowlarr's API key.
    /// PSRCH-06: <paramref name="SentAt"/> is when a release with this title was last sent to SABnzbd, if ever.
    /// PSRCH-08: <paramref name="Category"/> is the release's most specific category; PSRCH-09: <paramref name="CategoryId"/> its id.</summary>
    public sealed record SearchResult(string Id, string Title, string Indexer, long Size, DateTimeOffset? PublishDate, int? Grabs,
        DateTime? SentAt = null, string? Category = null, int? CategoryId = null);

    public sealed record SentRelease(string Title, string Indexer, string Category, string Sabnzbd, DateTime SentAt, long Id);

    /// <summary>One of Prowlarr's Newznab categories; sub-categories are named "Parent/Sub".</summary>
    public sealed record Category(int Id, string Name);

    public sealed record Indexer(int Id, string Name);

    public sealed record SendRequest(string? Id, string? Category);

    private sealed record Release(string DownloadUrl, string Title, string Indexer);

    /// <summary>How long a search's results can be sent to SABnzbd.</summary>
    public static readonly TimeSpan ResultLifetime = TimeSpan.FromHours(2);

    /// <summary>PSRCH-08: a standard sub-category (Movies/HD) before a standard parent (Movies) before the indexer's own (100000+).</summary>
    private static (int Id, string Name)? ReleaseCategory(JsonElement release) =>
        release.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array
            ? cats.EnumerateArray()
                .Where(c => c.ValueKind == JsonValueKind.Object && c.TryGetProperty("id", out var id) && id.TryGetInt32(out _) && Str(c, "name") is { Length: > 0 })
                .Select(c => (Id: c.GetProperty("id").GetInt32(), Name: Str(c, "name")!))
                .OrderBy(c => c.Id >= 100000 ? 2 : c.Id % 1000 == 0 ? 1 : 0)
                .Select(c => ((int, string)?)c).FirstOrDefault()
            : null;

    public static void MapProwlarrEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/prowlarr");

        // PSRCH-01: usenet results only, since they go to SABnzbd; newest first.
        g.MapGet("/search", async (string? query, int? category, int? indexer, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, IMemoryCache cache, CancellationToken ct) =>
        {
            query = query?.Trim() ?? "";
            // A blank query with a category lists that category's latest releases (Prowlarr's empty search).
            if (query.Length > 200 || (query.Length == 0 && category is null))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["query"] = ["Enter 1 to 200 characters, or choose a category."] });
            var s = Settings(db);
            if (!s.Enabled || s.ApiUrl.Length == 0 || !s.HasApiKey)
                return Results.Json(new { error = "Prowlarr is disabled or not configured." }, statusCode: StatusCodes.Status409Conflict);
            try
            {
                var json = await KeyedApi.GetJson(http, $"{s.ApiUrl}/api/v1/search?query={Uri.EscapeDataString(query)}&type=search&limit=100{(category is { } c ? $"&categories={c}" : "")}{(indexer is { } x ? $"&indexerIds={x}" : "")}",
                    s.ApiKey, db.GeneralSettings.Single(), clock, ct, JsonValueKind.Array);
                var results = new List<SearchResult>();
                foreach (var r in json.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object))
                {
                    if (!string.Equals(Str(r, "protocol"), "usenet", StringComparison.OrdinalIgnoreCase) || Str(r, "downloadUrl") is not { Length: > 0 } url)
                        continue;
                    var id = Guid.NewGuid().ToString("N");
                    var title = Str(r, "title") ?? "";
                    cache.Set($"prowlarr-release:{id}", new Release(url, title, Str(r, "indexer") ?? ""), ResultLifetime);
                    results.Add(new(id, title, Str(r, "indexer") ?? "",
                        r.TryGetProperty("size", out var size) && size.TryGetInt64(out var bytes) ? bytes : 0,
                        r.TryGetProperty("publishDate", out var p) && p.ValueKind == JsonValueKind.String && p.TryGetDateTimeOffset(out var d) ? d : null,
                        r.TryGetProperty("grabs", out var gr) && gr.ValueKind == JsonValueKind.Number && gr.TryGetInt32(out var n) ? n : null,
                        Category: ReleaseCategory(r)?.Name, CategoryId: ReleaseCategory(r)?.Id));
                }
                // PSRCH-06: flag what was sent before, by title.
                var titles = results.Select(r => r.Title).Distinct().ToList();
                var sent = db.ProwlarrGrabs.Where(g => titles.Contains(g.Title)).GroupBy(g => g.Title)
                    .Select(g => new { Title = g.Key, At = g.Max(x => x.SentAt) }).ToDictionary(g => g.Title, g => g.At);
                return Results.Ok(results.Select(r => sent.TryGetValue(r.Title, out var at) ? r with { SentAt = DateTime.SpecifyKind(at, DateTimeKind.Utc) } : r)
                    .OrderByDescending(r => r.PublishDate).ToList());
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return Results.Json(new { error = Describe(e) }, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        // Every category Prowlarr supports, flattened (parents then their sub-categories), to narrow a search. PSRCH-07: then
        // the enabled usenet indexers' own categories (Prowlarr ids 100000+, e.g. an indexer's Emulation), named after the indexer.
        g.MapGet("/categories", async (HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var s = Settings(db);
            if (!s.Enabled || s.ApiUrl.Length == 0 || !s.HasApiKey)
                return Results.Json(new { error = "Prowlarr is disabled or not configured." }, statusCode: StatusCodes.Status409Conflict);
            try
            {
                var general = db.GeneralSettings.Single();
                var standard = KeyedApi.GetJson(http, $"{s.ApiUrl}/api/v1/indexer/categories", s.ApiKey, general, clock, ct, JsonValueKind.Array);
                var indexers = KeyedApi.GetJson(http, $"{s.ApiUrl}/api/v1/indexer", s.ApiKey, general, clock, ct, JsonValueKind.Array);
                var list = new List<Category>();
                void Add(JsonElement arr, List<Category> into)
                {
                    foreach (var c in arr.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object))
                    {
                        if (c.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var n) && Str(c, "name") is { Length: > 0 } name)
                            into.Add(new(n, name));
                        if (c.TryGetProperty("subCategories", out var subs) && subs.ValueKind == JsonValueKind.Array) Add(subs, into);
                    }
                }
                Add(await standard, list);
                // Custom ids can repeat across indexers, so one entry per id, naming every indexer that has it.
                var custom = (await indexers).EnumerateArray()
                    .Where(i => i.ValueKind == JsonValueKind.Object && i.TryGetProperty("enable", out var e) && e.ValueKind == JsonValueKind.True
                        && string.Equals(Str(i, "protocol"), "usenet", StringComparison.OrdinalIgnoreCase)
                        && i.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Object
                        && caps.TryGetProperty("categories", out var cs) && cs.ValueKind == JsonValueKind.Array)
                    .SelectMany(i =>
                    {
                        var own = new List<Category>();
                        Add(i.GetProperty("capabilities").GetProperty("categories"), own);
                        return own.Where(c => c.Id >= 100000).Select(c => (c.Id, c.Name, Indexer: Str(i, "name") ?? ""));
                    })
                    .GroupBy(c => c.Id)
                    .Select(g => new Category(g.Key,
                        $"{string.Join(" / ", g.Select(c => c.Name).Distinct())} ({string.Join(", ", g.Select(c => c.Indexer).Distinct())})"))
                    .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase);
                list.AddRange(custom);
                return Results.Ok(list);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return Results.Json(new { error = Describe(e) }, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        // The enabled usenet indexers, by name, to narrow a search to one.
        g.MapGet("/indexers", async (HuntarrDb db, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var s = Settings(db);
            if (!s.Enabled || s.ApiUrl.Length == 0 || !s.HasApiKey)
                return Results.Json(new { error = "Prowlarr is disabled or not configured." }, statusCode: StatusCodes.Status409Conflict);
            try
            {
                var json = await KeyedApi.GetJson(http, $"{s.ApiUrl}/api/v1/indexer", s.ApiKey, db.GeneralSettings.Single(), clock, ct, JsonValueKind.Array);
                return Results.Ok(json.EnumerateArray()
                    .Where(i => i.ValueKind == JsonValueKind.Object && i.TryGetProperty("enable", out var e) && e.ValueKind == JsonValueKind.True
                        && string.Equals(Str(i, "protocol"), "usenet", StringComparison.OrdinalIgnoreCase)
                        && i.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out _))
                    .Select(i => new Indexer(i.GetProperty("id").GetInt32(), Str(i, "name") ?? ""))
                    .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList());
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return Results.Json(new { error = Describe(e) }, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        // PSRCH-04: SABnzbd (the primary instance, SAB-06) fetches the release from Prowlarr itself.
        g.MapPost("/send", async (SendRequest req, HuntarrDb db, IHttpClientFactory http, TimeProvider clock, IMemoryCache cache,
            ILoggerFactory logs, CancellationToken ct) =>
        {
            if (req.Category is not { Length: > 0 and <= 100 } category)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["category"] = ["Choose a category."] });
            if (req.Id is null || !cache.TryGetValue<Release>($"prowlarr-release:{req.Id}", out var release) || release is null)
                return Results.Json(new { error = "This result has expired; search again." }, statusCode: StatusCodes.Status410Gone);
            if (db.SabnzbdInstances.SingleOrDefault(i => i.Primary) is not { Enabled: true } sab || sab.ApiUrl.Length == 0 || !sab.HasApiKey)
                return Results.Json(new { error = "Add and enable a SABnzbd instance first." }, statusCode: StatusCodes.Status409Conflict);
            try
            {
                await SabnzbdClient.Create(http, sab, db.GeneralSettings.Single(), clock).AddUrl(release.DownloadUrl, release.Title, category, ct);
                db.ProwlarrGrabs.Add(new ProwlarrGrab
                {
                    Title = release.Title, Indexer = release.Indexer, Category = category, Sabnzbd = sab.Name, SentAt = clock.GetUtcNow().UtcDateTime,
                });
                db.SaveChanges();
                logs.CreateLogger("RnHuntarr.Prowlarr").LogInformation("Sent {Title} from Prowlarr to SABnzbd {Name} in category {Category}",
                    release.Title, sab.Name, category);
                return Results.Ok(new { message = $"Sent to {sab.Name} ({(category == "*" ? "default category" : category)})." });
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return Results.Json(new { error = SabnzbdClient.Describe(e) }, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        // PSRCH-06: the latest sends, newest first.
        g.MapGet("/sent", (int? limit, HuntarrDb db) => db.ProwlarrGrabs.OrderByDescending(x => x.SentAt).ThenByDescending(x => x.Id)
            .Take(Math.Clamp(limit ?? 50, 1, 500)).AsEnumerable()
            .Select(x => new SentRelease(x.Title, x.Indexer, x.Category, x.Sabnzbd, DateTime.SpecifyKind(x.SentAt, DateTimeKind.Utc), x.Id)).ToList());

        // HOME-07: the Sent tile on Home
        g.MapGet("/sent/count", (HuntarrDb db) => db.ProwlarrGrabs.Count());

        // PSRCH-10: forget one send; later searches stop flagging its title unless it was sent again.
        g.MapDelete("/sent/{sentId:long}", (long sentId, HuntarrDb db) =>
            db.ProwlarrGrabs.Where(x => x.Id == sentId).ExecuteDelete() > 0 ? Results.NoContent() : Results.NotFound());

        g.MapGet("/settings", (HuntarrDb db) => Settings(db));

        g.MapPut("/settings", (JsonObject body, HuntarrDb db, Json json, Health.HealthMonitor health) =>
        {
            var current = Settings(db);
            if (SettingsEndpoints.Merge(current, body, json, out var merged, m => m.Id = 1) is { Count: > 0 } errors)
                return Results.ValidationProblem(errors);
            db.Entry(current).CurrentValues.SetValues(merged);
            db.SaveChanges();
            health.Wake(); // HEALTH-01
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
        if (Str(json, "appName") is { } name && !string.Equals(name, "Prowlarr", StringComparison.OrdinalIgnoreCase))
            throw new WrongAppException($"This server is {name}, not Prowlarr.");
        return Str(json, "version");
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private sealed class WrongAppException(string message) : Exception(message);

    /// <summary>A friendly, key-free message for the UI (SEC-09).</summary>
    private static string Describe(Exception e) => e is WrongAppException ? e.Message : ArrErrors.Describe(e, "Prowlarr");
}
