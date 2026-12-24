using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Notify;

namespace RnHuntarr.Media;

/// <summary>REQ-02: Key: TMDB's or TVDB's id; Here: it is in the library already; Requested: this user asked for it; ItemId: the *arr's, when it is in the library (REQ-19).</summary>
public sealed record RequestHit(int Key, string Title, int? Year, string? Overview, string? Poster, bool Here, bool Requested, List<RequestSeason>? Seasons = null, int? ItemId = null);
/// <summary>REQ-10: Here: downloaded, or Sonarr looks for it already.</summary>
public sealed record RequestSeason(int Number, bool Here);
public sealed record RequestHits(Guid InstanceId, List<RequestHit> Results);
public sealed record RequestBody(Guid InstanceId, int Key, List<int>? Seasons = null);
/// <summary>REQ-09: Progress: 0 to 1, while it downloads. REQ-10: Waits: nobody answered it and it isn't here yet.
/// REQ-03: Kind: movie or show; ItemId: the *arr's, once it is in the library; Ready: something of it is downloaded.</summary>
public sealed record RequestOut(long Id, string Kind, Guid InstanceId, int Key, string Title, int Year, string? Poster, string Username, DateTimeOffset CreatedAt, bool? Approved, int? ItemId, bool Ready, string? Reason = null,
    bool Waits = false, List<int>? Seasons = null, double? Progress = null, int? SecondsLeft = null);
public sealed record RequestRules(int? PerMonth, int? Left, bool AutoMovies, bool AutoShows);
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
        app.MapGet("/api/media/requests/search", async (string? kind, string? term, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            term = term?.Trim();
            if (kind is not ("movie" or "show")) return Invalid("kind", "Use movie or show.");
            if (term is not { Length: > 0 and <= 200 }) return Invalid("term", "Enter a name of up to 200 characters.");
            var which = kind == "movie" ? ArrApp.Radarr : ArrApp.Sonarr;
            if (await First(db, which, ct) is not { } id) return Error(StatusCodes.Status404NotFound, $"There is no {which} to ask.");
            return await LibraryEndpoints.With(which, id, db, arr, ct, async (client, instance) =>
            {
                var results = await client.Get<List<LookupIn>>($"{(kind == "movie" ? "movie" : "series")}/lookup?term={Uri.EscapeDataString(term)}", ct);
                var user = LikeEndpoints.UserId(ctx);
                var asked = (await db.MediaRequests.Where(r => r.UserId == user && r.InstanceId == id && r.Approved != false && !r.Removed).Select(r => r.Key).ToListAsync(ct)).ToHashSet();
                // REQ-10: a show's seasons, with what is here of one that is in the library
                var shows = kind == "show" && results.Exists(r => r.Id > 0) ? (await LibraryEndpoints.AllSeries(cache, instance, client, false, ct)).Value.ToDictionary(s => s.Id) : [];
                List<RequestSeason>? Seasons(LookupIn r) => kind != "show" ? null
                    : [.. (r.Seasons ?? []).Select(s => s.SeasonNumber).Where(n => n > 0).Order().Select(n => new RequestSeason(n, shows.GetValueOrDefault(r.Id) is { } s && Held(s, n)))];
                return Results.Ok(new RequestHits(id, [.. results.Select(r => (Hit: r, Result: LookupResult.From(r, instance))).Where(r => r.Result is not null && AgeLimit.Allows(AgeLimit.Of(ctx), r.Hit.Certification))
                    .DistinctBy(r => r.Result!.Key).Take(30).Select(r => (r.Hit, r.Result!, Key: int.Parse(r.Result!.Key)))
                    .Select(r => new RequestHit(r.Key, r.Item2.Title, r.Item2.Year, r.Item2.Overview, r.Item2.Poster, r.Hit.Id > 0, asked.Contains(r.Key), Seasons(r.Hit), r.Hit.Id > 0 ? r.Hit.Id : null))]));
            });
        });

        app.MapPost("/api/media/requests", (RequestBody body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, NotifyRules notify, WebPush push, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            LibraryEndpoints.With(null, body.InstanceId, db, arr, ct, async (client, instance) =>
            {
                if (instance.App is not (ArrApp.Radarr or ArrApp.Sonarr) || !instance.Enabled || body.Key <= 0) return Results.NotFound();
                var seasons = body.Seasons?.Distinct().Order().ToList();
                if (seasons is not null && (instance.App != ArrApp.Sonarr || seasons.Count is 0 or > 200 || seasons[0] <= 0)) return Invalid("seasons", "Pick at least one season of a show.");
                var user = LikeEndpoints.UserId(ctx);
                var mine = await db.MediaRequests.SingleOrDefaultAsync(r => r.UserId == user && r.InstanceId == body.InstanceId && r.Key == body.Key, ct);
                if (mine is { Approved: not false, Removed: false } && (seasons is null || mine is { Approved: null, Seasons: null })) return Results.NoContent();
                if (await db.MediaRequests.CountAsync(r => r.UserId == user && r.Approved == null, ct) >= MaxWaiting)
                    return Error(StatusCodes.Status409Conflict, $"You have {MaxWaiting} requests waiting already.");
                var rules = Auth.Account(ctx) is { Role: UserRole.User } account ? account : null; // REQ-14
                // more of what was asked for this month already is the same request
                if (rules?.RequestsPerMonth is { } most && !(mine is { Approved: not false } && mine.CreatedAt >= MonthStart(clock))
                    && await ThisMonth(db, user, clock, ct) >= most)
                    return Error(StatusCodes.Status409Conflict, most == 0 ? "Your account can't ask for anything." : $"You asked for {most} this month, which is as many as your account can. You can ask again next month.");
                // its name comes from the *arr, not from the request
                var found = await LookUp(client, instance.App, body.Key, ct);
                var (known, title, year) = (found.Id > 0, found.Title, found.Year);
                var show = known && instance.App == ArrApp.Sonarr ? (await LibraryEndpoints.AllSeries(cache, instance, client, false, ct)).Value.Find(s => s.Id == found.Id) : null;
                if (title is null || !AgeLimit.Allows(AgeLimit.Of(ctx), found.Rating, known ? ctx.RequestServices.GetRequiredService<TitleAges>().Of(instance.Id, found.Id) : null)) return Error(StatusCodes.Status404NotFound, $"{instance.App} doesn't know this one.");
                if (seasons is not null)
                {
                    if (seasons.Except(found.Seasons).Any()) return Invalid("seasons", $"{title} doesn't have all of these seasons.");
                    if (show is not null) seasons = [.. seasons.Where(n => !Held(show, n))];
                    if (seasons.Count == 0) return Error(StatusCodes.Status409Conflict, $"These seasons of {title} are in the library already.");
                    if (mine is { Approved: null }) seasons = [.. seasons.Union(Numbers(mine.Seasons)!).Order()]; // more of what waits already
                    if (!known && seasons.Count == found.Seasons.Count) seasons = null; // all of it
                }
                else if (known) return Error(StatusCodes.Status409Conflict, $"{title} is in the library already.");
                var text = seasons is null ? null : string.Join(',', seasons);
                if (mine is { Approved: not false, Removed: false } && mine.Seasons == text) return Results.NoContent();
                if (mine is null) db.MediaRequests.Add(mine = new() { UserId = user, InstanceId = body.InstanceId, App = instance.App, Key = body.Key });
                (mine.Title, mine.Year, mine.CreatedAt, mine.Approved, mine.Reason, mine.Seasons, mine.Told, mine.Removed) = (title, year, clock.GetUtcNow().UtcDateTime, null, null, text, false, false); // a declined one can be asked for again
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException) when (db.MediaRequests.AsNoTracking().Any(r => r.UserId == user && r.InstanceId == body.InstanceId && r.Key == body.Key)) { return Results.NoContent(); } // pressed twice
                var (name, what) = (await db.Users.Where(u => u.Id == user).Select(u => u.Username).SingleOrDefaultAsync(ct) ?? "Someone", $"{(year > 0 ? $"{title} ({year})" : title)}{Said(seasons)}");
                if ((instance.App == ArrApp.Radarr ? rules?.AutoMovieProfile : rules?.AutoShowProfile) is { } profile && await First(db, instance.App, ct) == instance.Id) // REQ-14: the profile is one of the first instance's
                    try
                    {
                        if (await Approve(client, mine, new(profile, null), db, cache, ct) is Microsoft.AspNetCore.Http.HttpResults.NoContent)
                        {
                            notify.MediaRequested(name, what, instance, added: true);
                            return Results.Ok(new { approved = true });
                        }
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested) // then an admin answers it, as for others
                    {
                        logs.CreateLogger("RnHuntarr.Requests").LogWarning("Couldn't add {Title} for {User} by itself, so it waits for an admin: {Error}", title, name, ArrErrors.Describe(e, instance.App));
                    }
                notify.MediaRequested(name, what, instance);
                push.SendAdmins(user, $"{name} asks for {what}", "Approve or decline it under Requests.", "/media/requests"); // REQ-13
                return Results.NoContent();
            }));

        // REQ-14: Left: how many more this month; null: no limit.
        app.MapGet("/api/media/requests/rules", async (HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var rules = Auth.Account(ctx) is { Role: UserRole.User } account ? account : null;
            return new RequestRules(rules?.RequestsPerMonth, rules?.RequestsPerMonth is { } most ? Math.Max(0, most - await ThisMonth(db, rules.Id, clock, ct)) : null, rules?.AutoMovieProfile is not null, rules?.AutoShowProfile is not null);
        });

        // An admin sees everyone's, a user their own.
        app.MapGet("/api/media/requests", async (bool? progress, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var (user, admin) = (LikeEndpoints.UserId(ctx), Auth.IsAdmin(ctx));
            var rows = await db.MediaRequests.AsNoTracking().Where(r => !r.Removed && (admin || r.UserId == user))
                .Join(db.Users, r => r.UserId, u => u.Id, (r, u) => new { Request = r, u.Username }).OrderByDescending(r => r.Request.CreatedAt).ToListAsync(ct);
            if (rows.Count == 0) return [];
            var asked = rows.Select(r => r.Request.InstanceId).ToHashSet();
            var read = await MediaEndpoints.Every<(Dictionary<int, InLibrary> Titles, List<ArrQueueEndpoints.Coming> Coming)>(db, arr, ct, async (i, _, client) =>
            {
                if (!asked.Contains(i.Id)) return ([], ([], []));
                List<ArrQueueEndpoints.Coming> coming = [];
                if (progress == true) // REQ-09: only the page asks, not the side panel
                    try { coming = await ArrQueueEndpoints.Downloads(client, ct); }
                    catch (Exception) when (!ct.IsCancellationRequested) { } // the requests are worth showing without
                if (i.App == ArrApp.Radarr)
                    return ([], ((await MediaEndpoints.Films(ctx, cache, i, client, false, ct)).Value.Where(m => m.TmdbId > 0).DistinctBy(m => m.TmdbId)
                        .ToDictionary(m => m.TmdbId, m => new InLibrary(m.Id, m.HasFile, SearchIndex.Cover(i.Id, m.Images, "poster"), null)), coming));
                return ([], ((await MediaEndpoints.Series(ctx, cache, i, client, false, ct)).Value.Where(s => s.TvdbId > 0).DistinctBy(s => s.TvdbId)
                    .ToDictionary(s => s.TvdbId, s => new InLibrary(s.Id, s.Statistics?.EpisodeFileCount > 0, SearchIndex.Cover(i.Id, s.Images, "poster"), s)), coming));
            });
            var here = read.Where(r => r.Value.Titles is not null).ToDictionary(r => r.Instance.Id, r => r.Value);
            return rows.Select(r =>
            {
                var q = r.Request;
                var (titles, coming) = here.GetValueOrDefault(q.InstanceId);
                var (known, seasons) = (titles?.GetValueOrDefault(q.Key), Numbers(q.Seasons));
                var ready = known is not null && (seasons is null || known.Show is null ? known.Ready : seasons.Exists(n => Files(known.Show, n)));
                var downloads = known is null || ready ? [] : coming.Where(c => c.MediaId == known.Id && (seasons is null || seasons.Contains(c.Season))).DistinctBy(c => c.Download).ToList();
                var size = downloads.Sum(c => c.Size);
                return new RequestOut(q.Id, q.App == ArrApp.Radarr ? "movie" : "show", q.InstanceId, q.Key, q.Title, q.Year, known?.Poster, r.Username, MediaPlan.Utc(q.CreatedAt), q.Approved, known?.Id, ready, q.Approved == false ? q.Reason : null,
                    q.Approved is null && (known is null || known.Show is { } show && seasons is not null && !seasons.TrueForAll(n => Held(show, n))), seasons,
                    size > 0 ? (double)(size - downloads.Sum(c => c.Left)) / size : null, downloads.Max(c => c.Time) is { } left ? (int)left.TotalSeconds : null);
            }).ToList();
        });

        // Taken back; an admin can clear anyone's.
        app.MapDelete("/api/media/requests/{requestId:long}", async (long requestId, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            var (user, admin) = (LikeEndpoints.UserId(ctx), Auth.IsAdmin(ctx));
            var one = db.MediaRequests.Where(r => r.Id == requestId && !r.Removed && (admin || r.UserId == user));
            // REQ-14: what was added counts for the month, so removing it from the list doesn't free a place
            if (!admin && await one.Where(r => r.Approved == true).ExecuteUpdateAsync(u => u.SetProperty(r => r.Removed, true), ct) > 0) return Results.NoContent();
            if (await one.AsNoTracking().SingleOrDefaultAsync(ct) is not { } row || await one.ExecuteDeleteAsync(ct) == 0) return Results.NotFound();
            removed.Keep(requestId, row, user);
            return Results.NoContent();
        });

        // REQ-16: Undo, for whoever removed it. As it was, so nobody is told again.
        app.MapPost("/api/media/requests/{requestId:long}/restore", async (long requestId, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (await db.MediaRequests.Where(r => r.Id == requestId && r.UserId == user && r.Removed).ExecuteUpdateAsync(u => u.SetProperty(r => r.Removed, false), ct) > 0) return Results.NoContent();
            if (removed.Take<MediaRequest>(requestId, user) is not { } row || !await db.Users.AnyAsync(u => u.Id == row.UserId, ct)) return Error(StatusCodes.Status404NotFound, "This request can't be brought back any more.");
            if (await db.MediaRequests.AnyAsync(r => r.UserId == row.UserId && r.InstanceId == row.InstanceId && r.Key == row.Key, ct)) return Error(StatusCodes.Status409Conflict, $"{row.Title} was asked for again meanwhile.");
            db.MediaRequests.Add(row);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // REQ-04: adds it as Discover does (DISC-02, FIND-02). Everyone who asked for it has their answer.
        app.MapPost("/api/media/requests/{requestId:long}/approve", async (long requestId, DiscoverAdd body, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            if (await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, ct) is not { } request) return Error(StatusCodes.Status404NotFound, "This request was taken back.");
            return await LibraryEndpoints.With(request.App, request.InstanceId, db, arr, ct, (client, _) => Approve(client, request, body, db, cache, ct));
        });

        app.MapPost("/api/media/requests/{requestId:long}/decline", async (long requestId, DeclineBody? body, HuntarrDb db, WebPush push, CancellationToken ct) =>
        {
            var reason = body?.Reason?.Trim();
            if (reason?.Length > MaxReason) return Invalid("reason", $"At most {MaxReason} characters.");
            if (await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, ct) is not { } request) return Error(StatusCodes.Status404NotFound, "This request was taken back.");
            foreach (var user in await Same(db, request, false).Select(r => r.UserId).ToListAsync(ct)) // REQ-11
                push.Send(user, $"Your request for {request.Title} was declined", string.IsNullOrEmpty(reason) ? "No reason was given." : reason, "/media/requests");
            await Answer(db, request, false, string.IsNullOrEmpty(reason) ? null : reason);
            return Results.NoContent();
        });
    }

    /// <summary>Adds what was asked for and answers everyone who asked; 204, or why it couldn't be added.</summary>
    private static async Task<IResult> Approve(ArrClient client, MediaRequest request, DiscoverAdd body, HuntarrDb db, ArrCache cache, CancellationToken ct)
    {
        var (found, seasons) = (await LookUp(client, request.App, request.Key, ct), Numbers(request.Seasons));
        if (found.Id > 0) // else it was added by hand
        {
            if (seasons is not null) await LibraryEndpoints.AddSeasons(client, request.InstanceId, found.Id, seasons, cache, ct); // REQ-10
        }
        else
        {
            if (body.QualityProfileId is not > 0) return Invalid("quality_profile_id", "Required.");
            var added = request.App == ArrApp.Radarr ? await LibraryEndpoints.AddMovie(client, request.InstanceId, body, cache, request.Key, ct)
                : await LibraryEndpoints.AddShow(client, request.InstanceId, body, cache, () => LibraryEndpoints.LookUpTvdbShow(client, request.Key, ct), ct, seasons);
            if (added is not Microsoft.AspNetCore.Http.HttpResults.NoContent) return added;
        }
        await Answer(db, request, true);
        if (seasons is not null && found.Seasons.Count > 0) // who asked for the whole show still waits for the rest of it
        {
            var all = string.Join(',', found.Seasons);
            await db.MediaRequests.Where(r => r.InstanceId == request.InstanceId && r.Key == request.Key && r.Approved == null && r.Seasons == null).ExecuteUpdateAsync(u => u.SetProperty(r => r.Seasons, all));
        }
        return Results.NoContent();
    }

    /// <summary>The instance users ask: the app's primary one.</summary>
    internal static Task<Guid?> First(HuntarrDb db, ArrApp app, CancellationToken ct) => db.Instances.AsNoTracking().Where(i => i.App == app && i.DeletedAt == null && i.Enabled)
        .OrderByDescending(i => i.Primary).ThenBy(i => i.Name).Select(i => (Guid?)i.Id).FirstOrDefaultAsync(ct);

    /// <summary>REQ-14: what this account asked for since the month began, by this server's calendar. A declined request doesn't count.</summary>
    private static Task<int> ThisMonth(HuntarrDb db, int user, TimeProvider clock, CancellationToken ct)
    {
        var since = MonthStart(clock);
        return db.MediaRequests.CountAsync(r => r.UserId == user && r.Approved != false && r.CreatedAt >= since, ct);
    }

    private static DateTime MonthStart(TimeProvider clock) => TimeZoneInfo.ConvertTimeToUtc(new DateTime(clock.GetLocalNow().Year, clock.GetLocalNow().Month, 1), clock.LocalTimeZone);

    /// <summary>MEDIA-46: the films this account asked for already, by TMDB id.</summary>
    internal static async Task<HashSet<(Guid, int)>> Asked(HuntarrDb db, int user, CancellationToken ct) =>
        [.. (await db.MediaRequests.Where(r => r.UserId == user && r.Approved != false && !r.Removed).Select(r => new { r.InstanceId, r.Key }).ToListAsync(ct)).Select(r => (r.InstanceId, r.Key))];

    /// <summary>Everyone waiting for the same: another's other seasons are a request of their own, unless the whole show comes.</summary>
    private static IQueryable<MediaRequest> Same(HuntarrDb db, MediaRequest request, bool approved)
    {
        var whole = approved && request.Seasons == null;
        return db.MediaRequests.Where(r => r.InstanceId == request.InstanceId && r.Key == request.Key && r.Approved == null && (whole || r.Seasons == request.Seasons) || r.Id == request.Id);
    }

    // no request token: once it is added, the answer is kept
    private static Task Answer(HuntarrDb db, MediaRequest request, bool approved, string? reason = null) =>
        Same(db, request, approved).ExecuteUpdateAsync(u => u.SetProperty(r => r.Approved, approved).SetProperty(r => r.Reason, reason));

    private sealed record InLibrary(int Id, bool Ready, string? Poster, SonarrSeries? Show);
    /// <summary>REQ-10: "1,3" as numbers.</summary>
    internal static List<int>? Numbers(string? seasons) => seasons?.Split(',').Select(int.Parse).ToList();
    private static string Said(List<int>? seasons) => seasons is null ? "" : $", {(seasons.Count == 1 ? "season" : "seasons")} {string.Join(", ", seasons)}";
    private static bool Files(SonarrSeries show, int season) => show.Seasons?.Find(s => s.SeasonNumber == season)?.Statistics?.EpisodeFileCount > 0;
    private static bool Held(SonarrSeries show, int season) => Files(show, season) || show.Monitored && show.Seasons?.Find(s => s.SeasonNumber == season)?.Monitored == true;

    /// <summary>Id: the *arr's; 0: it isn't in the library. Title null: there is no such movie or show.</summary>
    private static async Task<(int Id, string? Title, int Year, string? Rating, List<int> Seasons)> LookUp(ArrClient client, ArrApp app, int key, CancellationToken ct)
    {
        // the search by name: Radarr's movie/lookup/tmdb doesn't say whether it has the movie
        var found = app == ArrApp.Sonarr ? (await client.Get<List<LookupIn>>($"series/lookup?term=tvdb:{key}", ct)).Find(r => r.TvdbId == key)
            : (await client.Get<List<LookupIn>>($"movie/lookup?term=tmdb:{key}", ct)).Find(r => r.TmdbId == key);
        return (found?.Id ?? 0, found?.Title, found?.Year ?? 0, found?.Certification, [.. (found?.Seasons ?? []).Select(s => s.SeasonNumber).Where(n => n > 0).Order()]);
    }

    private static IResult Invalid(string field, string why) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [why] });
    private static IResult Error(int status, string error) => Results.Json(new { error }, statusCode: status);
}
