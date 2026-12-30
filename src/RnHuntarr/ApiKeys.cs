using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr;

public sealed record ApiKeyDto(int Id, string Name, bool CanControl, DateTime CreatedAt, DateTime? LastUsedAt);
public sealed record NewApiKey(string? Name, bool CanControl = false);
public sealed record MadeApiKey(string Key, ApiKeyDto Made);

/// <summary>AUTH-17: keys for scripts, sent in the X-Api-Key header. A request with one is that key's and nobody else's: a session or a bypass doesn't count.</summary>
public sealed class ApiKeys : IDisposable
{
    public const string Header = Engine.SummaryEndpoints.Header;
    public const int Most = 20, WrongPerMinute = 30;
    private const string I = "/api/instances/{id}";

    /// <summary>What every key may call. Nothing with settings, accounts, backups or logs belongs here.</summary>
    public static readonly IReadOnlySet<string> Reads = new HashSet<string>
    {
        "GET /api/openapi.json", "GET /api/summary", "GET /api/status", "GET /api/health", "GET /api/stats", "GET /api/library-stats", "GET /api/hourly-caps", "GET /api/state/summary",
        "GET /api/history", "GET /api/history/export", "GET /api/system/info", "GET /api/system/new-version", "GET /api/system/load",
        $"GET {I}/arr-queue", $"GET {I}/calendar", "GET /api/encoding/queue", "GET /api/sabnzbd/progress", "GET /api/sabnzbd/daily-limit",
    };

    /// <summary>What a key that may control hunting can call besides.</summary>
    public static readonly IReadOnlySet<string> Controls = new HashSet<string>
    {
        "POST /api/run-now/{app}", "POST /api/run-now/instance/{id}", $"POST {I}/pause", $"POST {I}/resume", "POST /api/hunting/pause", "POST /api/hunting/resume",
    };

    private readonly PartitionedRateLimiter<string> _wrong = PartitionedRateLimiter.Create<string, string>(address =>
        RateLimitPartition.GetFixedWindowLimiter(address, _ => new FixedWindowRateLimiterOptions { PermitLimit = WrongPerMinute, Window = TimeSpan.FromMinutes(1) }));
    public void Dispose() => _wrong.Dispose();

    /// <summary>The key this request came with; null without one.</summary>
    public static ApiKey? Of(HttpContext ctx) => ctx.Items[typeof(ApiKey)] as ApiKey;

    public static bool Allows(ApiKey key, string name) => Reads.Contains(name) || key.CanControl && Controls.Contains(name);

    /// <summary>Lets a request with a key in as that key. False: it was answered here, as the key is wrong or may not do this.</summary>
    public async Task<bool> LetIn(HttpContext ctx, HuntarrDb db)
    {
        if (!ctx.Request.Headers.TryGetValue(Header, out var sent) || !ctx.Request.Path.StartsWithSegments("/api")) return true;
        var from = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        using (var free = _wrong.AttemptAcquire(from, 0))
            if (!free.IsAcquired)
            {
                if (free.TryGetMetadata(MetadataName.RetryAfter, out var wait)) ctx.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests; // API-01 gives it words
                return false;
            }
        var hash = Hash(sent.ToString());
        if (await db.ApiKeys.AsNoTracking().SingleOrDefaultAsync(k => k.KeyHash == hash && (k.UserId == null || db.Users.Any(u => u.Id == k.UserId && u.Role == UserRole.Admin))) is not { } key)
        {
            if (ctx.Request.Path == "/api/summary") return true; // SUM-01: it has a key of its own
            _wrong.AttemptAcquire(from).Dispose();
            await Refuse(ctx, StatusCodes.Status401Unauthorized, "This API key isn't valid. It may have been removed.");
            return false;
        }
        ctx.Items.Remove(typeof(User));
        ctx.Items[typeof(ApiKey)] = key;
        ctx.User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "api-key")], "api-key"));
        if (!UserAccess.Allows(ctx)) // here, as some addresses need no sign-in and so aren't asked about later
        {
            await Refuse(ctx, StatusCodes.Status403Forbidden, "This API key can't do this.");
            return false;
        }
        var now = ctx.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        try
        {
            if (key.LastUsedAt is not { } last || now - last >= Auth.SeenEvery)
                await db.ApiKeys.Where(k => k.Id == key.Id).ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAt, now));
        }
        catch (System.Data.Common.DbException) { } // the database is busy: the next request writes it
        return true;
    }

    private static Task Refuse(HttpContext ctx, int status, string error)
    {
        ctx.Response.StatusCode = status;
        return ctx.Response.WriteAsJsonAsync(new { error });
    }

    private static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    private static DateTime Utc(DateTime at) => DateTime.SpecifyKind(at, DateTimeKind.Utc);
    private static ApiKeyDto Dto(ApiKey k) => new(k.Id, k.Name, k.CanControl, Utc(k.CreatedAt), k.LastUsedAt is { } last ? Utc(last) : null);

    /// <summary>For admins (<see cref="UserAccess"/>), and never with a key.</summary>
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/keys", async (HuntarrDb db, CancellationToken ct) => (await db.ApiKeys.AsNoTracking().OrderBy(k => k.Id).ToListAsync(ct)).Select(Dto));

        app.MapPost("/api/keys", async (NewApiKey body, HttpContext ctx, HuntarrDb db, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
        {
            var name = body.Name?.Trim() ?? "";
            if (name.Length is 0 or > 50 || name.Any(char.IsControl)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["A name of 1 to 50 characters."] });
            if (await db.ApiKeys.CountAsync(ct) >= Most) return Results.Conflict(new { error = $"There are {Most} keys already. Remove one first." });
            var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            var made = new ApiKey { UserId = Auth.Account(ctx)?.Id, Name = name, KeyHash = Hash(key), CanControl = body.CanControl, CreatedAt = clock.GetUtcNow().UtcDateTime };
            db.ApiKeys.Add(made);
            await db.SaveChangesAsync(ct);
            logs.CreateLogger("RnHuntarr.Auth").LogInformation("API key {Name} made, to {Scope}", name, made.CanControl ? "read and control hunting" : "read");
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new MadeApiKey(key, Dto(made)));
        });

        app.MapDelete("/api/keys/{keyId:int}", async (int keyId, HuntarrDb db, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (await db.ApiKeys.Where(k => k.Id == keyId).ExecuteDeleteAsync(ct) == 0) return Results.NotFound(new { error = "This key is gone already." });
            logs.CreateLogger("RnHuntarr.Auth").LogInformation("API key {Id} removed", keyId);
            return Results.NoContent();
        });
    }
}
