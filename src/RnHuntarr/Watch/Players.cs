using System.Collections.Concurrent;
using System.Text.Json;
using RnHuntarr.Arr;

namespace RnHuntarr.Watch;

/// <summary>PLAY-49: what a player says of itself. Kind: video or music.</summary>
public sealed record PlayerBody(string? Kind, string? Title, string? Detail, double Position, double Duration, bool Paused);
/// <summary>Wanted: another device of the account takes over: hand over what plays, and stop.</summary>
public sealed record PlayerHeard(bool Wanted);
public sealed record PlayerOut(Guid Id, string Device, string Kind, string Title, string? Detail, double Position, double Duration, bool Paused);

/// <summary>PLAY-49: what each account plays in its browsers, so another one of them can go on with it. In memory, and only for the account itself.</summary>
public sealed class Players(TimeProvider clock)
{
    public const int Most = 20, MaxGiven = 4 * 1024 * 1024, MaxText = 300;
    /// <summary>A player says something every 4 seconds; one that is silent for longer couldn't hand over anything.</summary>
    public static readonly TimeSpan Silent = TimeSpan.FromSeconds(20), Wait = TimeSpan.FromSeconds(10);

    private sealed record Entry(PlayerOut Player, DateTimeOffset At);
    private readonly ConcurrentDictionary<(int User, Guid Id), Entry> _players = new();
    private readonly ConcurrentDictionary<(int User, Guid Id), TaskCompletionSource<JsonElement>> _wanted = new();

    /// <summary>null: too many.</summary>
    public PlayerHeard? Hear(int user, PlayerOut player)
    {
        var now = clock.GetUtcNow();
        foreach (var (key, old) in _players) if (now - old.At > Silent) _players.TryRemove(key, out _);
        if (!_players.ContainsKey((user, player.Id)) && _players.Keys.Count(k => k.User == user) >= Most) return null;
        _players[(user, player.Id)] = new(player, now);
        return new(_wanted.ContainsKey((user, player.Id)));
    }

    public void Gone(int user, Guid id) => _players.TryRemove((user, id), out _);

    public List<PlayerOut> Of(int user) => [.. _players.Where(p => p.Key.User == user && clock.GetUtcNow() - p.Value.At <= Silent).OrderBy(p => p.Value.Player.Paused).ThenByDescending(p => p.Value.At).Select(p => p.Value.Player)];

    /// <summary>Asks the player for what it plays; null: it isn't there, or doesn't answer.</summary>
    public async Task<JsonElement?> Take(int user, Guid id, CancellationToken ct)
    {
        if (!Of(user).Exists(p => p.Id == id)) return null;
        var asked = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_wanted.TryAdd((user, id), asked)) return null; // a third device was first
        try { return await asked.Task.WaitAsync(Wait, clock, ct); }
        catch (TimeoutException) { return null; }
        finally { _wanted.TryRemove((user, id), out _); }
    }

    /// <summary>False: nobody waits for it any more, so the player goes on.</summary>
    public bool Give(int user, Guid id, JsonElement what)
    {
        if (!_wanted.TryGetValue((user, id), out var asked) || !asked.TrySetResult(what)) return false;
        Gone(user, id);
        return true;
    }

    public static void MapPlayerEndpoints(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/players", (HttpContext ctx, Players players) => players.Of(LikeEndpoints.UserId(ctx)));
        app.MapPut("/api/players/{playerId:guid}", (Guid playerId, PlayerBody body, HttpContext ctx, Players players) =>
        {
            if (body.Kind is not ("video" or "music") || body.Title is not { Length: > 0 and <= MaxText } || body.Detail?.Length > MaxText || !double.IsFinite(body.Position) || !double.IsFinite(body.Duration))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["title"] = ["What plays, and where in it."] });
            return players.Hear(LikeEndpoints.UserId(ctx), new(playerId, Auth.Device(ctx.Request.Headers.UserAgent.ToString()), body.Kind, body.Title, body.Detail, body.Position, body.Duration, body.Paused)) is { } heard
                ? Results.Ok(heard) : Error(StatusCodes.Status429TooManyRequests, "Too many players are open.");
        });
        app.MapDelete("/api/players/{playerId:guid}", (Guid playerId, HttpContext ctx, Players players) =>
        {
            players.Gone(LikeEndpoints.UserId(ctx), playerId);
            return Results.NoContent();
        });
        app.MapPost("/api/players/{playerId:guid}/take", async (Guid playerId, HttpContext ctx, Players players, CancellationToken ct) =>
            await players.Take(LikeEndpoints.UserId(ctx), playerId, ct) is { } what ? Results.Ok(what) : Error(StatusCodes.Status409Conflict, "That device doesn't answer, so it plays on there."));
        // What it holds is the player's own business: only the same account gets it back.
        app.MapPost("/api/players/{playerId:guid}/give", (Guid playerId, JsonElement body, HttpContext ctx, Players players) =>
            players.Give(LikeEndpoints.UserId(ctx), playerId, body) ? Results.NoContent() : Error(StatusCodes.Status409Conflict, "Nobody waits for it any more."))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxGiven));
    }

    private static IResult Error(int status, string error) => Results.Json(new { error }, statusCode: status);
}
