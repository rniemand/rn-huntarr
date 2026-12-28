using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Subtitles;
using RnHuntarr.Transcode;

namespace RnHuntarr.Watch;

/// <summary>AudioLanguage: the one this account's player goes by; Quiet: no message once it is made, as the app asked by itself (MEDIA-76).</summary>
public sealed record PhoneVideoBody(int Height, string? AudioLanguage = null, bool Quiet = false);
/// <summary>State: waiting, making, ready or failed; Progress: 0 to 1; Size: the most it can be, until it is ready; File: where to save it from.</summary>
public sealed record PhoneVideoOut(long Id, string Title, string Url, int Height, long Size, string State, double? Progress, string? Error, DateTime? KeptUntil, string? File, Guid InstanceId, int ItemId, int FileId);
public sealed record PhoneSubtitleOut(string? Language, string Label, bool Forced, bool Sdh, string Text);

/// <summary>MEDIA-74: asking for a movie or episode as a smaller MP4, and saving it once it is made. Each account sees its own.</summary>
public static class PhoneVideoEndpoints
{
    public static void MapPhoneVideoEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/phone-videos", async (HttpContext ctx, HuntarrDb db, PhoneVideos videos, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            return (await db.PhoneVideos.AsNoTracking().Where(v => v.UserId == user).OrderBy(v => v.Id).ToListAsync(ct)).Select(v => Out(v, videos)).ToList();
        });

        app.MapDelete("/api/phone-videos/{videoId:long}", async (long videoId, HttpContext ctx, HuntarrDb db, PhoneVideos videos, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            await db.PhoneVideos.Where(v => v.Id == videoId && v.UserId == user).ExecuteDeleteAsync(ct);
            await videos.Tidy(db, ct);
            return Results.NoContent();
        });

        // The routes name the original's file, so that an age limit (USERS-36) stops both.
        app.MapPost("/api/instances/{id:guid}/videofiles/{fileId:int}/phone", (Guid id, int fileId, PhoneVideoBody body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, EncodePaths paths, Ffmpeg ffmpeg,
                PhoneVideos videos, TimeProvider clock, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (ScreenTime.NoDownload(ctx) is { } refused) return refused; // USERS-38
                if (Array.Find(PhoneVideos.Sizes, s => s.Height == body.Height) is not { } size) return Results.ValidationProblem(new Dictionary<string, string[]> { ["height"] = ["Choose 720 or 480."] });
                var (file, path, error) = await VideoEndpoints.OnDisk(ctx, db, client, instance.App, fileId, null, null, paths, ct);
                if (path is null) return error!;
                MediaProbe probe;
                try { probe = await ffmpeg.Probe(path, ct); }
                catch (Win32Exception) { return Error(StatusCodes.Status503ServiceUnavailable, "ffmpeg isn't installed, so videos can't be converted. RnHuntarr's Docker image has it."); }
                catch (EncodeException e) { return Error(StatusCodes.Status409Conflict, UserAccess.Message(ctx, e.Message, "The server can't read this video.")); }
                if (probe.Video is null || probe.Duration <= 0) return Error(StatusCodes.Status409Conflict, "This file has no video RnHuntarr can read.");

                var (user, original, track) = (LikeEndpoints.UserId(ctx), new FileInfo(path), WatchAudio.Pick(probe, null, body.AudioLanguage));
                var (title, item) = await About(client, instance.App, file!, ct);
                var key = PhoneVideos.KeyOf(original, size.Height, track);
                var video = new PhoneVideo
                {
                    UserId = user, InstanceId = id, FileId = fileId, ItemId = item, Title = title, Path = path, Height = size.Height, Track = track, Key = key,
                    Url = $"/media/{(instance.App == ArrApp.Radarr ? "movie" : "show")}/{id}/{file!.MediaId}", Size = PhoneVideos.Estimate(probe, original.Length, size), CreatedAt = clock.GetUtcNow().UtcDateTime, Told = body.Quiet,
                };
                await videos.Files.WaitAsync(ct);
                try
                {
                    var (all, there) = (await db.PhoneVideos.ToListAsync(ct), File.Exists(videos.FileOf(key)));
                    if (all.Find(v => v.UserId == user && v.Key == key) is { } mine)
                    {
                        if (mine.Error is null && (mine.ReadyAt is null || there)) return Results.Ok(Out(mine, videos)); // asked for already
                        db.PhoneVideos.Remove(mine); // try again
                    }
                    if (there && all.Find(v => v.Key == key && v.ReadyAt is not null) is { } made) (video.ReadyAt, video.Size, video.Told) = (clock.GetUtcNow().UtcDateTime, made.Size, true); // somebody else has it
                    else
                    {
                        if (all.Count(v => v.UserId == user && v.ReadyAt is null && v.Error is null) >= PhoneVideos.MostWaiting)
                            return Error(StatusCodes.Status409Conflict, $"{PhoneVideos.MostWaiting} of your videos are waiting already. Try again when some are done.");
                        if (all.Where(v => v.Error is null && v.Key != key).DistinctBy(v => v.Key).Sum(v => v.Size) + video.Size > PhoneVideos.Most)
                            return Error(StatusCodes.Status409Conflict, $"The videos made for phones take all the room there is for them on the server ({PhoneVideos.Most / 1_000_000_000} GB). Remove some under Downloads, or try again in a few days.");
                    }
                    db.PhoneVideos.Add(video);
                    await db.SaveChangesAsync(ct);
                }
                finally { videos.Files.Release(); }
                videos.Wake();
                return Results.Ok(Out(video, videos));
            }));

        app.MapGet("/api/instances/{id:guid}/videofiles/{fileId:int}/phone/{videoId:long}", async (Guid id, int fileId, long videoId, HttpContext ctx, HuntarrDb db, PhoneVideos videos, CancellationToken ct) =>
        {
            if (ScreenTime.NoDownload(ctx) is { } refused) return refused;
            if (await Ready(id, fileId, videoId, ctx, db, videos, ct) is not { } video) return Gone;
            var name = string.Concat($"{video.Title.Replace(" · ", " - ")} {video.Height}p.mp4".Select(c => "\\/:*?\"<>|".Contains(c) || char.IsControl(c) ? '_' : c));
            return TypedResults.PhysicalFile(videos.FileOf(video.Key), "video/mp4", name, enableRangeProcessing: true);
        });

        // MEDIA-75: what is in the file as WebVTT, for browsers that show no subtitles of an MP4.
        app.MapGet("/api/instances/{id:guid}/videofiles/{fileId:int}/phone/{videoId:long}/subtitles", async (Guid id, int fileId, long videoId, HttpContext ctx, HuntarrDb db, PhoneVideos videos, CancellationToken ct) =>
        {
            if (ScreenTime.NoDownload(ctx) is { } refused) return refused;
            if (await Ready(id, fileId, videoId, ctx, db, videos, ct) is not { } video) return Gone;
            try { return Results.Ok(await videos.Subtitles(videos.FileOf(video.Key), ct)); }
            catch (Exception e) when (e is Win32Exception or EncodeException) { return Error(StatusCodes.Status409Conflict, "The subtitles of this video can't be read."); }
        });
    }

    private static readonly IResult Gone = Error(StatusCodes.Status404NotFound, "This video isn't there any more. Ask for it again.");
    /// <summary>This account's, once it is made.</summary>
    private static async Task<PhoneVideo?> Ready(Guid id, int fileId, long videoId, HttpContext ctx, HuntarrDb db, PhoneVideos videos, CancellationToken ct)
    {
        var user = LikeEndpoints.UserId(ctx);
        var video = await db.PhoneVideos.AsNoTracking().SingleOrDefaultAsync(v => v.Id == videoId && v.UserId == user && v.InstanceId == id && v.FileId == fileId && v.ReadyAt != null, ct);
        return video is not null && File.Exists(videos.FileOf(video.Key)) ? video : null;
    }

    private static IResult Error(int status, string error) => Results.Json(new { error }, statusCode: status);

    private static PhoneVideoOut Out(PhoneVideo v, PhoneVideos videos)
    {
        var progress = v is { ReadyAt: null, Error: null } ? videos.Progress(v.Key) : null;
        return new(v.Id, v.Title, v.Url, v.Height, v.Size, v.Error is not null ? "failed" : v.ReadyAt is not null ? "ready" : progress is null ? "waiting" : "making", progress, v.Error,
            v.ReadyAt is { } at ? DateTime.SpecifyKind(at + PhoneVideos.Kept, DateTimeKind.Utc) : null, v.ReadyAt is null ? null : $"/api/instances/{v.InstanceId}/videofiles/{v.FileId}/phone/{v.Id}", v.InstanceId, v.ItemId, v.FileId);
    }

    private static async Task<(string Title, int Item)> About(ArrClient client, ArrApp app, VideoFile file, CancellationToken ct)
    {
        if (app == ArrApp.Radarr)
        {
            var m = await client.Get<RadarrMovieIn>($"movie/{file.MediaId}", ct);
            return (m.Year > 0 ? $"{m.Title} ({m.Year})" : m.Title, m.Id);
        }
        var show = (await client.Get<SonarrSeriesTitle>($"series/{file.MediaId}", ct)).Title ?? "Episode";
        var episodes = (await client.Get<List<SonarrEpisode>>($"episode?seriesId={file.MediaId}", ct)).Where(e => e.EpisodeFileId == file.Id).OrderBy(e => e.EpisodeNumber).ToList();
        if (episodes.Count == 0) return (show, 0);
        var code = $"S{episodes[0].SeasonNumber:00}{string.Join("-", episodes.Select(e => $"E{e.EpisodeNumber:00}"))}";
        return ($"{show} {code}{(string.IsNullOrEmpty(episodes[0].Title) ? "" : $" · {episodes[0].Title}")}", episodes[0].Id);
    }
}
