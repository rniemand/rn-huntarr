using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RnHuntarr.Data;

namespace RnHuntarr.Watch;

/// <summary>PLAY-47: listening together. As with <see cref="TogetherEndpoints"/>, a player listens to its room's events, which is also what makes it a member.</summary>
public static class ListenEndpoints
{
    public sealed record StartBody(List<ListenSong>? Songs, int Index = 0, double Position = 0, bool Paused = false);
    /// <summary>Songs with Index: the whole queue as it should be, in place of QueueVersion's. Without them: what was done with the song Key.</summary>
    public sealed record ChangeBody(Guid Member, long QueueVersion, List<ListenSong>? Songs = null, int Index = 0, string? Key = null, bool? Paused = null, double? Position = null);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(200), KeepAlive = TimeSpan.FromSeconds(15);

    public static void MapListenEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/listen-together", (ListenRooms rooms) => rooms.Open());

        app.MapPost("/api/listen-together", async (StartBody body, HuntarrDb db, ListenRooms rooms, CancellationToken ct) =>
        {
            if (await Checked(body.Songs, body.Index, body.Position, db, ct) is not { } songs) return Bad();
            return rooms.Start(songs, body.Index, body.Position, body.Paused) is { } room ? Results.Ok(room.Now())
                : Results.Json(new { error = "Too many people are listening together." }, statusCode: StatusCodes.Status429TooManyRequests);
        });

        // 409: the queue was changed meanwhile, with how it is now
        app.MapPost("/api/listen-together/{code}", async (string code, ChangeBody body, HuntarrDb db, ListenRooms rooms, CancellationToken ct) =>
        {
            if (rooms.Find(code) is not { } room || !room.Has(body.Member)) return Gone();
            if (body.Songs is not null)
            {
                if (await Checked(body.Songs, body.Index, body.Position ?? 0, db, ct) is not { } songs) return Bad();
                if (!room.Queue(body.QueueVersion, songs, body.Index, body.Position ?? 0, body.Paused)) return Results.Json(room.Now(), statusCode: StatusCodes.Status409Conflict);
                return Results.Ok(room.Now() with { Songs = null });
            }
            if (body.Position is { } p && !Valid(p)) return Bad();
            room.Change(body.Key, body.Paused, body.Position);
            return Results.Ok(room.Now(body.QueueVersion));
        });

        app.MapGet("/api/listen-together/{code}/events", async (string code, HttpContext http, ListenRooms rooms, TimeProvider clock, IHostApplicationLifetime lifetime, IOptions<JsonOptions> json) =>
        {
            if (rooms.Find(code) is not { } room) return Gone();
            if (room.Join(http.User.Identity?.Name ?? "?") is not { } member) return Results.Conflict(new { error = $"{ListenRooms.MaxMembers} players are in it, which is the most." });
            try
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
                var ct = stop.Token;
                http.Response.ContentType = "text/event-stream";
                http.Response.Headers.CacheControl = "no-cache";
                http.Response.Headers["X-Accel-Buffering"] = "no";
                var (sent, queue, at) = (0L, 0L, clock.GetUtcNow());
                while (true)
                {
                    var state = room.Now(queue);
                    if (state.Version != sent || clock.GetUtcNow() - at >= KeepAlive) // also a clock to go by, for one that drifted
                    {
                        await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(new { member, state }, json.Value.SerializerOptions)}\n\n", ct);
                        await http.Response.Body.FlushAsync(ct);
                        (sent, queue, at) = (state.Version, state.QueueVersion, clock.GetUtcNow());
                    }
                    await Task.Delay(Poll, clock, ct);
                }
            }
            catch (OperationCanceledException) { } // the player went away or the host is stopping
            finally { room.Leave(member); }
            return Results.Empty;
        });
    }

    /// <summary>What every other player will load and show: only songs of a Lidarr here, with short names. null: it isn't.</summary>
    private static async Task<List<ListenSong>?> Checked(List<ListenSong>? songs, int index, double position, HuntarrDb db, CancellationToken ct)
    {
        if (songs is not { Count: > 0 and <= ListenRooms.MaxSongs } || index < 0 || index >= songs.Count || !Valid(position)) return null;
        if (songs.Exists(s => s?.Key is not { Length: > 0 and <= 64 } || s.TrackFileId <= 0) || songs.DistinctBy(s => s.Key).Count() < songs.Count) return null;
        var instances = songs.Select(s => s.InstanceId).Distinct().ToList();
        if (await db.Instances.CountAsync(i => instances.Contains(i.Id) && i.DeletedAt == null && i.App == ArrApp.Lidarr, ct) < instances.Count) return null;
        return songs.ConvertAll(s => s with { Title = Clip(s.Title), Artist = Clip(s.Artist), Album = Clip(s.Album) });
    }

    private static string Clip(string? s) => s is { Length: > 300 } ? s[..300] : s ?? "";
    private static bool Valid(double position) => position is >= 0 and < 1_000_000; // not NaN either
    private static IResult Bad() => Results.BadRequest(new { error = $"Send from 1 to {ListenRooms.MaxSongs} songs of a Lidarr, which of them plays, and its position in seconds." });
    private static IResult Gone() => Results.NotFound(new { error = "Nobody is listening together here any more." });
}
