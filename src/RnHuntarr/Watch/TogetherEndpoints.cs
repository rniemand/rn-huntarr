using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Watch;

/// <summary>WATCH-45: watching together. A player listens to its room's events, which is also what makes it a member, and says what its viewer did.
/// Who joins still opens the title as always, so what an account may see (USERS-36) stays with that.</summary>
public static class TogetherEndpoints
{
    public sealed record StartBody(Guid InstanceId, int ItemId, double Position = 0, bool Paused = false);
    /// <summary>Member: this player's, from its events. Move: go to this title with everyone; else what is said is about this title.</summary>
    public sealed record ChangeBody(Guid Member, Guid InstanceId, int ItemId, bool? Paused = null, double? Position = null, bool? Waiting = null, bool Move = false);
    public sealed record ReactBody(Guid Member, string? What);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(200), KeepAlive = TimeSpan.FromSeconds(15);

    public static void MapTogetherEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/watch-together", (HttpContext ctx, Together rooms) => AgeLimit.Of(ctx) is null ? rooms.Open() : []);

        app.MapPost("/api/watch-together", async (StartBody body, HttpContext ctx, HuntarrDb db, WatchSessions sessions, Together rooms, CancellationToken ct) =>
        {
            if (!Valid(body.Position)) return BadPosition();
            if (await Title(ctx, db, sessions, body.InstanceId, body.ItemId, ct) is not { } title) return NotPlaying();
            return rooms.Start(title, body.Position, body.Paused) is { } room ? Results.Ok(room.Now())
                : Results.Json(new { error = "Too many people are watching together." }, statusCode: StatusCodes.Status429TooManyRequests);
        });

        app.MapPost("/api/watch-together/{code}", async (string code, ChangeBody body, HttpContext ctx, HuntarrDb db, WatchSessions sessions, Together rooms, CancellationToken ct) =>
        {
            if (rooms.Find(code) is not { } room || !room.Has(body.Member)) return Gone();
            if (body.Position is { } p && !Valid(p)) return BadPosition();
            if (body.Move)
            {
                if (await Title(ctx, db, sessions, body.InstanceId, body.ItemId, ct) is not { } title) return NotPlaying();
                room.Move(title, body.Position ?? 0);
            }
            else room.Change(body.Member, body.InstanceId, body.ItemId, body.Paused, body.Position, body.Waiting);
            return Results.Ok(room.Now());
        });

        app.MapPost("/api/watch-together/{code}/react", (string code, ReactBody body, Together rooms) =>
        {
            if (rooms.Find(code) is not { } room || !room.Has(body.Member)) return Gone();
            if (body.What is null || !Together.Kinds.Contains(body.What)) return Results.BadRequest(new { error = "Unknown reaction." });
            room.React(body.Member, body.What);
            return Results.NoContent();
        });

        app.MapGet("/api/watch-together/{code}/events", async (string code, HttpContext http, Together rooms, TimeProvider clock, IHostApplicationLifetime lifetime, IOptions<JsonOptions> json) =>
        {
            if (rooms.Find(code) is not { } room) return Gone();
            if (room.Join(http.User.Identity?.Name ?? "?") is not { } member) return Results.Conflict(new { error = $"{Together.MaxMembers} players are in it, which is the most." });
            try
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
                var ct = stop.Token;
                http.Response.ContentType = "text/event-stream";
                http.Response.Headers.CacheControl = "no-cache";
                http.Response.Headers["X-Accel-Buffering"] = "no";
                var (sent, at) = (0L, clock.GetUtcNow());
                while (true)
                {
                    var state = room.Now();
                    if (state.Version != sent || clock.GetUtcNow() - at >= KeepAlive) // also a clock to go by, for one that drifted
                    {
                        await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(new { member, state }, json.Value.SerializerOptions)}\n\n", ct);
                        await http.Response.Body.FlushAsync(ct);
                        (sent, at) = (state.Version, clock.GetUtcNow());
                    }
                    await Task.Delay(Poll, clock, ct);
                }
            }
            catch (OperationCanceledException) { } // the player went away or the host is stopping
            finally { room.Leave(member); }
            return Results.Empty;
        });
    }

    /// <summary>Only what this account is playing: opening it checked that it may, and gave its name.</summary>
    private static async Task<Together.Title?> Title(HttpContext ctx, HuntarrDb db, WatchSessions sessions, Guid instance, int item, CancellationToken ct) =>
        sessions.TitleOf(LikeEndpoints.UserId(ctx), instance, item) is { } name && await db.Instances.Where(i => i.Id == instance).Select(i => (ArrApp?)i.App).SingleOrDefaultAsync(ct) is { } app
            ? new(app.ToString().ToLowerInvariant(), instance, item, name) : null;

    private static bool Valid(double position) => position is >= 0 and < 1_000_000; // not NaN either
    private static IResult BadPosition() => Results.BadRequest(new { error = "position must be a number of seconds." });
    private static IResult NotPlaying() => Results.Conflict(new { error = "Play it first." });
    private static IResult Gone() => Results.NotFound(new { error = "Nobody is watching together here any more." });
}
