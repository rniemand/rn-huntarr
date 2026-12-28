using System.Collections.Concurrent;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;

namespace RnHuntarr.Media;

/// <summary>MEDIA-04/09: a movie or show with something to play; Unwatched: a show's episodes, Position and Duration: a movie's place;
/// Listed: when it was put on My List (MEDIA-14); Codec, Uhd: a movie's (MEDIA-19, 20); Started: partway through it (MEDIA-29); Runtime: its minutes, or an episode's (MEDIA-45), 0 when not known.</summary>
public sealed record MediaTitle(string Kind, Guid InstanceId, string? InstanceName, int Id, string Title, int Year, DateTimeOffset? Added, double? Rating,
    List<string> Genres, string? Poster, bool Watched, int Unwatched, double Position, double Duration, DateTimeOffset? Listed = null, string? Codec = null, string? Uhd = null, bool Started = false, int Runtime = 0,
    bool Here = true, // MEDIA-66: false: nothing of it is downloaded, but it is on a list
    int Place = 0, // MEDIA-68: on My List, from 1 once that has an order
    bool Hidden = false); // MEDIA-97: this user doesn't want it suggested
/// <summary>MEDIA-19: what a show's files are, the most common first. Uhd: the best any of them is (MEDIA-20).</summary>
public sealed record ShowCodecs(Guid InstanceId, int Id, List<string> Codecs, string? Uhd);
/// <summary>MEDIA-04: an instance that doesn't answer; Age: how old its titles are, in seconds, null when there are none.</summary>
public sealed record MediaUnreachable(string Name, string Error, long? Age);
public sealed record MediaTitles(List<MediaTitle> Titles, List<MediaUnreachable> Unreachable);

/// <summary>MEDIA-37: titles like one this user watched. MEDIA-38: a film series with two or more films here, by year.</summary>
/// Liked: it has this user's thumb up (MEDIA-40).
public sealed record MediaBecause(string Title, List<MediaTitle> Titles, bool Liked = false);
public sealed record ThumbBody(bool? Up);
/// <summary>MEDIA-93: Others: who else gave it a thumb up and lets the others see that. Hidden: MEDIA-97.</summary>
public sealed record TitleThumb(bool? Up, List<string> Others, bool Hidden);
/// <summary>MEDIA-43: what this user gave a thumb up and down, the last first.</summary>
public sealed record MediaThumbs(List<MediaTitle> Up, List<MediaTitle> Down, List<MediaUnreachable> Unreachable, List<MediaTitle> Hidden); // Hidden: MEDIA-97
/// <summary>NOTIFY-18: a show this user follows, also one with nothing downloaded yet.</summary>
/// <summary>MEDIA-104: Next: when a show's next episode or an artist's next album (NextTitle) is out; Release: why a movie isn't here yet.</summary>
public sealed record FollowedTitle(Guid InstanceId, string? InstanceName, int Id, string Title, int Year, string? Poster, DateTimeOffset? Next = null, string? NextTitle = null, Release? Release = null);
/// <summary>Artists: NOTIFY-19; Year 0.</summary>
public sealed record MediaFollowing(List<FollowedTitle> Shows, List<FollowedTitle> Movies, List<FollowedTitle> Artists, List<MediaUnreachable> Unreachable);
/// <summary>MEDIA-60: someone with that name; Titles: how many they are in, or directed, that are here.</summary>
public sealed record MediaPersonHit(int Id, string Name, string? Picture, string? Known, int Titles);
/// <summary>USERS-37: Age: what an admin set; Rated: the rating's own age; Limits: whether any account has an age limit.</summary>
public sealed record TitleAgeOut(int? Age, string? Rating, int? Rated, bool Limits);
public sealed record TitleAgeBody(int? Age);
public sealed record MediaCollection(Guid InstanceId, int Id, string Title, List<MediaTitle> Films, List<MissingFilm> Missing);
public sealed record MediaCollections(List<MediaCollection> Collections, List<MediaUnreachable> Unreachable);

/// <summary>MEDIA-64: the languages any file of a title has.</summary>
public sealed record TitleLanguages(Guid InstanceId, int Id, List<string> Audio, List<string> Subtitles);
/// <summary>MEDIA-66: of a movie that isn't here: when it is out (null: it is), how far its download is, and whether Radarr looks for it.</summary>
public sealed record MovieComing(Release? Release, double? Progress, int? SecondsLeft, bool Wanted);
public sealed record MediaSource(Guid InstanceId, ArrApp App, string Name, bool Primary);

/// <summary>USERS-26..28: Music; only what is downloaded. Songs: how many. Duration is in milliseconds, as Lidarr gives it.</summary>
public sealed record MediaArtist(Guid InstanceId, string? InstanceName, int Id, string Name, string? Poster, int Songs, List<string> Genres);
public sealed record MediaArtists(List<MediaArtist> Artists, List<MediaUnreachable> Unreachable);
/// <summary>MEDIA-36: Added: when Lidarr got to know it.</summary>
public sealed record MediaAlbumCard(Guid InstanceId, string? InstanceName, int Id, string Title, int ArtistId, string Artist, string? Cover, DateTimeOffset? Added);
/// <summary>MEDIA-102: Genres are its artist's; Plays: this account's, of all its songs.</summary>
public sealed record MediaAlbumRow(Guid InstanceId, string? InstanceName, int Id, string Title, int ArtistId, string Artist, string? Cover, DateTimeOffset? Added, DateTimeOffset? Released, List<string> Genres, int Plays);
public sealed record MediaAllAlbums(List<MediaAlbumRow> Albums, List<MediaUnreachable> Unreachable);
public sealed record MediaAlbums(List<MediaAlbumCard> Added, List<MediaAlbumCard> Recent, List<MediaAlbumCard> Most, List<MediaUnreachable> Unreachable);
public sealed record MediaArtistPage(int Id, string Name, string? Overview, string? Poster, List<MediaArtistAlbum> Albums, List<string> Genres);
public sealed record MediaArtistAlbum(int Id, string Title, string? Type, DateTimeOffset? ReleaseDate, string? Cover, int Songs);
public sealed record MediaAlbumPage(int Id, string Title, string? Type, DateTimeOffset? ReleaseDate, string? Cover, int ArtistId, string Artist, List<MediaSong> Songs);
public sealed record MediaSong(int Id, int FileId, int Disc, string? Number, string? Title, int Duration);

/// <summary>MEDIA-13: a movie, or of a show an episode, a season or, without either, all of it.</summary>
/// <summary>Position, Duration and UpdatedAt: MEDIA-24's Undo, for one movie or episode: exactly as it was before it was marked.</summary>
/// <summary>WATCH-56: what was watched at a moment before the last time; SeriesId: 0 for a movie.</summary>
public sealed record PastBody(int SeriesId, DateTimeOffset At, List<PastItem> Items);
/// <summary>MEDIA-109: what Clear history removed.</summary>
public sealed record ClearedHistory(List<WatchProgress> Places, List<PastViewing> Past, List<WatchedTime> Times);
/// <summary>MEDIA-105: an entry of the history that was at another time.</summary>
public sealed record MovedBody(int? SeriesId, int? MovieId, DateTimeOffset At, DateTimeOffset To);
public sealed record PastItem(int ItemId, double Duration);
public sealed record WatchedBody(int? MovieId, int? SeriesId, int? Season, int? EpisodeId, bool? Watched, double? Position, double? Duration, DateTimeOffset? UpdatedAt,
    bool UpTo = false, // MEDIA-27: watched, with every downloaded episode before it
    DateTimeOffset? On = null); // MEDIA-101: when it was, if not now; with Watched false that time is taken back

/// <summary>My Media: every Sonarr and Radarr instance's playable titles together.</summary>
public static class MediaEndpoints
{
    /// <summary>MEDIA-04: every title this account may see, with how far it is in each.</summary>
    internal static async Task<MediaTitles> Titles(HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, bool? refresh, CancellationToken ct)
    {
        var progress = await Progress(db, ctx, ct);
        var mine = await Listed(db, ctx, ct);
        var user = LikeEndpoints.UserId(ctx);
        var onLists = (await db.NamedListItems.AsNoTracking().Where(x => db.NamedLists.Where(ListEndpoints.Seen(user)).Any(l => l.Id == x.ListId)).Select(x => new { x.InstanceId, x.ItemId }).Distinct().ToListAsync(ct))
            .ToLookup(x => x.InstanceId, x => x.ItemId);
        var read = await Every<List<MediaTitle>>(db, arr, ct, async (i, name, client) =>
        {
            var also = mine[i.Id].Select(l => l.ItemId).Concat(onLists[i.Id]).ToHashSet(); // MEDIA-66
            if (i.App == ArrApp.Sonarr)
            {
                var shows = await Series(ctx, cache, i, client, refresh, ct);
                return ([shows], Shows(i, name, shows.Value, await Left(cache, i, client, shows.Value, progress[i.Id], ct), progress[i.Id], also));
            }
            var movies = await Films(ctx, cache, i, client, refresh, ct);
            return ([movies], Movies(i, name, movies.Value, progress[i.Id], also));
        });
        var hidden = await Hidden(db, user, ct);
        var listed = mine.SelectMany(g => g).ToDictionary(l => (l.InstanceId, l.ItemId), l => (At: MediaPlan.Utc(l.CreatedAt), l.Place));
        return new MediaTitles([.. read.SelectMany(r => r.Value ?? []).Select(t => listed.TryGetValue((t.InstanceId, t.Id), out var l) ? t with { Listed = l.At, Place = l.Place } : t).Select(t => hidden.ContainsKey((t.InstanceId, t.Id)) ? t with { Hidden = true } : t)], Unreachable(ctx.Response, read));
    }

    public static void MapMediaEndpoints(this IEndpointRouteBuilder app)
    {
        // Where a user's app finds the libraries (/api/status is for admins).
        app.MapGet("/api/media/sources", async (HuntarrDb db, CancellationToken ct) => (await db.Instances.AsNoTracking().Where(i => i.DeletedAt == null && i.Enabled).ToListAsync(ct))
            .OrderBy(i => i.App).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Select(i => new MediaSource(i.Id, i.App, i.Name, i.Primary)));

        // shortcut: every title in one answer, filtered in the browser, as the library pages do; page it if huge libraries make it slow.
        app.MapGet("/api/media/titles", (bool? refresh, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) => Titles(ctx, db, arr, cache, refresh, ct));

        // MEDIA-19: apart from the titles, which don't wait for it: Sonarr lists files per show only, so that's a call per show the first time.
        // No cache headers: they would make the page ask Sonarr for every show again. Imports refresh what they touch (CACHE-05).
        app.MapGet("/api/media/codecs", async (HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var read = await Every<List<ShowCodecs>>(db, arr, ct, async (i, _, client) =>
            {
                var found = new ConcurrentBag<ShowCodecs>();
                if (i.App != ArrApp.Sonarr) return ([], []);
                var shows = await Series(ctx, cache, i, client, false, ct);
                await Parallel.ForEachAsync(shows.Value.Where(s => s.Statistics?.EpisodeFileCount > 0), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (s, token) =>
                {
                    try
                    {
                        var files = (await LibraryEndpoints.Episodes(cache, i, client, s.Id, false, token)).Value.Files;
                        found.Add(new(i.Id, s.Id, [.. files.Select(f => MediaPlan.Codec(f.Path, f.MediaInfo)).OfType<string>().CountBy(c => c)
                            .OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Key)],
                            files.Select(f => MediaPlan.Uhd(f.MediaInfo)).OfType<string>().Distinct().OrderBy(u => u switch { "4K HDR" => 0, "4K" => 1, _ => 2 }).FirstOrDefault()));
                    }
                    catch (Exception) when (!token.IsCancellationRequested) { } // this show goes without
                });
                return ([], [.. found]);
            });
            return read.SelectMany(r => r.Value ?? []);
        });

        // MEDIA-64: apart from the titles too. From the media scan; of a movie it hasn't read, what Radarr says.
        app.MapGet("/api/media/languages", async (HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var known = new Dictionary<Guid, Dictionary<int, TrackLanguages>>();
            foreach (var i in await db.Instances.Where(i => i.DeletedAt == null && i.Enabled && (i.App == ArrApp.Sonarr || i.App == ArrApp.Radarr)).Select(i => i.Id).ToListAsync(ct)) known[i] = await TrackLanguages.Titles(db, i, ct);
            var read = await Every<List<TitleLanguages>>(db, arr, ct, async (i, _, client) =>
            {
                var scanned = known.GetValueOrDefault(i.Id) ?? [];
                IEnumerable<(int Id, TrackLanguages? Of)> all = i.App == ArrApp.Radarr
                    ? (await Films(ctx, cache, i, client, false, ct)).Value.Where(m => m.HasFile).Select(m => (m.Id, (TrackLanguages?)(scanned.GetValueOrDefault(m.Id) ?? TrackLanguages.Of(m.MovieFile?.MediaInfo))))
                    : (await Series(ctx, cache, i, client, false, ct)).Value.Where(s => s.Statistics?.EpisodeFileCount > 0).Select(s => (s.Id, scanned.GetValueOrDefault(s.Id)));
                return ([], [.. all.Where(t => t.Of is { } l && l.Audio.Count + l.Subtitles.Count > 0).Select(t => new TitleLanguages(i.Id, t.Id, t.Of!.Audio, t.Of.Subtitles))]);
            });
            return read.SelectMany(r => r.Value ?? []);
        });

        // MEDIA-66
        app.MapGet("/api/media/{id:guid}/coming/{itemId:int}", (Guid id, int itemId, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Radarr, id, db, arr, ct, async (client, i) =>
            {
                if ((await Films(ctx, cache, i, client, false, ct)).Value.Find(m => m.Id == itemId) is not { } m) return Results.NotFound();
                List<ArrQueueEndpoints.Coming> coming = [];
                try { coming = [.. (await ArrQueueEndpoints.Downloads(client, ct)).Where(c => c.MediaId == itemId).DistinctBy(c => c.Download)]; }
                catch (Exception) when (!ct.IsCancellationRequested) { } // the rest is worth saying without
                var size = coming.Sum(c => c.Size);
                return Results.Ok(new MovieComing(Release.Movie(m.InCinemas, m.DigitalRelease, m.PhysicalRelease, m.Status, clock.GetUtcNow()),
                    size > 0 ? (double)(size - coming.Sum(c => c.Left)) / size : null, coming.Max(c => c.Time) is { } left ? (int)left.TotalSeconds : null, m.Monitored));
            }));

        app.MapGet("/api/media/home", async (bool? refresh, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            var progress = await Progress(db, ctx, ct);
            var listed = await Listed(db, ctx, ct);
            var leaving = (await LeavingTitles.Going(db).ToListAsync(ct)).ToLookup(l => l.InstanceId); // CLEAN-10
            var read = await Every<MediaRows>(db, arr, ct, async (i, name, client) =>
            {
                // MEDIA-22, 34: whole days, so that the entry is good for the day; "calendar/" has it refreshed with the rest (CACHE-04)
                var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
                string Day(int days) => $"{today.AddDays(days):yyyy-MM-ddTHH:mm:ssZ}";
                List<ICacheResult> parts = [];
                async Task<List<T>> Calendar<T>(int from, string more)
                {
                    try
                    {
                        var found = await cache.Get(i, $"calendar/{Day(from)}/{Day(MediaPlan.SoonDays + 1)}", refresh == true, t => client.Get<List<T>>(
                            $"calendar?start={Day(from)}&end={Day(MediaPlan.SoonDays + 1)}&unmonitored=true{more}", t), ct);
                        parts.Add(found);
                        return found.Value;
                    }
                    catch (Exception) when (!ct.IsCancellationRequested) { return []; } // only its rows go without
                }
                if (i.App == ArrApp.Radarr)
                {
                    var movies = await Films(ctx, cache, i, client, refresh, ct);
                    parts.Add(movies);
                    return (parts, MediaPlan.Movies(i, name, movies.Value, progress[i.Id], listed[i.Id], await Calendar<RadarrCalendarMovie>(0, ""), now) with { Leaving = MediaPlan.Leaving(i, name, movies.Value, leaving[i.Id]) });
                }
                var shows = await Series(ctx, cache, i, client, refresh, ct);
                parts.Add(shows);
                List<SonarrImport> imports = [];
                try
                {
                    // eventType 3: downloadFolderImported. Without a date, so that a quiet month still has its row.
                    var found = await cache.Get(i, "imports", refresh == true, t => client.Get<SonarrImportsIn>(
                        $"history?page=1&pageSize={MediaPlan.Imports}&sortKey=date&sortDirection=descending&eventType=3&includeEpisode=true", t), ct);
                    parts.Add(found);
                    imports = found.Value.Records ?? [];
                }
                catch (Exception) when (!ct.IsCancellationRequested) { } // only that row goes without
                var calendar = await Calendar<SonarrCalendarIn>(-MediaPlan.AiredDays, "&includeSeries=true");
                var going = new ConcurrentBag<MediaCard>();
                await Parallel.ForEachAsync(MediaPlan.Begun(shows.Value, progress[i.Id]), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (show, token) =>
                {
                    try
                    {
                        var episodes = await LibraryEndpoints.Episodes(cache, i, client, show.Id, false, token);
                        if (MediaPlan.GoOn(i, name, show, LibraryEndpoints.Over(episodes.Value.Episodes, await LibraryEndpoints.PlexEpisodes(cache, i, client, show.Id, token)), progress[i.Id]) is { } card) going.Add(card);
                    }
                    catch (Exception) when (!token.IsCancellationRequested) { } // this show isn't there until Sonarr answers
                });
                return (parts, new MediaRows([.. going], MediaPlan.Listed(i, name, shows.Value, listed[i.Id]), [], MediaPlan.Episodes(i, name, shows.Value, imports),
                    MediaPlan.Aired(i, name, shows.Value, calendar, now), MediaPlan.Soon(i, name, shows.Value, calendar, now), MediaPlan.Leaving(i, name, shows.Value, leaving[i.Id])));
            });
            static List<MediaCard> Newest(IEnumerable<MediaCard> cards) => [.. cards.OrderByDescending(c => c.At).Take(MediaPlan.Most)];
            var rows = read.Select(r => r.Value).OfType<MediaRows>().ToList();
            return new MediaHome(Newest(rows.SelectMany(r => r.Continue)), Newest(rows.SelectMany(r => r.List)), Newest(rows.SelectMany(r => r.Movies)),
                Newest(rows.SelectMany(r => r.Episodes)), Newest(rows.SelectMany(r => r.Aired)), [.. rows.SelectMany(r => r.Soon).OrderBy(c => c.At).Take(MediaPlan.Most)], Unreachable(ctx.Response, read),
                [.. rows.SelectMany(r => r.Leaving ?? []).OrderBy(c => c.At)]);
        });

        // MEDIA-31
        app.MapGet("/api/media/history", (int? page, string? q, string? kind, string? month, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) => History(LikeEndpoints.UserId(ctx), page, q, kind, month, ctx, db, arr, cache, ct));

        // MEDIA-35: out of the history. An entry is all with its moment. When it was the last time, the title goes back to the time before (WATCH-56), or without one is no longer watched.
        app.MapDelete("/api/media/{id:guid}/history", async (Guid id, [FromQuery(Name = "series_id")] int? seriesId, [FromQuery(Name = "movie_id")] int? movieId, DateTimeOffset at,
            HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            if (seriesId is > 0 == movieId is > 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["series_id"] = ["Either series_id or movie_id is required."] });
            var (user, moment) = (LikeEndpoints.UserId(ctx), at.UtcDateTime);
            var entry = db.WatchProgress.Where(p => p.UserId == user && p.InstanceId == id && p.UpdatedAt == moment && (seriesId > 0 ? p.SeriesId == seriesId : p.SeriesId == 0 && p.ItemId == movieId));
            var rows = await entry.ToListAsync(ct);
            var mine = db.PastViewings.Where(v => v.UserId == user && v.InstanceId == id);
            var past = await mine.Where(v => v.At == moment && (seriesId > 0 ? v.SeriesId == seriesId : v.SeriesId == 0 && v.ItemId == movieId)).ToListAsync(ct);
            var items = rows.Select(p => p.ItemId).Union(past.Select(v => v.ItemId)).ToList();
            var others = (await mine.Where(v => items.Contains(v.ItemId) && v.At != moment).ToListAsync(ct)).ToLookup(v => v.ItemId);
            DateOnly Day(DateTime when) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(when, DateTimeKind.Utc), clock.LocalTimeZone));
            foreach (var item in items) // MEDIA-41: the time spent on it, but not on another viewing
            {
                var (from, to) = (others[item].Where(v => v.At < moment).Select(v => (DateOnly?)Day(v.At)).Max() ?? DateOnly.MinValue, rows.Exists(p => p.ItemId == item) ? DateOnly.MaxValue : Day(moment));
                await db.WatchedTimes.Where(t => t.UserId == user && t.InstanceId == id && t.ItemId == item && t.Day > from && t.Day <= to).ExecuteDeleteAsync(ct);
            }
            foreach (var row in rows)
                if (others[row.ItemId].MaxBy(v => v.At) is { } last)
                {
                    (row.Watched, row.Position, row.Duration, row.UpdatedAt, row.PlexAt) = (true, 0, last.Duration, last.At, last.At); // Plex isn't told: it was, then
                    db.Remove(last);
                }
                else db.Remove(row);
            db.RemoveRange(past);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new PastBody(seriesId ?? 0, at, [.. past.Select(v => new PastItem(v.ItemId, v.Duration))]));
        });
        // Takes back removing a time before the last one.
        app.MapPut("/api/media/{id:guid}/history", async (Guid id, PastBody body, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var (user, moment) = (LikeEndpoints.UserId(ctx), body.At.UtcDateTime);
            if (await App(db, id, ct) is not { } kind) return Results.NotFound();
            if (body.Items is not { Count: > 0 and <= 5000 } || kind == ArrApp.Sonarr != body.SeriesId > 0 || moment > clock.GetUtcNow().UtcDateTime || body.Items.Exists(i => i.ItemId <= 0 || i.Duration is not >= 0))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["items"] = ["What was watched, and when."] });
            var there = (await db.PastViewings.Where(v => v.UserId == user && v.InstanceId == id && v.At == moment).Select(v => v.ItemId).ToListAsync(ct)).ToHashSet();
            db.PastViewings.AddRange(body.Items.Where(i => there.Add(i.ItemId)).Select(i => new PastViewing { UserId = user, InstanceId = id, ItemId = i.ItemId, SeriesId = body.SeriesId, Duration = i.Duration, At = moment }));
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        // MEDIA-105: an entry of the history to another day: all that was watched at that moment.
        app.MapPost("/api/media/{id:guid}/history/move", async (Guid id, MovedBody body, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            if (body.SeriesId is > 0 == body.MovieId is > 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["series_id"] = ["Either series_id or movie_id is required."] });
            var (user, from, to) = (LikeEndpoints.UserId(ctx), body.At.UtcDateTime, body.To.UtcDateTime);
            if (to > clock.GetUtcNow().UtcDateTime || to.Year < 1900) return Results.ValidationProblem(new Dictionary<string, string[]> { ["to"] = ["Pick a day that has been."] });
            var (series, movie) = (body.SeriesId ?? 0, body.MovieId ?? 0);
            var rows = await db.WatchProgress.Where(p => p.UserId == user && p.InstanceId == id && p.SeriesId == series && (series > 0 || p.ItemId == movie)).ToListAsync(ct);
            var past = await db.PastViewings.Where(v => v.UserId == user && v.InstanceId == id && v.SeriesId == series && (series > 0 || v.ItemId == movie)).ToListAsync(ct);
            var (last, before) = (rows.FindAll(p => p.UpdatedAt == from && Rewatch.Over(p)), past.FindAll(v => v.At == from));
            if (last.Count + before.Count == 0) return Results.Json(new { error = "This isn't in your history any more." }, statusCode: StatusCodes.Status404NotFound);
            var moved = last.Select(p => p.ItemId).Concat(before.Select(v => v.ItemId)).ToHashSet();
            if (from != to && (rows.Exists(p => moved.Contains(p.ItemId) && p.UpdatedAt == to) || past.Exists(v => moved.Contains(v.ItemId) && v.At == to)))
                return Results.Json(new { error = "It is in your history at that very moment already." }, statusCode: StatusCodes.Status409Conflict);
            foreach (var row in last) (row.UpdatedAt, row.PlexAt) = (to, to); // Plex isn't told: it knows of it
            foreach (var v in before) v.At = to;
            // the last time is the place's (WATCH-56), so the two may change places
            var times = past.ToLookup(v => v.ItemId);
            foreach (var row in rows.Where(Rewatch.Over))
                if (times[row.ItemId].MaxBy(v => v.At) is { } newest && newest.At > row.UpdatedAt)
                    (row.UpdatedAt, row.PlexAt, row.Duration, newest.At, newest.Duration) = (newest.At, newest.At, newest.Duration, row.UpdatedAt, row.Duration);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        // WATCH-56: a show from its first episode again: nothing of it is watched any more, but when it was stays in the history.
        app.MapPost("/api/media/{id:guid}/again/{seriesId:int}", async (Guid id, int seriesId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (seriesId <= 0 || await App(db, id, ct) != ArrApp.Sonarr) return Results.NotFound();
            var rows = await db.WatchProgress.Where(p => p.UserId == user && p.InstanceId == id && p.SeriesId == seriesId).ToListAsync(ct);
            var kept = (await db.PastViewings.Where(v => v.UserId == user && v.InstanceId == id && v.SeriesId == seriesId).Select(v => v.ItemId).ToListAsync(ct)).ToHashSet();
            db.PastViewings.AddRange(rows.Where(p => Rewatch.Over(p) || p.Watched && !kept.Contains(p.ItemId)).Select(Rewatch.Of));
            db.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        app.MapDelete("/api/media/history", async (HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            removed.Keep(user, new ClearedHistory(await db.WatchProgress.AsNoTracking().Where(p => p.UserId == user).ToListAsync(ct), await db.PastViewings.AsNoTracking().Where(v => v.UserId == user).ToListAsync(ct),
                await db.WatchedTimes.AsNoTracking().Where(t => t.UserId == user).ToListAsync(ct)), user); // MEDIA-109
            await db.WatchedTimes.Where(t => t.UserId == user).ExecuteDeleteAsync(ct); // MEDIA-41
            await db.PastViewings.Where(v => v.UserId == user).ExecuteDeleteAsync(ct); // WATCH-56
            await db.WatchProgress.Where(p => p.UserId == user).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
        // MEDIA-109: takes clearing back. What was played since stays, and is the last time.
        app.MapPost("/api/media/history/restore", async (HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (removed.Take<ClearedHistory>(user, user) is not { } was) return Results.Json(new { error = "It can't be brought back any more." }, statusCode: StatusCodes.Status404NotFound);
            var places = await db.WatchProgress.Where(p => p.UserId == user).ToDictionaryAsync(p => (p.InstanceId, p.ItemId), ct);
            var past = (await db.PastViewings.AsNoTracking().Where(v => v.UserId == user).Select(v => new { v.InstanceId, v.ItemId, v.At }).ToListAsync(ct)).Select(v => (v.InstanceId, v.ItemId, v.At)).ToHashSet();
            var times = await db.WatchedTimes.Where(t => t.UserId == user).ToDictionaryAsync(t => (t.InstanceId, t.ItemId, t.Day), ct);
            foreach (var p in was.Places)
                if (!places.TryGetValue((p.InstanceId, p.ItemId), out var now)) { p.Id = 0; db.Add(p); }
                else
                {
                    now.Watched |= p.Watched;
                    if (Rewatch.Over(p) && past.Add((p.InstanceId, p.ItemId, p.UpdatedAt))) db.Add(Rewatch.Of(p));
                }
            foreach (var v in was.Past.Where(v => past.Add((v.InstanceId, v.ItemId, v.At)))) { v.Id = 0; db.Add(v); }
            foreach (var t in was.Times)
                if (times.TryGetValue((t.InstanceId, t.ItemId, t.Day), out var today)) today.Seconds += t.Seconds;
                else { t.Id = 0; db.Add(t); }
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // MEDIA-32: apart from the title's page, which doesn't wait for it. What a source can't say is left out.
        app.MapGet("/api/media/{id:guid}/more/{itemId:int}", (Guid id, int itemId, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, IHttpClientFactory http,
                TimeProvider clock, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, i) =>
            {
                if (i.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                Task<T?> Kept<T>(string key, Func<CancellationToken, Task<T>> fetch) where T : class => KeptMore(cache, i, key, fetch, ct);
                Task<Tmdb.More?> FromTmdb(int tmdbId) => TmdbMore(cache, i, http, general, clock, tmdbId, ct);
                static List<MediaPerson> Faces(IEnumerable<MediaPerson> cast) =>
                    [.. cast.Select(p => p with { Role = string.IsNullOrWhiteSpace(p.Role) ? null : p.Role, Picture = MediaPlan.Face(p.Picture) })];
                var progress = (await Progress(db, ctx, ct))[id];
                var hidden = (await Hidden(db, LikeEndpoints.UserId(ctx), ct)).Keys.Where(h => h.Item1 == id).Select(h => h.Item2).ToHashSet(); // MEDIA-97
                if (i.App == ArrApp.Radarr)
                {
                    var movies = (await Films(ctx, cache, i, client, false, ct)).Value;
                    if (movies.Find(m => m.Id == itemId) is not { } movie) return Results.NotFound();
                    var credits = Kept($"crew/{itemId}", t => client.Get<List<RadarrCredit>>($"credit?movieId={itemId}", t));
                    var tmdb = await FromTmdb(movie.TmdbId);
                    var cast = (await credits ?? []).Where(c => c.Type == "cast" && !string.IsNullOrWhiteSpace(c.PersonName)).OrderBy(c => c.Order).Take(MediaPlan.Most)
                        .Select(c => new MediaPerson(c.PersonName!, c.Character, c.Images?.Find(x => x.CoverType == "headshot")?.RemoteUrl, general.HasTmdbApiKey ? c.PersonTmdbId : 0)).ToList();
                    var directors = (await credits ?? []).Where(c => c is { Type: "crew", Job: "Director" } && !string.IsNullOrWhiteSpace(c.PersonName)).DistinctBy(c => c.PersonName)
                        .Select(c => new MediaPerson(c.PersonName!, null, null, general.HasTmdbApiKey ? c.PersonTmdbId : 0)).ToList();
                    var others = movies.Where(m => m.HasFile && m.Id != itemId).ToList();
                    var together = movie.Collection is { TmdbId: > 0 } c ? others.Where(m => m.Collection?.TmdbId == c.TmdbId).OrderBy(m => m.Year).ToList() : [];
                    return Results.Ok(new MediaMore(MediaPlan.Trailer(movie.YouTubeTrailerId) ?? MediaPlan.Trailer(tmdb?.Trailer), Faces(cast.Count > 0 ? cast : tmdb?.Cast ?? []), movie.Collection?.Title,
                        Movies(i, null, together, progress),
                        Movies(i, null, Alike(movie, others.Except(together).Where(m => !hidden.Contains(m.Id)), tmdb), progress), directors.Count > 0 ? directors : tmdb?.Makers ?? []));
                }
                var shows = (await Series(ctx, cache, i, client, false, ct)).Value;
                if (shows.Find(s => s.Id == itemId) is not { } show) return Results.NotFound();
                var more = await FromTmdb(show.TmdbId);
                var alike = Alike(show, shows.Where(s => !hidden.Contains(s.Id)), more);
                return Results.Ok(new MediaMore(MediaPlan.Trailer(more?.Trailer), Faces(more?.Cast ?? []), null, [], Shows(i, null, alike, await Left(cache, i, client, alike, progress, ct), progress), more?.Makers ?? []));
            }));

        // MEDIA-37: apart from Home's other rows, which don't wait for TMDB. Of the titles watched last, those with enough like them that weren't watched.
        app.MapGet("/api/media/because", async (HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var progress = await Progress(db, ctx, ct);
            var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var user = LikeEndpoints.UserId(ctx);
            var thumbs = (await db.TitleRatings.AsNoTracking().Where(r => r.UserId == user).ToListAsync(ct)).ToLookup(r => r.InstanceId); // MEDIA-40
            var hidden = await Hidden(db, user, ct);
            var read = await Every<List<(DateTime At, MediaBecause Row)>>(db, arr, ct, async (i, _, client) =>
            {
                var rows = new List<(DateTime, MediaBecause)>();
                var last = MediaPlan.Sources(progress[i.Id], thumbs[i.Id]);
                var down = thumbs[i.Id].Where(r => !r.Up).Select(r => r.ItemId).Concat(hidden.Keys.Where(h => h.Item1 == i.Id).Select(h => h.Item2)).ToHashSet();
                if (last.Count == 0) return ([], rows);
                var begun = progress[i.Id].Select(p => p.SeriesId > 0 ? p.SeriesId : p.ItemId).Concat(down).ToHashSet();
                if (i.App == ArrApp.Radarr)
                {
                    var movies = (await Films(ctx, cache, i, client, false, ct)).Value;
                    foreach (var (id, at, liked) in last)
                        if (movies.Find(m => m.Id == id) is { } movie)
                            rows.Add((at, new(movie.Title, Movies(i, null, Alike(movie, movies.Where(m => m.HasFile && m.Id != id && !begun.Contains(m.Id)), await TmdbMore(cache, i, http, general, clock, movie.TmdbId, ct)), []), liked)));
                    return ([], rows);
                }
                var shows = (await Series(ctx, cache, i, client, false, ct)).Value;
                foreach (var (id, at, liked) in last)
                    if (shows.Find(s => s.Id == id) is { } show)
                        rows.Add((at, new(show.Title, Shows(i, null, Alike(show, shows.Where(s => !begun.Contains(s.Id)), await TmdbMore(cache, i, http, general, clock, show.TmdbId, ct)), new Dictionary<int, int>(), []), liked)));
                return ([], rows);
            });
            // each title in the first row that has it
            var shown = new HashSet<(Guid, int)>();
            return read.SelectMany(r => r.Value ?? []).OrderByDescending(r => r.Row.Liked).ThenByDescending(r => r.At).Select(r => r.Row with { Titles = [.. r.Row.Titles.Where(t => !shown.Contains((t.InstanceId, t.Id)))] })
                .Where(r => r.Titles.Count >= MediaPlan.BecauseLeast).Select(r =>
                {
                    shown.UnionWith(r.Titles.Select(t => (t.InstanceId, t.Id)));
                    return r;
                }).Take(MediaPlan.BecauseRows).ToList();
        });

        // MEDIA-43
        app.MapGet("/api/media/ratings", async (HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var progress = await Progress(db, ctx, ct);
            var user = LikeEndpoints.UserId(ctx);
            var thumbs = (await db.TitleRatings.AsNoTracking().Where(r => r.UserId == user).ToListAsync(ct)).ToDictionary(r => (r.InstanceId, r.ItemId));
            var hidden = await Hidden(db, user, ct);
            bool Shown(Guid instance, int item) => thumbs.ContainsKey((instance, item)) || hidden.ContainsKey((instance, item));
            var read = await Every<List<MediaTitle>>(db, arr, ct, async (i, name, client) =>
            {
                if (!thumbs.Keys.Concat(hidden.Keys).Any(k => k.Item1 == i.Id)) return ([], []);
                if (i.App == ArrApp.Radarr)
                {
                    var movies = await Films(ctx, cache, i, client, false, ct);
                    return ([movies], Movies(i, name, [.. movies.Value.Where(m => Shown(i.Id, m.Id))], progress[i.Id]));
                }
                var shows = await Series(ctx, cache, i, client, false, ct);
                var mine = shows.Value.Where(s => Shown(i.Id, s.Id)).ToList();
                return ([shows], Shows(i, name, mine, await Left(cache, i, client, mine, progress[i.Id], ct), progress[i.Id]));
            });
            var titles = read.SelectMany(r => r.Value ?? []).ToList();
            var all = titles.Where(t => thumbs.ContainsKey((t.InstanceId, t.Id))).Select(t => (Title: t, Thumb: thumbs[(t.InstanceId, t.Id)])).OrderByDescending(t => t.Thumb.CreatedAt).ToLookup(t => t.Thumb.Up, t => t.Title);
            return new MediaThumbs([.. all[true]], [.. all[false]], Unreachable(ctx.Response, read), [.. titles.Where(t => hidden.ContainsKey((t.InstanceId, t.Id))).OrderByDescending(t => hidden[(t.InstanceId, t.Id)])]);
        });

        // USERS-37: for admins.
        app.MapGet("/api/media/{id:guid}/age/{itemId:int}", (Guid id, int itemId, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TitleAges ages, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, i) =>
            {
                var rating = i.App == ArrApp.Radarr ? (await Films(ctx, cache, i, client, false, ct)).Value.Find(m => m.Id == itemId)?.Certification
                    : i.App == ArrApp.Sonarr ? (await Series(ctx, cache, i, client, false, ct)).Value.Find(s => s.Id == itemId)?.Certification : null;
                return Results.Ok(new TitleAgeOut(ages.Of(id, itemId), string.IsNullOrWhiteSpace(rating) ? null : rating, AgeLimit.AgeOf(rating), await db.Users.AnyAsync(u => u.MaxAge != null, ct)));
            }));
        app.MapPut("/api/media/{id:guid}/age/{itemId:int}", async (Guid id, int itemId, TitleAgeBody body, HuntarrDb db, TitleAges ages, CancellationToken ct) =>
        {
            if (body.Age is < 0 or > AgeLimit.Highest + 1) return Results.ValidationProblem(new Dictionary<string, string[]> { ["age"] = [$"An age from 0 to {AgeLimit.Highest + 1}, or none."] });
            if (await App(db, id, ct) is null) return Results.NotFound();
            var row = await db.TitleAges.FindAsync([id, itemId], ct);
            if (body.Age is not { } age) { if (row is not null) db.TitleAges.Remove(row); }
            else if (row is not null) row.Age = age;
            else db.TitleAges.Add(new() { InstanceId = id, ItemId = itemId, Age = age });
            await db.SaveChangesAsync(ct);
            ages.Changed();
            return Results.NoContent();
        });

        // MEDIA-38
        app.MapGet("/api/media/collections", async (bool? refresh, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var progress = await Progress(db, ctx, ct);
            var asked = await RequestEndpoints.Asked(db, LikeEndpoints.UserId(ctx), ct);
            var read = await Every<List<MediaCollection>>(db, arr, ct, async (i, name, client) =>
            {
                if (i.App != ArrApp.Radarr) return ([], []);
                var movies = await Films(ctx, cache, i, client, refresh, ct);
                // MEDIA-46: an extra, so the page does without when Radarr can't tell; with an age limit nobody knows whether a film that isn't here is allowed
                RadarrCollectionsIn? all = null;
                if (AgeLimit.Of(ctx) is null)
                    try { all = (await LibraryEndpoints.FilmSeries(cache, i, client, refresh == true, ct)).Value; }
                    catch (Exception) when (!ct.IsCancellationRequested) { }
                var ours = movies.Value.Select(m => m.TmdbId).Concat(all?.Excluded ?? []).ToHashSet();
                List<MissingFilm> Missing(IEnumerable<RadarrMovieIn> films)
                {
                    var ids = films.Select(m => m.TmdbId).Where(t => t > 0).ToHashSet();
                    return [.. (all?.Collections.Find(c => c.Movies?.Exists(m => ids.Contains(m.TmdbId)) == true)?.Movies ?? [])
                        .Where(m => m.TmdbId > 0 && m.Status is "inCinemas" or "released" && !ours.Contains(m.TmdbId)).OrderBy(m => m.Year)
                        .Select(m => new MissingFilm(i.Id, m.TmdbId, m.Title, m.Year, MediaPlan.Face(m.Images?.Find(x => x.CoverType == "poster")?.RemoteUrl), asked.Contains((i.Id, m.TmdbId))))];
                }
                return ([movies], [.. movies.Value.Where(m => m.HasFile && m.Collection is { TmdbId: > 0 }).GroupBy(m => m.Collection!.TmdbId).Where(g => g.Count() > 1)
                    .Select(g => new MediaCollection(i.Id, g.Key, g.First().Collection!.Title ?? g.First().Title, Movies(i, name, [.. g.OrderBy(m => m.Year)], progress[i.Id]), Missing(g)))]);
            });
            return new MediaCollections([.. read.SelectMany(r => r.Value ?? [])], Unreachable(ctx.Response, read));
        });

        // MEDIA-44: what someone of a cast is in, of what is here. TMDB knows what that is, so nothing links here without its key.
        // MEDIA-60: who has that name and is in something here. TMDB says what they are in, kept for a week with the person's page.
        app.MapGet("/api/media/people", async (string? q, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            const int most = 4;
            q = q is null ? "" : SearchQuery.Plain(q);
            var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            if (q.Length is < 3 or > 100 || !general.HasTmdbApiKey) return [];
            List<Tmdb.Found> found;
            try { found = [.. (await Tmdb.FindPeople(http, general.TmdbApiKey, q, general, clock, ct)).Take(most)]; }
            catch (Exception) when (!ct.IsCancellationRequested) { return []; } // the rest of the search is worth having without
            var read = found.Count == 0 ? [] : await Every<List<MediaPersonHit>>(db, arr, ct, async (i, _, client) =>
            {
                var here = i.App == ArrApp.Radarr ? (await Films(ctx, cache, i, client, false, ct)).Value.Where(m => m.HasFile).Select(m => m.TmdbId).ToHashSet()
                    : [.. (await Series(ctx, cache, i, client, false, ct)).Value.Where(s => s.Statistics?.EpisodeFileCount > 0).Select(s => s.TmdbId)];
                var hits = await Task.WhenAll(found.Select(async p =>
                    await KeptMore(cache, i, $"person/{p.Id}", t => Tmdb.GetPerson(http, general.TmdbApiKey, p.Id, general, clock, t), ct) is { } who
                        ? new MediaPersonHit(p.Id, p.Name, MediaPlan.Face(p.Picture), p.Known, (i.App == ArrApp.Radarr ? who.Movies : who.Shows).Count(here.Contains)) : null));
                return ([], [.. hits.OfType<MediaPersonHit>().Where(h => h.Titles > 0)]);
            });
            return read.SelectMany(r => r.Value ?? []).GroupBy(h => h.Id).Select(g => g.First() with { Titles = g.Sum(h => h.Titles) }).OrderByDescending(h => h.Titles).ToList();
        });

        app.MapGet("/api/media/people/{personId:int}", async (int personId, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            if (personId <= 0 || !general.HasTmdbApiKey) return Results.NotFound();
            var progress = await Progress(db, ctx, ct);
            Tmdb.Person? person = null;
            var (first, asked, missing) = (AgeLimit.Of(ctx) is null ? await RequestEndpoints.First(db, ArrApp.Radarr, ct) : null, await RequestEndpoints.Asked(db, LikeEndpoints.UserId(ctx), ct), new List<MissingFilm>());
            var read = await Every<List<MediaTitle>>(db, arr, ct, async (i, name, client) =>
            {
                if (await KeptMore(cache, i, $"person/{personId}", t => Tmdb.GetPerson(http, general.TmdbApiKey, personId, general, clock, t), ct) is not { } who) return ([], []);
                person = who;
                if (i.App == ArrApp.Radarr)
                {
                    var movies = await Films(ctx, cache, i, client, false, ct);
                    if (i.Id == first) // MEDIA-46: asked for there
                    {
                        var ours = movies.Value.Select(m => m.TmdbId).ToHashSet();
                        missing = [.. who.Films.Where(f => !ours.Contains(f.Id)).Take(20).Select(f => new MissingFilm(i.Id, f.Id, f.Title, f.Year, f.Poster, asked.Contains((i.Id, f.Id))))];
                    }
                    return ([movies], Movies(i, name, [.. movies.Value.Where(m => who.Movies.Contains(m.TmdbId))], progress[i.Id]));
                }
                var shows = await Series(ctx, cache, i, client, false, ct);
                var theirs = shows.Value.Where(s => who.Shows.Contains(s.TmdbId)).ToList();
                return ([shows], Shows(i, name, theirs, await Left(cache, i, client, theirs, progress[i.Id], ct), progress[i.Id]));
            });
            return person is { Name.Length: 0 } ? Results.NotFound() : Results.Ok(new MediaPersonPage(person?.Name, MediaPlan.Face(person?.Picture),
                [.. read.SelectMany(r => r.Value ?? []).OrderByDescending(t => t.Year)], Unreachable(ctx.Response, read), missing));
        });

        // USERS-26
        app.MapGet("/api/media/artists", async (bool? refresh, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var read = await Every<List<MediaArtist>>(db, arr, ct, async (i, name, client) =>
            {
                var artists = await LibraryEndpoints.Artists(cache, i, client, refresh == true, ct);
                return ([artists], [.. artists.Value.Where(a => a.Statistics?.TrackFileCount > 0)
                    .Select(a => new MediaArtist(i.Id, name, a.Id, a.ArtistName, SearchIndex.Cover(i.Id, a.Images, "poster"), a.Statistics!.TrackFileCount, a.Genres ?? []))]);
            }, music: true);
            return new MediaArtists([.. read.SelectMany(r => r.Value ?? [])], Unreachable(ctx.Response, read));
        });

        // MEDIA-36: albums: the newest here, and by what this user played.
        app.MapGet("/api/media/albums", async (bool? refresh, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var plays = await AlbumPlays(LikeEndpoints.UserId(ctx), db, ct);
            var read = await Every<List<MediaAlbumCard>>(db, arr, ct, async (i, name, client) =>
            {
                var artists = LibraryEndpoints.Artists(cache, i, client, refresh == true, ct);
                var albums = LibraryEndpoints.AllAlbums(cache, i, client, refresh == true, ct);
                await Task.WhenAll(artists, albums);
                var names = artists.Result.Value.ToDictionary(a => a.Id, a => a.ArtistName);
                return ([artists.Result, albums.Result], [.. albums.Result.Value.Where(a => a.Statistics?.TrackFileCount > 0 && names.ContainsKey(a.ArtistId))
                    .Select(a => new MediaAlbumCard(i.Id, name, a.Id, a.Title, a.ArtistId, names[a.ArtistId], SearchIndex.Cover(i.Id, a.Images, "cover"), a.Added))]);
            }, music: true);
            var all = read.SelectMany(r => r.Value ?? []).ToList();
            var played = all.Where(a => plays.ContainsKey((a.InstanceId, a.Id))).ToList();
            (int Count, DateTime Last) Of(MediaAlbumCard a) => plays[(a.InstanceId, a.Id)];
            return new MediaAlbums([.. all.Where(a => a.Added is not null).OrderByDescending(a => a.Added).Take(MediaPlan.Most)], [.. played.OrderByDescending(a => Of(a).Last).Take(MediaPlan.Most)],
                [.. played.OrderByDescending(a => Of(a).Count).ThenByDescending(a => Of(a).Last).Take(MediaPlan.Most)], Unreachable(ctx.Response, read));
        });

        // MEDIA-102
        app.MapGet("/api/media/albums/all", async (bool? refresh, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var plays = await AlbumPlays(LikeEndpoints.UserId(ctx), db, ct);
            var read = await Every<List<MediaAlbumRow>>(db, arr, ct, async (i, name, client) =>
            {
                var artists = LibraryEndpoints.Artists(cache, i, client, refresh == true, ct);
                var albums = LibraryEndpoints.AllAlbums(cache, i, client, refresh == true, ct);
                await Task.WhenAll(artists, albums);
                var by = artists.Result.Value.ToDictionary(a => a.Id);
                return ([artists.Result, albums.Result], [.. albums.Result.Value.Where(a => a.Statistics?.TrackFileCount > 0 && by.ContainsKey(a.ArtistId)).Select(a => new MediaAlbumRow(i.Id, name, a.Id, a.Title, a.ArtistId,
                    by[a.ArtistId].ArtistName, SearchIndex.Cover(i.Id, a.Images, "cover"), a.Added, a.ReleaseDate, by[a.ArtistId].Genres ?? [], plays.GetValueOrDefault((i.Id, a.Id)).Count))]);
            }, music: true);
            return new MediaAllAlbums([.. read.SelectMany(r => r.Value ?? [])], Unreachable(ctx.Response, read));
        });

        // USERS-27
        app.MapGet("/api/media/{id:guid}/artists/{artistId:int}", (Guid id, int artistId, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, i) =>
            {
                var artist = LibraryEndpoints.Artist(cache, i, client, artistId, refresh == true, ct);
                var albums = LibraryEndpoints.ArtistAlbums(cache, i, client, artistId, refresh == true, ct);
                await Task.WhenAll(artist, albums);
                ArrCache.Describe(response, artist.Result, albums.Result);
                var a = artist.Result.Value;
                return Results.Ok(new MediaArtistPage(a.Id, a.ArtistName, a.Overview, SearchIndex.Cover(id, a.Images, "poster"),
                    [.. albums.Result.Value.Where(x => x.Statistics?.TrackFileCount > 0).OrderByDescending(x => x.ReleaseDate).ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
                        .Select(x => new MediaArtistAlbum(x.Id, x.Title, x.AlbumType, x.ReleaseDate, SearchIndex.Cover(id, x.Images, "cover"), x.Statistics!.TrackFileCount))], a.Genres ?? []));
            }, item: "artist"));

        // USERS-28: its files say whose album it is, so it and the artist come from what the artist's page keeps.
        app.MapGet("/api/media/{id:guid}/albums/{albumId:int}", (Guid id, int albumId, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, i) =>
            {
                static IResult Gone() => Results.Json(new { error = "Nothing of this album is downloaded." }, statusCode: StatusCodes.Status404NotFound);
                var tracks = await LibraryEndpoints.AlbumTracks(cache, i, client, albumId, refresh == true, ct);
                if (tracks.Value.Files.Find(f => f.ArtistId > 0)?.ArtistId is not { } artistId) return Gone();
                var artist = LibraryEndpoints.Artist(cache, i, client, artistId, refresh == true, ct);
                var albums = LibraryEndpoints.ArtistAlbums(cache, i, client, artistId, refresh == true, ct);
                await Task.WhenAll(artist, albums);
                if (albums.Result.Value.Find(a => a.Id == albumId) is not { } album) return Gone();
                ArrCache.Describe(response, tracks, artist.Result, albums.Result);
                return Results.Ok(new MediaAlbumPage(album.Id, album.Title, album.AlbumType, album.ReleaseDate, SearchIndex.Cover(id, album.Images, "cover"), artistId, artist.Result.Value.ArtistName,
                    [.. tracks.Value.Tracks.Where(t => t.HasFile && t.TrackFileId > 0).OrderBy(t => t.MediumNumber).ThenBy(t => t.AbsoluteTrackNumber)
                        .Select(t => new MediaSong(t.Id, t.TrackFileId, t.MediumNumber, t.TrackNumber, t.Title, t.Duration))]));
            }));

        // MEDIA-15: the page adds ?file=, so the browser asks again once the file is replaced. The path comes from Sonarr, never the request.
        app.MapGet("/api/instances/{id:guid}/series/{seriesId:int}/episodes/{episodeId:int}/picture", (Guid id, int seriesId, int episodeId, HttpResponse response, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, EpisodePictures pictures, CoverCache covers, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Sonarr, id, db, arr, ct, async (client, instance) =>
            {
                response.Headers.CacheControl = "no-store"; // there may be one next time
                var show = (await LibraryEndpoints.Episodes(cache, instance, client, seriesId, false, ct)).Value;
                if (show.Episodes.Find(e => e.Id == episodeId && e.HasFile) is not { } episode || show.Files.Find(f => f.Id == episode.EpisodeFileId) is not { } file)
                    return Results.NotFound();
                // PLEX-10: Plex's own first
                if ((await LibraryEndpoints.PlexEpisodes(cache, instance, client, seriesId, ct)).Find(e => e.Season == episode.SeasonNumber && e.Episode == episode.EpisodeNumber) is { } known
                    && await cache.Plex!.Picture(covers, id, known.Thumb, 640, 360, ct, episode: true) is { } own)
                {
                    response.Headers.CacheControl = "private, max-age=86400";
                    return Results.File(own.Bytes, own.ContentType);
                }
                var path = (await db.GeneralSettings.AsNoTracking().SingleAsync(ct)).LocalPath(ArrApp.Sonarr, file.Path);
                if (path is null || !EncodePaths.VideoExtensions.Contains(Path.GetExtension(path)) || !File.Exists(path = Path.GetFullPath(path))) return Results.NotFound();
                if (await pictures.Get(id, file.Id, path, ct) is not { } picture) return Results.NotFound();
                var jpeg = await File.ReadAllBytesAsync(picture, ct);
                response.Headers.CacheControl = "private, max-age=86400";
                return Results.Bytes(jpeg, "image/jpeg");
            }));

        // MEDIA-14: a movie or a show, as the instance's app says.
        app.MapGet("/api/media/{id:guid}/list/{itemId:int}", async (Guid id, int itemId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            return Results.Ok(new { Listed = await db.MediaList.AnyAsync(l => l.UserId == user && l.InstanceId == id && l.ItemId == itemId, ct) });
        });
        app.MapPut("/api/media/{id:guid}/list/{itemId:int}", async (Guid id, int itemId, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (await App(db, id, ct) is null) return Results.NotFound();
            if (await db.MediaList.AnyAsync(l => l.UserId == user && l.InstanceId == id && l.ItemId == itemId, ct)) return Results.NoContent();
            db.MediaList.Add(new() { UserId = user, InstanceId = id, ItemId = itemId, CreatedAt = clock.GetUtcNow().UtcDateTime, Place = ListEndpoints.After(await db.MediaList.Where(l => l.UserId == user).MaxAsync(l => (int?)l.Place, ct)) });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) when (db.MediaList.Any(l => l.UserId == user && l.InstanceId == id && l.ItemId == itemId)) { } // pressed twice
            return Results.NoContent();
        });
        app.MapDelete("/api/media/{id:guid}/list/{itemId:int}", async (Guid id, int itemId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            await db.MediaList.Where(l => l.UserId == user && l.InstanceId == id && l.ItemId == itemId).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        // MEDIA-40
        app.MapGet("/api/media/{id:guid}/rating/{itemId:int}", async (Guid id, int itemId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            var here = db.TitleRatings.Where(r => r.InstanceId == id && r.ItemId == itemId);
            return new TitleThumb(await here.Where(r => r.UserId == user).Select(r => (bool?)r.Up).SingleOrDefaultAsync(ct),
                [.. (await here.Where(r => r.UserId != user && r.Up).Join(db.Users.Where(u => u.ShowsThumbs), r => r.UserId, u => u.Id, (_, u) => u.Username).ToListAsync(ct)).Order(StringComparer.OrdinalIgnoreCase)],
                await db.HiddenTitles.AnyAsync(h => h.UserId == user && h.InstanceId == id && h.ItemId == itemId, ct));
        });
        // MEDIA-97
        app.MapPut("/api/media/{id:guid}/hidden/{itemId:int}", async (Guid id, int itemId, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            if (await App(db, id, ct) is null) return Results.NotFound();
            var user = LikeEndpoints.UserId(ctx);
            var mine = db.HiddenTitles.Where(h => h.UserId == user && h.InstanceId == id && h.ItemId == itemId);
            if (await mine.AnyAsync(ct)) return Results.NoContent();
            db.HiddenTitles.Add(new() { UserId = user, InstanceId = id, ItemId = itemId, CreatedAt = clock.GetUtcNow().UtcDateTime });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) when (mine.Any()) { } // pressed twice
            return Results.NoContent();
        });
        app.MapDelete("/api/media/{id:guid}/hidden/{itemId:int}", async (Guid id, int itemId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            await db.HiddenTitles.Where(h => h.UserId == user && h.InstanceId == id && h.ItemId == itemId).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
        app.MapPut("/api/media/{id:guid}/rating/{itemId:int}", async (Guid id, int itemId, ThumbBody body, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            if (body.Up is not { } up) return Results.ValidationProblem(new Dictionary<string, string[]> { ["up"] = ["Required."] });
            if (await App(db, id, ct) is null) return Results.NotFound();
            var user = LikeEndpoints.UserId(ctx);
            var mine = db.TitleRatings.Where(r => r.UserId == user && r.InstanceId == id && r.ItemId == itemId);
            Task<int> Set() => mine.ExecuteUpdateAsync(u => u.SetProperty(r => r.Up, up), ct);
            if (await Set() > 0) return Results.NoContent();
            db.TitleRatings.Add(new() { UserId = user, InstanceId = id, ItemId = itemId, Up = up, CreatedAt = clock.GetUtcNow().UtcDateTime });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) when (mine.Any()) { await Set(); } // pressed twice
            return Results.NoContent();
        });
        app.MapDelete("/api/media/{id:guid}/rating/{itemId:int}", async (Guid id, int itemId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            await db.TitleRatings.Where(r => r.UserId == user && r.InstanceId == id && r.ItemId == itemId).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        // NOTIFY-18, 20: the shows and movies this user follows, by name
        app.MapGet("/api/media/following", async (HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            var user = LikeEndpoints.UserId(ctx);
            var mine = (await db.FollowedShows.AsNoTracking().Where(f => f.UserId == user).ToListAsync(ct)).Select(f => (f.InstanceId, f.SeriesId)).ToHashSet();
            var read = await Every<List<FollowedTitle>>(db, arr, ct, async (i, name, client) =>
            {
                if (!mine.Any(f => f.InstanceId == i.Id)) return ([], []);
                if (i.App == ArrApp.Radarr)
                {
                    var movies = await Films(ctx, cache, i, client, false, ct);
                    return ([movies], [.. movies.Value.Where(m => mine.Contains((i.Id, m.Id))).Select(m => new FollowedTitle(i.Id, name, m.Id, m.Title, m.Year, SearchIndex.Cover(i.Id, m.Images, "poster"),
                        Release: m.HasFile ? null : Release.Movie(m.InCinemas, m.DigitalRelease, m.PhysicalRelease, m.Status, now)))]);
                }
                var shows = await Series(ctx, cache, i, client, false, ct);
                return ([shows], [.. shows.Value.Where(s => mine.Contains((i.Id, s.Id))).Select(s => new FollowedTitle(i.Id, name, s.Id, s.Title, s.Year, SearchIndex.Cover(i.Id, s.Images, "poster"), s.NextAiring > now ? s.NextAiring : null))]);
            });
            var music = await Every<List<FollowedTitle>>(db, arr, ct, async (i, name, client) => // NOTIFY-19
            {
                if (!mine.Any(f => f.InstanceId == i.Id)) return ([], []);
                var artists = LibraryEndpoints.Artists(cache, i, client, false, ct);
                var albums = LibraryEndpoints.AllAlbums(cache, i, client, false, ct);
                await Task.WhenAll(artists, albums);
                var next = albums.Result.Value.Where(a => a.Monitored && a.ReleaseDate > now).GroupBy(a => a.ArtistId).ToDictionary(g => g.Key, g => g.MinBy(a => a.ReleaseDate)!);
                return ([artists.Result, albums.Result], [.. artists.Result.Value.Where(a => mine.Contains((i.Id, a.Id))).Select(a => new FollowedTitle(i.Id, name, a.Id, a.ArtistName, 0, SearchIndex.Cover(i.Id, a.Images, "poster"),
                    next.GetValueOrDefault(a.Id)?.ReleaseDate, next.GetValueOrDefault(a.Id)?.Title))]);
            }, music: true);
            static List<FollowedTitle> Sorted(IEnumerable<Read<List<FollowedTitle>>> read) => [.. read.SelectMany(r => r.Value ?? []).OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase)];
            return new MediaFollowing(Sorted(read.Where(r => r.Instance.App == ArrApp.Sonarr)), Sorted(read.Where(r => r.Instance.App == ArrApp.Radarr)), Sorted(music), Unreachable(ctx.Response, [.. read, .. music]));
        });

        // NOTIFY-17: a message on the user's devices when an episode of the show is ready
        app.MapGet("/api/media/{id:guid}/follow/{seriesId:int}", async (Guid id, int seriesId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            return Results.Ok(new { Following = await db.FollowedShows.AnyAsync(f => f.UserId == user && f.InstanceId == id && f.SeriesId == seriesId, ct) });
        });
        app.MapPut("/api/media/{id:guid}/follow/{seriesId:int}", async (Guid id, int seriesId, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            // NOTIFY-19, 20: or a Lidarr artist, or a movie that isn't here yet
            if (!await db.Instances.AnyAsync(i => i.Id == id && i.DeletedAt == null, ct)) return Results.NotFound();
            var user = LikeEndpoints.UserId(ctx);
            var mine = db.FollowedShows.AsNoTracking().Where(f => f.UserId == user && f.InstanceId == id && f.SeriesId == seriesId);
            if (await mine.AnyAsync(ct)) return Results.NoContent();
            db.FollowedShows.Add(new() { UserId = user, InstanceId = id, SeriesId = seriesId, CreatedAt = clock.GetUtcNow().UtcDateTime });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) when (mine.Any()) { } // pressed twice
            return Results.NoContent();
        });
        app.MapDelete("/api/media/{id:guid}/follow/{seriesId:int}", async (Guid id, int seriesId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            await db.FollowedShows.Where(f => f.UserId == user && f.InstanceId == id && f.SeriesId == seriesId).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        // MEDIA-06: out of Continue watching, without forgetting the place; playing it, or MEDIA-23's Undo, brings it back.
        app.MapDelete("/api/media/{id:guid}/continue/{itemId:int}", (Guid id, int itemId, HttpContext ctx, HuntarrDb db, CancellationToken ct) => Hide(id, itemId, true, ctx, db, ct));
        app.MapPut("/api/media/{id:guid}/continue/{itemId:int}", (Guid id, int itemId, HttpContext ctx, HuntarrDb db, CancellationToken ct) => Hide(id, itemId, false, ctx, db, ct));
        static async Task<IResult> Hide(Guid id, int itemId, bool hidden, HttpContext ctx, HuntarrDb db, CancellationToken ct)
        {
            var user = LikeEndpoints.UserId(ctx);
            if (await App(db, id, ct) is not { } kind) return Results.NotFound();
            await db.WatchProgress.Where(p => p.UserId == user && p.InstanceId == id && (kind == ArrApp.Radarr ? p.ItemId == itemId : p.SeriesId == itemId))
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.Hidden, hidden), ct);
            return Results.NoContent();
        }

        // MEDIA-13: marked by hand, for this user. Not watched also forgets the place: without a row there's nothing to go on with.
        app.MapPut("/api/media/{id:guid}/watched", (Guid id, WatchedBody body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache,
                TimeProvider clock, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (body.Watched is not { } watched || body.MovieId is > 0 == body.SeriesId is > 0)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["watched"] = ["watched and either movie_id or series_id are required."] });
                if (body.UpdatedAt is not null && (body.MovieId is null && body.EpisodeId is null || body.Position is not >= 0 || body.Duration is not >= 0))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["updated_at"] = ["Needs a movie or an episode, with its position and duration."] });
                if (body.On is { } on && (body.UpdatedAt is not null || body.UpTo || on > clock.GetUtcNow() || on.Year < 1900))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["on"] = ["Pick a day that has been."] });
                if (instance.App != (body.MovieId is > 0 ? ArrApp.Radarr : ArrApp.Sonarr)) return Results.NotFound();
                var (series, ids) = (body.SeriesId ?? 0, new List<int>());
                if (body.MovieId is { } movie) ids.Add(movie);
                else
                {
                    var show = await WatchEndpoints.Show(cache, instance, client, series, null, ct);
                    if (body.EpisodeId is not { } episode)
                        ids.AddRange(show.Where(e => (e.HasFile || !watched) && (body.Season is null || e.SeasonNumber == body.Season)).Select(e => e.Id));
                    else if (show.Find(e => e.Id == episode) is { } one)
                    {
                        ids = WatchEndpoints.Items(show, one).Ids; // as the player: all in its file
                        if (body.UpTo && watched && body.UpdatedAt is null) // the specials are a list of their own
                            ids = [.. ids.Union(show.Where(e => e.HasFile && e.SeasonNumber == 0 == (one.SeasonNumber == 0)
                                && (e.SeasonNumber, e.EpisodeNumber).CompareTo((one.SeasonNumber, one.EpisodeNumber)) < 0).Select(e => e.Id))];
                    }
                    else return Results.NotFound();
                }
                var user = LikeEndpoints.UserId(ctx);
                var rows = db.WatchProgress.Where(p => p.UserId == user && p.InstanceId == id && ids.Contains(p.ItemId));
                if (body.On is { } day)
                {
                    var then = day.UtcDateTime;
                    if (!watched) await db.PastViewings.Where(v => v.UserId == user && v.InstanceId == id && ids.Contains(v.ItemId) && v.At == then).ExecuteDeleteAsync(ct);
                    else
                    {
                        // of a season or show only what wasn't watched yet
                        var seen = body.MovieId is null && body.EpisodeId is null ? await rows.Where(p => p.Watched).Select(p => p.ItemId).ToListAsync(ct) : [];
                        await Rewatch.Merge(db, user, [.. ids.Except(seen).Select(item => new Viewed(then, true, 0, 0, id, series, item))], ct);
                    }
                }
                else if (!watched && body.UpdatedAt is null) await rows.ExecuteDeleteAsync(ct);
                else
                {
                    var now = clock.GetUtcNow().UtcDateTime; // one moment for all: the show goes on after the last of them
                    var at = body.UpdatedAt?.UtcDateTime is { } was && was < now ? was : now;
                    // MEDIA-06: marking isn't playing, so a show that was removed from Continue watching stays away
                    var show = db.WatchProgress.Where(p => p.UserId == user && p.InstanceId == id && p.SeriesId == series);
                    var hidden = series > 0 && await show.AnyAsync(ct) && !await show.AnyAsync(p => !p.Hidden, ct);
                    async Task Save()
                    {
                        var found = await rows.ToDictionaryAsync(p => p.ItemId, ct);
                        // WATCH-56: what taking something back puts at its old moment isn't also a time before it
                        if (body.UpdatedAt is not null) db.RemoveRange(await db.PastViewings.Where(v => v.UserId == user && v.InstanceId == id && ids.Contains(v.ItemId) && v.At == at).ToListAsync(ct));
                        foreach (var item in ids)
                        {
                            if (!found.TryGetValue(item, out var row)) db.WatchProgress.Add(row = new() { UserId = user, InstanceId = id, ItemId = item, Hidden = hidden });
                            else if (body.UpdatedAt is null ? Rewatch.Keep(db, row, now) : row.UpdatedAt < at && Rewatch.Over(row) && db.Add(Rewatch.Of(row)) is not null) row.Duration = 0; // marked by hand: no time was spent on it (MEDIA-41)
                            (row.SeriesId, row.Watched, row.Position, row.Duration, row.UpdatedAt) =
                                body.UpdatedAt is null ? (series, true, 0, row.Duration, at) : (series, watched, body.Position!.Value, body.Duration!.Value, at);
                        }
                        await db.SaveChangesAsync(ct);
                    }
                    try { await Save(); }
                    catch (DbUpdateException) { db.ChangeTracker.Clear(); await Save(); } // the player saved its place in between
                }
                return Results.NoContent();
            }));
    }

    private static async Task<Dictionary<(Guid, int), (int Count, DateTime Last)>> AlbumPlays(int user, HuntarrDb db, CancellationToken ct) =>
        (await db.TrackPlays.AsNoTracking().Where(p => p.UserId == user)
            .Join(db.Songs, p => new { p.InstanceId, p.TrackId }, s => new { s.InstanceId, s.TrackId }, (p, s) => new { p.InstanceId, s.AlbumId, p.Count, p.LastPlayedAt }).ToListAsync(ct))
            .GroupBy(p => (p.InstanceId, p.AlbumId)).ToDictionary(g => g.Key, g => (g.Sum(p => p.Count), g.Max(p => p.LastPlayedAt)));

    /// <summary>MEDIA-32: a cast and a trailer hardly change.</summary>
    private static readonly TimeSpan MoreFor = TimeSpan.FromDays(7);

    /// <summary>MEDIA-32: an extra of a title, kept for a week; null when its source doesn't answer.</summary>
    internal static async Task<T?> KeptMore<T>(ArrCache cache, Instance i, string key, Func<CancellationToken, Task<T>> fetch, CancellationToken ct) where T : class
    {
        try
        {
            var kept = await cache.Get(i, key, false, fetch, ct, MoreFor);
            return (kept.State == CacheState.Stale ? await cache.Get(i, key, true, fetch, ct) : kept).Value;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }
    private static Task<Tmdb.More?> TmdbMore(ArrCache cache, Instance i, IHttpClientFactory http, GeneralSettings general, TimeProvider clock, int tmdbId, CancellationToken ct) => tmdbId > 0 && general.HasTmdbApiKey
        ? KeptMore(cache, i, $"tmdb-more/{tmdbId}", t => Tmdb.GetMore(http, general.TmdbApiKey, i.App == ArrApp.Radarr, tmdbId, general, clock, t), ct) : Task.FromResult<Tmdb.More?>(null);

    private static List<RadarrMovieIn> Alike(RadarrMovieIn movie, IEnumerable<RadarrMovieIn> others, Tmdb.More? tmdb) =>
        MediaPlan.Similar(movie.Genres, others, tmdb?.Similar ?? [], m => (m.TmdbId, m.Genres, Score(m.Ratings)));
    private static List<SonarrSeries> Alike(SonarrSeries show, IEnumerable<SonarrSeries> others, Tmdb.More? tmdb) =>
        MediaPlan.Similar(show.Genres, others.Where(s => s.Statistics?.EpisodeFileCount > 0 && s.Id != show.Id), tmdb?.Similar ?? [], s => (s.TmdbId, s.Genres, Score(s.Ratings)));

    internal sealed record Read<T>(Instance Instance, IReadOnlyList<ICacheResult> Parts, T? Value, string? Error);

    /// <summary>MEDIA-31: what <paramref name="user"/> watched, of what whoever asks may see (USERS-43).</summary>
    internal static async Task<MediaHistory> History(int user, int? page, string? q, string? kind, string? month, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct)
    {
        const int size = 50;
        var zone = ctx.RequestServices.GetRequiredService<TimeProvider>().LocalTimeZone;
        string Month(DateTime at) => $"{TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(at, DateTimeKind.Utc), zone):yyyy-MM}";
        var search = string.IsNullOrWhiteSpace(q) ? null : new SearchQuery(q); // MEDIA-57
        var progress = Rewatch.All(await db.WatchProgress.AsNoTracking().Where(p => p.UserId == user).ToListAsync(ct), await db.PastViewings.AsNoTracking().Where(v => v.UserId == user).ToListAsync(ct)).ToLookup(p => p.InstanceId); // WATCH-56
        // each entry with what makes its card, which only this page's need: a show's episodes are a call the first time
        var read = await Every<List<(DateTime At, string Title, bool Movie, Func<Task<MediaCard>> Card)>>(db, arr, ct, async (i, name, client) =>
        {
            if (i.App == ArrApp.Radarr)
            {
                var movies = await Films(ctx, cache, i, client, false, ct);
                var films = movies.Value.ToDictionary(m => m.Id);
                return ([movies], [.. MediaPlan.Watched(progress[i.Id], films.Keys.ToHashSet()).Select(g => (g[0].UpdatedAt, films[g[0].ItemId].Title, true, (Func<Task<MediaCard>>)(() =>
                {
                    var (m, p) = (films[g[0].ItemId], g[0]);
                    return Task.FromResult(new MediaCard("movie", i.Id, name, m.Id, 0, m.Title, m.Year, MediaPlan.Utc(p.UpdatedAt), SearchIndex.Cover(i.Id, m.Images, "poster"), null, null,
                        p.Watched, p.Position, p.Duration));
                })))]);
            }
            var series = await Series(ctx, cache, i, client, false, ct);
            var shows = series.Value.ToDictionary(s => s.Id);
            return ([series], [.. MediaPlan.Watched(progress[i.Id], shows.Keys.ToHashSet()).Select(g => (g[0].UpdatedAt, shows[g[0].SeriesId].Title, false, (Func<Task<MediaCard>>)(async () =>
            {
                List<SonarrEpisode> episodes = [];
                try { episodes = (await LibraryEndpoints.Episodes(cache, i, client, g[0].SeriesId, false, ct)).Value.Episodes; }
                catch (Exception) when (!ct.IsCancellationRequested) { } // the show, without which episode
                return MediaPlan.Seen(i, name, shows[g[0].SeriesId], g, episodes);
            })))]);
        });
        var every = read.SelectMany(r => r.Value ?? []).ToList();
        var all = every.Where(e => (kind is not ("movie" or "show") || e.Movie == (kind == "movie")) && (string.IsNullOrEmpty(month) || Month(e.At) == month)).Where(e => search is null || search.Score(SearchQuery.Plain(e.Title), null) > 0).OrderByDescending(e => e.At).ToList();
        var items = new List<MediaCard>();
        foreach (var (_, _, _, card) in all.Skip((Math.Clamp(page ?? 1, 1, 100_000) - 1) * size).Take(size)) items.Add(await card());
        return new MediaHistory(items, all.Count, Unreachable(ctx.Response, read), Auth.Account(ctx) is { } me && me.Id == user && Accounts.Limited(me), Months: [.. every.Select(e => Month(e.At)).Distinct().OrderDescending()]);
    }

    /// <summary>MEDIA-04: reads every enabled Sonarr and Radarr, or for music Lidarr, at once. The name is null when it's the app's only one.</summary>
    internal static async Task<Read<T>[]> Every<T>(HuntarrDb db, ArrClientFactory arr, CancellationToken ct,
        Func<Instance, string?, ArrClient, Task<(IReadOnlyList<ICacheResult> Parts, T Value)>> read, bool music = false)
    {
        var instances = (await db.Instances.AsNoTracking().Where(i => i.DeletedAt == null && i.Enabled && (music ? i.App == ArrApp.Lidarr : i.App == ArrApp.Sonarr || i.App == ArrApp.Radarr)).ToListAsync(ct))
            .Where(i => i.ApiUrl.Length > 0 && i.HasApiKey).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        return await Task.WhenAll(instances.Select(async i =>
        {
            try
            {
                var (parts, value) = await read(i, instances.Count(x => x.App == i.App) > 1 ? i.Name : null, arr.Create(i, settings));
                return new Read<T>(i, parts, value, parts.FirstOrDefault(p => p.Error is not null)?.Error);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return new Read<T>(i, [], default, ArrErrors.Describe(e, i.App));
            }
        }));
    }

    /// <summary>Those that don't answer; the others still say in the headers whether to ask again (CACHE-02).</summary>
    internal static List<MediaUnreachable> Unreachable<T>(HttpResponse response, Read<T>[] read)
    {
        ArrCache.Describe(response, [.. read.Where(r => r.Error is null).SelectMany(r => r.Parts)]);
        return [.. read.Where(r => r.Error is not null).Select(r => new MediaUnreachable(r.Instance.Name, r.Error!, r.Parts.Count == 0 ? null : (long)r.Parts.Max(p => p.Age.TotalSeconds)))];
    }

    private static async Task<ILookup<Guid, WatchProgress>> Progress(HuntarrDb db, HttpContext ctx, CancellationToken ct)
    {
        var user = LikeEndpoints.UserId(ctx);
        return (await db.WatchProgress.AsNoTracking().Where(p => p.UserId == user).ToListAsync(ct)).ToLookup(p => p.InstanceId);
    }

    /// <summary>MEDIA-97: what this account doesn't want suggested, and since when.</summary>
    private static async Task<Dictionary<(Guid, int), DateTime>> Hidden(HuntarrDb db, int user, CancellationToken ct) =>
        (await db.HiddenTitles.AsNoTracking().Where(h => h.UserId == user).ToListAsync(ct)).ToDictionary(h => (h.InstanceId, h.ItemId), h => h.CreatedAt);

    private static async Task<ILookup<Guid, MediaListItem>> Listed(HuntarrDb db, HttpContext ctx, CancellationToken ct)
    {
        var user = LikeEndpoints.UserId(ctx);
        return (await db.MediaList.AsNoTracking().Where(l => l.UserId == user).ToListAsync(ct)).ToLookup(l => l.InstanceId);
    }

    /// <summary>Radarr or Sonarr; null when it's neither, or gone.</summary>
    internal static Task<ArrApp?> App(HuntarrDb db, Guid id, CancellationToken ct) => db.Instances
        .Where(i => i.Id == id && i.DeletedAt == null && (i.App == ArrApp.Sonarr || i.App == ArrApp.Radarr)).Select(i => (ArrApp?)i.App).SingleOrDefaultAsync(ct);

    /// <summary>USERS-36: the shows, or movies, whoever asks may see.</summary>
    internal static async Task<CacheResult<List<SonarrSeries>>> Series(HttpContext ctx, ArrCache cache, Instance i, ArrClient client, bool? refresh, CancellationToken ct) =>
        AgeLimit.Only(ctx, i.Id, await LibraryEndpoints.AllSeries(cache, i, client, refresh == true, ct), s => s.Id, s => s.Certification);
    internal static async Task<CacheResult<List<RadarrMovieIn>>> Films(HttpContext ctx, ArrCache cache, Instance i, ArrClient client, bool? refresh, CancellationToken ct) =>
        AgeLimit.Only(ctx, i.Id, await LibraryEndpoints.AllMovies(cache, i, client, refresh == true, ct), m => m.Id, m => m.Certification);

    /// <param name="also">MEDIA-66: those that are listed even without a file.</param>
    public static List<MediaTitle> Movies(Instance i, string? name, List<RadarrMovieIn> movies, IEnumerable<WatchProgress> progress, IReadOnlySet<int>? also = null)
    {
        var places = progress.ToDictionary(p => p.ItemId);
        return [.. movies.Where(m => m.HasFile || also?.Contains(m.Id) == true).Select(m =>
        {
            var p = places.GetValueOrDefault(m.Id);
            return new MediaTitle("movie", i.Id, name, m.Id, m.Title, m.Year, m.MovieFile?.DateAdded ?? m.Added, Score(m.Ratings),
                m.Genres ?? [], SearchIndex.Cover(i.Id, m.Images, "poster"), p?.Watched ?? false, 0, p?.Position ?? 0, p?.Duration ?? 0,
                Codec: MediaPlan.Codec(m.MovieFile?.Path, m.MovieFile?.MediaInfo), Uhd: MediaPlan.Uhd(m.MovieFile?.MediaInfo), Started: p is not null && MediaPlan.HasPlace(p), Runtime: m.Runtime, Here: m.HasFile);
        })];
    }

    public static List<MediaTitle> Shows(Instance i, string? name, List<SonarrSeries> shows, IReadOnlyDictionary<int, int> unwatched, IEnumerable<WatchProgress> progress, IReadOnlySet<int>? also = null)
    {
        var begun = progress.Where(p => p.Watched || MediaPlan.HasPlace(p)).Select(p => p.SeriesId).ToHashSet();
        return [.. shows.Where(s => s.Statistics?.EpisodeFileCount > 0 || also?.Contains(s.Id) == true).Select(s =>
        {
            var here = s.Statistics?.EpisodeFileCount > 0;
            var left = unwatched.TryGetValue(s.Id, out var n) ? n : s.Statistics?.EpisodeFileCount ?? 0;
            return new MediaTitle("show", i.Id, name, s.Id, s.Title, s.Year, s.Added, Score(s.Ratings), s.Genres ?? [], SearchIndex.Cover(i.Id, s.Images, "poster"),
                here && left == 0, left, 0, 0, Started: left > 0 && begun.Contains(s.Id), Runtime: s.Runtime, Here: here);
        })];
    }

    /// <summary>The episodes still to watch of the shows with a watched one. Counted from the episodes that have a file: subtracting would
    /// be wrong once a watched episode is deleted.</summary>
    private static async Task<IReadOnlyDictionary<int, int>> Left(ArrCache cache, Instance i, ArrClient client, List<SonarrSeries> shows,
        IEnumerable<WatchProgress> progress, CancellationToken ct)
    {
        var watched = progress.Where(p => p.Watched).Select(p => p.ItemId).ToHashSet();
        var started = progress.Where(p => p.Watched).Select(p => p.SeriesId).ToHashSet();
        var left = new ConcurrentDictionary<int, int>();
        await Parallel.ForEachAsync(shows.Where(s => started.Contains(s.Id) && s.Statistics?.EpisodeFileCount > 0),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (s, token) =>
            {
                try
                {
                    var episodes = await LibraryEndpoints.Episodes(cache, i, client, s.Id, false, token);
                    left[s.Id] = episodes.Value.Episodes.Count(e => e.HasFile && !watched.Contains(e.Id));
                }
                catch (Exception) when (!token.IsCancellationRequested) { } // the poster then shows all of its episodes as not watched
            });
        return left;
    }

    internal static double? Score(RadarrRatings? r) => Score(r?.Imdb) ?? Score(r?.Tmdb);
    private static double? Score(ArrRating? r) => r is { Value: > 0 } ? Math.Round(r.Value, 1) : null; // 0: nobody voted
}
