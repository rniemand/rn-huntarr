using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Transcode;

/// <summary>ENC-01..07: encoder status, the queue (pause, resume, cancel), queuing an album and restoring originals.</summary>
public static class EncodingEndpoints
{
    private static readonly EncodeStatus[] Finished = [EncodeStatus.Done, EncodeStatus.Skipped, EncodeStatus.Failed, EncodeStatus.Cancelled, EncodeStatus.Restored];

    public static void MapEncodingEndpoints(this IEndpointRouteBuilder app)
    {
        // What the Encoding settings tab shows: the formats, whether ffmpeg is there and whether the backup folder is writable.
        // VENC-03/04: and for video, HandBrake's version and presets and whether the video folder is writable.
        app.MapGet("/api/encoding/status", async (Ffmpeg ffmpeg, HandBrake handBrake, EncodePaths paths, CancellationToken ct) => new
        {
            Ffmpeg = await ffmpeg.Version(ct),
            BackupDir = paths.BackupDir,
            BackupWritable = Writable(paths.BackupDir),
            HandBrake = await handBrake.Version(ct),
            // VENC-13: a hardware preset is available only when HandBrake found that encoder (GPU passed to the container)
            Presets = await handBrake.HardwareEncoders(ct) is var hardware
                ? (await handBrake.Presets(ct)).Select(p => new { p.Category, p.Name, p.Description, p.Container,
                    Available = p.Hardware is null || hardware.Contains(p.Hardware) })
                : null,
            VideoDir = paths.VideoDir,
            VideoWritable = Directory.Exists(paths.VideoDir) && Writable(paths.VideoDir),
            Formats = EncodeFormats.All.Select(f => new
            {
                Key = f.Key, f.Value.Label, f.Value.Extension, Lossless = EncodeFormats.IsLossless(f.Value.Codec),
                Qualities = f.Value.Qualities.Select(q => new { Key = q.Key, q.Value.Label }),
            }),
        });

        // ENC-07: the queue: counts, then queued and running files first, then the latest finished ones.
        // ENC-12: active_page / recent_page page each list by limit.
        app.MapGet("/api/encoding/queue", async (int? limit, [FromQuery(Name = "active_page")] int? activePage, [FromQuery(Name = "recent_page")] int? recentPage, HuntarrDb db, Encoder encoder, CancellationToken ct) =>
        {
            var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var counts = await db.EncodeJobs.Where(j => j.ClearedAt == null).GroupBy(j => j.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
            var take = Math.Clamp(limit ?? 200, 0, 1000);
            var active = await db.EncodeJobs.AsNoTracking()
                .Where(j => j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running || j.Status == EncodeStatus.Held)
                .OrderByDescending(j => j.Status == EncodeStatus.Running).ThenBy(j => j.Position ?? j.Id).ThenBy(j => j.Id).Skip(Skip(activePage, take)).Take(take).ToListAsync(ct);
            var done = await db.EncodeJobs.AsNoTracking().Where(j => Finished.Contains(j.Status) && j.ClearedAt == null)
                .OrderByDescending(j => j.FinishedAt).ThenByDescending(j => j.Id).Skip(Skip(recentPage, take)).Take(take).ToListAsync(ct);
            foreach (var j in active.Concat(done).Where(j => j.Status != EncodeStatus.Skipped || j.App != ArrApp.Lidarr)) j.Command = EncodeFormats.Command(j); // ENC-09
            foreach (var j in active.Where(j => j.Status == EncodeStatus.Running))
                (j.Progress, j.EtaSeconds) = (encoder.ProgressOf(j.Id), encoder.EtaOf(j.Id)); // VENC-10, ENC-13
            foreach (var j in active.Where(j => j.SizeBefore is null)) // ENC-19: the size of a file still waiting, read from disk
                j.SizeBefore = new FileInfo(j.SourcePath) is { Exists: true } file ? file.Length : null; // one look: the encoder may replace the file meanwhile
            return new
            {
                Enabled = settings.EncodingEnabled,
                Sonarr = settings.VideoEncodingSonarr, // VENC-01
                Radarr = settings.VideoEncodingRadarr,
                Format = settings.EncodingFormat, // ENC-11: the artist page offers Encode for albums not in it
                encoder.Paused,
                LowMemory = encoder.LowMemory && counts.GetValueOrDefault(EncodeStatus.Queued) > 0, // VENC-21
                encoder.Progress, // ENC-10
                Queued = counts.GetValueOrDefault(EncodeStatus.Queued),
                Running = counts.GetValueOrDefault(EncodeStatus.Running),
                Held = counts.GetValueOrDefault(EncodeStatus.Held), // VENC-07
                Finished = Finished.Sum(s => counts.GetValueOrDefault(s)),
                Active = active,
                Recent = done,
            };
        });

        app.MapPost("/api/encoding/pause", (Encoder encoder) => { encoder.Pause(); return Results.NoContent(); });
        app.MapPost("/api/encoding/resume", (Encoder encoder) => { encoder.Resume(); return Results.NoContent(); });
        app.MapPost("/api/encoding/cancel", async (HuntarrDb db, Encoder encoder, CancellationToken ct) =>
            Results.Ok(new { Cancelled = await encoder.CancelAll(db, ct) }));

        // Clears finished files from the list, except encoded ones whose original can still be restored. ENC-16: encoded music
        // files are only hidden, for the Music Compression report.
        app.MapDelete("/api/encoding/finished", async (HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var cleared = db.EncodeJobs.Where(j => Finished.Contains(j.Status) && j.ClearedAt == null && !(j.Status == EncodeStatus.Done && j.BackupPath != null));
            var hidden = await cleared.Where(j => j.Status == EncodeStatus.Done && j.App == ArrApp.Lidarr)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.ClearedAt, clock.GetUtcNow().UtcDateTime), ct);
            return Results.Ok(new { Deleted = hidden + await cleared.Where(j => !(j.Status == EncodeStatus.Done && j.App == ArrApp.Lidarr)).ExecuteDeleteAsync(ct) });
        });

        // ENC-20: the History tab: finished files, filtered by name and result, sorted and paged on the server.
        app.MapGet("/api/encoding/history", async (int? page, int? size, string? sort, bool? desc, string? q, string? status, HuntarrDb db, CancellationToken ct) =>
        {
            var jobs = db.EncodeJobs.AsNoTracking().Where(j => Finished.Contains(j.Status) && j.ClearedAt == null);
            if (!string.IsNullOrEmpty(status))
            {
                if (!Enum.TryParse<EncodeStatus>(status, true, out var s) || !Finished.Contains(s))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["status must be done, skipped, failed, cancelled or restored."] });
                jobs = jobs.Where(j => j.Status == s);
            }
            if (q?.Trim().ToLowerInvariant() is { Length: > 0 } text)
                jobs = jobs.Where(j => j.SourcePath.ToLower().Contains(text) || (j.OutputPath != null && j.OutputPath.ToLower().Contains(text)));
            var down = desc ?? sort is null;
            IOrderedQueryable<EncodeJob> sorted = (sort ?? "finished") switch
            {
                "finished" => down ? jobs.OrderByDescending(j => j.FinishedAt) : jobs.OrderBy(j => j.FinishedAt),
                "file" => down ? jobs.OrderByDescending(j => j.SourcePath) : jobs.OrderBy(j => j.SourcePath),
                "status" => down ? jobs.OrderByDescending(j => j.Status) : jobs.OrderBy(j => j.Status),
                "before" => down ? jobs.OrderByDescending(j => j.SizeBefore) : jobs.OrderBy(j => j.SizeBefore),
                "after" => down ? jobs.OrderByDescending(j => j.SizeAfter) : jobs.OrderBy(j => j.SizeAfter),
                "saved" => down ? jobs.OrderByDescending(j => j.SizeBefore - j.SizeAfter) : jobs.OrderBy(j => j.SizeBefore - j.SizeAfter),
                _ => null!,
            };
            if (sorted is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["sort"] = ["sort must be finished, file, status, before, after or saved."] });
            var take = Math.Clamp(size ?? 25, 1, 100);
            var items = await (down ? sorted.ThenByDescending(j => j.Id) : sorted.ThenBy(j => j.Id)).Skip(Skip(page, take)).Take(take).ToListAsync(ct);
            foreach (var j in items.Where(j => j.Status != EncodeStatus.Skipped || j.App != ArrApp.Lidarr)) j.Command = EncodeFormats.Command(j); // ENC-09
            return Results.Ok(new { Total = await jobs.CountAsync(ct), Items = items });
        });

        // ENC-16: Music Compression report: space saved by encoding music, from the sizes logged for each encoded file (restored
        // ones don't count: their original is back). A file encoded more than once counts each time.
        app.MapGet("/api/encoding/reports/music-compression", async (HuntarrDb db, CancellationToken ct) =>
        {
            var jobs = db.EncodeJobs.Where(j => j.App == ArrApp.Lidarr && j.Status == EncodeStatus.Done && j.SizeBefore != null && j.SizeAfter != null);
            var before = await jobs.SumAsync(j => j.SizeBefore!.Value, ct);
            var after = await jobs.SumAsync(j => j.SizeAfter!.Value, ct);
            return new { Files = await jobs.CountAsync(ct), SizeBefore = before, SizeAfter = after, Saved = before - after };
        });

        app.MapPost("/api/encoding/jobs/{jobId:long}/restore", async (long jobId, HuntarrDb db, Encoder encoder, CancellationToken ct) =>
            await db.EncodeJobs.FindAsync([jobId], ct) is not { } job ? Results.NotFound()
                : await encoder.Restore(db, job, ct) is { } error ? Results.Json(new { error }, statusCode: StatusCodes.Status409Conflict)
                : Results.NoContent());

        // ENC-17: download an encoded file's original from the backup folder. The path comes from the job, never the request.
        app.MapGet("/api/encoding/jobs/{jobId:long}/backup", async (long jobId, HuntarrDb db, CancellationToken ct) =>
            await db.EncodeJobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId, ct) is not { Status: EncodeStatus.Done, BackupPath: { } path }
                ? Results.Json(new { error = "This file has no backup." }, statusCode: StatusCodes.Status404NotFound)
                : !File.Exists(path) ? Results.Json(new { error = $"The backup is gone: {path}." }, statusCode: StatusCodes.Status404NotFound)
                : TypedResults.PhysicalFile(path, "application/octet-stream", Path.GetFileName(path), enableRangeProcessing: true));

        // ENC-02: queue an album's files with the current default format and quality.
        app.MapPost("/api/instances/{id:guid}/albums/{albumId:int}/encode", (Guid id, int albumId, HuntarrDb db, ArrClientFactory arr,
                Encoder encoder, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                if (await EncodingOn(db, ct) is not { } settings) return EncodingOff();
                var files = await client.Get<List<LidarrTrackFile>>($"trackfile?albumId={albumId}", ct);
                return Results.Ok(new { Queued = await encoder.Enqueue(db, id, files, settings, ct) });
            }));

        // ENC-02: queue every album of an artist the same way.
        app.MapPost("/api/instances/{id:guid}/artists/{artistId:int}/encode", (Guid id, int artistId, HuntarrDb db, ArrClientFactory arr,
                Encoder encoder, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                if (await EncodingOn(db, ct) is not { } settings) return EncodingOff();
                var files = await client.Get<List<LidarrTrackFile>>($"trackfile?artistId={artistId}", ct);
                return Results.Ok(new { Queued = await encoder.Enqueue(db, id, files, settings, ct) });
            }));

        // ENC-18: one track file, from the Encode candidates list.
        app.MapPost("/api/instances/{id:guid}/trackfiles/{fileId:int}/encode", (Guid id, int fileId, HuntarrDb db, ArrClientFactory arr,
                Encoder encoder, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
                await EncodingOn(db, ct) is not { } settings ? EncodingOff()
                    : Results.Ok(new { Queued = await encoder.Enqueue(db, id, [await client.Get<LidarrTrackFile>($"trackfile/{fileId}", ct)], settings, ct) })));

        // ENC-18: every file in the library still to encode (what Encode would queue), from the cached track file lists.
        app.MapGet("/api/instances/{id:guid}/encoding/candidates", (Guid id, bool? refresh, bool? changed, HttpResponse response, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, Encoder encoder, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                if (await EncodingOn(db, ct) is not { } settings) return EncodingOff();
                var (files, artists) = await Candidates(db, encoder, cache, instance, client, settings, refresh == true, changed == true, response, ct);
                files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(artists.GetValueOrDefault(a.File.ArtistId), artists.GetValueOrDefault(b.File.ArtistId)) is not 0 and var by
                    ? by : StringComparer.Ordinal.Compare(a.File.Path, b.File.Path));
                return Results.Ok(files.Select(c => new // made one by one while sending: there can be 100,000
                {
                    c.File.Id, c.File.Path, c.File.Size, c.File.AlbumId, c.File.ArtistId, Quality = c.File.Quality?.Quality?.Name,
                    ArtistName = artists.GetValueOrDefault(c.File.ArtistId), Folder = Path.GetFileName(Path.GetDirectoryName(c.File.Path)),
                    c.Lossy, FromBackup = c.Backup is not null, // ENC-26
                }));
            }));

        // ENC-18: queue every candidate at once.
        app.MapPost("/api/instances/{id:guid}/encoding/candidates/encode", (Guid id, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, Encoder encoder, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                if (await EncodingOn(db, ct) is not { } settings) return EncodingOff();
                var (files, _) = await Candidates(db, encoder, cache, instance, client, settings, false, false, response, ct);
                return Results.Ok(new { Queued = await encoder.Enqueue(db, id, files.Select(c => c.File), settings, ct) });
            }));

        // What the album page needs: how many of its files are queued, and how many originals can be restored.
        app.MapGet("/api/instances/{id:guid}/albums/{albumId:int}/encoding", async (Guid id, int albumId, HuntarrDb db, CancellationToken ct) =>
        {
            var jobs = db.EncodeJobs.Where(j => j.InstanceId == id && j.AlbumId == albumId);
            return new
            {
                Queued = await jobs.CountAsync(j => j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running, ct),
                Restorable = await jobs.Where(j => j.Status == EncodeStatus.Done && j.BackupPath != null).Select(j => j.BackupPath).Distinct().CountAsync(ct),
            };
        });

        // ENC-05: put back every original of an album that has a backup.
        app.MapPost("/api/instances/{id:guid}/albums/{albumId:int}/restore", async (Guid id, int albumId, HuntarrDb db, Encoder encoder,
            CancellationToken ct) =>
        {
            var jobs = await db.EncodeJobs.Where(j => j.InstanceId == id && j.AlbumId == albumId && j.Status == EncodeStatus.Done && j.BackupPath != null)
                .ToListAsync(ct);
            jobs = [.. jobs.DistinctBy(j => j.BackupPath)]; // ENC-26: a re-encoded file has several jobs, one original
            var errors = new List<string>();
            foreach (var job in jobs)
                if (await encoder.Restore(db, job, ct, rescan: false) is { } error) errors.Add(error);
            if (jobs.Count > errors.Count)
                await encoder.Rescan(db, id, albumId, jobs.Select(j => Path.GetDirectoryName(j.SourcePath)!).Distinct(), ct);
            return errors.Count == 0 ? Results.Ok(new { Restored = jobs.Count })
                : Results.Json(new { error = string.Join(" ", errors), restored = jobs.Count - errors.Count }, statusCode: StatusCodes.Status409Conflict);
        });
    }

    private static async Task<GeneralSettings?> EncodingOn(HuntarrDb db, CancellationToken ct) =>
        await db.GeneralSettings.AsNoTracking().SingleAsync(ct) is { EncodingEnabled: true } s ? s : null;

    private static IResult EncodingOff() =>
        Results.Json(new { error = "Turn on encoding in Settings → Encoding first." }, statusCode: StatusCodes.Status409Conflict);

    /// <summary>ENC-18: the library's files still to encode, and the artists' names. One cached track file list per artist with files.</summary>
    private static async Task<(List<Encoder.Candidate> Files, Dictionary<int, string> Artists)> Candidates(HuntarrDb db, Encoder encoder, ArrCache cache, Instance instance,
        ArrClient client, GeneralSettings settings, bool refresh, bool changedOnly, HttpResponse response, CancellationToken ct)
    {
        var choose = await encoder.Chooser(db, instance.Id, null, settings, ct);
        var found = new List<Encoder.Candidate>();
        var qualities = new Dictionary<string, RadarrQuality>(); // one of each, not one per file
        var (artists, reads) = await LibraryEndpoints.AllFiles(cache, instance, client, refresh, changedOnly,
            (_, files) =>
            {
                foreach (var c in choose(files))
                {
                    var quality = c.File.Quality;
                    if (quality?.Quality?.Name is { } name && !qualities.TryAdd(name, quality)) quality = qualities[name];
                    found.Add(c with { File = c.File with { MediaInfo = null, Quality = quality } }); // the audio details aren't needed, and big
                }
            }, ct);
        ArrCache.Describe(response, reads);
        return (found, artists.ToDictionary(a => a.Id, a => a.ArtistName));
    }

    private static int Skip(int? page, int size) => (int)Math.Min(int.MaxValue, (Math.Max(page ?? 1, 1) - 1L) * size);

    internal static bool Writable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".rnh-write-test");
            lock (Encoder.Probe)
            {
                File.WriteAllText(probe, "");
                File.Delete(probe);
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
