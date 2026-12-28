using System.Security.Cryptography;
using System.ComponentModel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Subtitles;
using RnHuntarr.Transcode;

namespace RnHuntarr.Watch;

/// <summary>WATCH-01/02/06/10: playing a Sonarr episode or Radarr movie in the browser, and how far each user is.</summary>
public static class WatchEndpoints
{
    /// <summary>The codecs the browser decodes, by ffmpeg's names; Convert: don't play the file as it is; Burn: a picture subtitle's key;
    /// HevcSegments: it also takes HEVC in segments (WATCH-23); Hdr: its screen shows HDR (WATCH-26); Height: convert to this size (WATCH-27); AudioTrack: the sound track picked; AudioLanguage: the one to take when none was (WATCH-21); ShowAudio: that of the shows with their own, by the show's id (WATCH-53);
    /// Tv: for a TV that fetches it by itself, with every subtitle drawn in, Late seconds later, or as kept (WATCH-58, 61); BurnLanguage: the language to draw in when no Burn was picked (CAST-10).</summary>
    public sealed record WatchBody(List<string>? Video, List<string>? Audio, bool Convert = false, string? Burn = null, int? AudioTrack = null, string? AudioLanguage = null,
        bool HevcSegments = false, bool Hdr = false, int? Height = null, Dictionary<int, string>? ShowAudio = null, bool Tv = false, double? Late = null, string? BurnLanguage = null);
    public sealed record SubtitleOut(string Key, string? Language, string Label, bool Forced, bool Sdh, bool Picture, double Late)
    {
        /// <summary>With the timing kept for each (WATCH-61).</summary>
        public static async Task<List<SubtitleOut>> Of(IReadOnlyList<WatchSubtitle> all, HuntarrDb db, CancellationToken ct)
        {
            var marks = all.Where(t => !t.Picture).Select(t => (t.Key, Mark: t.Mark())).Where(t => t.Mark is not null).ToDictionary(t => t.Key, t => t.Mark!);
            var asked = marks.Values.Distinct().ToList();
            var kept = asked.Count == 0 ? [] : await db.SubtitleTimings.AsNoTracking().Where(t => asked.Contains(t.Mark)).ToDictionaryAsync(t => t.Mark, t => t.Late, ct);
            return [.. all.Select(t => new SubtitleOut(t.Key, t.Language, t.Label, t.Forced, t.Sdh, t.Picture, marks.TryGetValue(t.Key, out var mark) ? kept.GetValueOrDefault(mark) : 0))];
        }
    }
    /// <summary>FileId: the *arr's, to fetch a subtitle for (WATCH-25); Heights: the sizes it can be converted to (WATCH-27); Skips: WATCH-29/30; SeriesId: 0 for a movie (WATCH-35); Pictures: the seek bar has them (WATCH-38).</summary>
    public sealed record WatchOut(Guid Session, string Mode, string Url, string Title, string? Detail, double Duration, double Position, NextOut? Next, List<SubtitleOut> Subtitles,
        List<WatchAudio> AudioTracks, int? AudioTrack, NextOut? Previous, int FileId, List<int> Heights, List<SkipPart> Skips, int SeriesId, bool Pictures, List<ChapterOut> Chapters, FilmOut? NextFilm, string? Poster,
        int? SecondsLeft = null); // USERS-38
    public sealed record LateBody(double Seconds);
    private const double MostLate = 600;
    /// <summary>WATCH-40: From: seconds into the video.</summary>
    public sealed record ChapterOut(double From, string? Title);
    /// <summary>An episode to play: Code is S01E02.</summary>
    public sealed record NextOut(int ItemId, string Code, string? Title);
    /// <summary>WATCH-48: the film after this one in its series.</summary>
    public sealed record FilmOut(int ItemId, string Title, int Year);
    private sealed record SeriesIn(string? Title, List<ArrImage>? Images, string? Certification);
    /// <param name="At">MEDIA-75: when it was reached, on a device that couldn't say so then.</param>
    public sealed record ProgressBody(double Position, double Duration, DateTimeOffset? At = null);
    public sealed record ProgressOut(int ItemId, int SeriesId, double Position, double Duration, bool Watched, DateTime UpdatedAt, List<DateTime> Before); // Before: WATCH-56, the last first

    /// <summary>WATCH-06: how far a user is, in every episode of the file; <see cref="WatchSessions.Items"/> knows them. Late: when it was, told afterwards.</summary>
    internal static async Task SavePlace(HuntarrDb db, WatchSessions sessions, TimeProvider clock, int user, Guid id, int itemId, double position, double duration, DateTime? late, CancellationToken ct)
    {
        var items = sessions.Items.TryGetValue((id, itemId), out var known) ? known : (Series: 0, Ids: [itemId]);
        var now = late ?? clock.GetUtcNow().UtcDateTime;
        if (late is null) sessions.Reached(user, id, itemId, position, duration);
        try { await Save(); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); await Save(); } // the first save from another browser got in between

        async Task Save()
        {
            var rows = await db.WatchProgress.Where(p => p.UserId == user && p.InstanceId == id && items.Ids.Contains(p.ItemId)).ToListAsync(ct);
            if (late is not null && rows.Exists(p => p.UpdatedAt > now)) return; // watched elsewhere since
            if (rows.Find(p => p.ItemId == itemId) is { } last && Media.Viewing.Between(last.Position, last.UpdatedAt, position, now) is > 0 and var seconds) // MEDIA-41
            {
                var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, clock.LocalTimeZone));
                if (await db.WatchedTimes.SingleOrDefaultAsync(t => t.UserId == user && t.InstanceId == id && t.ItemId == itemId && t.Day == day, ct) is not { } spent)
                    db.WatchedTimes.Add(spent = new() { UserId = user, InstanceId = id, ItemId = itemId, SeriesId = items.Series, Day = day });
                spent.Seconds += seconds;
                await ScreenTime.Add(db, user, seconds, clock, ct); // USERS-38
            }
            foreach (var item in items.Ids)
            {
                var row = rows.Find(p => p.ItemId == item);
                if (row is null) db.WatchProgress.Add(row = new() { UserId = user, InstanceId = id, ItemId = item });
                var watched = position >= WatchPlan.WatchedAt * duration;
                if (watched && Media.Rewatch.Over(row) && now - row.UpdatedAt > Media.Rewatch.Gap) continue; // only its end was looked at again
                Media.Rewatch.Keep(db, row, now); // WATCH-56
                (row.SeriesId, row.Position, row.Duration, row.Watched, row.UpdatedAt, row.Hidden) =
                    (items.Series, watched ? 0 : row.Watched ? Math.Max(position, Media.Rewatch.Begun) : position, duration, row.Watched || watched, now, false);
            }
            await db.SaveChangesAsync(ct);
        }
    }

    public static void MapWatchEndpoints(this IEndpointRouteBuilder app)
    {
        // The item is Sonarr's episode or Radarr's movie; the paths come from the *arr, never the request (WATCH-19).
        app.MapPost("/api/instances/{id:guid}/watch/{itemId:int}", (Guid id, int itemId, WatchBody body, HttpContext ctx, CancellationToken ct) => Open(id, itemId, body, ctx, ct));

        // WATCH-06: saved for every episode in the file.
        app.MapPut("/api/instances/{id:guid}/watch/{itemId:int}/progress", (Guid id, int itemId, ProgressBody body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, WatchSessions sessions, TimeProvider clock, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                if (body.Position < 0 || body.Duration <= 0) return Error(StatusCodes.Status400BadRequest, "A place needs a position and a duration.");
                var now = clock.GetUtcNow().UtcDateTime;
                var late = body.At?.UtcDateTime is { } then && then < now; // a device's clock can be ahead
                if (late) now = body.At!.Value.UtcDateTime;
                if (clock.GetUtcNow().UtcDateTime - now > LikeEndpoints.LatePlay) return Error(StatusCodes.Status400BadRequest, "That is too long ago.");
                (int Series, List<int> Ids) items = (0, [itemId]);
                if (instance.App == ArrApp.Sonarr && !sessions.Items.TryGetValue((id, itemId), out items)) // RnHuntarr restarted meanwhile
                {
                    var e = await client.Get<SonarrEpisode>($"episode/{itemId}", ct);
                    sessions.Items[(id, itemId)] = items = Items(await Show(cache, instance, client, e.SeriesId, e, ct), e);
                }
                await SavePlace(db, sessions, clock, LikeEndpoints.UserId(ctx), id, itemId, body.Position, body.Duration, late ? now : null, ct);
                return await ScreenTime.Now(ctx, db, clock, ct) is { SecondsLeft: not null } screen ? Results.Ok(screen) : Results.NoContent();
            }));

        app.MapGet("/api/instances/{id:guid}/watch", (Guid id, [FromQuery(Name = "series_id")] int? seriesId, HttpContext ctx, HuntarrDb db) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            var before = db.PastViewings.AsNoTracking().Where(v => v.UserId == user && v.InstanceId == id && (seriesId == null || v.SeriesId == seriesId)).Select(v => new { v.ItemId, v.At }).AsEnumerable()
                .OrderByDescending(v => v.At).ToLookup(v => v.ItemId, v => v.At);
            return db.WatchProgress.AsNoTracking().Where(p => p.UserId == user && p.InstanceId == id && (seriesId == null || p.SeriesId == seriesId))
                .AsEnumerable()
                .Select(p => new ProgressOut(p.ItemId, p.SeriesId, p.Position, p.Duration, p.Watched, p.UpdatedAt, [.. before[p.ItemId]])).ToList();
        });

        // WATCH-08: the episode a show goes on with: the last watched one if unfinished, else the next. 204: nothing watched, or nothing left.
        app.MapGet("/api/instances/{id:guid}/watch/continue", (Guid id, [FromQuery(Name = "series_id")] int seriesId, HttpContext ctx, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Sonarr, id, db, arr, ct, async (client, instance) =>
            {
                var user = LikeEndpoints.UserId(ctx);
                var rows = await db.WatchProgress.AsNoTracking().Where(p => p.UserId == user && p.InstanceId == id && p.SeriesId == seriesId)
                    .ToListAsync(ct);
                if (rows.Count == 0) return Results.NoContent();
                return WatchPlan.Continue(await Show(cache, instance, client, seriesId, null, ct), rows) is { } e ? Results.Ok(Named(e)) : Results.NoContent();
            }));

        app.MapGet("/api/watch/{session:guid}/file", DirectFile);
        app.MapGet("/api/watch/{session:guid}/index.m3u8", Playlist);
        app.MapGet("/api/watch/{session:guid}/{n:int}.ts", Segment);

        // WATCH-58: the same for a TV, which fetches the video itself and can't sign in: the key in the address is the permission, for this one
        // stream while it lasts. A Chromecast's player is a web page elsewhere, so it needs CORS; nothing here depends on cookies.
        var tvs = app.MapGroup("/api/tv/{key}").AllowAnonymous().AddEndpointFilter(async (c, next) =>
        {
            if (c.HttpContext.Request.RouteValues["key"] is string asked) c.HttpContext.RequestServices.GetRequiredService<Cast.Caster>().Fetched(asked); // CAST-05
            var h = c.HttpContext.Response.Headers;
            (h.AccessControlAllowOrigin, h.AccessControlExposeHeaders, h.CacheControl) = ("*", "Content-Length, Content-Range, Accept-Ranges", "no-store");
            return await next(c);
        });
        string[] read = ["GET", "HEAD"];
        tvs.MapMethods("video.mp4", read, (string key, WatchSessions sessions) => sessions.OfTv(key) is { } session ? DirectFile(session, sessions) : Ended());
        tvs.MapMethods("index.m3u8", read, (string key, WatchSessions sessions) => sessions.OfTv(key) is { } session ? Playlist(session, sessions) : Ended());
        tvs.MapMethods("{n:int}.ts", read, async (string key, int n, WatchSessions sessions, HttpContext ctx, CancellationToken ct) =>
            sessions.OfTv(key) is { } session ? await Segment(session, n, sessions, ctx, ct) : Ended());
        tvs.MapMethods("song", read, (string key, SpeakerSongs songs) => songs.Of(key) is { } song && File.Exists(song.Path) // PLAY-45
            ? TypedResults.PhysicalFile(song.Path, song.Type, enableRangeProcessing: true) : Ended());
        tvs.MapMethods("{**file}", ["OPTIONS"], (HttpContext ctx) =>
        {
            (ctx.Response.Headers.AccessControlAllowMethods, ctx.Response.Headers.AccessControlAllowHeaders) = ("GET, HEAD", "Range, Content-Type, Accept-Encoding");
            return Results.NoContent();
        });

        static IResult DirectFile(Guid session, WatchSessions sessions) =>
            sessions.DirectFile(session) is not { } path || !File.Exists(path) ? Ended()
                : TypedResults.PhysicalFile(path, Path.GetExtension(path).Equals(".webm", StringComparison.OrdinalIgnoreCase) ? "video/webm" : "video/mp4",
                    enableRangeProcessing: true);

        static IResult Playlist(Guid session, WatchSessions sessions) =>
            sessions.Playlist(session) is { } playlist ? Results.Text(playlist, "application/vnd.apple.mpegurl") : Ended();

        static async Task<IResult> Segment(Guid session, int n, WatchSessions sessions, HttpContext ctx, CancellationToken ct)
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var (state, value) = await sessions.Segment(session, n, ct);
            try
            {
                return state switch
                {
                    // opened here: it may be deleted, once watched, before the answer is written
                    SegmentState.Ready => Results.Stream(new FileStream(value!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), "video/mp2t"),
                    SegmentState.PastEnd => Error(StatusCodes.Status410Gone, "The video ends before this."), // the file claims to be longer than its picture
                    SegmentState.Failed => Error(StatusCodes.Status500InternalServerError, UserAccess.Message(ctx, value!, "The server can't convert this video.")),
                    SegmentState.Late => Error(StatusCodes.Status503ServiceUnavailable, value!),
                    _ => Ended(),
                };
            }
            catch (IOException) // the stream ended or moved elsewhere just now
            {
                return Error(StatusCodes.Status503ServiceUnavailable, "Another place was asked for.");
            }
        }

        // WATCH-25: read again, once one was fetched.
        app.MapGet("/api/watch/{session:guid}/subtitles", async (Guid session, WatchSessions sessions, HuntarrDb db, CancellationToken ct) =>
            sessions.LookAgain(session) is { } all ? Results.Ok(await SubtitleOut.Of(all, db, ct)) : Ended());

        // WATCH-61: for everyone
        app.MapPut("/api/watch/{session:guid}/subtitles/{key}/late", async (Guid session, string key, LateBody body, WatchSessions sessions, HuntarrDb db, CancellationToken ct) =>
        {
            if (!double.IsFinite(body.Seconds) || Math.Abs(body.Seconds) > MostLate) return Error(StatusCodes.Status400BadRequest, "At most 10 minutes.");
            if (sessions.Written(session, key) is not { } track) return Ended();
            if (track.Mark() is not { } mark) return Error(StatusCodes.Status409Conflict, "The subtitle's file isn't there any more.");
            for (var again = false; ; again = true)
                try
                {
                    var kept = await db.SubtitleTimings.FindAsync([mark], ct);
                    if (body.Seconds == 0) { if (kept is not null) db.Remove(kept); }
                    else if (kept is null) db.Add(new SubtitleTiming { Mark = mark, Late = body.Seconds });
                    else kept.Late = body.Seconds;
                    await db.SaveChangesAsync(ct);
                    return Results.NoContent();
                }
                catch (DbUpdateException) when (!again) { db.ChangeTracker.Clear(); } // someone else set it at the same moment
        });

        app.MapGet("/api/watch/{session:guid}/subtitles/{key}", async (Guid session, string key, WatchSessions sessions, HttpContext ctx, CancellationToken ct) =>
            await sessions.Subtitle(session, key, ct) switch
            {
                (SegmentState.Ready, var text) => Results.Text(text, "text/vtt", System.Text.Encoding.UTF8),
                (SegmentState.Failed, var why) => Error(StatusCodes.Status500InternalServerError, UserAccess.Message(ctx, why!, "The server can't read this subtitle.")),
                _ => Ended(),
            });

        // WATCH-38
        app.MapGet("/api/watch/{session:guid}/picture", async (Guid session, double at, HttpResponse response, HuntarrDb db, WatchSessions sessions, Media.EpisodePictures pictures, SeekPictures kept, CancellationToken ct) =>
        {
            if (!await db.GeneralSettings.Select(s => s.VideoSeekPictures).SingleAsync(ct) || sessions.Source(session) is not { } source) return Ended();
            at = Math.Clamp(double.IsFinite(at) ? at : 0, 0, Math.Max(0, source.Probe.Duration));
            if ((await kept.At(source.Path, at, ct) ?? await pictures.At(source.Path, source.Probe, at, ct)) is not { } jpeg) return Results.NotFound();
            response.Headers.CacheControl = "private, max-age=3600";
            return Results.Bytes(jpeg, "image/jpeg");
        });

        app.MapDelete("/api/watch/{session:guid}", (Guid session, WatchSessions sessions) => sessions.End(session) ? Results.NoContent() : Results.NotFound());
    }

    /// <summary>Starts a stream of an episode or movie: <see cref="WatchOut"/>, or what stands in the way. Also for a TV that goes on by itself (CAST-10), with a context that stands for the account.</summary>
    internal static Task<IResult> Open(Guid id, int itemId, WatchBody body, HttpContext ctx, CancellationToken ct)
    {
        T Get<T>() where T : notnull => ctx.RequestServices.GetRequiredService<T>();
        var (db, cache, ffmpeg, paths, sessions, clock) = (Get<HuntarrDb>(), Get<ArrCache>(), Get<Ffmpeg>(), Get<EncodePaths>(), Get<WatchSessions>(), Get<TimeProvider>());
        return LibraryEndpoints.With(null, id, db, Get<ArrClientFactory>(), ct, async (client, instance) =>
        {
            if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
            var screen = await ScreenTime.Now(ctx, db, clock, ct); // USERS-38
            if (screen.Why is { } over) return Results.Json(new { error = over, screen_time = true }, statusCode: StatusCodes.Status403Forbidden);
            string title;
            string? detail = null, path, certification;
            List<ArrImage>? images;
            NextOut? next = null, previous = null;
            FilmOut? nextFilm = null;
            int fileId, seriesId = 0;
            var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            if (instance.App == ArrApp.Sonarr)
            {
                var e = await client.Get<SonarrEpisode>($"episode/{itemId}", ct);
                if (!e.HasFile) return Error(StatusCodes.Status404NotFound, "This episode isn't downloaded.");
                var file = await client.Get<SonarrEpisodeFile>($"episodefile/{e.EpisodeFileId}", ct);
                var show = await Show(cache, instance, client, e.SeriesId, e, ct);
                sessions.Items[(id, itemId)] = Items(show, e);
                next = WatchPlan.Next(show, e) is { } n ? Named(n) : null;
                previous = WatchPlan.Previous(show, e) is { } p ? Named(p) : null;
                (fileId, seriesId) = (file.Id, e.SeriesId);
                var series = await client.Get<SeriesIn>($"series/{e.SeriesId}", ct);
                (title, images, certification) = (series.Title ?? "", series.Images, series.Certification);
                (detail, path) = ($"{Named(e).Code}{(string.IsNullOrEmpty(e.Title) ? "" : $" · {e.Title}")}", file.Path);
            }
            else
            {
                var m = await client.Get<RadarrMovieIn>($"movie/{itemId}", ct);
                if (m.MovieFile is null) return Error(StatusCodes.Status404NotFound, "This movie isn't downloaded.");
                (title, path, fileId, images, certification) = (m.Title, m.MovieFile.Path, m.MovieFile.Id, m.Images, m.Certification);
                if (m.Collection is { TmdbId: > 0 })
                    try
                    {
                        nextFilm = WatchPlan.NextFilm((await Media.MediaEndpoints.Films(ctx, cache, instance, client, false, ct)).Value, itemId) is { } film ? new(film.Id, film.Title, film.Year) : null;
                    }
                    catch (Exception) when (!ct.IsCancellationRequested) { } // an extra: this film plays without it
            }
            path = s.LocalPath(instance.App, path);
            if (path is null || !EncodePaths.VideoExtensions.Contains(Path.GetExtension(path))) // VENC-05: only video files, whatever the *arr says
                return Error(StatusCodes.Status415UnsupportedMediaType, "Not a video file.");
            path = Path.GetFullPath(path);
            if (!File.Exists(path)) return Error(StatusCodes.Status404NotFound,
                UserAccess.Message(ctx, $"RnHuntarr can't find {path}. {VideoEndpoints.NotFound(instance.App)}", UserAccess.FileGone));

            try
            {
                var original = await ffmpeg.Probe(path, ct);
                var asked = WatchAudio.Pick(original, body.AudioTrack, seriesId > 0 && body.ShowAudio?.GetValueOrDefault(seriesId) is { } own ? own : body.AudioLanguage);
                original = original with { Track = asked };
                var track = original.Audio?.Index;
                var (play, probe, direct) = (path, original, false);
                List<WatchSubtitle> Look() => WatchSubtitle.Of(path, original, SubtitleFiles.In(Path.GetDirectoryName(path)!) ?? []);
                var subtitles = Look();
                var offered = await SubtitleOut.Of(subtitles, db, ct);
                var drawn = body.Burn is null ? body.Tv ? WatchSubtitle.Preferred(subtitles, body.BurnLanguage) : null : subtitles.Find(t => t.Key == body.Burn && (t.Picture || body.Tv)); // one that isn't there any more: without
                var burn = drawn is { Picture: true } ? drawn.Stream : null;
                var written = drawn is { Picture: false } ? drawn : null;
                (string, double)? words = null;
                try { if (written is not null) words = (await sessions.Words(written, ct), Math.Clamp(body.Late is { } late && double.IsFinite(late) ? late : offered.Find(t => t.Key == written.Key)?.Late ?? 0, -MostLate, MostLate)); }
                catch (Exception e) when (e is EncodeException or IOException or UnauthorizedAccessException)
                {
                    if (body.Burn is null) drawn = null; // nobody picked it: the video goes first
                    else return Error(StatusCodes.Status409Conflict, "This subtitle can't be read, so it can't be drawn into the video for the TV. Turn it off, or choose another.");
                }
                var quality = Array.Find(WatchPlan.Qualities, q => q.Height == body.Height && WatchPlan.Heights(original.Video).Contains(q.Height)); // WATCH-55: kept from another video, which may have been larger
                var convert = body.Convert || quality is not null || words is not null || body.Tv && original.Video is { Width: > 1920 } or { Height: > 1088 }; // many TVs and sticks stop at 1080p
                if (!convert && burn is null)
                {
                    var copies = instance.App == ArrApp.Radarr ? paths.Versions(path).Select(v => v.Path)
                        : paths.EncodedFor(instance.App, path) is { } copy ? [copy] : [];
                    foreach (var file in copies.Prepend(path))
                    {
                        MediaProbe found;
                        try { found = file == path ? original : await ffmpeg.Probe(file, ct); }
                        catch (EncodeException) { continue; } // a broken copy doesn't stop the original
                        var same = file == path ? track : WatchAudio.Same(original, found);
                        if (same is null && asked is not null) continue; // a copy without the sound asked for
                        if (file != path) found = found with { Track = same };
                        if (!WatchPlan.Direct(file, found, body.Video ?? [], body.Audio ?? [])) continue;
                        (play, probe, direct, track) = (file, found, true, same is null ? null : track);
                        break;
                    }
                }
                if (!direct && (probe.Video is null || probe.Duration <= 0))
                    return Error(StatusCodes.Status409Conflict, "This file has no video RnHuntarr can read.");
                // WATCH-22: the picture as it is, when the file says where its key frames are
                var cuts = !direct && !convert && burn is null && WatchPlan.KeepsPicture(path, original, body.Video ?? [], body.HevcSegments, body.Hdr) && MatroskaIndex.KeyFrames(path) is { } keys
                    ? WatchPlan.Cuts(keys, original) : null;
                var skips = WatchPlan.Skips(original);
                if (s.FindIntros && seriesId > 0) skips = [.. (await IntroFinder.Of(db, id, fileId, path, ct)).Where(f => !skips.Exists(p => p.Kind == f.Kind)).Concat(skips).OrderBy(p => p.From)]; // WATCH-43, 60
                var user = LikeEndpoints.UserId(ctx);
                var place = await db.WatchProgress.Where(p => p.UserId == user && p.InstanceId == id && p.ItemId == itemId).Select(p => new { p.Position, p.UpdatedAt }).SingleOrDefaultAsync(ct);
                var tv = body.Tv ? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)) : null;
                var added = sessions.Add(play, probe, direct, subtitles, burn, cuts, Look, quality, tv, words);
                if (added is not null) sessions.Opened(user, id, itemId, detail is null ? title : $"{title} {detail}");
                if (added is not { } session) return Error(StatusCodes.Status409Conflict, $"{WatchSessions.MaxConverting} videos are being converted to play already. Try again in a few minutes.");
                var (sounds, from, poster) = (WatchAudio.Of(original), place is null ? 0 : WatchPlan.StartAt(place.Position, probe.Duration, clock.GetUtcNow().UtcDateTime - place.UpdatedAt), SearchIndex.Cover(id, images, "poster"));
                if (tv is not null) sessions.Shows(new(session, id, itemId, instance.App.ToString().ToLowerInvariant(), title, detail, poster, seriesId, offered, drawn?.Key, sounds, track, skips,
                    next is null ? null : new(next.ItemId, next.Code, next.Title), from, seriesId > 0 ? seriesId : itemId, certification));
                return Results.Ok(new WatchOut(session, direct ? "direct" : cuts is null ? "converted" : "repackaged", $"/api/{(tv is null ? $"watch/{session}" : $"tv/{tv}")}/{(direct ? tv is null ? "file" : "video.mp4" : "index.m3u8")}", title, detail, probe.Duration,
                        from, next, offered, sounds, track, previous, fileId, WatchPlan.Heights(original.Video), skips, seriesId, s.VideoSeekPictures && probe.Video is not null, WatchPlan.Chapters(original), nextFilm, poster, screen.SecondsLeft));
            }
            catch (Win32Exception)
            {
                return Error(StatusCodes.Status503ServiceUnavailable, "ffmpeg isn't installed, so videos can't be played. RnHuntarr's Docker image has it.");
            }
            catch (EncodeException e)
            {
                return Error(StatusCodes.Status409Conflict, UserAccess.Message(ctx, e.Message, "The server can't read this video."));
            }
        });
    }

    /// <summary>A show's episodes: the cached ones only while fresh and, when it is given, knowing this episode's file.</summary>
    internal static async Task<List<SonarrEpisode>> Show(ArrCache cache, Instance instance, ArrClient client, int seriesId, SonarrEpisode? episode, CancellationToken ct)
    {
        var read = await LibraryEndpoints.Episodes(cache, instance, client, seriesId, false, ct);
        if (read.State == CacheState.Stale || (episode is not null && !read.Value.Episodes.Any(e => e.Id == episode.Id && e.EpisodeFileId == episode.EpisodeFileId)))
            read = await LibraryEndpoints.Episodes(cache, instance, client, seriesId, true, ct);
        return read.Value.Episodes;
    }

    /// <summary>The show and the episodes that share this one's file.</summary>
    internal static (int Series, List<int> Ids) Items(List<SonarrEpisode> show, SonarrEpisode e) =>
        (e.SeriesId, [.. show.Where(x => e.HasFile && x.EpisodeFileId == e.EpisodeFileId).Select(x => x.Id).Append(e.Id).Distinct()]);

    private static NextOut Named(SonarrEpisode e) => new(e.Id, Code(e.SeasonNumber, e.EpisodeNumber), e.Title);
    internal static string Code(int season, int episode) => $"S{season:00}E{episode:00}";

    private static IResult Ended() => Error(StatusCodes.Status404NotFound, "This stream has ended.");
    private static IResult Error(int status, string error) => Results.Json(new { error }, statusCode: status);
}
