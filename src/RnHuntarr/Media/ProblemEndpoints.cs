using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Notify;
using RnHuntarr.Watch;

namespace RnHuntarr.Media;

public sealed record ProblemBody(string? Kind, string? Note = null);
public sealed record SolveBody(string? Answer);
/// <summary>PROB-02: MediaId: the movie's, or the episode's show.</summary>
public sealed record ProblemOut(long Id, string Kind, string Type, Guid InstanceId, int ItemId, int MediaId, int Season, string Title, string? Episode, string? Note, string Username, bool Mine,
    DateTimeOffset CreatedAt, DateTimeOffset? SolvedAt, string? Answer, bool Seen);

/// <summary>PROB: a user says what is wrong with a movie or an episode; an admin solves it and says so.</summary>
public static class ProblemEndpoints
{
    /// <summary>What can be wrong, with the words for a message.</summary>
    public static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string>
    {
        ["subtitles"] = "the subtitles are wrong or missing", ["sound"] = "the sound is bad", ["broken"] = "it doesn't play properly", ["wrong"] = "it is another movie or episode", ["other"] = "something else is wrong",
    };
    /// <summary>How many one account can have open.</summary>
    public const int MaxOpen = 50;
    public const int MaxText = 500;

    public static void MapProblemEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/media/{id:guid}/problems/{itemId:int}", (Guid id, int itemId, ProblemBody body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, NotifyRules notify, WebPush push, TimeProvider clock,
                CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, i) =>
            {
                if (i.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                if (body.Kind is null || !Kinds.TryGetValue(body.Kind, out var what)) return Invalid("kind", $"Use {string.Join(", ", Kinds.Keys)}.");
                if (Text(body.Note) is var note && note?.Length > MaxText) return Invalid("note", $"At most {MaxText} characters.");
                if (body.Kind == "other" && note is null) return Invalid("note", "Say what is wrong.");
                var user = LikeEndpoints.UserId(ctx);
                var open = db.ProblemReports.Where(p => p.UserId == user && p.SolvedAt == null);
                if (await open.AnyAsync(p => p.InstanceId == id && p.ItemId == itemId && p.Kind == body.Kind, ct))
                    return Results.Json(new { error = "You reported this already. It is under Problems." }, statusCode: StatusCodes.Status409Conflict);
                if (await open.CountAsync(ct) >= MaxOpen) return Results.Json(new { error = $"You have {MaxOpen} open reports already." }, statusCode: StatusCodes.Status409Conflict);

                // what it is called comes from the *arr, not from the request
                var report = new ProblemReport { UserId = user, InstanceId = id, App = i.App, ItemId = itemId, GroupId = itemId, Kind = body.Kind, Note = note, CreatedAt = clock.GetUtcNow().UtcDateTime };
                if (i.App == ArrApp.Radarr) report.Title = (await client.Get<RadarrMovieIn>($"movie/{itemId}", ct)).Title;
                else
                {
                    var e = await client.Get<SonarrEpisode>($"episode/{itemId}", ct);
                    (report.GroupId, report.Season, report.Title) = (e.SeriesId, e.SeasonNumber, (await client.Get<SonarrSeriesTitle>($"series/{e.SeriesId}", ct)).Title ?? "");
                    report.Episode = string.Join(" · ", new[] { WatchEndpoints.Code(e.SeasonNumber, e.EpisodeNumber), e.Title }.Where(t => !string.IsNullOrWhiteSpace(t)));
                }
                db.ProblemReports.Add(report);
                await db.SaveChangesAsync(ct);
                var name = await db.Users.Where(u => u.Id == user).Select(u => u.Username).SingleOrDefaultAsync(ct) ?? "Someone";
                var (title, text) = ($"Problem with {Named(report)}", $"{name} says {what}.{(note is null ? "" : $" “{note}”")}");
                notify.ProblemReported(title, text, i);
                push.SendAdmins(user, title, text, "/media/problems");
                return Results.NoContent();
            }));

        // An admin sees everyone's, a user their own. No question to an *arr: it is read every minute.
        app.MapGet("/api/media/problems", async (HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var (user, admin) = (LikeEndpoints.UserId(ctx), Auth.IsAdmin(ctx));
            return (await db.ProblemReports.AsNoTracking().Where(p => admin || p.UserId == user).Join(db.Users, p => p.UserId, u => u.Id, (p, u) => new { Report = p, u.Username })
                    .OrderByDescending(p => p.Report.CreatedAt).ToListAsync(ct))
                .ConvertAll(r => new ProblemOut(r.Report.Id, r.Report.Kind, r.Report.App == ArrApp.Radarr ? "movie" : "show", r.Report.InstanceId, r.Report.ItemId, r.Report.GroupId, r.Report.Season, r.Report.Title,
                    r.Report.Episode, r.Report.Note, r.Username, r.Report.UserId == user, MediaPlan.Utc(r.Report.CreatedAt), r.Report.SolvedAt is { } at ? MediaPlan.Utc(at) : null, r.Report.Answer, r.Report.Seen));
        });

        app.MapPost("/api/media/problems/seen", async (HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            await db.ProblemReports.Where(p => p.UserId == user && p.SolvedAt != null && !p.Seen).ExecuteUpdateAsync(u => u.SetProperty(p => p.Seen, true), ct);
            return Results.NoContent();
        });

        // Everyone who reported the same has their answer.
        app.MapPost("/api/media/problems/{problemId:long}/solve", async (long problemId, SolveBody? body, HttpContext ctx, HuntarrDb db, WebPush push, TimeProvider clock, CancellationToken ct) =>
        {
            if (Text(body?.Answer) is var answer && answer?.Length > MaxText) return Invalid("answer", $"At most {MaxText} characters.");
            if (await db.ProblemReports.AsNoTracking().SingleOrDefaultAsync(p => p.Id == problemId, ct) is not { } one)
                return Results.Json(new { error = "This report was taken back." }, statusCode: StatusCodes.Status404NotFound);
            var me = LikeEndpoints.UserId(ctx);
            foreach (var p in await db.ProblemReports.Where(p => p.InstanceId == one.InstanceId && p.ItemId == one.ItemId && p.Kind == one.Kind && p.SolvedAt == null).ToListAsync(ct))
            {
                (p.SolvedAt, p.Answer, p.Seen) = (clock.GetUtcNow().UtcDateTime, answer, p.UserId == me);
                if (p.UserId != me) push.Send(p.UserId, $"Solved: {Named(p)}", answer ?? "What you reported was looked at. Try it again.", "/media/problems");
            }
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        app.MapDelete("/api/media/problems/{problemId:long}", async (long problemId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var (user, admin) = (LikeEndpoints.UserId(ctx), Auth.IsAdmin(ctx));
            return await db.ProblemReports.Where(p => p.Id == problemId && (admin || p.UserId == user)).ExecuteDeleteAsync(ct) > 0 ? Results.NoContent() : Results.NotFound();
        });
    }

    private static string Named(ProblemReport p) => p.Episode is null ? p.Title : $"{p.Title} {p.Episode.Split(' ')[0]}";
    private static string? Text(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    private static IResult Invalid(string field, string why) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [why] });
}
