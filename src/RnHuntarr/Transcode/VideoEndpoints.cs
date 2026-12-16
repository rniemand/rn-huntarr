using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Transcode;

/// <summary>VENC-02: a Sonarr episode file or Radarr movie file: its show or movie, season (0 for a movie) and paths, as the *arr gives them.</summary>
public sealed record VideoFile(int Id, int MediaId, int Season, string? Path);

/// <summary>VENC-02/05/06: queuing Sonarr and Radarr files to encode, and downloading or deleting a file's encoded copy.</summary>
public static class VideoEndpoints
{
    public sealed record MoveBody(int? Index);

    public static void MapVideoEndpoints(this IEndpointRouteBuilder app)
    {
        // VENC-02: every downloaded episode of a season.
        app.MapPost("/api/instances/{id:guid}/series/{seriesId:int}/seasons/{season:int}/encode", (Guid id, int seriesId, int season, HuntarrDb db,
                ArrClientFactory arr, HandBrake handBrake, Encoder encoder, EncodePaths paths, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Sonarr, id, db, arr, ct, async (client, _) =>
            {
                var files = (await client.Get<List<SonarrEpisodeFile>>($"episodefile?seriesId={seriesId}", ct))
                    .Where(f => f.SeasonNumber == season).Select(f => new VideoFile(f.Id, seriesId, season, f.Path));
                return await Enqueue(db, id, ArrApp.Sonarr, files, handBrake, encoder, paths, ct);
            }));

        // VENC-02: one episode file (Sonarr) or movie file (Radarr).
        app.MapPost("/api/instances/{id:guid}/videofiles/{fileId:int}/encode", (Guid id, int fileId, HuntarrDb db, ArrClientFactory arr,
                HandBrake handBrake, Encoder encoder, EncodePaths paths, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
                await File(client, instance.App, fileId, ct) is not { } file ? Results.NotFound()
                    : await Enqueue(db, id, instance.App, [file], handBrake, encoder, paths, ct)));

        // VENC-05: the original file, or with ?encoded=true its encoded copy, as a download. The paths come from the *arr, never the request.
        app.MapGet("/api/instances/{id:guid}/videofiles/{fileId:int}/download", (Guid id, int fileId, bool? encoded, HuntarrDb db,
                ArrClientFactory arr, EncodePaths paths, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (await File(client, instance.App, fileId, ct) is not { Path: { } source } file) return Results.NotFound();
                var path = encoded == true ? paths.EncodedFor(instance.App, source) : Path.GetFullPath(source);
                if (path is null) return Results.Json(new { error = "This file has no encoded copy." }, statusCode: StatusCodes.Status404NotFound);
                if (!System.IO.File.Exists(path))
                    return Results.Json(new { error = $"RnHuntarr can't find {path}. Mount your media folder in RnHuntarr at the same path {instance.App} uses." },
                        statusCode: StatusCodes.Status404NotFound);
                return TypedResults.PhysicalFile(path, VideoType(path), Path.GetFileName(path), enableRangeProcessing: true);
            }));

        // VENC-06: deletes a file's encoded copy (the original is untouched). The UI asks first.
        app.MapDelete("/api/instances/{id:guid}/videofiles/{fileId:int}/encoded", (Guid id, int fileId, HuntarrDb db, ArrClientFactory arr,
                EncodePaths paths, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (await File(client, instance.App, fileId, ct) is not { } file
                    || paths.EncodedFor(instance.App, file.Path) is not { } path)
                    return Results.NotFound();
                try
                {
                    System.IO.File.Delete(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return Results.Json(new { error = $"Can't delete {Path.GetFileName(path)}: {e.Message} Is the video folder mounted read-write?" },
                        statusCode: StatusCodes.Status409Conflict);
                }
                return Results.NoContent();
            }));

        // VENC-07: hold a waiting or encoding file, or put a held one back in the queue.
        app.MapPost("/api/encoding/jobs/{jobId:long}/hold", async (long jobId, HuntarrDb db, Encoder encoder, CancellationToken ct) =>
            await db.EncodeJobs.FindAsync([jobId], ct) is not { } job ? Results.NotFound()
                : await encoder.Hold(db, job, ct) ? Results.NoContent()
                : Results.Json(new { error = "Only a waiting or encoding file can be held." }, statusCode: StatusCodes.Status409Conflict));
        app.MapPost("/api/encoding/jobs/{jobId:long}/release", async (long jobId, HuntarrDb db, Encoder encoder, CancellationToken ct) =>
            await db.EncodeJobs.FindAsync([jobId], ct) is not { } job ? Results.NotFound()
                : await encoder.Release(db, job, ct) ? Results.NoContent()
                : Results.Json(new { error = "This file isn't held." }, statusCode: StatusCodes.Status409Conflict));

        // VENC-08: move a waiting file to a place among the waiting files (0 first).
        app.MapPost("/api/encoding/jobs/{jobId:long}/move", async (long jobId, MoveBody body, HuntarrDb db, CancellationToken ct) =>
            body.Index is not { } index ? Results.ValidationProblem(new Dictionary<string, string[]> { ["index"] = ["Required."] })
                : await Encoder.Move(db, jobId, index, ct) ? Results.NoContent()
                : Results.Json(new { error = "Only a waiting file can be moved." }, statusCode: StatusCodes.Status409Conflict));
    }

    private static async Task<VideoFile?> File(ArrClient client, ArrApp app, int fileId, CancellationToken ct)
    {
        if (app == ArrApp.Sonarr)
        {
            var f = await client.Get<SonarrEpisodeFile>($"episodefile/{fileId}", ct);
            return new VideoFile(f.Id, f.SeriesId, f.SeasonNumber, f.Path);
        }
        if (app != ArrApp.Radarr) return null;
        var m = await client.Get<RadarrMovieFile>($"moviefile/{fileId}", ct);
        return new VideoFile(m.Id, m.MovieId, 0, m.Path);
    }

    private static async Task<IResult> Enqueue(HuntarrDb db, Guid id, ArrApp app, IEnumerable<VideoFile> files, HandBrake handBrake,
        Encoder encoder, EncodePaths paths, CancellationToken ct)
    {
        var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        var (on, name) = app == ArrApp.Sonarr ? (s.VideoEncodingSonarr, s.VideoPresetSonarr) : (s.VideoEncodingRadarr, s.VideoPresetRadarr);
        if (!on) return Conflict($"Turn on {app} encoding in Settings → Encoding first.");
        // VENC-04: not into the container's own disk, where the copies would be lost
        if (!Directory.Exists(paths.VideoDir) || !EncodingEndpoints.Writable(paths.VideoDir))
            return Conflict($"The video folder {paths.VideoDir} isn't mounted or isn't writable: mount a folder there, read-write (VIDEO_DIR).");
        var presets = await handBrake.Presets(ct);
        if (presets.Count == 0) return Conflict("HandBrakeCLI isn't installed, so files can't be encoded.");
        if (presets.FirstOrDefault(p => p.Name == name) is not { } preset) return Conflict($"HandBrake has no preset called {name}: pick another in Settings → Encoding.");
        return Results.Ok(new { Queued = await encoder.EnqueueVideo(db, id, app, files, preset, HandBrake.Options(s), ct) });
    }

    private static IResult Conflict(string error) => Results.Json(new { error }, statusCode: StatusCodes.Status409Conflict);

    private static string VideoType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".mkv" => "video/x-matroska",
        ".webm" => "video/webm",
        ".avi" => "video/x-msvideo",
        _ => "application/octet-stream",
    };
}
