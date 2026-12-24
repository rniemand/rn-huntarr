using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Notify;

namespace RnHuntarr.Media;

/// <summary>REQ-02: Key: TMDB's or TVDB's id; Here: it is in the library already; Requested: this user asked for it.</summary>
public sealed record RequestHit(int Key, string Title, int? Year, string? Overview, string? Poster, bool Here, bool Requested);
public sealed record RequestHits(Guid InstanceId, List<RequestHit> Results);
public sealed record RequestBody(Guid InstanceId, int Key);
/// <summary>REQ-03: Kind: movie or show; ItemId: the *arr's, once it is in the library; Ready: something of it is downloaded.</summary>
public sealed record RequestOut(long Id, string Kind, Guid InstanceId, int Key, string Title, int Year, string? Poster, string Username, DateTimeOffset CreatedAt, bool? Approved, int? ItemId, bool Ready, string? Reason = null);
public sealed record DeclineBody(string? Reason);

/// <summary>REQ: users ask for a movie or show; an admin has it added, or declines.</summary>
public static class RequestEndpoints
{
    /// <summary>How many one account can have waiting.</summary>
    public const int MaxWaiting = 50;
    public const int MaxReason = 300;

    public static void MapRequestEndpoints(this IEndpointRouteBuilder app)
    {
        // shortcut: asks the app's primary instance only, let the user or the admin pick one when somebody has a second for 4K.
        app.MapGet("/api/media/requests/search", async (string? kind, string? term, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
        {
            term = term?.Trim();
            if (kind is not ("movie" or "show")) return Invalid("kind", "Use movie or show.");
            if (term is not { Length: > 0 and <= 200 }) return Invalid("term", "Enter a name of up to 200 characters.");
            var which = kind == "movie" ? ArrApp.Radarr : ArrApp.Sonarr;
            var found = await db.Instances.AsNoTracking().Where(i => i.App == which && i.DeletedAt == null && i.Enabled).OrderByDescending(i => i.Primary).ThenBy(i => i.Name).Select(i => (Guid?)i.Id).FirstOrDefaultAsync(ct);
            if (found is not { } id) return Error(StatusCodes.Status404NotFound, $"There is no {which} to ask.");
            return await LibraryEndpoints.With(which, id, db, arr, ct, async (client, instance) =>
            {
                var results = await client.Get<List<LookupIn>>($"{(kind == "movie" ? "movie" : "series")}/lookup?term={Uri.EscapeDataString(term)}", ct);
                var user = LikeEndpoints.UserId(ctx);
                var asked = (await db.MediaRequests.Where(r => r.UserId == user && r.InstanceId == id && r.Approved != false).Select(r => r.Key).ToListAsync(ct)).ToHashSet();
                return Results.Ok(new RequestHits(id, [.. results.Select(r => (Hit: r, Result: LookupResult.From(r, instance))).Where(r => r.Result is not null && AgeLimit.Allows(AgeLimit.Of(ctx), r.Hit.Certification))
                    .DistinctBy(r => r.Result!.Key).Take(30).Select(r => (r.Hit, r.Result!, Key: int.Parse(r.Result!.Key)))
                    .Select(r => new RequestHit(r.Key, r.Item2.Title, r.Item2.Year, r.Item2.Overview, r.Item2.Poster, r.Hit.Id > 0, asked.Contains(r.Key)))]));
            });
        });

        app.MapPost("/api/media/requests", (RequestBody body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, NotifyRules notify, TimeProvider clock, CancellationToken ct) =>
            LibraryEndpoints.With(null, body.InstanceId, db, arr, ct, async (client, instance) =>
            {
                if (instance.App is not (ArrApp.Radarr or ArrApp.Sonarr) || !instance.Enabled || body.Key <= 0) return Results.NotFound();
                var user = LikeEndpoints.UserId(ctx);
                var mine = await db.MediaRequests.SingleOrDefaultAsync(r => r.UserId == user && r.InstanceId == body.InstanceId && r.Key == body.Key, ct);
                if (mine is { Approved: not false }) return Results.NoContent();
                if (await db.MediaRequests.CountAsync(r => r.UserId == user && r.Approved == null, ct) >= MaxWaiting)
                    return Error(StatusCodes.Status409Conflict, $"You have {MaxWaiting} requests waiting already.");
                // its name comes from the *arr, not from the request
                var (known, title, year, rating) = await LookUp(client, instance.App, body.Key, ct);
                if (title is null || !AgeLimit.Allows(AgeLimit.Of(ctx), rating)) return Error(StatusCodes.Status404NotFound, $"{instance.App} doesn't know this one.");
                if (known) return Error(StatusCodes.Status409Conflict, $"{title} is in the library already.");
                if (mine is null) db.MediaRequests.Add(mine = new() { UserId = user, InstanceId = body.InstanceId, App = instance.App, Key = body.Key });
                (mine.Title, mine.Year, mine.CreatedAt, mine.Approved, mine.Reason) = (title, year, clock.GetUtcNow().UtcDateTime, null, null); // a declined one can be asked for again
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException) when (db.MediaRequests.AsNoTracking().Any(r => r.UserId == user && r.InstanceId == body.InstanceId && r.Key == body.Key)) { return Results.NoContent(); } // pressed twice
                notify.MediaRequested(await db.Users.Where(u => u.Id == user).Select(u => u.Username).SingleOrDefaultAsync(ct) ?? "Someone", year > 0 ? $"{title} ({year})" : title, instance);
                return Results.NoContent();
            }));

        // An admin sees everyone's, a user their own.
        app.MapGet("/api/media/requests", async (HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var (user, admin) = (LikeEndpoints.UserId(ctx), Auth.IsAdmin(ctx));
            var rows = await db.MediaRequests.AsNoTracking().Where(r => admin || r.UserId == user)
                .Join(db.Users, r => r.UserId, u => u.Id, (r, u) => new { Request = r, u.Username }).OrderByDescending(r => r.Request.CreatedAt).ToListAsync(ct);
            if (rows.Count == 0) return [];
            var asked = rows.Select(r => r.Request.InstanceId).ToHashSet();
            var read = await MediaEndpoints.Every<Dictionary<int, (int Id, bool Ready, string? Poster)>>(db, arr, ct, async (i, _, client) =>
            {
                if (!asked.Contains(i.Id)) return ([], []);
                if (i.App == ArrApp.Radarr)
                    return ([], (await MediaEndpoints.Films(ctx, cache, i, client, false, ct)).Value.Where(m => m.TmdbId > 0).DistinctBy(m => m.TmdbId)
                        .ToDictionary(m => m.TmdbId, m => (m.Id, m.HasFile, SearchIndex.Cover(i.Id, m.Images, "poster"))));
                return ([], (await MediaEndpoints.Series(ctx, cache, i, client, false, ct)).Value.Where(s => s.TvdbId > 0).DistinctBy(s => s.TvdbId)
                    .ToDictionary(s => s.TvdbId, s => (s.Id, s.Statistics?.EpisodeFileCount > 0, SearchIndex.Cover(i.Id, s.Images, "poster"))));
            });
            var here = read.Where(r => r.Value is not null).ToDictionary(r => r.Instance.Id, r => r.Value!);
            return rows.Select(r =>
            {
                var (q, known) = (r.Request, here.GetValueOrDefault(r.Request.InstanceId)?.TryGetValue(r.Request.Key, out var k) == true ? k : ((int Id, bool Ready, string? Poster)?)null);
                return new RequestOut(q.Id, q.App == ArrApp.Radarr ? "movie" : "show", q.InstanceId, q.Key, q.Title, q.Year, known?.Poster, r.Username, MediaPlan.Utc(q.CreatedAt), q.Approved, known?.Id, known?.Ready ?? false, q.Approved == false ? q.Reason : null);
            }).ToList();
        });

        // Taken back; an admin can clear anyone's.
        app.MapDelete("/api/media/requests/{requestId:long}", async (long requestId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var (user, admin) = (LikeEndpoints.UserId(ctx), Auth.IsAdmin(ctx));
            return await db.MediaRequests.Where(r => r.Id == requestId && (admin || r.UserId == user)).ExecuteDeleteAsync(ct) > 0 ? Results.NoContent() : Results.NotFound();
        });

        // REQ-04: adds it as Discover does (DISC-02, FIND-02). Everyone who asked for it has their answer.
        app.MapPost("/api/media/requests/{requestId:long}/approve", async (long requestId, DiscoverAdd body, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            if (await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, ct) is not { } request) return Error(StatusCodes.Status404NotFound, "This request was taken back.");
            return await LibraryEndpoints.With(request.App, request.InstanceId, db, arr, ct, async (client, _) =>
            {
                if (!(await LookUp(client, request.App, request.Key, ct)).Known) // else it was added by hand
                {
                    if (body.QualityProfileId is not > 0) return Invalid("quality_profile_id", "Required.");
                    var added = request.App == ArrApp.Radarr ? await LibraryEndpoints.AddMovie(client, request.InstanceId, body, cache, request.Key, ct)
                        : await LibraryEndpoints.AddShow(client, request.InstanceId, body, cache, () => LibraryEndpoints.LookUpTvdbShow(client, request.Key, ct), ct);
                    if (added is not Microsoft.AspNetCore.Http.HttpResults.NoContent) return added;
                }
                await Answer(db, request, true);
                return Results.NoContent();
            });
        });

        app.MapPost("/api/media/requests/{requestId:long}/decline", async (long requestId, DeclineBody? body, HuntarrDb db, CancellationToken ct) =>
        {
            var reason = body?.Reason?.Trim();
            if (reason?.Length > MaxReason) return Invalid("reason", $"At most {MaxReason} characters.");
            if (await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, ct) is not { } request) return Error(StatusCodes.Status404NotFound, "This request was taken back.");
            await Answer(db, request, false, string.IsNullOrEmpty(reason) ? null : reason);
            return Results.NoContent();
        });
    }

    // no request token: once it is added, the answer is kept
    private static Task Answer(HuntarrDb db, MediaRequest request, bool approved, string? reason = null) =>
        db.MediaRequests.Where(r => r.InstanceId == request.InstanceId && r.Key == request.Key && r.Approved == null || r.Id == request.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Approved, approved).SetProperty(r => r.Reason, reason));

    /// <summary>Known: the *arr has it. Title null: there is no such movie or show.</summary>
    private static async Task<(bool Known, string? Title, int Year, string? Rating)> LookUp(ArrClient client, ArrApp app, int key, CancellationToken ct)
    {
        // the search by name: Radarr's movie/lookup/tmdb doesn't say whether it has the movie
        var found = app == ArrApp.Sonarr ? (await client.Get<List<LookupIn>>($"series/lookup?term=tvdb:{key}", ct)).Find(r => r.TvdbId == key)
            : (await client.Get<List<LookupIn>>($"movie/lookup?term=tmdb:{key}", ct)).Find(r => r.TmdbId == key);
        return (found?.Id > 0, found?.Title, found?.Year ?? 0, found?.Certification);
    }

    private static IResult Invalid(string field, string why) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [why] });
    private static IResult Error(int status, string error) => Results.Json(new { error }, statusCode: status);
}
