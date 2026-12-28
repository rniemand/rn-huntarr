using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;

namespace RnHuntarr.Watch;

public sealed record MomentIn(Guid InstanceId, int ItemId, double Position, string? Note);
public sealed record MomentNote(string? Note);
public sealed record MomentOut(long Id, ArrApp App, Guid InstanceId, int ItemId, int SeriesId, double Position, string Title, string Note, DateTimeOffset CreatedAt);

/// <summary>WATCH-65: moments an account keeps.</summary>
public static class MomentEndpoints
{
    public const int MaxMoments = 500, MaxNote = 200;

    public static void MapMomentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/media/moments", async (HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            return (await db.SavedMoments.AsNoTracking().Where(m => m.UserId == user).Join(db.Instances.Where(i => i.DeletedAt == null), m => m.InstanceId, i => i.Id, (m, i) => new { m, i.App })
                .OrderByDescending(x => x.m.Id).ToListAsync(ct))
                .Select(x => new MomentOut(x.m.Id, x.App, x.m.InstanceId, x.m.ItemId, x.m.SeriesId, x.m.Position, x.m.Title, x.m.Note, MediaPlan.Utc(x.m.CreatedAt))).ToList();
        });
        // Only of what this account is playing: opening it checked that it may, and gave its name.
        app.MapPost("/api/media/moments", async (MomentIn body, HttpContext ctx, HuntarrDb db, WatchSessions sessions, TimeProvider clock, CancellationToken ct) =>
        {
            var (user, note) = (LikeEndpoints.UserId(ctx), body.Note?.Trim() ?? "");
            if (body.Position is not (>= 0 and < 1_000_000) || note.Length > MaxNote)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = [$"At most {MaxNote} characters, and a place in seconds."] });
            if (sessions.TitleOf(user, body.InstanceId, body.ItemId) is not { } title) return Results.Conflict(new { error = "Play it first." });
            if (await db.SavedMoments.CountAsync(m => m.UserId == user, ct) >= MaxMoments) return Results.Conflict(new { error = $"You have {MaxMoments} saved moments, which is the most." });
            var moment = new SavedMoment { UserId = user, InstanceId = body.InstanceId, ItemId = body.ItemId, SeriesId = sessions.Items.TryGetValue((body.InstanceId, body.ItemId), out var of) ? of.Series : 0,
                Position = body.Position, Title = title, Note = note, CreatedAt = clock.GetUtcNow().UtcDateTime };
            db.SavedMoments.Add(moment);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { moment.Id });
        });
        app.MapPut("/api/media/moments/{momentId:long}", async (long momentId, MomentNote body, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var (user, note) = (LikeEndpoints.UserId(ctx), body.Note?.Trim() ?? "");
            if (note.Length > MaxNote) return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = [$"At most {MaxNote} characters."] });
            return await db.SavedMoments.Where(m => m.Id == momentId && m.UserId == user).ExecuteUpdateAsync(u => u.SetProperty(m => m.Note, note), ct) > 0 ? Results.NoContent() : Results.NotFound();
        });
        app.MapDelete("/api/media/moments/{momentId:long}", async (long momentId, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (await db.SavedMoments.AsNoTracking().SingleOrDefaultAsync(m => m.Id == momentId && m.UserId == user, ct) is not { } moment) return Results.NotFound();
            await db.SavedMoments.Where(m => m.Id == momentId && m.UserId == user).ExecuteDeleteAsync(ct);
            removed.Keep(momentId, moment, user);
            return Results.NoContent();
        });
        app.MapPost("/api/media/moments/{momentId:long}/restore", async (long momentId, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            if (removed.Take<SavedMoment>(momentId, LikeEndpoints.UserId(ctx)) is not { } moment) return Results.Json(new { error = "This moment can't be brought back any more." }, statusCode: StatusCodes.Status404NotFound);
            db.SavedMoments.Add(moment);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }
}
