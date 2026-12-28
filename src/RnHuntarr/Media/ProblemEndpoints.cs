using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Notify;
using RnHuntarr.Watch;

namespace RnHuntarr.Media;

public sealed record ProblemBody(string? Kind, string? Note = null);
public sealed record SolveBody(string? Answer);
/// <summary>PROB-02: MediaId: the movie's, or the episode's show. PROB-09: Type music: the album's, with the song as Episode and the artist as Season.</summary>
public sealed record ProblemOut(long Id, string Kind, string Type, Guid InstanceId, int ItemId, int MediaId, int Season, string Title, string? Episode, string? Note, string Username, bool Mine,
    DateTimeOffset CreatedAt, DateTimeOffset? SolvedAt, string? Answer, bool Seen, bool Replacing, List<ProblemMessageOut> Messages, bool New);
/// <summary>PROB-08: Mine: whoever asks wrote it.</summary>
public sealed record ProblemMessageOut(string Username, bool Mine, string Text, DateTimeOffset At);
public sealed record MessageBody(string? Text);
/// <summary>PROB-05: Blocked: the *arr won't take that release again; false: it doesn't know which one the file came from.</summary>
public sealed record ReplacedOut(bool Blocked);

/// <summary>PROB: a user says what is wrong with a movie or an episode; an admin solves it and says so.</summary>
public static class ProblemEndpoints
{
    /// <summary>What can be wrong, with the words for a message.</summary>
    public static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string>
    {
        ["subtitles"] = "the subtitles are wrong or missing", ["sound"] = "the sound is bad", ["broken"] = "it doesn't play properly", ["wrong"] = "it is another movie or episode", ["other"] = "something else is wrong",
    };
        private static string? What(string kind, bool music) => !Kinds.TryGetValue(kind, out var what) || (music && kind == "subtitles") ? null : music && kind == "wrong" ? "it is another song or album" : what;
    /// <summary>How many one account can have open.</summary>
    public const int MaxOpen = 50;
    public const int MaxText = 500;
    /// <summary>PROB-08: how many messages one report can have.</summary>
    public const int MaxMessages = 200;

    public static void MapProblemEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/media/{id:guid}/problems/{itemId:int}", (Guid id, int itemId, bool? album, ProblemBody body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, NotifyRules notify, WebPush push, TimeProvider clock,
                CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, i) =>
            {
                var music = i.App == ArrApp.Lidarr;
                if (itemId <= 0 || (album == true && !music)) return Results.NotFound();
                if (body.Kind is null || What(body.Kind, music) is not { } what) return Invalid("kind", $"Use {string.Join(", ", Kinds.Keys.Where(k => What(k, music) is not null))}.");
                if (Text(body.Note) is var note && note?.Length > MaxText) return Invalid("note", $"At most {MaxText} characters.");
                if (body.Kind == "other" && note is null) return Invalid("note", "Say what is wrong.");
                var user = LikeEndpoints.UserId(ctx);
                var item = album == true ? -itemId : itemId;
                var open = db.ProblemReports.Where(p => p.UserId == user && p.SolvedAt == null);
                if (await open.AnyAsync(p => p.InstanceId == id && p.ItemId == item && p.Kind == body.Kind, ct))
                    return Results.Json(new { error = "You reported this already. It is under Problems." }, statusCode: StatusCodes.Status409Conflict);
                if (await open.CountAsync(ct) >= MaxOpen) return Results.Json(new { error = $"You have {MaxOpen} open reports already." }, statusCode: StatusCodes.Status409Conflict);

                // what it is called comes from the *arr, not from the request
                var report = new ProblemReport { UserId = user, InstanceId = id, App = i.App, ItemId = item, GroupId = itemId, Kind = body.Kind, Note = note, CreatedAt = clock.GetUtcNow().UtcDateTime };
                if (i.App == ArrApp.Radarr) report.Title = (await client.Get<RadarrMovieIn>($"movie/{itemId}", ct)).Title;
                else if (music) // PROB-09
                {
                    if (album != true)
                    {
                        var track = await client.Get<LidarrTrack>($"track/{itemId}", ct);
                        (report.GroupId, report.Episode) = (track.AlbumId, track.Title ?? "A song");
                    }
                    var of = await client.Get<LidarrAlbumOf>($"album/{report.GroupId}", ct);
                    (report.Title, report.Season) = (of.Artist is { } by ? $"{of.Title} by {by.ArtistName}" : of.Title, of.Artist?.Id ?? 0);
                }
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
                push.SendAdmins(PushKinds.NewProblems, user, title, text, "/media/problems");
                return Results.NoContent();
            }));

        // An admin sees everyone's, a user their own. No question to an *arr: it is read every minute.
        app.MapGet("/api/media/problems", async (HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var (user, admin) = (LikeEndpoints.UserId(ctx), Auth.IsAdmin(ctx));
            var messages = (await db.ProblemMessages.AsNoTracking().Where(m => db.ProblemReports.Any(p => p.Id == m.ReportId && (admin || p.UserId == user))).Join(db.Users, m => m.UserId, u => u.Id, (m, u) => new { Message = m, u.Username })
                .OrderBy(m => m.Message.Id).ToListAsync(ct)).ToLookup(m => m.Message.ReportId, m => new ProblemMessageOut(m.Username, m.Message.UserId == user, m.Message.Text, MediaPlan.Utc(m.Message.CreatedAt)));
            return (await db.ProblemReports.AsNoTracking().Where(p => admin || p.UserId == user).Join(db.Users, p => p.UserId, u => u.Id, (p, u) => new { Report = p, u.Username })
                    .OrderByDescending(p => p.Report.CreatedAt).ToListAsync(ct))
                .ConvertAll(r => new ProblemOut(r.Report.Id, r.Report.Kind, r.Report.App switch { ArrApp.Radarr => "movie", ArrApp.Lidarr => "music", _ => "show" }, r.Report.InstanceId, r.Report.ItemId, r.Report.GroupId, r.Report.Season, r.Report.Title,
                    r.Report.Episode, r.Report.Note, r.Username, r.Report.UserId == user, MediaPlan.Utc(r.Report.CreatedAt), r.Report.SolvedAt is { } at ? MediaPlan.Utc(at) : null, r.Report.Answer, r.Report.Seen, r.Report.SolvedAt is null && r.Report.ReplacingSince is not null,
                    [.. messages[r.Report.Id]], r.Report.NewForUser && r.Report.UserId == user || r.Report.NewForAdmins && admin));
        });

        app.MapPost("/api/media/problems/seen", async (HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            await db.ProblemReports.Where(p => p.UserId == user && p.SolvedAt != null && !p.Seen).ExecuteUpdateAsync(u => u.SetProperty(p => p.Seen, true), ct);
            await db.ProblemReports.Where(p => p.UserId == user && p.NewForUser).ExecuteUpdateAsync(u => u.SetProperty(p => p.NewForUser, false), ct);
            if (Auth.IsAdmin(ctx)) await db.ProblemReports.Where(p => p.NewForAdmins).ExecuteUpdateAsync(u => u.SetProperty(p => p.NewForAdmins, false), ct);
            return Results.NoContent();
        });

        // PROB-08: between whoever reported it and the admins, without solving it.
        app.MapPost("/api/media/problems/{problemId:long}/messages", async (long problemId, MessageBody? body, HttpContext ctx, HuntarrDb db, WebPush push, TimeProvider clock, CancellationToken ct) =>
        {
            if (Text(body?.Text) is not { } text) return Invalid("text", "Write something.");
            if (text.Length > MaxText) return Invalid("text", $"At most {MaxText} characters.");
            var (user, admin) = (LikeEndpoints.UserId(ctx), Auth.IsAdmin(ctx));
            if (await db.ProblemReports.SingleOrDefaultAsync(p => p.Id == problemId && (admin || p.UserId == user), ct) is not { } report)
                return Results.Json(new { error = "This report was taken back." }, statusCode: StatusCodes.Status404NotFound);
            if (report.SolvedAt is not null) return Results.Json(new { error = "This is solved. Report it again if it isn't." }, statusCode: StatusCodes.Status409Conflict);
            if (await db.ProblemMessages.CountAsync(m => m.ReportId == problemId, ct) >= MaxMessages) return Results.Json(new { error = $"This report has {MaxMessages} messages, which is the most." }, statusCode: StatusCodes.Status409Conflict);
            db.ProblemMessages.Add(new() { ReportId = problemId, UserId = user, Text = text, CreatedAt = clock.GetUtcNow().UtcDateTime });
            var own = report.UserId == user;
            if (own) report.NewForAdmins = true;
            else report.NewForUser = true;
            await db.SaveChangesAsync(ct);
            var name = await db.Users.Where(u => u.Id == user).Select(u => u.Username).SingleOrDefaultAsync(ct) ?? "Someone";
            if (own) push.SendAdmins(PushKinds.NewProblems, user, $"{name} about {Named(report)}", text, "/media/problems");
            else push.Send(PushKinds.Problems, report.UserId, $"{name} about {Named(report)}", text, "/media/problems");
            return Results.NoContent();
        });

        // Everyone who reported the same has their answer.
        app.MapPost("/api/media/problems/{problemId:long}/solve", async (long problemId, SolveBody? body, HttpContext ctx, HuntarrDb db, WebPush push, TimeProvider clock, CancellationToken ct) =>
        {
            if (Text(body?.Answer) is var answer && answer?.Length > MaxText) return Invalid("answer", $"At most {MaxText} characters.");
            if (await db.ProblemReports.AsNoTracking().SingleOrDefaultAsync(p => p.Id == problemId, ct) is not { } one)
                return Results.Json(new { error = "This report was taken back." }, statusCode: StatusCodes.Status404NotFound);
            var me = LikeEndpoints.UserId(ctx);
            await Solve(db, push, clock, await db.ProblemReports.Where(p => p.InstanceId == one.InstanceId && p.ItemId == one.ItemId && p.Kind == one.Kind && p.SolvedAt == null).ToListAsync(ct), answer, me, ct);
            return Results.NoContent();
        });

        // PROB-05: deletes the file, blocks the release it came from and searches for another. Every report about the title closes once there is one.
        app.MapPost("/api/media/problems/{problemId:long}/replace", async (long problemId, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (await db.ProblemReports.AsNoTracking().SingleOrDefaultAsync(p => p.Id == problemId && p.SolvedAt == null && p.App != ArrApp.Lidarr, ct) is not { } one)
                return Results.Json(new { error = "This report was solved or taken back." }, statusCode: StatusCodes.Status404NotFound);
            return await LibraryEndpoints.With(one.App, one.InstanceId, db, arr, ct, async (client, _) =>
            {
                var movie = one.App == ArrApp.Radarr;
                var blocked = false;
                List<int> items = [one.ItemId];
                var file = movie ? (await client.Get<RadarrMovieIn>($"movie/{one.ItemId}", ct)).MovieFile?.Id ?? 0
                    : await client.Get<SonarrEpisode>($"episode/{one.ItemId}", ct) is { HasFile: true } e ? e.EpisodeFileId : 0;
                if (file > 0) // else it was deleted by hand, or the search didn't start the last time
                {
                    if (!movie) items = [.. (await client.Get<List<SonarrEpisode>>($"episode?episodeFileId={file}", ct)).Select(x => x.Id).Append(one.ItemId).Distinct()]; // a file can hold two
                    var grab = await Grab(client, one, ct);
                    try { await client.Delete($"{(movie ? "moviefile" : "episodefile")}/{file}", ct); }
                    finally { await (movie ? LibraryEndpoints.MovieChanged(cache, one.InstanceId, one.ItemId) : LibraryEndpoints.SeriesChanged(cache, one.InstanceId, one.GroupId, episodes: true)); }
                    if (grab is { } release)
                        try
                        {
                            await client.Post($"history/failed/{release}", new { }, ct);
                            blocked = true;
                        }
                        catch (Exception x) when (!ct.IsCancellationRequested) // the file is gone: a search is worth more than an error
                        {
                            logs.CreateLogger("RnHuntarr.Problems").LogWarning("Couldn't block the release of {Title}: {Error}", Named(one), ArrErrors.Describe(x, one.App));
                        }
                }
                await client.PostCommand(movie ? new { name = "MoviesSearch", movieIds = items } : new { name = "EpisodeSearch", episodeIds = items }, ct);
                var now = clock.GetUtcNow().UtcDateTime;
                await db.ProblemReports.Where(p => p.InstanceId == one.InstanceId && items.Contains(p.ItemId) && p.SolvedAt == null).ExecuteUpdateAsync(u => u.SetProperty(p => p.ReplacingSince, now), CancellationToken.None);
                return Results.Ok(new ReplacedOut(blocked));
            });
        });

        app.MapDelete("/api/media/problems/{problemId:long}", async (long problemId, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            var (user, admin) = (LikeEndpoints.UserId(ctx), Auth.IsAdmin(ctx));
            var one = db.ProblemReports.Where(p => p.Id == problemId && (admin || p.UserId == user));
            if (await one.AsNoTracking().SingleOrDefaultAsync(ct) is not { } row) return Results.NotFound();
            var messages = await db.ProblemMessages.AsNoTracking().Where(m => m.ReportId == problemId).ToListAsync(ct);
            if (await one.ExecuteDeleteAsync(ct) == 0) return Results.NotFound();
            await db.ProblemMessages.Where(m => m.ReportId == problemId).ExecuteDeleteAsync(CancellationToken.None);
            removed.Keep(problemId, new Removed(row, messages), user);
            return Results.NoContent();
        });

        // PROB-06: Undo, for whoever removed it. As it was, so nobody is told again.
        app.MapPost("/api/media/problems/{problemId:long}/restore", async (long problemId, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            if (removed.Take<Removed>(problemId, LikeEndpoints.UserId(ctx)) is not var (row, messages) || !await db.Users.AnyAsync(u => u.Id == row.UserId, ct))
                return Results.Json(new { error = "This report can't be brought back any more." }, statusCode: StatusCodes.Status404NotFound);
            if (row.SolvedAt is null && await db.ProblemReports.AnyAsync(p => p.UserId == row.UserId && p.InstanceId == row.InstanceId && p.ItemId == row.ItemId && p.Kind == row.Kind && p.SolvedAt == null, ct))
                return Results.Json(new { error = "The same was reported again meanwhile." }, statusCode: StatusCodes.Status409Conflict);
            db.ProblemReports.Add(row);
            var there = await db.Users.Select(u => u.Id).ToListAsync(ct);
            db.ProblemMessages.AddRange(messages.Where(m => there.Contains(m.UserId)));
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    /// <summary>PROB-04: answers these reports; whoever solves them needs no message.</summary>
    internal static async Task Solve(HuntarrDb db, WebPush push, TimeProvider clock, List<ProblemReport> reports, string? answer, int? me, CancellationToken ct)
    {
        foreach (var p in reports)
        {
            (p.SolvedAt, p.Answer, p.Seen, p.NewForAdmins) = (clock.GetUtcNow().UtcDateTime, answer, p.UserId == me, false);
            if (p.UserId != me) push.Send(PushKinds.Problems, p.UserId, $"Solved: {Named(p)}", answer ?? "What you reported was looked at. Try it again.", "/media/problems");
        }
        await db.SaveChangesAsync(ct);
    }

    private sealed record Removed(ProblemReport Report, List<ProblemMessage> Messages);
    private sealed record GrabEvent(int Id, string? EventType, DateTimeOffset Date, string? DownloadId, int EpisodeId = 0);
    /// <summary>The *arr's note of when it grabbed the release the title's file came from; null when it was imported by hand.</summary>
    private static async Task<int?> Grab(ArrClient client, ProblemReport p, CancellationToken ct)
    {
        try
        {
            var events = await client.Get<List<GrabEvent>>(p.App == ArrApp.Radarr ? $"history/movie?movieId={p.ItemId}" : $"history/series?seriesId={p.GroupId}&seasonNumber={p.Season}", ct);
            events = [.. events.Where(e => p.App == ArrApp.Radarr || e.EpisodeId == p.ItemId).OrderByDescending(e => e.Date)];
            return events.Find(e => e.EventType == "downloadFolderImported")?.DownloadId is { Length: > 0 } download
                ? events.Find(e => e.EventType == "grabbed" && string.Equals(e.DownloadId, download, StringComparison.OrdinalIgnoreCase))?.Id : null;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    private static string Named(ProblemReport p) => p.Episode is null ? p.Title : p.App == ArrApp.Lidarr ? $"{p.Episode} on {p.Title}" : $"{p.Title} {p.Episode.Split(' ')[0]}";
    private static string? Text(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    private static IResult Invalid(string field, string why) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [why] });
}
