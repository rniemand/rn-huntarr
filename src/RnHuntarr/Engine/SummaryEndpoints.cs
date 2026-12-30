using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Health;

namespace RnHuntarr.Engine;

/// <summary>SUM-02: an app, all its enabled instances together. A count is null when none of them could be read.</summary>
public sealed record AppSummary(bool Online, int? Missing, int? Queue, long Hunted, long Upgraded, int Problems);

/// <summary>SUM-02: the numbers for a dashboard. No names, addresses or titles.</summary>
public sealed record Summary(string Version, bool Healthy, int Offline, int Problems, int Missing, int Queue, long Hunted, long Upgraded, Dictionary<string, AppSummary> Apps, DateTimeOffset At);

/// <summary>SUM: a few numbers for another dashboard (Homepage, Home Assistant), read with a key of its own that opens nothing else. Off until an admin makes one.</summary>
public static class SummaryEndpoints
{
    public const string Header = "X-Api-Key";
    private const string Kept = "summary";
    /// <summary>Dashboards ask every few seconds, and every answer is several questions to each app.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);

    public static void MapSummaryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/summary-key", async (HuntarrDb db, CancellationToken ct) => Results.Ok(new { made = await db.GeneralSettings.AnyAsync(s => s.SummaryKeyHash != "", ct) }));
        // The key is only in this answer; a new one ends the last.
        app.MapPost("/api/summary-key", async (HuntarrDb db, HttpResponse response, CancellationToken ct) =>
        {
            var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            await db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.SummaryKeyHash, Hash(key)), ct);
            response.Headers.CacheControl = "no-store";
            return Results.Ok(new { key });
        });
        app.MapDelete("/api/summary-key", async (HuntarrDb db, CancellationToken ct) =>
        {
            await db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.SummaryKeyHash, ""), ct);
            return Results.NoContent();
        });

        // Without a sign-in: the key in the header is the permission. Never in the address, which ends up in logs.
        app.MapGet("/api/summary", async (HttpContext ctx, HuntarrDb db, IServiceScopeFactory scopes, IMemoryCache memory, TimeProvider clock, CancellationToken ct) =>
        {
            var real = ApiKeys.Of(ctx) is not null ? null : await db.GeneralSettings.Select(s => s.SummaryKeyHash).SingleAsync(ct);
            if (real is not null && (real.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(real), Encoding.UTF8.GetBytes(Hash(ctx.Request.Headers[Header].ToString())))))
                return Results.Json(new { error = $"Send the key in the {Header} header." }, statusCode: StatusCodes.Status401Unauthorized);
            ctx.Response.Headers.CacheControl = "private, no-store";
            Task<Summary> reading;
            lock (memory)
                if (!memory.TryGetValue(Kept, out (DateTimeOffset At, Task<Summary> Read) kept) || kept.Read.IsFaulted || clock.GetUtcNow() - kept.At >= Fresh)
                    memory.Set(Kept, (clock.GetUtcNow(), reading = Task.Run(() => Read(scopes), CancellationToken.None))); // whoever asked first may leave
                else reading = kept.Read;
            return Results.Ok(await reading.WaitAsync(ct));
        }).AllowAnonymous();
    }

    private static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static async Task<Summary> Read(IServiceScopeFactory scopes)
    {
        using var scope = scopes.CreateScope();
        var of = scope.ServiceProvider;
        var (db, arr, clock) = (of.GetRequiredService<HuntarrDb>(), of.GetRequiredService<ArrClientFactory>(), of.GetRequiredService<TimeProvider>());
        var general = await db.GeneralSettings.AsNoTracking().SingleAsync();
        var instances = await db.Instances.AsNoTracking().Where(i => i.DeletedAt == null && i.Enabled).ToListAsync();
        var stats = await db.Stats.AsNoTracking().ToDictionaryAsync(s => s.InstanceId);
        var health = (await HealthEndpoints.Dto(db, of.GetRequiredService<HealthMonitor>().Current, default)).ToDictionary(h => h.InstanceId);
        var read = (await Task.WhenAll(instances.Select(i => StatsEndpoints.LibraryStats(i, arr, general, clock, default)))).ToDictionary(r => r.InstanceId);
        static int? Sum(IEnumerable<int?> counts) => counts.OfType<int>().ToList() is { Count: > 0 } known ? known.Sum() : null;
        var apps = instances.GroupBy(i => i.App).ToDictionary(g => g.Key.ToString().ToLowerInvariant(), g => new AppSummary(g.All(i => read[i.Id].Online),
            Sum(g.Select(i => read[i.Id].Counts?.Missing)), Sum(g.Select(i => read[i.Id].Counts?.Queue)),
            g.Sum(i => stats.GetValueOrDefault(i.Id)?.Hunted ?? 0), g.Sum(i => stats.GetValueOrDefault(i.Id)?.Upgraded ?? 0), g.Sum(i => health.GetValueOrDefault(i.Id)?.Issues.Count ?? 0)));
        var problems = health.Values.Sum(h => h.Issues.Count);
        // SABnzbd and Prowlarr are only in the health check
        var offline = read.Values.Count(r => !r.Online) + health.Values.Count(h => !h.Online && !read.ContainsKey(h.InstanceId));
        return new(SystemEndpoints.Version.Split('+')[0], offline == 0 && problems == 0, offline, problems, apps.Values.Sum(a => a.Missing ?? 0), apps.Values.Sum(a => a.Queue ?? 0),
            apps.Values.Sum(a => a.Hunted), apps.Values.Sum(a => a.Upgraded), apps, clock.GetUtcNow());
    }
}
