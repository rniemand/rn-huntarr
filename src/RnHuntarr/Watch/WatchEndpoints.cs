using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Transcode;

namespace RnHuntarr.Watch;

/// <summary>WATCH-01/02/10: playing a Sonarr episode or Radarr movie in the browser.</summary>
public static class WatchEndpoints
{
    /// <summary>The codecs the browser decodes, by ffmpeg's names; Convert: don't play the file as it is.</summary>
    public sealed record WatchBody(List<string>? Video, List<string>? Audio, bool Convert = false);
    public sealed record WatchOut(Guid Session, string Mode, string Url, string Title, string? Detail, double Duration);

    public static void MapWatchEndpoints(this IEndpointRouteBuilder app)
    {
        // The item is Sonarr's episode or Radarr's movie; the paths come from the *arr, never the request (WATCH-19).
        app.MapPost("/api/instances/{id:guid}/watch/{itemId:int}", (Guid id, int itemId, WatchBody body, HuntarrDb db, ArrClientFactory arr,
                Ffmpeg ffmpeg, EncodePaths paths, WatchSessions sessions, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                string title;
                string? detail = null, path;
                var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                if (instance.App == ArrApp.Sonarr)
                {
                    var e = await client.Get<SonarrEpisode>($"episode/{itemId}", ct);
                    if (!e.HasFile) return Error(StatusCodes.Status404NotFound, "This episode isn't downloaded.");
                    var file = await client.Get<SonarrEpisodeFile>($"episodefile/{e.EpisodeFileId}", ct);
                    title = (await client.Get<SonarrSeriesTitle>($"series/{e.SeriesId}", ct)).Title ?? "";
                    (detail, path) = ($"S{e.SeasonNumber:00}E{e.EpisodeNumber:00}{(string.IsNullOrEmpty(e.Title) ? "" : $" · {e.Title}")}", file.Path);
                }
                else
                {
                    var m = await client.Get<RadarrMovieIn>($"movie/{itemId}", ct);
                    if (m.MovieFile is null) return Error(StatusCodes.Status404NotFound, "This movie isn't downloaded.");
                    (title, path) = (m.Title, m.MovieFile.Path);
                }
                path = s.LocalPath(instance.App, path);
                if (path is null || !EncodePaths.VideoExtensions.Contains(Path.GetExtension(path))) // VENC-05: only video files, whatever the *arr says
                    return Error(StatusCodes.Status415UnsupportedMediaType, "Not a video file.");
                path = Path.GetFullPath(path);
                if (!File.Exists(path)) return Error(StatusCodes.Status404NotFound, $"RnHuntarr can't find {path}. {VideoEndpoints.NotFound(instance.App)}");

                try
                {
                    var original = await ffmpeg.Probe(path, ct);
                    var (play, probe, direct) = (path, original, false);
                    if (!body.Convert)
                    {
                        var copies = instance.App == ArrApp.Radarr ? paths.Versions(path).Select(v => v.Path)
                            : paths.EncodedFor(instance.App, path) is { } copy ? [copy] : [];
                        foreach (var file in copies.Prepend(path))
                        {
                            MediaProbe found;
                            try { found = file == path ? original : await ffmpeg.Probe(file, ct); }
                            catch (EncodeException) { continue; } // a broken copy doesn't stop the original
                            if (!WatchPlan.Direct(file, found, body.Video ?? [], body.Audio ?? [])) continue;
                            (play, probe, direct) = (file, found, true);
                            break;
                        }
                    }
                    if (!direct && (probe.Video is null || probe.Duration <= 0))
                        return Error(StatusCodes.Status409Conflict, "This file has no video RnHuntarr can read.");
                    return sessions.Add(play, probe, direct) is not { } session
                        ? Error(StatusCodes.Status409Conflict, $"{WatchSessions.MaxConverting} videos are being converted to play already. Close one and try again.")
                        : Results.Ok(new WatchOut(session, direct ? "direct" : "converted", $"/api/watch/{session}/{(direct ? "file" : "index.m3u8")}", title, detail, probe.Duration));
                }
                catch (Win32Exception)
                {
                    return Error(StatusCodes.Status503ServiceUnavailable, "ffmpeg isn't installed, so videos can't be played. RnHuntarr's Docker image has it.");
                }
                catch (EncodeException e)
                {
                    return Error(StatusCodes.Status409Conflict, e.Message);
                }
            }));

        app.MapGet("/api/watch/{session:guid}/file", (Guid session, WatchSessions sessions) =>
            sessions.DirectFile(session) is not { } path || !File.Exists(path) ? Ended()
                : TypedResults.PhysicalFile(path, Path.GetExtension(path).Equals(".webm", StringComparison.OrdinalIgnoreCase) ? "video/webm" : "video/mp4",
                    enableRangeProcessing: true));

        app.MapGet("/api/watch/{session:guid}/index.m3u8", (Guid session, WatchSessions sessions) =>
            sessions.Playlist(session) is { } playlist ? Results.Text(playlist, "application/vnd.apple.mpegurl") : Ended());

        app.MapGet("/api/watch/{session:guid}/{n:int}.ts", async (Guid session, int n, WatchSessions sessions, HttpContext ctx, CancellationToken ct) =>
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
                    SegmentState.Failed => Error(StatusCodes.Status500InternalServerError, value!),
                    SegmentState.Late => Error(StatusCodes.Status503ServiceUnavailable, value!),
                    _ => Ended(),
                };
            }
            catch (IOException) // the stream ended or moved elsewhere just now
            {
                return Error(StatusCodes.Status503ServiceUnavailable, "Another place was asked for.");
            }
        });

        app.MapDelete("/api/watch/{session:guid}", (Guid session, WatchSessions sessions) => sessions.End(session) ? Results.NoContent() : Results.NotFound());
    }

    private static IResult Ended() => Error(StatusCodes.Status404NotFound, "This stream has ended.");
    private static IResult Error(int status, string error) => Results.Json(new { error }, statusCode: status);
}
