using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Subtitles;

namespace RnHuntarr.Transcode;

/// <summary>VENC-02: a Sonarr episode file or Radarr movie file: its show or movie, season (0 for a movie) and paths, as the *arr gives them.</summary>
public sealed record VideoFile(int Id, int MediaId, int Season, string? Path);

/// <summary>LIB-79: a video, audio or subtitle track, as the media info dialog shows it; 0, null or "" where the file doesn't say.
/// Extra: a commentary or a description for the blind. Hdr: "HDR10", "HLG", "Dolby Vision" or two of them.</summary>
public sealed record TrackDetails(string Type, string Codec, string? Profile, string? Language, string? Title, bool Default, bool Forced, bool Sdh, bool Extra,
    int Width, int Height, double FrameRate, int BitDepth, string Hdr, int Channels, string? Layout, int SampleRate, long BitRate);
/// <summary>LIB-79: a video file; Duration in seconds, BitRate in bits a second.</summary>
public sealed record MediaDetails(string? Container, double Duration, long BitRate, List<TrackDetails> Tracks);

/// <summary>VENC-02/05/06: queuing Sonarr and Radarr files to encode, and downloading or deleting a file's encoded copy.</summary>
public static class VideoEndpoints
{
    public sealed record MoveBody(int? Index);
    public sealed record JobsBody(List<long>? JobIds, int? Index);

    public static void MapVideoEndpoints(this IEndpointRouteBuilder app)
    {
        // VENC-02: every downloaded episode of a season.
        app.MapPost("/api/instances/{id:guid}/series/{seriesId:int}/seasons/{season:int}/encode", (Guid id, int seriesId, int season, HuntarrDb db,
                ArrClientFactory arr, HandBrake handBrake, Encoder encoder, EncodePaths paths, CancellationToken ct) =>
            EncodeSeries(id, seriesId, season, db, arr, handBrake, encoder, paths, ct));

        // VENC-02: every downloaded episode of a show, every season.
        app.MapPost("/api/instances/{id:guid}/series/{seriesId:int}/encode", (Guid id, int seriesId, HuntarrDb db,
                ArrClientFactory arr, HandBrake handBrake, Encoder encoder, EncodePaths paths, CancellationToken ct) =>
            EncodeSeries(id, seriesId, null, db, arr, handBrake, encoder, paths, ct));

        // VENC-02: one episode file (Sonarr) or movie file (Radarr). VENC-18: ?preset= encodes a movie as an extra version with that preset.
        app.MapPost("/api/instances/{id:guid}/videofiles/{fileId:int}/encode", (Guid id, int fileId, string? preset, HuntarrDb db, ArrClientFactory arr,
                HandBrake handBrake, Encoder encoder, EncodePaths paths, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
                preset is not null && instance.App != ArrApp.Radarr
                    ? Results.ValidationProblem(new Dictionary<string, string[]> { ["preset"] = ["Only Radarr movies can have several encoded versions."] })
                    : await File(db, client, instance.App, fileId, ct) is not { } file ? Results.NotFound()
                    : await Enqueue(db, id, instance.App, [file], handBrake, encoder, paths, ct, preset)));

        // VENC-05: the original file, or with ?encoded=true its encoded copy (VENC-18: &version= one of its versions), as a download. The
        // paths come from the *arr, never the request.
        app.MapGet("/api/instances/{id:guid}/videofiles/{fileId:int}/download", (Guid id, int fileId, bool? encoded, string? version, HttpContext ctx, HuntarrDb db,
                ArrClientFactory arr, EncodePaths paths, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (ScreenTime.NoDownload(ctx) is { } refused) return refused; // USERS-38
                var (_, path, error) = await OnDisk(ctx, db, client, instance.App, fileId, encoded, version, paths, ct);
                return path is null ? error! : TypedResults.PhysicalFile(path, VideoTypes.GetValueOrDefault(Path.GetExtension(path), "application/octet-stream"),
                    Path.GetFileName(path), enableRangeProcessing: true);
            }));

        // MEDIA-42: a season's downloaded episodes as one zip.
        app.MapGet("/api/instances/{id:guid}/series/{seriesId:int}/seasons/{season:int}/download", (Guid id, int seriesId, int season, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Sonarr, id, db, arr, ct, async (client, _) =>
            {
                if (ScreenTime.NoDownload(ctx) is { } refused) return refused; // USERS-38
                var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                var paths = (await client.Get<List<SonarrEpisodeFile>>($"episodefile?seriesId={seriesId}", ct)).Where(f => f.SeasonNumber == season).Select(f => s.LocalPath(ArrApp.Sonarr, f.Path))
                    .OfType<string>().Where(p => EncodePaths.VideoExtensions.Contains(Path.GetExtension(p))).Select(Path.GetFullPath).Order(StringComparer.OrdinalIgnoreCase).ToList();
                if (paths.Count == 0) return Results.Json(new { error = "This season has no downloaded episodes." }, statusCode: StatusCodes.Status404NotFound);
                if (paths.Find(p => !System.IO.File.Exists(p)) is { } gone)
                    return Results.Json(new { error = UserAccess.Message(ctx, $"RnHuntarr can't find {gone}. {NotFound(ArrApp.Sonarr)}", UserAccess.FileGone) }, statusCode: StatusCodes.Status404NotFound);
                var title = (await client.Get<SonarrSeriesTitle>($"series/{seriesId}", ct)).Title;
                return LibraryEndpoints.Zip(ctx, paths, $"{title} - {(season == 0 ? "Specials" : $"Season {season}")}", "season", ct);
            }));

        // LIB-79: what's in the original file or an encoded copy (as VENC-05's download), and the subtitle files beside it.
        app.MapGet("/api/instances/{id:guid}/videofiles/{fileId:int}/info", (Guid id, int fileId, bool? encoded, string? version, HttpContext ctx, HuntarrDb db,
                ArrClientFactory arr, EncodePaths paths, Ffmpeg ffmpeg, Media.MediaScanner scanner, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                var (file, path, error) = await OnDisk(ctx, db, client, instance.App, fileId, encoded, version, paths, ct);
                if (path is null) return error!;
                try
                {
                    return Results.Ok(new
                    {
                        Name = Path.GetFileName(path),
                        Size = new FileInfo(path).Length,
                        Details = encoded == true ? await ffmpeg.Details(path, ct) : await scanner.Details(id, file! with { Path = path }, ct), // SCAN-04
                        SubtitleFiles = SubtitleFiles.For(path, SubtitleFiles.In(Path.GetDirectoryName(path)!) ?? []).Select(f => new { Name = Path.GetFileName(f.File), f.Language, f.Forced, f.Sdh }),
                    });
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    return Results.Json(new { error = "ffprobe isn't installed, so files can't be read. RnHuntarr's Docker image has it." }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
                catch (Exception e) when (e is EncodeException or IOException or UnauthorizedAccessException)
                {
                    return Conflict(e.Message);
                }
            }));

        // SCAN-05: how far the background scan of the media files is.
        app.MapGet("/api/media-scan", async (HuntarrDb db, Media.MediaScanner scanner, CancellationToken ct) => Results.Ok(new
        {
            scanner.Enabled, scanner.Status.Running, scanner.Status.Done, scanner.Status.Total, scanner.Status.Unseen, scanner.Status.FinishedAt,
            Files = await db.MediaFiles.CountAsync(ct),
            Unreadable = await db.MediaFiles.CountAsync(f => f.Error != null, ct),
        }));

        // VENC-06: deletes a file's encoded copy, or with ?version= one of its versions (the original is untouched). The UI asks first.
        app.MapDelete("/api/instances/{id:guid}/videofiles/{fileId:int}/encoded", (Guid id, int fileId, string? version, HuntarrDb db, ArrClientFactory arr,
                EncodePaths paths, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (await File(db, client, instance.App, fileId, ct) is not { } file
                    || Copy(paths, instance.App, file.Path, version) is not { } path)
                    return Results.NotFound();
                try
                {
                    System.IO.File.Delete(path);
                    paths.PruneEmpty(instance.App, Path.GetDirectoryName(path)); // VENC-14: no empty folders left behind
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return Results.Json(new { error = $"Can't delete {Path.GetFileName(path)}: {e.Message} Is the video folder mounted read-write?" },
                        statusCode: StatusCodes.Status409Conflict);
                }
                return Results.NoContent();
            }));

        // VENC-14: copies whose original is gone: list them (with their size), then delete them and the folders that empties.
        app.MapGet("/api/encoding/leftovers", (EncodePaths paths) =>
        {
            var files = paths.Leftovers().Select(f => new { Path = f, Size = new FileInfo(f).Length }).ToList();
            return Results.Ok(new { Files = files, Size = files.Sum(f => f.Size) });
        });
        app.MapDelete("/api/encoding/leftovers", (EncodePaths paths, ILogger<Encoder> log) =>
        {
            var (deleted, freed, errors) = (0, 0L, new List<string>());
            foreach (var f in paths.Leftovers())
            {
                try
                {
                    var size = new FileInfo(f).Length;
                    System.IO.File.Delete(f);
                    (deleted, freed) = (deleted + 1, freed + size);
                    paths.PruneEmpty(f.StartsWith(Path.GetFullPath(paths.VideoRoot(ArrApp.Sonarr)), StringComparison.Ordinal) ? ArrApp.Sonarr : ArrApp.Radarr,
                        Path.GetDirectoryName(f));
                    log.LogInformation("Deleted leftover copy {Path}", f);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"{Path.GetFileName(f)}: {e.Message}");
                }
            }
            return errors.Count == 0 ? Results.Ok(new { Deleted = deleted, Freed = freed })
                : Results.Json(new { error = string.Join(" ", errors.Take(5)), deleted, freed }, statusCode: StatusCodes.Status409Conflict);
        });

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
            body.Index is not { } index ? Required("index")
                : await Encoder.Move(db, [jobId], index, ct) > 0 ? Results.NoContent()
                : Results.Json(new { error = "Only a waiting file can be moved." }, statusCode: StatusCodes.Status409Conflict));

        // ENC-40: the same for several jobs. Those not waiting (or not held) any more are left alone; the answer says how many it was done to.
        app.MapPost("/api/encoding/hold", async (JobsBody body, HuntarrDb db, CancellationToken ct) =>
            body.JobIds is not { } ids ? Required("job_ids") : Results.Ok(new { Jobs = await Encoder.HoldWaiting(db, ids, ct) }));
        app.MapPost("/api/encoding/release", async (JobsBody body, HuntarrDb db, Encoder encoder, CancellationToken ct) =>
            body.JobIds is not { } ids ? Required("job_ids") : Results.Ok(new { Jobs = await encoder.ReleaseHeld(db, ids, ct) }));
        app.MapPost("/api/encoding/move", async (JobsBody body, HuntarrDb db, CancellationToken ct) =>
            body.JobIds is not { } ids ? Required("job_ids") : body.Index is not { } index ? Required("index")
                : Results.Ok(new { Jobs = await Encoder.Move(db, ids, index, ct) }));
    }

    private static IResult Required(string field) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = ["Required."] });

    /// <summary>VENC-02: queues a show's downloaded episode files, of one season or (null) all of them.</summary>
    private static Task<IResult> EncodeSeries(Guid id, int seriesId, int? season, HuntarrDb db, ArrClientFactory arr, HandBrake handBrake,
            Encoder encoder, EncodePaths paths, CancellationToken ct) =>
        LibraryEndpoints.With(ArrApp.Sonarr, id, db, arr, ct, async (client, _) =>
        {
            var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var files = (await client.Get<List<SonarrEpisodeFile>>($"episodefile?seriesId={seriesId}", ct))
                .Where(f => season is null || f.SeasonNumber == season)
                .Select(f => new VideoFile(f.Id, seriesId, f.SeasonNumber, s.LocalPath(ArrApp.Sonarr, f.Path)));
            return await Enqueue(db, id, ArrApp.Sonarr, files, handBrake, encoder, paths, ct);
        });

    /// <summary>VENC-05: where the original file or its encoded copy is, when it's there; else the answer that says why not.</summary>
    internal static async Task<(VideoFile? File, string? Path, IResult? Error)> OnDisk(HttpContext ctx, HuntarrDb db, ArrClient client, ArrApp app, int fileId, bool? encoded, string? version,
        EncodePaths paths, CancellationToken ct)
    {
        if (await File(db, client, app, fileId, ct) is not { Path: { } source } file) return (null, null, Results.NotFound());
        if (!EncodePaths.VideoExtensions.Contains(Path.GetExtension(source))) // VENC-05: only video files, whatever the *arr says
            return (null, null, Results.Json(new { error = "Not a video file." }, statusCode: StatusCodes.Status415UnsupportedMediaType));
        var path = encoded == true ? Copy(paths, app, source, version) : Path.GetFullPath(source);
        if (path is null) return (null, null, Results.Json(new { error = "This file has no encoded copy." }, statusCode: StatusCodes.Status404NotFound));
        return System.IO.File.Exists(path) ? (file, path, null)
            : (null, null, Results.Json(new { error = UserAccess.Message(ctx, $"RnHuntarr can't find {path}. {NotFound(app)}", UserAccess.FileGone) }, statusCode: StatusCodes.Status404NotFound));
    }

    /// <summary>VENC-18: a file's plain copy, or the version asked for, picked from those on disk: the request never makes a path.</summary>
    private static string? Copy(EncodePaths paths, ArrApp app, string? source, string? version) =>
        version is null ? paths.EncodedFor(app, source)
            : app == ArrApp.Radarr ? paths.Versions(source).FirstOrDefault(v => v.Version == version).Path : null;

    /// <summary>VENC-16: what to tell someone whose Sonarr or Radarr file isn't where RnHuntarr looked.</summary>
    public static string NotFound(ArrApp app)
    {
        var (name, folder) = app == ArrApp.Sonarr ? ("Sonarr", "/tv") : ("Radarr", "/movies");
        return $"Mount your {name} folder in RnHuntarr (read-only is enough), at {folder} or the path {name} uses, and if they differ, " +
            $"set {name}'s folder under Settings → Encoding → {name} so RnHuntarr can translate its paths.";
    }

    /// <summary>A Sonarr episode file or Radarr movie file, its path as RnHuntarr sees it (VENC-16).</summary>
    internal static async Task<VideoFile?> File(HuntarrDb db, ArrClient client, ArrApp app, int fileId, CancellationToken ct) =>
        await File(await db.GeneralSettings.AsNoTracking().SingleAsync(ct), client, app, fileId, ct);

    internal static async Task<VideoFile?> File(GeneralSettings s, ArrClient client, ArrApp app, int fileId, CancellationToken ct)
    {
        if (app == ArrApp.Sonarr)
        {
            var f = await client.Get<SonarrEpisodeFile>($"episodefile/{fileId}", ct);
            return new VideoFile(f.Id, f.SeriesId, f.SeasonNumber, s.LocalPath(app, f.Path));
        }
        if (app != ArrApp.Radarr) return null;
        var m = await client.Get<RadarrMovieFile>($"moviefile/{fileId}", ct);
        return new VideoFile(m.Id, m.MovieId, 0, s.LocalPath(app, m.Path));
    }

    private static async Task<IResult> Enqueue(HuntarrDb db, Guid id, ArrApp app, IEnumerable<VideoFile> files, HandBrake handBrake,
        Encoder encoder, EncodePaths paths, CancellationToken ct, string? versionPreset = null)
    {
        var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        var (preset, error) = await Preset(s, app, handBrake, paths, ct, versionPreset);
        return preset is null ? Conflict(error!) : Results.Ok(new { Queued = await encoder.EnqueueVideo(db, id, app, files, preset, HandBrake.Options(s), ct, versionPreset is not null) });
    }

    /// <summary>The app's preset, or the one asked for (VENC-18), when its files can be encoded now; else why not.</summary>
    public static async Task<(HandBrakePreset? Preset, string? Error)> Preset(GeneralSettings s, ArrApp app, HandBrake handBrake, EncodePaths paths,
        CancellationToken ct, string? wanted = null)
    {
        var (on, name) = app == ArrApp.Sonarr ? (s.VideoEncodingSonarr, s.VideoPresetSonarr) : (s.VideoEncodingRadarr, s.VideoPresetRadarr);
        name = wanted ?? name;
        if (!on) return (null, $"Turn on {app} encoding in Settings → Encoding first.");
        // VENC-04: not into the container's own disk, where the copies would be lost
        if (!Directory.Exists(paths.VideoDir) || !EncodingEndpoints.Writable(paths.VideoDir))
            return (null, $"The video folder {paths.VideoDir} isn't mounted or isn't writable: mount a folder there, read-write (VIDEO_DIR).");
        var presets = await handBrake.Presets(ct);
        if (presets.Count == 0) return (null, "HandBrakeCLI isn't installed, so files can't be encoded.");
        if (presets.FirstOrDefault(p => p.Name == name) is not { } preset) return (null, $"HandBrake has no preset called {name}: pick another{(wanted is null ? " in Settings → Encoding" : "")}.");
        if (preset.Hardware is { } hw && !(await handBrake.HardwareEncoders(ct)).Contains(hw))
            return (null, $"{name} needs a {hw.ToUpperInvariant()} hardware encoder, and HandBrake found none: pass the GPU to the container, or pick another preset.");
        return (preset, null);
    }

    private static IResult Conflict(string error) => Results.Json(new { error }, statusCode: StatusCodes.Status409Conflict);

    private static readonly Dictionary<string, string> VideoTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mkv"] = "video/x-matroska", [".mp4"] = "video/mp4", [".m4v"] = "video/mp4", [".avi"] = "video/x-msvideo", [".webm"] = "video/webm",
        [".mov"] = "video/quicktime", [".ts"] = "video/mp2t", [".m2ts"] = "video/mp2t", [".wmv"] = "video/x-ms-wmv", [".mpg"] = "video/mpeg",
        [".mpeg"] = "video/mpeg", [".flv"] = "video/x-flv", [".ogm"] = "video/ogg", [".divx"] = "video/x-msvideo",
    };
}
