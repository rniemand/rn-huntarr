using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Notify;

namespace RnHuntarr.Media;

/// <summary>REQ-02: Key: TMDB's or TVDB's id, 0 for music, which has an Mbid, and an album its Artist and AlbumId (REQ-23); Release: why it can't be here yet (REQ-20); Tmdb: a suggested show, whose Key isn't known yet (REQ-21); Here: it is in the library already; Requested: this user asked for it; ItemId: the *arr's, when it is in the library (REQ-19).</summary>
public sealed record RequestHit(int Key, string Title, int? Year, string? Overview, string? Poster, bool Here, bool Requested, List<RequestSeason>? Seasons = null, int? ItemId = null,
    string? Mbid = null, string? Artist = null, int? AlbumId = null, Release? Release = null, int? Tmdb = null);
/// <summary>REQ-10: Here: downloaded, or Sonarr looks for it already.</summary>
public sealed record RequestSeason(int Number, bool Here);
public sealed record RequestHits(Guid InstanceId, List<RequestHit> Results);
/// <summary>REQ-22: Rest: what is missing of those seasons. REQ-23: Mbid instead of Key for music; Album: it is one, else an artist.</summary>
public sealed record RequestBody(Guid InstanceId, int Key, List<int>? Seasons = null, bool Rest = false, Guid? Mbid = null, bool Album = false, string? Note = null); // Note: REQ-24
/// <summary>REQ-09: Progress: 0 to 1, while it downloads. REQ-10: Waits: nobody answered it and it isn't here yet.
/// Wanted: the *arr looks for it (REQ-29).
/// REQ-03: Kind: movie, show, artist or album; ItemId: the *arr's, once it is in the library; Ready: something of it is downloaded, or with Rest all that aired.</summary>
public sealed record RequestOut(long Id, string Kind, Guid InstanceId, int Key, string Title, int Year, string? Poster, string Username, DateTimeOffset CreatedAt, bool? Approved, int? ItemId, bool Ready, string? Reason = null,
    bool Waits = false, List<int>? Seasons = null, double? Progress = null, int? SecondsLeft = null,
    bool Rest = false, Release? Release = null, string? Mbid = null, string? Artist = null, int? AlbumId = null, string? Note = null, bool Wanted = false);
public sealed record RequestRules(int? PerMonth, int? Left, bool AutoMovies, bool AutoShows);
public sealed record DeclineBody(string? Reason);

/// <summary>REQ: users ask for a movie or show; an admin has it added, or declines.</summary>
public static class RequestEndpoints
{
    /// <summary>How many one account can have waiting.</summary>
    public const int MaxWaiting = 50;
    public const int MaxReason = 300, MaxNote = 300;

    public static void MapRequestEndpoints(this IEndpointRouteBuilder app)
    {
        // REQ-32: instance: which one of the app to ask; the primary one when not given
        app.MapGet("/api/media/requests/search", async (string? kind, string? term, int? tmdb, Guid? instance, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            term = term?.Trim();
            if (kind is not ("movie" or "show" or "artist" or "album")) return Invalid("kind", "Use movie, show, artist or album.");
            // REQ-28
            var link = term is { Length: <= 2000 } ? TitleLink.Of(term) : null;
            var other = link is not null && (kind is "artist" or "album" || link.Kind is { } what && what != kind); // a movie's link says nothing to Sonarr
            if (link is null && term is not null && TitleLink.IsLink(term)) return Invalid("term", "Only a link to a movie or show on IMDb or TMDB can be looked up. Search by name instead.");
            var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            if (link is { Kind: "show" } && !other && general.HasTmdbApiKey) tmdb = link.Tmdb;
            else if (link is not null) term = link.Imdb is { } imdb ? $"imdb:{imdb}" : $"tmdb:{link.Tmdb}";
            if (kind == "show" && tmdb is > 0) // REQ-21
            {
                try { term = general.HasTmdbApiKey && await Tmdb.GetTvdbId(http, general.TmdbApiKey, tmdb.Value, general, clock, ct) is { } tvdb ? $"tvdb:{tvdb}" : null; }
                catch (Exception e) when (!ct.IsCancellationRequested) { return Error(StatusCodes.Status502BadGateway, Tmdb.Describe(e)); }
                if (term is null) return Error(StatusCodes.Status404NotFound, "Sonarr doesn't know this show.");
            }
            if (term is not { Length: > 0 and <= 200 }) return Invalid("term", "Enter a name of up to 200 characters.");
            var which = kind switch { "movie" => ArrApp.Radarr, "show" => ArrApp.Sonarr, _ => ArrApp.Lidarr };
            if (await First(db, which, ct, instance) is not { } id) return Error(StatusCodes.Status404NotFound, $"There is no {which} to ask.");
            if (other) return Results.Ok(new RequestHits(id, []));
            return await LibraryEndpoints.With(which, id, db, arr, ct, async (client, from) =>
            {
                if (which == ArrApp.Lidarr) return await MusicRequests.Search(kind == "album", term, LikeEndpoints.UserId(ctx), db, from, client, cache, ct);
                List<LookupIn> results;
                try { results = await client.Get<List<LookupIn>>($"{(kind == "movie" ? "movie" : "series")}/lookup?term={Uri.EscapeDataString(term)}", ct); }
                catch (HttpRequestException e) when (link?.Imdb is not null && e.StatusCode is not (null or System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)) { results = []; } // REQ-28: the other app's: it answers with an error
                var user = LikeEndpoints.UserId(ctx);
                var asked = (await db.MediaRequests.Where(r => r.UserId == user && r.InstanceId == id && r.Approved != false && !r.Removed).Select(r => r.Key).ToListAsync(ct)).ToHashSet();
                // REQ-10: a show's seasons, with what is here of one that is in the library
                var shows = kind == "show" && results.Exists(r => r.Id > 0) ? (await LibraryEndpoints.AllSeries(cache, from, client, false, ct)).Value.ToDictionary(s => s.Id) : [];
                List<RequestSeason>? Seasons(LookupIn r) => kind != "show" ? null
                    : [.. (r.Seasons ?? []).Select(s => s.SeasonNumber).Where(n => n > 0).Order().Select(n => new RequestSeason(n, shows.GetValueOrDefault(r.Id) is { } s && Held(s, n)))];
                return Results.Ok(new RequestHits(id, [.. results.Select(r => (Hit: r, Result: LookupResult.From(r, from))).Where(r => r.Result is not null && AgeLimit.Allows(AgeLimit.Of(ctx), r.Hit.Certification))
                    .DistinctBy(r => r.Result!.Key).Take(30).Select(r => (r.Hit, r.Result!, Key: int.Parse(r.Result!.Key)))
                    .Select(r => new RequestHit(r.Key, r.Item2.Title, r.Item2.Year, r.Item2.Overview, r.Item2.Poster, r.Hit.Id > 0, asked.Contains(r.Key), Seasons(r.Hit), r.Hit.Id > 0 ? r.Hit.Id : null,
                        Release: kind == "movie" ? Release.Movie(r.Hit.InCinemas, r.Hit.DigitalRelease, r.Hit.PhysicalRelease, r.Hit.Status, clock.GetUtcNow()) : Release.Show(r.Hit.FirstAired, r.Hit.Status, clock.GetUtcNow())))]));
            });
        });

        app.MapPost("/api/media/requests", (RequestBody body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, NotifyRules notify, WebPush push, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
            LibraryEndpoints.With(null, body.InstanceId, db, arr, ct, async (client, instance) =>
            {
                var note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim(); // REQ-24
                if (note?.Length > MaxNote) return Invalid("note", $"At most {MaxNote} characters.");
                if (instance.App == ArrApp.Lidarr && instance.Enabled && body.Mbid is { } mbid) return await AskMusic(client, instance, mbid, body.Album, note, ctx, db, cache, notify, push, clock, ct);
                if (instance.App is not (ArrApp.Radarr or ArrApp.Sonarr) || !instance.Enabled || body.Key <= 0) return Results.NotFound();
                var seasons = body.Seasons?.Distinct().Order().ToList();
                if (seasons is not null && (instance.App != ArrApp.Sonarr || seasons.Count is 0 or > 200 || seasons[0] <= 0)) return Invalid("seasons", "Pick at least one season of a show.");
                var user = LikeEndpoints.UserId(ctx);
                var mine = await db.MediaRequests.SingleOrDefaultAsync(r => r.UserId == user && r.InstanceId == body.InstanceId && r.Key == body.Key, ct);
                if (mine is { Approved: not false, Removed: false } && (seasons is null || mine is { Approved: null, Seasons: null })) return Results.NoContent();
                if (await Full(db, ctx, mine, clock, ct) is { } full) return full;
                var rules = Auth.Account(ctx) is { Role: UserRole.User } account ? account : null; // REQ-14
                // its name comes from the *arr, not from the request
                var found = await LookUp(client, instance.App, body.Key, ct);
                var (known, title, year) = (found.Id > 0, found.Title, found.Year);
                var show = known && instance.App == ArrApp.Sonarr ? (await LibraryEndpoints.AllSeries(cache, instance, client, false, ct)).Value.Find(s => s.Id == found.Id) : null;
                if (title is null || !AgeLimit.Allows(AgeLimit.Of(ctx), found.Rating, known ? ctx.RequestServices.GetRequiredService<TitleAges>().Of(instance.Id, found.Id) : null)) return Error(StatusCodes.Status404NotFound, $"{instance.App} doesn't know this one.");
                if (body.Rest) // REQ-22
                {
                    if (show is null || seasons is null) return Invalid("rest", "Only for seasons of a show that is here.");
                    var gone = (await LibraryEndpoints.Episodes(cache, instance, client, show.Id, true, ct)).Value.Episodes.Where(e => seasons.Contains(e.SeasonNumber) && !e.HasFile && e.AirDateUtc <= clock.GetUtcNow()).ToList();
                    if (gone.Count == 0) return Error(StatusCodes.Status409Conflict, "Every episode that aired is here already.");
                    if (show.Monitored) gone.RemoveAll(e => e.Monitored);
                    if (gone.Count == 0) return Error(StatusCodes.Status409Conflict, "The missing episodes are being looked for already.");
                    seasons = [.. gone.Select(e => e.SeasonNumber).Distinct()];
                    if (mine is { Approved: null, Seasons: not null }) seasons = [.. seasons.Union(Numbers(mine.Seasons)!)];
                    seasons.Sort();
                }
                else if (seasons is not null)
                {
                    if (seasons.Except(found.Seasons).Any()) return Invalid("seasons", $"{title} doesn't have all of these seasons.");
                    if (show is not null) seasons = [.. seasons.Where(n => !Held(show, n))];
                    if (seasons.Count == 0) return Error(StatusCodes.Status409Conflict, $"These seasons of {title} are in the library already.");
                    if (mine is { Approved: null }) seasons = [.. seasons.Union(Numbers(mine.Seasons)!).Order()]; // more of what waits already
                    if (!known && seasons.Count == found.Seasons.Count) seasons = null; // all of it
                }
                else if (known) return Error(StatusCodes.Status409Conflict, $"{title} is in the library already.");
                var text = seasons is null ? null : string.Join(',', seasons);
                if (mine is { Approved: not false, Removed: false } && mine.Seasons == text && (mine.Approved is null || !body.Rest)) return Results.NoContent();
                if (mine is null) db.MediaRequests.Add(mine = new() { UserId = user, InstanceId = body.InstanceId, App = instance.App, Key = body.Key });
                mine.Rest = body.Rest || mine is { Approved: null, Rest: true };
                mine.Note = note ?? (mine is { Id: > 0, Approved: null } ? mine.Note : null); // more seasons of what waits: what was said of it stays
                (mine.Title, mine.Year, mine.CreatedAt, mine.Approved, mine.Reason, mine.Seasons, mine.Told, mine.Removed) = (title, year, clock.GetUtcNow().UtcDateTime, null, null, text, false, false); // a declined one can be asked for again
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException) when (db.MediaRequests.AsNoTracking().Any(r => r.UserId == user && r.InstanceId == body.InstanceId && r.Key == body.Key)) { return Results.NoContent(); } // pressed twice
                var (name, what) = (await db.Users.Where(u => u.Id == user).Select(u => u.Username).SingleOrDefaultAsync(ct) ?? "Someone", $"{(year > 0 ? $"{title} ({year})" : title)}{Said(seasons)}{(body.Rest ? " (the missing episodes)" : "")}");
                if ((instance.App == ArrApp.Radarr ? rules?.AutoMovieProfile : rules?.AutoShowProfile) is { } profile && await First(db, instance.App, ct) == instance.Id) // REQ-14: the profile is one of the first instance's
                    try
                    {
                        if (await Approve(client, mine, new(profile, null), db, cache, clock, ct) is Microsoft.AspNetCore.Http.HttpResults.NoContent)
                        {
                            notify.MediaRequested(name, what, instance, note, added: true);
                            return Results.Ok(new { approved = true });
                        }
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested) // then an admin answers it, as for others
                    {
                        logs.CreateLogger("RnHuntarr.Requests").LogWarning("Couldn't add {Title} for {User} by itself, so it waits for an admin: {Error}", title, name, ArrErrors.Describe(e, instance.App));
                    }
                notify.MediaRequested(name, what, instance, note);
                push.SendAdmins(PushKinds.NewRequests, user, $"{name} asks for {what}", Asks(note), "/media/requests", mine.Id); // REQ-13, REQ-27
                return Results.NoContent();
            }));

        // REQ-21: what is popular and isn't here, from the app's Discover list (DISC-01, SDISC-01, LDISC-01), which is kept for an hour.
        app.MapGet("/api/media/requests/suggestions", async (string? kind, Guid? instance, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            const int most = 20;
            if (kind is not ("movie" or "show" or "artist")) return Invalid("kind", "Use movie, show or artist.");
            var which = kind switch { "movie" => ArrApp.Radarr, "show" => ArrApp.Sonarr, _ => ArrApp.Lidarr };
            var (user, limit) = (LikeEndpoints.UserId(ctx), AgeLimit.Of(ctx));
            // TMDB's recommended shows come without an age rating
            if (await First(db, which, ct, instance) is not { } id || kind == "show" && limit is not null) return Results.Ok(new RequestHits(Guid.Empty, []));
            return await LibraryEndpoints.With(which, id, db, arr, ct, async (client, from) =>
            {
                var asked = await db.MediaRequests.AsNoTracking().Where(r => r.UserId == user && r.InstanceId == id && r.Approved != false && !r.Removed).ToListAsync(ct);
                if (which == ArrApp.Radarr)
                    return Results.Ok(new RequestHits(id, [.. (await LibraryEndpoints.MovieDiscover(cache, from, client, false, ct)).Value.Movies
                        .Where(m => AgeLimit.Allows(limit, m.Certification) && !asked.Exists(r => r.Key == m.TmdbId)).OrderByDescending(m => m.Trending).ThenByDescending(m => m.Popular).DistinctBy(m => m.TmdbId).Take(most)
                        .Select(m => new RequestHit(m.TmdbId, m.Title, m.Year, m.Overview, m.Poster, false, false))]));
                var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                if (which == ArrApp.Sonarr)
                    return Results.Ok(new RequestHits(id, !general.HasTmdbApiKey ? [] : [.. (await cache.Get(from, "discover", false, t => LibraryEndpoints.SeriesDiscover(client, http, general, clock, t), ct, LibraryEndpoints.DiscoverFor)).Value.Shows
                        .Where(s => !asked.Exists(r => r.Title == s.Title && r.Year == s.Year)).DistinctBy(s => s.TmdbId).Take(most).Select(s => new RequestHit(0, s.Title, s.Year, s.Overview, s.Poster, false, false, Tmdb: s.TmdbId))]));
                return Results.Ok(new RequestHits(id, [.. (await cache.Get(from, "discover", false, t => LibraryEndpoints.ArtistDiscover(client, http, general, clock, t), ct, LibraryEndpoints.DiscoverFor)).Value.Artists
                    .Where(a => !asked.Exists(r => r.Mbid == a.Mbid)).DistinctBy(a => a.Mbid).Take(most).Select(a => new RequestHit(0, a.Name, null, a.Comment, $"/api/instances/{id}/artist-discover/{a.Mbid}/image", false, false, Mbid: a.Mbid))]));
            });
        });

        // REQ-14: Left: how many more this month; null: no limit.
        app.MapGet("/api/media/requests/rules", async (HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var rules = Auth.Account(ctx) is { Role: UserRole.User } account ? account : null;
            return new RequestRules(rules?.RequestsPerMonth, rules?.RequestsPerMonth is { } most ? Math.Max(0, most - await ThisMonth(db, rules.Id, clock, ct)) : null, rules?.AutoMovieProfile is not null, rules?.AutoShowProfile is not null);
        });

        // An admin sees everyone's, a user their own.
        app.MapGet("/api/media/requests", async (bool? progress, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            return (await All(progress == true, ctx, db, arr, cache, clock, ct)).Requests;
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
            if (await db.MediaRequests.AnyAsync(r => r.UserId == row.UserId && r.InstanceId == row.InstanceId && r.Key == row.Key && r.Mbid == row.Mbid, ct)) return Error(StatusCodes.Status409Conflict, $"{row.Title} was asked for again meanwhile.");
            db.MediaRequests.Add(row);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // REQ-04: adds it as Discover does (DISC-02, FIND-02). Everyone who asked for it has their answer.
        app.MapPost("/api/media/requests/{requestId:long}/approve", async (long requestId, DiscoverAdd body, bool? usual, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            if (await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, ct) is not { } request) return Error(StatusCodes.Status404NotFound, "This request was taken back.");
            return await LibraryEndpoints.With(request.App, request.InstanceId, db, arr, ct, async (client, _) => await Approve(client, request, usual == true ? await Usual(client, request, LikeEndpoints.UserId(ctx), db, ct) : body, db, cache, clock, ct));
        });

        app.MapPost("/api/media/requests/{requestId:long}/decline", async (long requestId, DeclineBody? body, HuntarrDb db, WebPush push, CancellationToken ct) =>
        {
            var reason = body?.Reason?.Trim();
            if (reason?.Length > MaxReason) return Invalid("reason", $"At most {MaxReason} characters.");
            if (await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, ct) is not { } request) return Error(StatusCodes.Status404NotFound, "This request was taken back.");
            foreach (var user in await Same(db, request, false).Select(r => r.UserId).ToListAsync(ct)) // REQ-11
                push.Send(PushKinds.Requests, user, $"Your request for {request.Title} was declined", string.IsNullOrEmpty(reason) ? "No reason was given." : reason, "/media/requests");
            await Answer(db, request, null, string.IsNullOrEmpty(reason) ? null : reason);
            return Results.NoContent();
        });
    }

    /// <summary>An admin gets everyone's, a user their own. Read: the instances that answered.</summary>
    internal static async Task<(List<RequestOut> Requests, HashSet<Guid> Read)> All(bool progress, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct)
    {
        var (user, admin) = (LikeEndpoints.UserId(ctx), Auth.IsAdmin(ctx));
        var rows = await db.MediaRequests.AsNoTracking().Where(r => !r.Removed && (admin || r.UserId == user))
            .Join(db.Users, r => r.UserId, u => u.Id, (r, u) => new { Request = r, u.Username }).OrderByDescending(r => r.Request.CreatedAt).ToListAsync(ct);
        if (rows.Count == 0) return ([], []);
        var (asked, now) = (rows.Select(r => r.Request.InstanceId).ToHashSet(), clock.GetUtcNow());
        var read = await MediaEndpoints.Every<(Dictionary<int, InLibrary> Titles, List<ArrQueueEndpoints.Coming> Coming)>(db, arr, ct, async (i, _, client) =>
        {
            if (!asked.Contains(i.Id)) return ([], ([], []));
            List<ArrQueueEndpoints.Coming> coming = [];
            if (progress) // REQ-09: only the page asks, not the side panel
                try { coming = await ArrQueueEndpoints.Downloads(client, ct); }
                catch (Exception) when (!ct.IsCancellationRequested) { } // the requests are worth showing without
            if (i.App == ArrApp.Radarr)
                return ([], ((await MediaEndpoints.Films(ctx, cache, i, client, false, ct)).Value.Where(m => m.TmdbId > 0).DistinctBy(m => m.TmdbId)
                    .ToDictionary(m => m.TmdbId, m => new InLibrary(m.Id, m.HasFile, SearchIndex.Cover(i.Id, m.Images, "poster"), null,
                        Release.Movie(m.InCinemas, m.DigitalRelease, m.PhysicalRelease, m.Status, now), m.Monitored)), coming));
            return ([], ((await MediaEndpoints.Series(ctx, cache, i, client, false, ct)).Value.Where(s => s.TvdbId > 0).DistinctBy(s => s.TvdbId)
                .ToDictionary(s => s.TvdbId, s => new InLibrary(s.Id, s.Statistics?.EpisodeFileCount > 0, SearchIndex.Cover(i.Id, s.Images, "poster"), s, Release.Show(s.FirstAired, s.Status, now), s.Monitored)), coming));
        });
        var music = !rows.Exists(r => r.Request.App == ArrApp.Lidarr) ? [] : (await MediaEndpoints.Every<(Dictionary<string, MusicRequests.Known> Known, List<ArrQueueEndpoints.Coming> Coming)>(db, arr, ct, async (i, _, client) =>
        {
            if (!asked.Contains(i.Id)) return ([], ([], []));
            List<ArrQueueEndpoints.Coming> coming = [];
            if (progress)
                try { coming = await ArrQueueEndpoints.Downloads(client, ct); }
                catch (Exception) when (!ct.IsCancellationRequested) { }
            return ([], (await MusicRequests.Library(cache, i, client, ct), coming));
        }, music: true)).Where(r => r.Value.Known is not null).ToDictionary(r => r.Instance.Id, r => r.Value);
        var here = read.Where(r => r.Value.Titles is not null).ToDictionary(r => r.Instance.Id, r => r.Value);
        return ([.. rows.Select(r =>
        {
            var q = r.Request;
            if (q.App == ArrApp.Lidarr) return Music(q, r.Username, music.GetValueOrDefault(q.InstanceId), now);
            var (titles, coming) = here.GetValueOrDefault(q.InstanceId);
            var (known, seasons) = (titles?.GetValueOrDefault(q.Key), Numbers(q.Seasons));
            var ready = known is not null && (seasons is null || known.Show is null ? known.Ready : q.Rest ? seasons.TrueForAll(n => Complete(known.Show, n, q.Approved == true)) : seasons.Exists(n => Files(known.Show, n)));
            var downloads = known is null || ready ? [] : coming.Where(c => c.MediaId == known.Id && (seasons is null || seasons.Contains(c.Season))).DistinctBy(c => c.Download).ToList();
            var size = downloads.Sum(c => c.Size);
            return new RequestOut(q.Id, q.App == ArrApp.Radarr ? "movie" : "show", q.InstanceId, q.Key, q.Title, q.Year, known?.Poster, r.Username, MediaPlan.Utc(q.CreatedAt), q.Approved, known?.Id, ready, q.Approved == false ? q.Reason : null,
                q.Approved is null && (known is null || known.Show is { } show && seasons is not null && !seasons.TrueForAll(n => q.Rest ? Complete(show, n, false) : Held(show, n))), seasons,
                size > 0 ? (double)(size - downloads.Sum(c => c.Left)) / size : null, downloads.Max(c => c.Time) is { } left ? (int)left.TotalSeconds : null,
                q.Rest, ready || q.Rest ? null : known?.Show is { } dated && seasons is not null ? Release.Show(dated.FirstAired, dated.Status, now) ?? Release.Seasons(dated, seasons, now) : known?.Release, Note: q.Note,
                Wanted: known?.Wanted == true && (known.Show?.Seasons is not { } all || all.Exists(s => s.Monitored && (seasons is null ? s.SeasonNumber > 0 : seasons.Contains(s.SeasonNumber)))));
        })], [.. here.Keys, .. music.Keys]);
    }

    private sealed record AddChoice(int? Profile, string? Folder, string? Episodes);
    /// <summary>REQ-27: what this admin chose last when adding something to this app (the choice the page starts with, kept with the account's preferences), as far as it is still there; else the first of each.</summary>
    private static async Task<DiscoverAdd> Usual(ArrClient client, MediaRequest request, int user, HuntarrDb db, CancellationToken ct)
    {
        var key = $"rn-huntarr.home.discover.{request.InstanceId}";
        AddChoice? last = null;
        try { last = await db.UserPrefs.Where(p => p.UserId == user && p.Key == key).Select(p => p.Value).SingleOrDefaultAsync(ct) is { } kept ? System.Text.Json.JsonSerializer.Deserialize<AddChoice>(kept, System.Text.Json.JsonSerializerOptions.Web) : null; }
        catch (System.Text.Json.JsonException) { }
        var (profiles, folders) = (client.Get<List<RadarrProfile>>("qualityprofile", ct), client.Get<List<RadarrRootFolder>>("rootfolder", ct));
        await Task.WhenAll(profiles, folders);
        return new((profiles.Result.Find(p => p.Id == last?.Profile) ?? profiles.Result.FirstOrDefault())?.Id, folders.Result.Find(f => f.Path == last?.Folder)?.Path,
            request.App == ArrApp.Sonarr && last?.Episodes is "all" or "firstSeason" or "pilot" or "lastSeason" or "future" or "none" ? last!.Episodes : null);
    }

    /// <summary>Adds what was asked for and answers everyone who asked; 204, or why it couldn't be added.</summary>
    private static async Task<IResult> Approve(ArrClient client, MediaRequest request, DiscoverAdd body, HuntarrDb db, ArrCache cache, TimeProvider clock, CancellationToken ct)
    {
        if (request.App == ArrApp.Lidarr)
        {
            if (await MusicRequests.Add(client, request, body, cache, ct) is var music and not Microsoft.AspNetCore.Http.HttpResults.NoContent) return music;
            await Answer(db, request, clock);
            return Results.NoContent();
        }
        var (found, seasons) = (await LookUp(client, request.App, request.Key, ct), Numbers(request.Seasons));
        if (found.Id > 0) // else it was added by hand
        {
            if (seasons is not null) await LibraryEndpoints.AddSeasons(client, request.InstanceId, found.Id, seasons, cache, ct, request.Rest); // REQ-10
        }
        else
        {
            if (body.QualityProfileId is not > 0) return Invalid("quality_profile_id", "Required.");
            var added = request.App == ArrApp.Radarr ? await LibraryEndpoints.AddMovie(client, request.InstanceId, body, cache, request.Key, ct)
                : await LibraryEndpoints.AddShow(client, request.InstanceId, body, cache, () => LibraryEndpoints.LookUpTvdbShow(client, request.Key, ct), ct, seasons);
            if (added is not Microsoft.AspNetCore.Http.HttpResults.NoContent) return added;
        }
        await Answer(db, request, clock);
        if (seasons is not null && found.Seasons.Count > 0) // who asked for the whole show still waits for the rest of it
        {
            var all = string.Join(',', found.Seasons);
            await db.MediaRequests.Where(r => r.InstanceId == request.InstanceId && r.Key == request.Key && r.Approved == null && r.Seasons == null).ExecuteUpdateAsync(u => u.SetProperty(r => r.Seasons, all));
        }
        return Results.NoContent();
    }

    /// <summary>The instance users ask: the app's primary one, unless they <paramref name="chose"/> another (REQ-32).</summary>
    internal static Task<Guid?> First(HuntarrDb db, ArrApp app, CancellationToken ct, Guid? chose = null) => db.Instances.AsNoTracking().Where(i => i.App == app && i.DeletedAt == null && i.Enabled && (chose == null || i.Id == chose))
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

    /// <summary>Everyone waiting for the same, or declined with it when that is approved after all: another's other seasons are a request of their own, unless the whole show comes.</summary>
    private static IQueryable<MediaRequest> Same(HuntarrDb db, MediaRequest request, bool approved)
    {
        var (whole, after) = (approved && request.Seasons == null, approved && request.Approved == false);
        return db.MediaRequests.Where(r => r.InstanceId == request.InstanceId && r.Key == request.Key && r.Mbid == request.Mbid && (r.Approved == null || after && r.Approved == false) && (whole || r.Seasons == request.Seasons) || r.Id == request.Id);
    }

    /// <summary>No request token: once it is added, the answer is kept.</summary>
    /// <param name="clock">Null: declined.</param>
    private static Task Answer(HuntarrDb db, MediaRequest request, TimeProvider? clock, string? reason = null)
    {
        var (approved, since) = (clock is not null, clock?.GetUtcNow().UtcDateTime); // REQ-30
        return Same(db, request, approved).ExecuteUpdateAsync(u => u.SetProperty(r => r.Approved, approved).SetProperty(r => r.Reason, reason).SetProperty(r => r.WaitsSince, since));
    }

    /// <summary>What the account's limits say to asking for one more; null: go on.</summary>
    private static async Task<IResult?> Full(HuntarrDb db, HttpContext ctx, MediaRequest? mine, TimeProvider clock, CancellationToken ct)
    {
        var user = LikeEndpoints.UserId(ctx);
        if (await db.MediaRequests.CountAsync(r => r.UserId == user && r.Approved == null, ct) >= MaxWaiting)
            return Error(StatusCodes.Status409Conflict, $"You have {MaxWaiting} requests waiting already.");
        // REQ-14; more of what was asked for this month already is the same request
        if (Auth.Account(ctx) is { Role: UserRole.User, RequestsPerMonth: { } most } && !(mine is { Approved: not false } && mine.CreatedAt >= MonthStart(clock))
            && await ThisMonth(db, user, clock, ct) >= most)
            return Error(StatusCodes.Status409Conflict, most == 0 ? "Your account can't ask for anything." : $"You asked for {most} this month, which is as many as your account can. You can ask again next month.");
        return null;
    }

    /// <summary>REQ-23: always for an admin to answer: accounts have no profile for music.</summary>
    private static async Task<IResult> AskMusic(ArrClient client, Instance instance, Guid id, bool album, string? note, HttpContext ctx, HuntarrDb db, ArrCache cache, NotifyRules notify, WebPush push, TimeProvider clock, CancellationToken ct)
    {
        var (user, mbid) = (LikeEndpoints.UserId(ctx), id.ToString());
        var mine = await db.MediaRequests.SingleOrDefaultAsync(r => r.UserId == user && r.InstanceId == instance.Id && r.Mbid == mbid, ct);
        if (mine is { Approved: not false, Removed: false }) return Results.NoContent();
        if (await Full(db, ctx, mine, clock, ct) is { } full) return full;
        if (await MusicRequests.LookUp(client, album, id, ct) is not { } found) return Error(StatusCodes.Status404NotFound, "Lidarr doesn't know this one.");
        if ((await MusicRequests.Library(cache, instance, client, ct)).GetValueOrDefault(mbid) is { Held: true } there)
            return Error(StatusCodes.Status409Conflict, there.Ready ? $"{found.Title} is in the library already." : $"{found.Title} is being looked for already.");
        if (mine is null) db.MediaRequests.Add(mine = new() { UserId = user, InstanceId = instance.Id, App = instance.App, Mbid = mbid });
        (mine.Title, mine.Artist, mine.Year, mine.CreatedAt, mine.Approved, mine.Reason, mine.Told, mine.Removed, mine.Note) = (found.Title, found.Artist, found.Year, clock.GetUtcNow().UtcDateTime, null, null, false, false, note);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) when (db.MediaRequests.AsNoTracking().Any(r => r.UserId == user && r.InstanceId == instance.Id && r.Mbid == mbid)) { return Results.NoContent(); } // pressed twice
        var (name, what) = (await db.Users.Where(u => u.Id == user).Select(u => u.Username).SingleOrDefaultAsync(ct) ?? "Someone", found.Artist is { Length: > 0 } by ? $"{found.Title} by {by}" : found.Title);
        notify.MediaRequested(name, what, instance, note);
        push.SendAdmins(PushKinds.NewRequests, user, $"{name} asks for {what}", Asks(note), "/media/requests", mine.Id);
        return Results.NoContent();
    }

    private static RequestOut Music(MediaRequest q, string username, (Dictionary<string, MusicRequests.Known> Known, List<ArrQueueEndpoints.Coming> Coming) lidarr, DateTimeOffset now)
    {
        var (known, album) = (lidarr.Known?.GetValueOrDefault(q.Mbid), q.Artist is not null);
        var downloads = known is null || known.Ready ? [] : lidarr.Coming.Where(c => c.MediaId == known.ArtistId && (!album || c.AlbumId == known.AlbumId)).DistinctBy(c => c.Download).ToList();
        var size = downloads.Sum(c => c.Size);
        // an album that is listed, but not looked for, isn't in the library as far as whoever asked is concerned
        if (known is { Held: false } && q.Approved != true) known = null;
        return new(q.Id, album ? "album" : "artist", q.InstanceId, 0, q.Title, q.Year, known?.Cover, username, MediaPlan.Utc(q.CreatedAt), q.Approved, known?.ArtistId, known?.Ready == true, q.Approved == false ? q.Reason : null,
            q.Approved is null && known is null, null, size > 0 ? (double)(size - downloads.Sum(c => c.Left)) / size : null, downloads.Max(c => c.Time) is { } left ? (int)left.TotalSeconds : null,
            Release: known is { Ready: false } && known.Released > now ? new("home", known.Released) : null, Mbid: q.Mbid, Artist: q.Artist, AlbumId: known is { AlbumId: > 0 } ? known.AlbumId : null, Note: q.Note, Wanted: known?.Wanted == true);
    }

    private static string Asks(string? note) => note is null ? "Approve or decline it under Requests." : $"“{note}”";
    private sealed record InLibrary(int Id, bool Ready, string? Poster, SonarrSeries? Show, Release? Release, bool Wanted);
    /// <summary>REQ-10: "1,3" as numbers.</summary>
    internal static List<int>? Numbers(string? seasons) => seasons?.Split(',').Select(int.Parse).ToList();
    private static string Said(List<int>? seasons) => seasons is null ? "" : $", {(seasons.Count == 1 ? "season" : "seasons")} {string.Join(", ", seasons)}";
    private static bool Files(SonarrSeries show, int season) => show.Seasons?.Find(s => s.SeasonNumber == season)?.Statistics?.EpisodeFileCount > 0;
    /// <summary>REQ-22: every episode is here; or, once Sonarr looks for them, every one that aired: until then it doesn't count those it doesn't look for.</summary>
    private static bool Complete(SonarrSeries show, int season, bool looked) => show.Seasons?.Find(s => s.SeasonNumber == season)?.Statistics is { EpisodeFileCount: > 0 } s
        && (s.EpisodeFileCount >= s.TotalEpisodeCount || looked && s.EpisodeFileCount >= s.EpisodeCount);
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
